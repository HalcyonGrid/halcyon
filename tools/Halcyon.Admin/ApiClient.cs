using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.Admin
{
    /// <summary>An answer of the API, or the failure to get one, in the shape every command reports: <c>{ "error", "message" }</c> and an exit code.</summary>
    internal sealed class ApiFailure : Exception
    {
        public ApiFailure(int status, string code, string message)
            : base(message)
        {
            Status = status;
            Code = code;
        }

        /// <summary>The HTTP status, or 0 when there was no answer.</summary>
        public int Status { get; }

        public string Code { get; }

        public int ExitCode => Status == 401 || Status == 403 ? ExitCodes.NotAuthorised : ExitCodes.Error;
    }

    internal sealed class ApiResponse
    {
        public int Status { get; init; }

        public string Body { get; init; }

        /// <summary>How long the server asked to wait before asking again, if it said.</summary>
        public TimeSpan? RetryAfter { get; init; }

        /// <summary>The server said this is the answer it already gave to the same <c>Idempotency-Key</c> (<c>Idempotent-Replay: true</c>): nothing ran again.</summary>
        public bool Replayed { get; init; }
    }

    /// <summary>
    /// The one place a request leaves this tool. It sends the token as <c>Authorization: Bearer</c> to the routes that need one and to no other, never follows a redirect (the
    /// token would go with it), reads at most <see cref="MaxResponseBytes"/>, retries only what is safe to repeat, and turns every failure into an <see cref="ApiFailure"/> whose
    /// code and message are the server's own (cleaned for a terminal) or the client's. It never prints, and nothing it throws carries a token, a header or a body sent.
    /// </summary>
    internal sealed class ApiClient : IDisposable
    {
        public const int MaxResponseBytes = 8 * 1024 * 1024;

        private const int MaxRetries = 2;
        private static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(10);

        private readonly Uri m_baseUri;
        private readonly string m_token;
        private readonly CliEnvironment m_env;
        private readonly HttpClient m_http;

        public ApiClient(Uri baseUri, string token, CliEnvironment env, TimeSpan timeout)
        {
            m_baseUri = baseUri;
            m_token = token;
            m_env = env;
            m_http = env.Handler != null
                ? new HttpClient(env.Handler, disposeHandler: false)
                : new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = timeout });
            m_http.Timeout = Timeout.InfiniteTimeSpan;
            m_timeout = timeout;
        }

        private readonly TimeSpan m_timeout;

        public void Dispose()
        {
            m_http.Dispose();
        }

        public async Task<ApiResponse> SendAsync(PlannedRequest plan, CancellationToken cancel)
        {
            CommandSpec command = plan.Command;
            // What is safe to send again: a read, and a login (a refusal to issue one, 503 with Retry-After, issued nothing).
            bool repeatable = command.Method == "GET" || command.Route == "/v1/auth/login";

            for (int attempt = 0; ; attempt++)
            {
                ApiResponse response = await SendOnce(plan, cancel);
                if (attempt < MaxRetries && repeatable && (response.Status == 503 || (response.Status == 429 && command.Method == "GET")) && response.RetryAfter is TimeSpan wait && wait <= MaxRetryWait)
                {
                    await m_env.Delay(wait, cancel);
                    continue;
                }

                if (response.Status >= 200 && response.Status < 300)
                    return response;
                throw ToFailure(response);
            }
        }

        private HttpRequestMessage CreateRequest(PlannedRequest plan, string accept)
        {
            Uri uri = new Uri(m_baseUri.GetLeftPart(UriPartial.Authority) + m_baseUri.AbsolutePath.TrimEnd('/') + plan.PathAndQuery);
            HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(plan.Command.Method), uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("halcyon-admin", typeof(ApiClient).Assembly.GetName().Version?.ToString(3) ?? "0"));
            if (plan.Command.NeedsToken)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m_token);
            if (plan.IdempotencyKey != null)
                request.Headers.TryAddWithoutValidation("Idempotency-Key", plan.IdempotencyKey);
            if (plan.Body != null)
                request.Content = new StringContent(plan.Body, new UTF8Encoding(false), "application/json");
            return request;
        }

        /// <summary>
        /// Opens a server-sent event stream and hands each event to <paramref name="onEvent"/> (which returns false to stop) until the server ends the stream, the callback stops it or
        /// <paramref name="cancel"/> is cancelled (which throws <see cref="OperationCanceledException"/>). The timeout bounds the wait for the answer's headers only: a stream is meant to last.
        /// </summary>
        public async Task StreamAsync(PlannedRequest plan, string lastEventId, Func<SseEvent, bool> onEvent, CancellationToken cancel)
        {
            using HttpRequestMessage request = CreateRequest(plan, "text/event-stream");
            if (lastEventId != null)
                request.Headers.TryAddWithoutValidation("Last-Event-ID", lastEventId);

            HttpResponseMessage response;
            using (CancellationTokenSource headers = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                headers.CancelAfter(m_timeout);
                try
                {
                    response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headers.Token);
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    throw new ApiFailure(0, "timeout", "No answer within " + (int)m_timeout.TotalSeconds + " seconds (--timeout changes that).");
                }
                catch (HttpRequestException e)
                {
                    throw new ApiFailure(0, "connection_failed", "Could not reach " + Text.Clean(m_baseUri.Authority, 100) + ": " + Text.Clean(Reason(e), 120) + ".");
                }
            }

            using (response)
            {
                int status = (int)response.StatusCode;
                if (status >= 300 && status < 400)
                    throw new ApiFailure(status, "unexpected_redirect", "The server answered with a redirect, which is not followed (the token would go with it). Check the address given with --url.");
                if (status < 200 || status >= 300)
                    throw ToFailure(new ApiResponse { Status = status, Body = await ReadLimited(response, cancel) });
                if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
                    throw new ApiFailure(status, "bad_answer", "The server's answer is not an event stream.");

                try
                {
                    using Stream body = await response.Content.ReadAsStreamAsync(cancel);
                    SseReader reader = new SseReader(body);
                    SseEvent next;
                    while ((next = await reader.ReadAsync(cancel)) != null)
                    {
                        if (!onEvent(next))
                            return;
                    }
                }
                catch (IOException)
                {
                    throw new ApiFailure(0, "connection_failed", "The connection to " + Text.Clean(m_baseUri.Authority, 100) + " broke.");
                }
            }
        }

        private async Task<ApiResponse> SendOnce(PlannedRequest plan, CancellationToken cancel)
        {
            using HttpRequestMessage request = CreateRequest(plan, plan.Xml ? "text/xml" : "application/json");

            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(m_timeout);
            try
            {
                using HttpResponseMessage response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                TimeSpan? retryAfter = response.Headers.RetryAfter?.Delta;

                int status = (int)response.StatusCode;
                if (status >= 300 && status < 400)
                    throw new ApiFailure(status, "unexpected_redirect", "The server answered with a redirect, which is not followed (the token would go with it). Check the address given with --url.");

                string body = await ReadLimited(response, timeout.Token);
                bool replayed = response.Headers.TryGetValues("Idempotent-Replay", out IEnumerable<string> replay) && replay.Contains("true");
                return new ApiResponse { Status = status, Body = body, RetryAfter = retryAfter, Replayed = replayed };
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                throw new ApiFailure(0, "timeout", "No answer within " + (int)m_timeout.TotalSeconds + " seconds (--timeout changes that).");
            }
            catch (IOException)
            {
                // The body stopped or broke part way (an HttpIOException from the response stream): no text of the exception, which a server or a proxy shaped.
                throw new ApiFailure(0, "connection_failed", "The connection broke before the whole answer from " + Text.Clean(m_baseUri.Authority, 100) + " arrived.");
            }
            catch (HttpRequestException e)
            {
                throw new ApiFailure(0, "connection_failed", "Could not reach " + Text.Clean(m_baseUri.Authority, 100) + ": " + Text.Clean(Reason(e), 120) + ".");
            }
        }

        /// <summary>Why a request failed, in words that carry neither the address nor anything sent (the exception's own text may name the address, which is not secret, but not more).</summary>
        private static string Reason(HttpRequestException e)
        {
            if (e.InnerException is SocketException socket)
                return socket.SocketErrorCode.ToString();
            if (e.InnerException is System.Security.Authentication.AuthenticationException)
                return "the TLS handshake failed (is the certificate trusted, and is the address https?)";
            return e.HttpRequestError.ToString();
        }

        private static async Task<string> ReadLimited(HttpResponseMessage response, CancellationToken cancel)
        {
            if (response.Content.Headers.ContentLength > MaxResponseBytes)
                throw new ApiFailure((int)response.StatusCode, "response_too_large", "The answer is larger than " + MaxResponseBytes / (1024 * 1024) + " MiB.");

            using Stream stream = await response.Content.ReadAsStreamAsync(cancel);
            using MemoryStream buffer = new MemoryStream();
            byte[] chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancel)) > 0)
            {
                if (buffer.Length + read > MaxResponseBytes)
                    throw new ApiFailure((int)response.StatusCode, "response_too_large", "The answer is larger than " + MaxResponseBytes / (1024 * 1024) + " MiB.");
                buffer.Write(chunk, 0, read);
            }
            return new UTF8Encoding(false).GetString(buffer.ToArray());
        }

        /// <summary>The server's <c>{ "error", "message" }</c>, or a code made of the status when the body is not that.</summary>
        private static ApiFailure ToFailure(ApiResponse response)
        {
            string code = null, message = null, expected = null;
            try
            {
                using JsonDocument document = JsonDocument.Parse(response.Body);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (document.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.String)
                        code = error.GetString();
                    if (document.RootElement.TryGetProperty("message", out JsonElement text) && text.ValueKind == JsonValueKind.String)
                        message = text.GetString();
                    // A destructive operation without its confirm says what the field must be: the one extra field of an error.
                    if (document.RootElement.TryGetProperty("expected", out JsonElement want) && want.ValueKind == JsonValueKind.String)
                        expected = want.GetString();
                }
            }
            catch (JsonException)
            {
                // Not the API's error shape (a proxy's page): the status says what happened.
            }

            code = string.IsNullOrWhiteSpace(code) ? "http_" + response.Status : Text.Clean(code, 64);
            message = string.IsNullOrWhiteSpace(message) ? "The server answered " + response.Status + " and not with an error of the API's shape." : Text.Clean(message, 400);
            if (!string.IsNullOrWhiteSpace(expected))
                message += " (--confirm must be \"" + Text.Clean(expected, 100) + "\")";
            return new ApiFailure(response.Status, code, message);
        }
    }
}

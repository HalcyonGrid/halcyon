using System;
using System.IO;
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

        private async Task<ApiResponse> SendOnce(PlannedRequest plan, CancellationToken cancel)
        {
            Uri uri = new Uri(m_baseUri.GetLeftPart(UriPartial.Authority) + m_baseUri.AbsolutePath.TrimEnd('/') + plan.PathAndQuery);
            using HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(plan.Command.Method), uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(plan.Xml ? "text/xml" : "application/json"));
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("halcyon-admin", typeof(ApiClient).Assembly.GetName().Version?.ToString(3) ?? "0"));
            if (plan.Command.NeedsToken)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m_token);
            if (plan.Body != null)
                request.Content = new StringContent(plan.Body, new UTF8Encoding(false), "application/json");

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
                return new ApiResponse { Status = status, Body = body, RetryAfter = retryAfter };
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
            string code = null, message = null;
            try
            {
                using JsonDocument document = JsonDocument.Parse(response.Body);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (document.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.String)
                        code = error.GetString();
                    if (document.RootElement.TryGetProperty("message", out JsonElement text) && text.ValueKind == JsonValueKind.String)
                        message = text.GetString();
                }
            }
            catch (JsonException)
            {
                // Not the API's error shape (a proxy's page): the status says what happened.
            }

            code = string.IsNullOrWhiteSpace(code) ? "http_" + response.Status : Text.Clean(code, 64);
            message = string.IsNullOrWhiteSpace(message) ? "The server answered " + response.Status + " and not with an error of the API's shape." : Text.Clean(message, 400);
            return new ApiFailure(response.Status, code, message);
        }
    }
}

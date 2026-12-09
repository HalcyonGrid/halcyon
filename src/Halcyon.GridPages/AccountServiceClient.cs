using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using log4net;

namespace Halcyon.GridPages
{
    /// <summary>What the account service says is open to sign up: the modes in force, from a fixed list of words. Empty means closed (or that the service could not be asked, which looks the same on purpose).</summary>
    internal sealed record SignUpOptions(IReadOnlyList<string> Modes)
    {
        public static readonly SignUpOptions Closed = new SignUpOptions(Array.Empty<string>());
    }

    /// <summary>
    /// The grid pages' client of the account service (ADR 0051 decision 1.3): <c>POST &lt;url&gt;/account-service/v1/&lt;name&gt;</c> with a JSON body and the shared secret in <c>Authorization: Bearer</c>. One pooled
    /// <c>HttpClient</c> for the process, a 3 second limit on every call, an answer read to at most 16 KiB, and <b>no retry</b> of a <c>POST</c>. Every way of getting no usable answer (no address or secret, an
    /// address nothing listens on, a timeout, any status but 200, a body that is not what the route says) is the same to a page: sign-up is closed. The log says which class it was, once a minute, and never
    /// the secret, the address asked about or a byte of the answer.
    /// </summary>
    internal sealed class AccountServiceClient
    {
        private static readonly ILog Log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const string OptionsPath = "/account-service/v1/signup/options";
        public const int MaximumAnswerBytes = 16 * 1024;
        public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(3);

        private static readonly string[] KnownModes = { "invite", "open", "approval" };
        private static readonly TimeSpan ReportEvery = TimeSpan.FromMinutes(1);

        private readonly string m_baseUrl;
        private readonly string m_token;
        private readonly HttpClient m_http;
        private long m_lastReport = Environment.TickCount64 - (long)ReportEvery.TotalMilliseconds;

        public AccountServiceClient(string baseUrl, string token)
        {
            m_baseUrl = (baseUrl ?? String.Empty).Trim().TrimEnd('/');
            m_token = token ?? String.Empty;
            m_http = new HttpClient(new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                ConnectTimeout = CallTimeout,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            })
            {
                Timeout = CallTimeout,
            };
        }

        /// <summary>True when there is an address and a secret to ask with. Otherwise no call is ever made.</summary>
        public bool Configured
        {
            get { return m_baseUrl.Length > 0 && m_token.Length > 0; }
        }

        /// <summary>The modes in force, or <see cref="SignUpOptions.Closed"/> for any failure. <paramref name="address"/> is the visitor's, for the service to count; it is never logged.</summary>
        public async Task<SignUpOptions> GetSignUpOptionsAsync(string address, CancellationToken cancel)
        {
            if (!Configured)
                return SignUpOptions.Closed;

            string failure = null;

            // The 3 seconds are for the whole call, the answer's body included, not only for its start.
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(CallTimeout);
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_baseUrl + OptionsPath))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m_token);
                    request.Content = new StringContent(JsonSerializer.Serialize(new { address = address ?? String.Empty }), Encoding.UTF8, "application/json");

                    using (HttpResponseMessage response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
                    {
                        if ((int)response.StatusCode != 200)
                        {
                            failure = "status " + (int)response.StatusCode;
                        }
                        else if (response.Content.Headers.ContentLength > MaximumAnswerBytes)
                        {
                            failure = "answer too long";
                        }
                        else
                        {
                            byte[] body = await ReadAtMostAsync(await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false), limit.Token).ConfigureAwait(false);
                            if (body == null)
                                failure = "answer too long";
                            else if (TryParse(body, out SignUpOptions options))
                                return options;
                            else
                                failure = "answer not understood";
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                failure = "timeout";
            }
            catch (HttpRequestException)
            {
                failure = "not reachable";
            }

            Report(failure);
            return SignUpOptions.Closed;
        }

        private static async Task<byte[]> ReadAtMostAsync(Stream stream, CancellationToken cancel)
        {
            using (stream)
            using (MemoryStream copy = new MemoryStream())
            {
                byte[] buffer = new byte[4096];
                int read;
                while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, cancel).ConfigureAwait(false)) > 0)
                {
                    if (copy.Length + read > MaximumAnswerBytes)
                        return null;
                    copy.Write(buffer, 0, read);
                }
                return copy.ToArray();
            }
        }

        private static bool TryParse(byte[] body, out SignUpOptions options)
        {
            options = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object
                        || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String || outcome.GetString() != "ok"
                        || !root.TryGetProperty("modes", out JsonElement modes) || modes.ValueKind != JsonValueKind.Array)
                    {
                        return false;
                    }

                    // A word this release does not know is ignored, not an error: a later user server may add one.
                    List<string> words = new List<string>();
                    foreach (JsonElement mode in modes.EnumerateArray())
                    {
                        string word = mode.ValueKind == JsonValueKind.String ? mode.GetString() : null;
                        if (word != null && Array.IndexOf(KnownModes, word) >= 0 && !words.Contains(word))
                            words.Add(word);
                    }
                    options = new SignUpOptions(words);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private void Report(string failure)
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastReport);
            if (now - last >= ReportEvery.TotalMilliseconds && Interlocked.CompareExchange(ref m_lastReport, now, last) == last)
                Log.WarnFormat("{0} The account service could not be asked ({1}); sign-up shows as closed. Check [GridPages] account_service_url and account_service_token, and that the user server's [AccountService] token is the same.", GridPagesService.LogTag, failure);
        }
    }
}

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
    internal sealed record SignUpOptions(IReadOnlyList<string> Modes, bool AskNote = true, bool AskTerms = false)
    {
        public static readonly SignUpOptions Closed = new SignUpOptions(Array.Empty<string>());
    }

    /// <summary>
    /// What <c>signup/create</c> answered: a word from the contract's fixed list (<c>created</c>, <c>closed</c>, <c>busy</c>, <c>name_unavailable</c>, <c>bad_first_name</c>, <c>bad_last_name</c>, <c>bad_password</c>, <c>bad_code</c>) or
    /// <c>unavailable</c> for any failure to get one. <see cref="Name"/> is the name as stored, for <c>created</c> only; it came from the service and is escaped wherever a page prints it.
    /// </summary>
    internal sealed record SignUpCreateAnswer(string Outcome, string Name)
    {
        public static readonly SignUpCreateAnswer Unavailable = new SignUpCreateAnswer("unavailable", String.Empty);
    }

    /// <summary>What <c>signup/apply</c> answered: <c>applied</c> (with the application code and how many days it waits), <c>closed</c>, <c>busy</c>, <c>full</c>, <c>name_unavailable</c>, <c>bad_first_name</c>, <c>bad_last_name</c>, or <c>unavailable</c> for any failure to get an answer.</summary>
    internal sealed record SignUpApplyAnswer(string Outcome, string Code, int Days)
    {
        public static readonly SignUpApplyAnswer Unavailable = new SignUpApplyAnswer("unavailable", String.Empty, 0);
    }

    /// <summary>What <c>signup/status</c> answered: <c>waiting</c>, <c>approved</c> (with the name the application was for), <c>not_approved</c>, <c>closed</c>, <c>busy</c>, or <c>unavailable</c>.</summary>
    internal sealed record SignUpStatusAnswer(string Outcome, string First, string Last, string Name)
    {
        public static readonly SignUpStatusAnswer Unavailable = new SignUpStatusAnswer("unavailable", String.Empty, String.Empty, String.Empty);
    }

    /// <summary>What <c>session/exchange</c> answered: <c>ok</c> (with the session value for the cookie and the anti-forgery value), <c>refused</c> (the token is not one that can be used: unknown, used, old, or its login session is over), or <c>unavailable</c> for any failure to get an answer.</summary>
    internal sealed record SessionExchangeAnswer(string Outcome, string Session, string AntiForgery)
    {
        public static readonly SessionExchangeAnswer Unavailable = new SessionExchangeAnswer("unavailable", String.Empty, String.Empty);

        public static readonly SessionExchangeAnswer Refused = new SessionExchangeAnswer("refused", String.Empty, String.Empty);
    }

    /// <summary>What <c>session/check</c> answered: <c>ok</c> (with the resident's name and the session's anti-forgery value), <c>no_session</c>, or <c>unavailable</c> for any failure to get an answer (which a page shows as no session, and does not remember).</summary>
    internal sealed record SessionCheckAnswer(string Outcome, string Name, string AntiForgery)
    {
        public static readonly SessionCheckAnswer Unavailable = new SessionCheckAnswer("unavailable", String.Empty, String.Empty);

        public static readonly SessionCheckAnswer NoSession = new SessionCheckAnswer("no_session", String.Empty, String.Empty);
    }

    /// <summary>
    /// The grid pages' client of the account service (ADR 0051 decision 1.3): <c>POST &lt;url&gt;/account-service/v1/&lt;name&gt;</c> with a JSON body and the shared secret in <c>Authorization: Bearer</c>. One pooled
    /// <c>HttpClient</c> for the process, a 3 second limit on every call, an answer read to at most 16 KiB, and <b>no retry</b> of a <c>POST</c>. Every way of getting no usable answer (no address or secret, an
    /// address nothing listens on, a timeout, any status but 200, a body that is not what the route says) is the same to a page: sign-up is closed. The log says which class it was, once a minute, and never
    /// the secret, the address asked about or a byte of the answer.
    /// </summary>
    internal sealed partial class AccountServiceClient
    {
        private static readonly ILog Log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const string OptionsPath = "/account-service/v1/signup/options";
        public const string CreatePath = "/account-service/v1/signup/create";
        public const string ApplyPath = "/account-service/v1/signup/apply";
        public const string StatusPath = "/account-service/v1/signup/status";
        public const string ExchangePath = "/account-service/v1/session/exchange";
        public const string CheckPath = "/account-service/v1/session/check";
        public const string EndPath = "/account-service/v1/session/end";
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

            (byte[] body, string failure) = await CallAsync(OptionsPath, JsonSerializer.Serialize(new { address = address ?? String.Empty }), cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (TryParse(body, out SignUpOptions options))
                    return options;
                failure = "answer not understood";
            }

            Report(failure);
            return SignUpOptions.Closed;
        }

        /// <summary>
        /// Asks the account service to make an account (<c>signup/create</c>). <paramref name="address"/> is the browser's, which the service counts for its throttles; it is sent and never logged, and neither is a name or the
        /// password. Any way of getting no usable answer (not configured, not reachable, a timeout, a status but 200, a body that is not an object with a word from the contract's list) is <see cref="SignUpCreateAnswer.Unavailable"/>:
        /// the form says so in one sentence, whatever the cause. A <c>POST</c> that made an account is never retried.
        /// </summary>
        public async Task<SignUpCreateAnswer> CreateAccountAsync(string address, string first, string last, string password, string code, bool agreeToTerms, CancellationToken cancel)
        {
            if (!Configured)
                return SignUpCreateAnswer.Unavailable;

            // An invitation code is sent as typed (the service reads it in any case, with spaces and dashes) and only when there is one; like a password it is never logged.
            Dictionary<string, object> fields = new Dictionary<string, object>
            {
                ["address"] = address ?? String.Empty,
                ["first"] = first ?? String.Empty,
                ["last"] = last ?? String.Empty,
                ["password"] = password ?? String.Empty,
            };
            if (!String.IsNullOrWhiteSpace(code))
                fields["code"] = code;
            // The agreement goes as a JSON true and only when the box was ticked: what a missing one means is the account service's to say.
            if (agreeToTerms)
                fields["agree_to_terms"] = true;
            string json = JsonSerializer.Serialize(fields);
            (byte[] body, string failure) = await CallAsync(CreatePath, json, cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (TryParseCreate(body, out SignUpCreateAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            Report(failure);
            return SignUpCreateAnswer.Unavailable;
        }

        /// <summary>
        /// Asks the account service to store an application (<c>signup/apply</c>, ADR 0051 decision 6). The name and the note are the visitor's words and the address is the browser's; none is logged. Any way of getting no
        /// usable answer is <see cref="SignUpApplyAnswer.Unavailable"/>. A <c>POST</c> that stored an application is never retried (the code in its answer is shown once and never kept).
        /// </summary>
        public async Task<SignUpApplyAnswer> ApplyAsync(string address, string first, string last, string note, CancellationToken cancel)
        {
            if (!Configured)
                return SignUpApplyAnswer.Unavailable;

            string json = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["address"] = address ?? String.Empty,
                ["first"] = first ?? String.Empty,
                ["last"] = last ?? String.Empty,
                ["note"] = note ?? String.Empty,
            });
            (byte[] body, string failure) = await CallAsync(ApplyPath, json, cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (TryParseApply(body, out SignUpApplyAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            Report(failure);
            return SignUpApplyAnswer.Unavailable;
        }

        /// <summary>Asks after an application by its code, as the applicant typed it (<c>signup/status</c>). The code and the address are sent and never logged.</summary>
        public async Task<SignUpStatusAnswer> StatusAsync(string address, string code, CancellationToken cancel)
        {
            if (!Configured)
                return SignUpStatusAnswer.Unavailable;

            string json = JsonSerializer.Serialize(new Dictionary<string, string> { ["address"] = address ?? String.Empty, ["code"] = code ?? String.Empty });
            (byte[] body, string failure) = await CallAsync(StatusPath, json, cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (TryParseStatus(body, out SignUpStatusAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            Report(failure);
            return SignUpStatusAnswer.Unavailable;
        }

        /// <summary>
        /// Takes a sign-in token to the account service (<c>session/exchange</c>, ADR 0051 decision 10.3): <paramref name="token"/> is the 43 characters after <c>token=</c>. The token and the session that comes back are never
        /// logged, and a <c>POST</c> that made a session is never retried (a second use of a token ends the session the first made).
        /// </summary>
        public async Task<SessionExchangeAnswer> ExchangeSessionAsync(string token, string address, CancellationToken cancel)
        {
            if (!Configured)
                return SessionExchangeAnswer.Unavailable;

            (byte[] body, string failure) = await CallAsync(ExchangePath, JsonSerializer.Serialize(new Dictionary<string, string> { ["token"] = token ?? String.Empty, ["address"] = address ?? String.Empty }), cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (TryParseExchange(body, out SessionExchangeAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            Report(failure, "the viewer's browser is not signed in");
            return SessionExchangeAnswer.Unavailable;
        }

        /// <summary>Asks who a session is (<c>session/check</c>). The session value is sent and never logged. Any way of getting no usable answer is <see cref="SessionCheckAnswer.Unavailable"/>.</summary>
        public async Task<SessionCheckAnswer> CheckSessionAsync(string session, CancellationToken cancel)
        {
            if (!Configured)
                return SessionCheckAnswer.Unavailable;

            (byte[] body, string failure) = await CallAsync(CheckPath, JsonSerializer.Serialize(new Dictionary<string, string> { ["session"] = session ?? String.Empty }), cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (TryParseCheck(body, out SessionCheckAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            Report(failure, "account pages show as not signed in");
            return SessionCheckAnswer.Unavailable;
        }

        /// <summary>Ends a session (<c>session/end</c>). True only when the account service said it did; a failure is false and the page says nothing more than that it could not be done.</summary>
        public async Task<bool> EndSessionAsync(string session, CancellationToken cancel)
        {
            if (!Configured)
                return false;

            (byte[] body, string failure) = await CallAsync(EndPath, JsonSerializer.Serialize(new Dictionary<string, string> { ["session"] = session ?? String.Empty }), cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (OutcomeIs(body, "ok"))
                    return true;
                failure = "answer not understood";
            }

            Report(failure, "a session could not be ended");
            return false;
        }

        private static bool OutcomeIs(byte[] body, string word)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("outcome", out JsonElement outcome)
                        && outcome.ValueKind == JsonValueKind.String && outcome.GetString() == word;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryParseExchange(byte[] body, out SessionExchangeAnswer answer)
        {
            answer = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String)
                        return false;

                    string word = outcome.GetString();
                    if (word == "ok")
                    {
                        // What goes in a cookie and a form field is checked for its shape: a value that is not what the service makes is no answer.
                        if (!TryText(root, "session", false, out string session) || !SessionCookie.LooksLikeValue(session) || !TryText(root, "anti_forgery", false, out string antiForgery) || !SessionCookie.LooksLikeValue(antiForgery))
                            return false;
                        answer = new SessionExchangeAnswer("ok", session, antiForgery);
                        return true;
                    }

                    // The service had a store problem: that is not the token's fault. Every other word is a token that cannot be used.
                    answer = word == "error" ? SessionExchangeAnswer.Unavailable : SessionExchangeAnswer.Refused;
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryParseCheck(byte[] body, out SessionCheckAnswer answer)
        {
            answer = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String)
                        return false;

                    string word = outcome.GetString();
                    if (word == "no_session")
                    {
                        answer = SessionCheckAnswer.NoSession;
                        return true;
                    }

                    if (word != "ok")
                    {
                        // "error", or a word a later service adds: not an answer about this cookie, so not remembered.
                        answer = SessionCheckAnswer.Unavailable;
                        return true;
                    }

                    if (!TryText(root, "name", false, out string name) || !TryText(root, "anti_forgery", false, out string antiForgery) || !SessionCookie.LooksLikeValue(antiForgery))
                        return false;
                    answer = new SessionCheckAnswer("ok", name, antiForgery);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>One call: the body of a <c>200</c> answer, or null and the class of what went wrong (never a value from the call).</summary>
        private async Task<(byte[] Body, string Failure)> CallAsync(string path, string json, CancellationToken cancel)
        {
            // The 3 seconds are for the whole call, the answer's body included, not only for its start.
            using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            limit.CancelAfter(CallTimeout);
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_baseUrl + path))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m_token);
                    request.Content = new StringContent(json, Encoding.UTF8, "application/json");

                    using (HttpResponseMessage response = await m_http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
                    {
                        if ((int)response.StatusCode != 200)
                            return (null, "status " + (int)response.StatusCode);
                        if (response.Content.Headers.ContentLength > MaximumAnswerBytes)
                            return (null, "answer too long");

                        byte[] body = await ReadAtMostAsync(await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false), limit.Token).ConfigureAwait(false);
                        return body == null ? (null, "answer too long") : (body, null);
                    }
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return (null, "timeout");
            }
            catch (HttpRequestException)
            {
                return (null, "not reachable");
            }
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

        private static readonly string[] CreateOutcomes = { "created", "closed", "busy", "name_unavailable", "bad_first_name", "bad_last_name", "bad_password", "bad_code", "terms_required" };

        /// <summary>The outcome word of <c>signup/create</c> and, for <c>created</c>, the name as stored. A word that is not on the list (a later user server's, or a failure class) is no answer.</summary>
        private static bool TryParseCreate(byte[] body, out SignUpCreateAnswer answer)
        {
            answer = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String)
                        return false;

                    string word = outcome.GetString();
                    if (Array.IndexOf(CreateOutcomes, word) < 0)
                        return false;

                    string name = String.Empty;
                    if (word == "created")
                    {
                        if (!root.TryGetProperty("name", out JsonElement nameElement) || nameElement.ValueKind != JsonValueKind.String || String.IsNullOrEmpty(nameElement.GetString()))
                            return false;
                        name = nameElement.GetString();
                    }

                    answer = new SignUpCreateAnswer(word, name);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static readonly string[] ApplyOutcomes = { "applied", "closed", "busy", "full", "name_unavailable", "bad_first_name", "bad_last_name" };

        private static readonly string[] StatusOutcomes = { "waiting", "approved", "not_approved", "closed", "busy" };

        /// <summary>An application code: four groups of five letters and digits joined by dashes (the format of an invitation code).</summary>
        private static bool LooksLikeCode(string text)
        {
            if (text == null || text.Length != 23)
                return false;
            for (int i = 0; i < text.Length; i++)
            {
                if (i % 6 == 5 ? text[i] != '-' : !((text[i] >= '0' && text[i] <= '9') || (text[i] >= 'A' && text[i] <= 'Z')))
                    return false;
            }
            return true;
        }

        private static bool TryParseApply(byte[] body, out SignUpApplyAnswer answer)
        {
            answer = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String)
                        return false;

                    string word = outcome.GetString();
                    if (Array.IndexOf(ApplyOutcomes, word) < 0)
                        return false;

                    string code = String.Empty;
                    int days = 0;
                    if (word == "applied")
                    {
                        if (!root.TryGetProperty("code", out JsonElement codeElement) || codeElement.ValueKind != JsonValueKind.String || !LooksLikeCode(codeElement.GetString())
                            || !root.TryGetProperty("days", out JsonElement daysElement) || daysElement.ValueKind != JsonValueKind.Number || !daysElement.TryGetInt32(out days) || days < 1)
                        {
                            return false;
                        }
                        code = codeElement.GetString();
                    }

                    answer = new SignUpApplyAnswer(word, code, days);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryParseStatus(byte[] body, out SignUpStatusAnswer answer)
        {
            answer = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String)
                        return false;

                    string word = outcome.GetString();
                    if (Array.IndexOf(StatusOutcomes, word) < 0)
                        return false;

                    string first = String.Empty, last = String.Empty, name = String.Empty;
                    if (word == "approved")
                    {
                        if (!TryText(root, "first", false, out first) || !TryText(root, "last", true, out last) || !TryText(root, "name", false, out name))
                            return false;
                    }

                    answer = new SignUpStatusAnswer(word, first, last, name);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryText(JsonElement root, string key, bool mayBeEmpty, out string text)
        {
            text = String.Empty;
            if (!root.TryGetProperty(key, out JsonElement element) || element.ValueKind != JsonValueKind.String)
                return false;
            text = element.GetString() ?? String.Empty;
            return mayBeEmpty || text.Length > 0;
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
                    // The note is asked for unless the service says, in a boolean, that it is not: any other value is the default.
                    bool askNote = !(root.TryGetProperty("ask_note", out JsonElement note) && note.ValueKind == JsonValueKind.False);
                    // The terms are asked only when the service says so in a boolean true: anything else is the default, which is no box.
                    bool askTerms = root.TryGetProperty("terms", out JsonElement terms) && terms.ValueKind == JsonValueKind.True;
                    options = new SignUpOptions(words, askNote, askTerms);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private void Report(string failure, string consequence = "sign-up shows as closed")
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastReport);
            if (now - last >= ReportEvery.TotalMilliseconds && Interlocked.CompareExchange(ref m_lastReport, now, last) == last)
                Log.WarnFormat("{0} The account service could not be asked ({1}); {2}. Check [GridPages] account_service_url and account_service_token, and that the user server's [AccountService] token is the same.", GridPagesService.LogTag, failure, consequence);
        }
    }
}

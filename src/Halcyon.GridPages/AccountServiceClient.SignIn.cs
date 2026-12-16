using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.GridPages
{
    /// <summary>
    /// What <c>session/sign-in</c> or <c>session/sign-in-code</c> answered: <c>ok</c> (with the session value for the cookie and the anti-forgery value), <c>second_factor</c> (with the step the code form carries),
    /// <c>refused</c> (every reason there is, in one word), <c>closed</c> (the sign-in page is not on) or <c>unavailable</c> for any failure to get an answer. Never holds what the visitor typed.
    /// </summary>
    internal sealed record SignInAnswer(string Outcome, string Session, string AntiForgery, string Step)
    {
        public static readonly SignInAnswer Unavailable = new SignInAnswer("unavailable", String.Empty, String.Empty, String.Empty);

        public static readonly SignInAnswer Closed = new SignInAnswer("closed", String.Empty, String.Empty, String.Empty);
    }

    /// <summary>
    /// The calls of the sign-in page (ADR 0051, the note of 2026-12-15, brief 123 item C6). <c>session/options</c> says whether the page is on; <c>session/sign-in</c> and <c>session/sign-in-code</c> are the two steps. Every way of getting no
    /// usable answer is "not available" (the question: off); a password, a code and a name go to the account service and nowhere else, and are never logged.
    /// </summary>
    internal sealed partial class AccountServiceClient
    {
        public const string SignInOptionsPath = "/account-service/v1/session/options";
        public const string SignInPath = "/account-service/v1/session/sign-in";
        public const string SignInCodePath = "/account-service/v1/session/sign-in-code";

        private static readonly string[] SignInOutcomes = { "ok", "second_factor", "refused", "closed" };

        /// <summary>
        /// True when the user server says the sign-in page is on. A user server that has no such route (a <c>404</c>) and any failure to ask is off: no link is shown and the form says it is closed. Nothing about a visitor is sent.
        /// </summary>
        public async Task<bool> SignInIsOnAsync(CancellationToken cancel)
        {
            if (!Configured)
                return false;

            (byte[] body, string failure) = await CallAsync(SignInOptionsPath, "{}", cancel).ConfigureAwait(false);
            if (body == null && failure == "status 404")
                return false;
            if (body != null)
            {
                try
                {
                    using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                    {
                        JsonElement root = document.RootElement;
                        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("sign_in", out JsonElement on) && (on.ValueKind == JsonValueKind.True || on.ValueKind == JsonValueKind.False))
                            return on.GetBoolean();
                    }
                }
                catch (JsonException)
                {
                }

                failure = "answer not understood";
            }

            Report(failure ?? "no answer", "the sign-in link shows as off");
            return false;
        }

        /// <summary>
        /// First step: the name and the password (<c>session/sign-in</c>). The visitor's words and the browser's address are sent and never logged; a <c>POST</c> that made a session is never retried. <paramref name="bind"/> is
        /// the browser binding (<see cref="SignInEndpoints.Binding"/>): the user server keeps it with the step and takes the step back only from the same one.
        /// </summary>
        public async Task<SignInAnswer> SignInAsync(string address, string bind, string first, string last, string password, CancellationToken cancel)
        {
            if (!Configured)
                return SignInAnswer.Closed;

            return await Call(SignInPath, new Dictionary<string, string>
            {
                ["address"] = address ?? String.Empty,
                ["bind"] = bind ?? String.Empty,
                ["first"] = first ?? String.Empty,
                ["last"] = last ?? String.Empty,
                ["password"] = password ?? String.Empty,
            }, cancel).ConfigureAwait(false);
        }

        /// <summary>Second step: the step the first answer gave and the code or recovery code (<c>session/sign-in-code</c>).</summary>
        public async Task<SignInAnswer> SignInCodeAsync(string address, string bind, string step, string code, CancellationToken cancel)
        {
            if (!Configured)
                return SignInAnswer.Closed;

            return await Call(SignInCodePath, new Dictionary<string, string>
            {
                ["address"] = address ?? String.Empty,
                ["bind"] = bind ?? String.Empty,
                ["step"] = step ?? String.Empty,
                ["code"] = code ?? String.Empty,
            }, cancel).ConfigureAwait(false);
        }

        private async Task<SignInAnswer> Call(string path, Dictionary<string, string> fields, CancellationToken cancel)
        {
            (byte[] body, string failure) = await CallAsync(path, JsonSerializer.Serialize(fields), cancel).ConfigureAwait(false);
            if (body == null && failure == "status 404")
                return SignInAnswer.Closed;
            if (body != null)
            {
                if (TryParseSignIn(body, out SignInAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            // Any other failure, whatever the cause: one answer, and the cause goes to the log only.
            Report(failure ?? "no answer", "the sign-in page says it is not available");
            return SignInAnswer.Unavailable;
        }

        private static bool TryParseSignIn(byte[] body, out SignInAnswer answer)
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
                    if (Array.IndexOf(SignInOutcomes, word) < 0)
                        return false;

                    string session = Text(root, "session");
                    string forgery = Text(root, "anti_forgery");
                    string step = Text(root, "step");
                    if (word == "ok" && (!SessionCookie.LooksLikeValue(session) || !SessionCookie.LooksLikeValue(forgery)))
                        return false;
                    if (word == "second_factor" && !SessionCookie.LooksLikeValue(step))
                        return false;

                    // Only what the outcome needs is kept: a refusal carries nothing, whatever else the body said.
                    answer = word == "ok" ? new SignInAnswer(word, session, forgery, String.Empty)
                        : word == "second_factor" ? new SignInAnswer(word, String.Empty, String.Empty, step)
                        : new SignInAnswer(word, String.Empty, String.Empty, String.Empty);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static string Text(JsonElement root, string name)
        {
            return root.TryGetProperty(name, out JsonElement element) && element.ValueKind == JsonValueKind.String ? element.GetString() : String.Empty;
        }
    }
}

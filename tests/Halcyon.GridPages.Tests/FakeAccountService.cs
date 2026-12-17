using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Halcyon.GridPages.Tests
{
    /// <summary>One request the fake account service received.</summary>
    internal sealed record AccountServiceCall(string Path, string Authorization, string ContentType, string Body);

    /// <summary>
    /// The user server's account service routes, in process on a free port: answers <c>signup/options</c> with the modes it is given (or any status, or nothing at all), and writes down every call it gets. The
    /// real routes and their checks are the user server's own tests; this is what the grid pages' client and pages are tested against.
    /// </summary>
    internal sealed class FakeAccountService : IAsyncDisposable
    {
        public const string Token = "fake-account-service-token-0123456789-abcdef";

        private readonly WebApplication m_app;
        private readonly List<AccountServiceCall> m_calls = new List<AccountServiceCall>();

        public FakeAccountService()
        {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            m_app = builder.Build();
            m_app.Map("/{**path}", async (HttpContext context) =>
            {
                string body;
                using (System.IO.StreamReader reader = new System.IO.StreamReader(context.Request.Body))
                    body = await reader.ReadToEndAsync();
                lock (m_calls)
                    m_calls.Add(new AccountServiceCall(context.Request.Path.Value, context.Request.Headers.Authorization.ToString(), context.Request.ContentType, body));

                if (Hang)
                {
                    await Task.Delay(Timeout.Infinite, context.RequestAborted);
                    return;
                }

                string path = context.Request.Path.Value ?? String.Empty;
                if (path.EndsWith("/account/two-factor", StringComparison.Ordinal))
                {
                    // Without [TwoFactor] enabled the user server registers no such route: its own 404.
                    context.Response.StatusCode = TwoFactorEnabled ? AccountStatus : 404;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(!TwoFactorEnabled ? String.Empty : TwoFactorOverride ?? TwoFactorReply(body));
                    return;
                }

                if (path.EndsWith("/password-reset/redeem", StringComparison.Ordinal))
                {
                    // Without a [PasswordReset] channel the user server registers no such route: its own 404. With one, a body with no fields (the page's question "is this on?") is a bad request that does nothing.
                    string text = RedeemReply(body, out int redeemStatus);
                    context.Response.StatusCode = redeemStatus;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(text);
                    return;
                }

                if (path.Contains("/account/", StringComparison.Ordinal))
                {
                    context.Response.StatusCode = AccountStatus;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(AccountReply(path, body));
                    return;
                }

                if (path.Contains("/session/", StringComparison.Ordinal))
                {
                    if (path.EndsWith("/session/options", StringComparison.Ordinal) || path.EndsWith("/session/sign-in", StringComparison.Ordinal) || path.EndsWith("/session/sign-in-code", StringComparison.Ordinal))
                    {
                        // Without the sign-in page's switch the user server registers no such route in a build that has none (its own 404); with the page off it answers options with false and the two steps with closed.
                        context.Response.StatusCode = SignInRoutes ? SignInStatus : 404;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsync(SignInRoutes ? SignInReply(path, body) : String.Empty);
                        return;
                    }

                    context.Response.StatusCode = SessionStatus;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(SessionReply(path, body));
                    return;
                }

                bool create = path.EndsWith("/signup/create", StringComparison.Ordinal);
                bool apply = path.EndsWith("/signup/apply", StringComparison.Ordinal);
                bool status = path.EndsWith("/signup/status", StringComparison.Ordinal);
                context.Response.StatusCode = create ? CreateStatus : apply ? ApplyStatus : status ? StatusStatus : Status;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(create ? CreateReply : apply ? ApplyReply : status ? StatusReply : Reply);
            });
            m_app.StartAsync().GetAwaiter().GetResult();
            BaseUrl = m_app.Urls.First().TrimEnd('/');
        }

        public string BaseUrl { get; }

        // The browser session routes (ADR 0051 decision 10), as the user server answers them: one stateful stand-in, so a page test can sign in, check, sign out and check again.

        private readonly object m_sessionLock = new object();
        private readonly HashSet<string> m_tokens = new HashSet<string>();
        private readonly Dictionary<string, string> m_alive = new Dictionary<string, string>();

        /// <summary>The status of the answers to <c>session/exchange</c>, <c>session/check</c> and <c>session/end</c>.</summary>
        public int SessionStatus { get; set; } = 200;

        /// <summary>The name <c>session/check</c> gives for a live session (the first name alone, or both).</summary>
        public string SessionName { get; set; } = "Alice Jones";

        /// <summary>The account id <c>session/check</c> gives; no page may show it.</summary>
        public string SessionAccount { get; set; } = "11111111-2222-3333-4444-555555555555";

        /// <summary>A new sign-in token as the login answer carries it (<c>token=</c> and 43 characters), which <c>session/exchange</c> takes once.</summary>
        public string NewSignIn()
        {
            string token = Random43();
            lock (m_sessionLock)
                m_tokens.Add(token);
            return "token=" + token;
        }

        /// <summary>Makes a live session directly (as an exchange would) and returns its value and its anti-forgery value.</summary>
        public (string Session, string AntiForgery) NewSession()
        {
            string session = Random43();
            string anti = Random43();
            lock (m_sessionLock)
                m_alive[session] = anti;
            return (session, anti);
        }

        public bool IsAlive(string session)
        {
            lock (m_sessionLock)
                return m_alive.ContainsKey(session);
        }

        /// <summary>The calls to one session route (<c>exchange</c>, <c>check</c>, <c>end</c>).</summary>
        public IReadOnlyList<AccountServiceCall> SessionCalls(string route)
        {
            return Calls.Where(c => c.Path.EndsWith("/session/" + route, StringComparison.Ordinal)).ToArray();
        }

        // The sign-in page (ADR 0051, the note of 2026-12-15): session/options, session/sign-in and session/sign-in-code, as the user server answers them. One account signs in with one password (and a code when it has a second factor).

        /// <summary>Whether the routes exist; off, every call to them is the host's <c>404</c> (a user server of a build that has no sign-in page).</summary>
        public bool SignInRoutes { get; set; } = true;

        /// <summary>The status of every answer of the three routes.</summary>
        public int SignInStatus { get; set; } = 200;

        /// <summary>The switch as <c>session/options</c> says it (<c>sign_in</c>); the two steps answer <c>closed</c> while it is off.</summary>
        public bool SignInOn { get; set; }

        /// <summary>The name (first, last) that signs in, as the form carries it (an empty last name is a single name).</summary>
        public (string First, string Last) SignInAccount { get; set; } = ("Alice", "Jones");

        /// <summary>The password of the account that signs in.</summary>
        public const string SignInPassword = "sign in password 1";

        /// <summary>Whether the account that signs in has two-factor login: a right password then gives a step, and the code <see cref="RightCode"/> the session.</summary>
        public bool SignInSecondFactor { get; set; }

        /// <summary>When set, the body the two steps answer with whatever was asked (a hostile or broken answer).</summary>
        public string SignInOverride { get; set; }

        /// <summary>The steps the stand-in has made and not yet taken, with the tries left and the browser binding they were made for (as the user server keeps them).</summary>
        private readonly Dictionary<string, (int Tries, string Bind)> m_steps = new Dictionary<string, (int, string)>();

        private string SignInReply(string path, string body)
        {
            if (path.EndsWith("/session/options", StringComparison.Ordinal))
                return "{\"outcome\":\"ok\",\"sign_in\":" + (SignInOn ? "true" : "false") + "}";

            if (SignInOverride != null)
                return SignInOverride;

            if (!SignInOn)
                return "{\"outcome\":\"closed\"}";

            string first = null, last = null, password = null, step = null, code = null, bind = null;
            try
            {
                using (System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(body))
                {
                    string Read(string name) => document.RootElement.TryGetProperty(name, out System.Text.Json.JsonElement e) && e.ValueKind == System.Text.Json.JsonValueKind.String ? e.GetString() : null;
                    first = Read("first");
                    last = Read("last");
                    password = Read("password");
                    step = Read("step");
                    code = Read("code");
                    bind = Read("bind");
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }

            lock (m_sessionLock)
            {
                if (path.EndsWith("/session/sign-in", StringComparison.Ordinal))
                {
                    bool name = String.Equals(first, SignInAccount.First, StringComparison.OrdinalIgnoreCase) && String.Equals(Halcyon.Framework.Communications.AccountRules.StoredLastName(last), Halcyon.Framework.Communications.AccountRules.StoredLastName(SignInAccount.Last), StringComparison.OrdinalIgnoreCase);
                    if (!name || password != SignInPassword || bind == null)
                        return "{\"outcome\":\"refused\"}";
                    if (SignInSecondFactor)
                    {
                        string made = Random43();
                        m_steps[made] = (3, bind);
                        return "{\"outcome\":\"second_factor\",\"step\":\"" + made + "\"}";
                    }

                    return MakeSession();
                }

                if (step == null || !m_steps.Remove(step, out (int Tries, string Bind) taken) || taken.Bind != bind)
                    return "{\"outcome\":\"refused\"}";
                int tries = taken.Tries;
                if (code == RightCode)
                    return MakeSession();
                if (tries <= 1)
                    return "{\"outcome\":\"refused\"}";
                string again = Random43();
                m_steps[again] = (tries - 1, bind);
                return "{\"outcome\":\"second_factor\",\"step\":\"" + again + "\"}";
            }
        }

        private string MakeSession()
        {
            string session = Random43();
            string anti = Random43();
            m_alive[session] = anti;
            return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["outcome"] = "ok", ["session"] = session, ["anti_forgery"] = anti });
        }

        private static string Random43()
        {
            return Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        private string SessionReply(string path, string body)
        {
            string field = null;
            try
            {
                using (System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(body))
                {
                    foreach (string name in new[] { "token", "session" })
                    {
                        if (document.RootElement.TryGetProperty(name, out System.Text.Json.JsonElement element))
                            field = element.GetString();
                    }
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }

            lock (m_sessionLock)
            {
                if (path.EndsWith("/session/exchange", StringComparison.Ordinal))
                {
                    if (field == null || !m_tokens.Remove(field))
                        return "{\"outcome\":\"no_session\"}";
                    string session = Random43();
                    string anti = Random43();
                    m_alive[session] = anti;
                    return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["outcome"] = "ok", ["session"] = session, ["anti_forgery"] = anti });
                }

                if (path.EndsWith("/session/check", StringComparison.Ordinal))
                {
                    if (field == null || !m_alive.TryGetValue(field, out string anti))
                        return "{\"outcome\":\"no_session\"}";
                    return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["outcome"] = "ok", ["account"] = SessionAccount, ["name"] = SessionName, ["anti_forgery"] = anti });
                }

                if (field != null)
                    m_alive.Remove(field);
                return "{\"outcome\":\"ok\"}";
            }
        }

        // The resident calls (ADR 0051 decision 11, item C4 stage 3): account/terms, account/invites and account/password, as the user server answers them. A call is for the account of its session value (the body names
        // no one); a change needs the password; a change that is applied is written down in Changes, so a test can tell "refused" from "done".

        /// <summary>The status of every answer of an <c>account/...</c> route.</summary>
        public int AccountStatus { get; set; } = 200;

        /// <summary>The password the stand-in takes as the resident's.</summary>
        public const string RightPassword = "the right password";

        /// <summary>The terms version in force, or null for none.</summary>
        public string TermsVersion { get; set; } = "2026-12-09";

        /// <summary>Whether the account accepted the version in force.</summary>
        public bool TermsAccepted { get; set; }

        /// <summary>Whether residents' codes are served (the answer's <c>allowed</c>).</summary>
        public bool InvitesAllowed { get; set; } = true;

        /// <summary>When set, the outcome every applied change answers with instead of <c>ok</c> (and the change is not applied unless it is <c>ok</c>).</summary>
        public string ChangeOutcome { get; set; }

        /// <summary>The code the stand-in makes.</summary>
        public const string MadeCode = "ABCDE-FGHJK-MNPQR-STVWX";

        /// <summary>The changes that were applied, as <c>route/action</c> (<c>account/password</c> has no action: <c>password</c>).</summary>
        public IReadOnlyList<string> Changes
        {
            get { lock (m_sessionLock) return m_changes.ToArray(); }
        }

        private readonly List<string> m_changes = new List<string>();

        /// <summary>The calls to an <c>account/...</c> route that were not a plain read (a list): every try to change something.</summary>
        public IReadOnlyList<AccountServiceCall> ChangeTries
        {
            get
            {
                return Calls.Where(c => c.Path.Contains("/account/", StringComparison.Ordinal)
                    && !c.Body.Contains("\"action\":\"list\"", StringComparison.Ordinal)
                    && !c.Body.Contains("\"action\":\"status\"", StringComparison.Ordinal)
                    && !c.Body.Contains("\"action\":\"computers\"", StringComparison.Ordinal)).ToArray();
            }
        }

        private string AccountReply(string path, string body)
        {
            string session = null;
            string action = null;
            string password = null;
            string postedVersion = null;
            string postedCode = null;
            try
            {
                using (System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(body))
                {
                    if (document.RootElement.TryGetProperty("code", out System.Text.Json.JsonElement c) && c.ValueKind == System.Text.Json.JsonValueKind.String)
                        postedCode = c.GetString();
                    if (document.RootElement.TryGetProperty("version", out System.Text.Json.JsonElement v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                        postedVersion = v.GetString();
                    if (document.RootElement.TryGetProperty("session", out System.Text.Json.JsonElement s))
                        session = s.GetString();
                    if (document.RootElement.TryGetProperty("action", out System.Text.Json.JsonElement a))
                        action = a.GetString();
                    if (document.RootElement.TryGetProperty("password", out System.Text.Json.JsonElement p))
                        password = p.GetString();
                }
            }
            catch (System.Text.Json.JsonException)
            {
            }

            string route = path.EndsWith("/account/terms", StringComparison.Ordinal) ? "terms" : path.EndsWith("/account/invites", StringComparison.Ordinal) ? "invites" : "password";
            lock (m_sessionLock)
            {
                if (session == null || !m_alive.ContainsKey(session))
                    return "{\"outcome\":\"no_session\"}";

                if (action == "list")
                {
                    if (route == "terms")
                    {
                        string version = TermsVersion == null ? String.Empty : "\"version\":\"" + TermsVersion + "\",";
                        return "{\"outcome\":\"ok\"," + version + "\"accepted_current\":" + (TermsAccepted ? "true" : "false")
                            + ",\"history\":[{\"version\":\"2025-01-01\",\"accepted\":1735689600,\"via\":\"sign-up\"}]}";
                    }

                    return "{\"outcome\":\"ok\",\"allowed\":" + (InvitesAllowed ? "true" : "false") + ",\"limit\":2,\"held\":1,\"invites\":["
                        + "{\"id\":\"11111111-1111-1111-1111-111111111111\",\"label\":\"for my sister\",\"state\":\"live\",\"created\":1800000000,\"expires\":1800604800,\"uses\":0,\"max_uses\":1},"
                        + "{\"id\":\"22222222-2222-2222-2222-222222222222\",\"label\":\"old one\",\"state\":\"revoked\",\"created\":1790000000,\"expires\":0,\"uses\":0,\"max_uses\":1}]}";
                }

                if (route == "terms" && action == "accept" && TermsVersion != null && postedVersion != TermsVersion)
                    return "{\"outcome\":\"stale\"}";
                if (password == null || password != RightPassword)
                    return "{\"outcome\":\"bad_password\"}";
                if (route == "password" && m_twoFactorState == "on")
                {
                    // As the user server's account/password: after the password, a code of an account that has two-factor login on.
                    if (String.IsNullOrEmpty(postedCode))
                        return "{\"outcome\":\"code_required\"}";
                    string refusal = CodeRefusal(postedCode);
                    if (refusal != null)
                        return refusal;
                }
                if (ChangeOutcome != null && ChangeOutcome != "ok")
                    return "{\"outcome\":\"" + ChangeOutcome + "\"}";

                m_changes.Add("account/" + route + "/" + (route == "password" ? "password" : action));
                if (route == "password")
                {
                    foreach (string key in m_alive.Keys.ToArray())
                        m_alive.Remove(key);
                }

                if (route == "invites" && action == "make")
                    return "{\"outcome\":\"ok\",\"id\":\"33333333-3333-3333-3333-333333333333\",\"code\":\"" + MadeCode + "\",\"created\":1800000000,\"expires\":1800604800,\"max_uses\":1,\"label\":\"\"}";
                if (route == "terms")
                    return "{\"outcome\":\"ok\",\"version\":\"" + TermsVersion + "\"}";
                return "{\"outcome\":\"ok\"}";
            }
        }


        // Two-factor login (ADR 0051 decision 12, item C5 stage 3): account/two-factor, as the user server answers it, one stateful stand-in so a page test can turn it on, confirm, turn it off and see the state between.

        /// <summary>Whether the route exists (the user server's <c>[TwoFactor] enabled</c>); off, every call to it is the host's <c>404</c>.</summary>
        public bool TwoFactorEnabled { get; set; }

        /// <summary>When set, the body every call to the two-factor route is answered with (a hostile or broken answer).</summary>
        public string TwoFactorOverride { get; set; }

        /// <summary>How many recovery codes the status says no key can check any more (made under a key that was changed away from and removed): said only when above zero, as the user server does.</summary>
        public int RecoveryCodesLost { get; set; }

        /// <summary>The code the stand-in takes from the authenticator.</summary>
        public const string RightCode = "123456";

        /// <summary>When set, every check of a code answers <c>locked</c> with this many seconds to wait.</summary>
        public int? LockedSeconds { get; set; }

        private string m_twoFactorState = "off";
        private string m_secret;
        private List<string> m_recovery = new List<string>();

        /// <summary>The key of the last <c>begin</c> (what a real authenticator would hold), or null.</summary>
        public string LastSecret
        {
            get { lock (m_sessionLock) return m_secret; }
        }

        /// <summary>The recovery codes in force, as the last <c>confirm</c> or <c>new_recovery_codes</c> made them.</summary>
        public IReadOnlyList<string> RecoveryCodes
        {
            get { lock (m_sessionLock) return m_recovery.ToArray(); }
        }

        /// <summary>The state word the stand-in is in: <c>off</c>, <c>pending</c> or <c>on</c>.</summary>
        public string TwoFactorState
        {
            get { lock (m_sessionLock) return m_twoFactorState; }
            set { lock (m_sessionLock) m_twoFactorState = value; }
        }

        private static readonly string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        private static string RandomBase32(int length)
        {
            return new string(Enumerable.Range(0, length).Select(_ => Base32Alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(32)]).ToArray());
        }

        /// <summary>A recovery code as the real user server sends it (<c>AccountTwoFactor.Group</c>): four groups of four joined by dashes.</summary>
        private static string Grouped(string code)
        {
            return code.Substring(0, 4) + "-" + code.Substring(4, 4) + "-" + code.Substring(8, 4) + "-" + code.Substring(12, 4);
        }

        private List<string> MakeRecoveryCodes()
        {
            return Enumerable.Range(0, 10).Select(_ => RandomBase32(16)).ToList();
        }

        private string CodeRefusal(string code)
        {
            if (LockedSeconds != null)
                return "{\"outcome\":\"locked\",\"retry_after\":" + LockedSeconds.Value + "}";
            if (code == RightCode)
                return null;
            int at = m_recovery.IndexOf(code);
            if (at >= 0)
            {
                m_recovery.RemoveAt(at);
                return null;
            }
            return "{\"outcome\":\"bad_code\"}";
        }

        private string TwoFactorReply(string body)
        {
            string session = null, action = null, password = null, code = null, id = null;
            try
            {
                using (System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(body))
                {
                    foreach ((string name, Action<string> set) in new (string, Action<string>)[] { ("session", v => session = v), ("action", v => action = v), ("password", v => password = v), ("code", v => code = v), ("id", v => id = v) })
                    {
                        if (document.RootElement.TryGetProperty(name, out System.Text.Json.JsonElement element) && element.ValueKind == System.Text.Json.JsonValueKind.String)
                            set(element.GetString());
                    }
                }
            }
            catch (System.Text.Json.JsonException)
            {
                return "{\"outcome\":\"bad_request\"}";
            }

            lock (m_sessionLock)
            {
                if (session == null || !m_alive.ContainsKey(session))
                    return "{\"outcome\":\"no_session\"}";

                if (action == "status")
                    return "{\"outcome\":\"ok\",\"state\":\"" + m_twoFactorState + "\",\"recovery_codes_left\":" + (m_twoFactorState == "on" ? m_recovery.Count : 0) + (m_twoFactorState == "on" && RecoveryCodesLost > 0 ? ",\"recovery_codes_lost\":" + RecoveryCodesLost : "") + ",\"computers\":" + (m_twoFactorState == "on" ? 2 : 0) + "}";
                if (action == "computers")
                {
                    return "{\"outcome\":\"ok\",\"computers\":["
                        + "{\"id\":\"aaaaaaaa-0000-0000-0000-000000000001\",\"viewer\":\"Firestorm-Release 7.2.5\",\"created\":1800000000,\"expires\":1802592000,\"last_used\":1800864000},"
                        + "{\"id\":\"aaaaaaaa-0000-0000-0000-000000000002\",\"viewer\":\"Second Life Release 7.1\",\"created\":1790000000,\"expires\":1792592000,\"last_used\":0}]}";
                }

                if (action == "confirm")
                {
                    if (m_twoFactorState != "pending")
                        return "{\"outcome\":\"not_pending\"}";
                    string refusal = code == null ? "{\"outcome\":\"bad_code\"}" : LockedSeconds != null ? CodeRefusal(code) : code == RightCode ? null : "{\"outcome\":\"bad_code\"}";
                    if (refusal != null)
                        return refusal;
                    m_twoFactorState = "on";
                    m_recovery = MakeRecoveryCodes();
                    m_changes.Add("account/two-factor/confirm");
                    return "{\"outcome\":\"ok\",\"recovery_codes\":[" + String.Join(",", m_recovery.Select(c => "\"" + Grouped(c) + "\"")) + "]}";
                }

                if (password == null || password != RightPassword)
                    return "{\"outcome\":\"bad_password\"}";

                switch (action)
                {
                    case "begin":
                        if (m_twoFactorState == "on")
                            return "{\"outcome\":\"already_on\"}";
                        m_twoFactorState = "pending";
                        m_secret = RandomBase32(32);
                        m_changes.Add("account/two-factor/begin");
                        return "{\"outcome\":\"ok\",\"secret\":\"" + m_secret + "\",\"digits\":6,\"period\":30}";
                    case "turn_off":
                    case "new_recovery_codes":
                    {
                        if (m_twoFactorState != "on")
                            return "{\"outcome\":\"not_on\"}";
                        string refusal = code == null ? "{\"outcome\":\"bad_code\"}" : CodeRefusal(code);
                        if (refusal != null)
                            return refusal;
                        m_changes.Add("account/two-factor/" + action);
                        if (action == "turn_off")
                        {
                            m_twoFactorState = "off";
                            m_recovery = new List<string>();
                            return "{\"outcome\":\"ok\"}";
                        }
                        m_recovery = MakeRecoveryCodes();
                        return "{\"outcome\":\"ok\",\"recovery_codes\":[" + String.Join(",", m_recovery.Select(c => "\"" + Grouped(c) + "\"")) + "]}";
                    }
                    case "forget":
                        m_changes.Add("account/two-factor/forget/" + id);
                        return id != null && id.StartsWith("aaaaaaaa-", StringComparison.Ordinal) ? "{\"outcome\":\"ok\"}" : "{\"outcome\":\"not_found\"}";
                    case "forget_all":
                        m_changes.Add("account/two-factor/forget_all");
                        return "{\"outcome\":\"ok\",\"forgotten\":2}";
                    default:
                        return "{\"outcome\":\"bad_request\"}";
                }
            }
        }

        // Password reset (ADR 0051 decision 9, item C3 stage 2): password-reset/redeem, as the user server answers it.

        /// <summary>Whether the user server has the route (a <c>[PasswordReset]</c> channel is configured); off, every call to it is the host's <c>404</c>.</summary>
        public bool PasswordResetEnabled { get; set; } = true;

        /// <summary>The outcome word a redeem with fields is answered with.</summary>
        public string RedeemOutcome { get; set; } = "ok";

        /// <summary>The status of a redeem with fields.</summary>
        public int RedeemStatus { get; set; } = 200;

        /// <summary>When set, the whole body of every answer of a redeem with fields (a hostile or broken answer).</summary>
        public string RedeemOverride { get; set; }

        /// <summary>The status of the answer to the page's question (a redeem with no fields): the user server's bad request, while the feature is on.</summary>
        public int EmptyQuestionStatus { get; set; } = 400;

        /// <summary>The body of the answer to the page's question.</summary>
        public string EmptyQuestionReply { get; set; } = "{\"outcome\":\"bad_request\"}";

        /// <summary>The calls to <c>password-reset/redeem</c>, the page's question included.</summary>
        public IReadOnlyList<AccountServiceCall> RedeemCalls
        {
            get { return Calls.Where(c => c.Path.EndsWith("/password-reset/redeem", StringComparison.Ordinal)).ToArray(); }
        }

        private string RedeemReply(string body, out int status)
        {
            if (!PasswordResetEnabled)
            {
                status = 404;
                return String.Empty;
            }

            bool empty = false;
            try
            {
                using (System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(body))
                    empty = document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && !document.RootElement.EnumerateObject().Any();
            }
            catch (System.Text.Json.JsonException)
            {
            }

            if (empty)
            {
                status = EmptyQuestionStatus;
                return EmptyQuestionReply;
            }

            status = RedeemStatus;
            return RedeemOverride ?? "{\"outcome\":\"" + RedeemOutcome + "\"}";
        }

        /// <summary>The status of the answer.</summary>
        public int Status { get; set; } = 200;

        /// <summary>The body of the answer: by default one open mode, <c>invite</c>.</summary>
        public string Reply { get; set; } = "{\"outcome\":\"ok\",\"modes\":[\"invite\"]}";

        /// <summary>The status of the answer to <c>signup/create</c>.</summary>
        public int CreateStatus { get; set; } = 200;

        /// <summary>The body of the answer to <c>signup/create</c>: by default a refusal of the first name, which every page that posts only the form token gets.</summary>
        public string CreateReply { get; set; } = "{\"outcome\":\"bad_first_name\"}";

        /// <summary>The status of the answer to <c>signup/apply</c>.</summary>
        public int ApplyStatus { get; set; } = 200;

        /// <summary>The body of the answer to <c>signup/apply</c>: by default an application received.</summary>
        public string ApplyReply { get; set; } = "{\"outcome\":\"applied\",\"code\":\"ABCDE-FGHJK-MNPQR-STVWX\",\"days\":14}";

        /// <summary>The status of the answer to <c>signup/status</c>.</summary>
        public int StatusStatus { get; set; } = 200;

        /// <summary>The body of the answer to <c>signup/status</c>: by default an application still waiting.</summary>
        public string StatusReply { get; set; } = "{\"outcome\":\"waiting\"}";

        /// <summary>The calls to <c>signup/apply</c> only.</summary>
        public IReadOnlyList<AccountServiceCall> ApplyCalls
        {
            get { return Calls.Where(c => c.Path.EndsWith("/signup/apply", StringComparison.Ordinal)).ToArray(); }
        }

        /// <summary>The calls to <c>signup/status</c> only.</summary>
        public IReadOnlyList<AccountServiceCall> StatusCalls
        {
            get { return Calls.Where(c => c.Path.EndsWith("/signup/status", StringComparison.Ordinal)).ToArray(); }
        }

        /// <summary>The calls to <c>signup/create</c> only.</summary>
        public IReadOnlyList<AccountServiceCall> CreateCalls
        {
            get { return Calls.Where(c => c.Path.EndsWith("/signup/create", StringComparison.Ordinal)).ToArray(); }
        }

        /// <summary>Accept the request and never answer.</summary>
        public bool Hang { get; set; }

        /// <summary>
        /// The calls a page made about a visitor or a form. The one question the layout asks for itself, <c>session/options</c> ("is the sign-in page on?", once in fifteen seconds for a copy of the pages and about nobody),
        /// is not among them, so the tests of what a page asks stay about what a page asks; <see cref="AllCalls"/> and <see cref="OptionsCalls"/> have it.
        /// </summary>
        public IReadOnlyList<AccountServiceCall> Calls
        {
            get { lock (m_calls) return m_calls.Where(c => !c.Path.EndsWith("/session/options", StringComparison.Ordinal)).ToArray(); }
        }

        /// <summary>Every call, the layout's question about the sign-in page included.</summary>
        public IReadOnlyList<AccountServiceCall> AllCalls
        {
            get { lock (m_calls) return m_calls.ToArray(); }
        }

        /// <summary>The questions "is the sign-in page on?".</summary>
        public IReadOnlyList<AccountServiceCall> OptionsCalls
        {
            get { lock (m_calls) return m_calls.Where(c => c.Path.EndsWith("/session/options", StringComparison.Ordinal)).ToArray(); }
        }

        public async ValueTask DisposeAsync()
        {
            using (CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
            {
                try
                {
                    await m_app.StopAsync(limit.Token);
                }
                catch (OperationCanceledException)
                {
                }
            }

            await m_app.DisposeAsync();
        }
    }
}

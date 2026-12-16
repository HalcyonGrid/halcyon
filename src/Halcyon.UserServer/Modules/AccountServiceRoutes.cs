using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Servers.HttpServer;
using log4net;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// The account service (ADR 0051 decision 1.3, brief 123 item C1): <c>POST /account-service/v1/&lt;name&gt;</c> on the user server's own port, JSON in and out, called by the grid pages and by nothing
    /// else. The user server decides everything about an account (who may sign up, what a name may be, what a password must be); the grid pages only show it and carry it.
    /// <para>
    /// The channel has a secret of its own (<see cref="AccountServiceSettings"/>), checked from the headers <b>before the body is read</b>: a call with none, a wrong one, another scheme or the header twice
    /// gets the server's own <c>404</c>, the answer of any path that is not there, whatever its body is, so a stranger learns nothing (not even that the service is on), and an oversized body from a stranger is never read. With no token configured the paths are not registered: the server's own
    /// <c>404</c>. The body is bounded (<see cref="RequestBytes"/>), a malformed one is a <c>400</c> of a fixed class that quotes nothing, and <b>nothing of a token or a body is logged</b>. The answer carries an
    /// <c>outcome</c> word from a fixed list; the route's own words are the contract with the caller, so a later release adds routes and words and a caller treats an unknown one as a failure.
    /// </para>
    /// </summary>
    public sealed class AccountServiceRoutes
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        // The routes are: signup/options, signup/create (with a sign-up service), signup/apply and signup/status (with the approval queue), terms/current, session/exchange, session/check, session/end and session/options (with the browser session service), session/sign-in and session/sign-in-code (with the sign-in page),
        // and the resident calls account/invites, account/terms, account/password and account/two-factor (each with its service, which the user server gives only while the browser session is on: the resident is the account of the call's session value).

        /// <summary>Where the routes are: the one prefix, versioned.</summary>
        public const string Prefix = "/account-service/v1/";

        /// <summary>The most bytes of a call that is read: a call is a few short fields. <c>413</c> over it, unread when it declares so.</summary>
        public const int RequestBytes = 16 * 1024;

        private static readonly TimeSpan RefusalReportEvery = TimeSpan.FromMinutes(1);

        private readonly byte[][] m_tokenDigests;
        private readonly SignUpModesSetting m_modes;
        private readonly AccountTerms m_terms;
        private readonly bool m_askNote;
        private readonly Dictionary<string, Func<JsonElement?, AccountServiceAnswer>> m_routes;
        private long m_refused;
        private long m_lastReport = Environment.TickCount64;

        public AccountServiceRoutes(AccountServiceSettings settings, SignUpModesSetting modes, SignUpService signUp = null, SignUpApplicationService applications = null, bool askNote = true, AccountTerms terms = null, WebSessionService webSessions = null,
            AccountInviteService invites = null, AccountTermsService accountTerms = null, AccountPasswordService accountPassword = null, AccountTwoFactorService accountTwoFactor = null, PasswordResetService passwordReset = null, WebSignInService signIn = null)
        {
            if (settings == null)
                throw new ArgumentNullException(nameof(settings));
            m_modes = modes ?? throw new ArgumentNullException(nameof(modes));
            Enabled = settings.Enabled;
            m_askNote = askNote;
            m_terms = terms;

            List<byte[]> digests = new List<byte[]>();
            if (settings.Enabled)
                digests.Add(Digest(settings.Token));
            if (settings.Enabled && !String.IsNullOrEmpty(settings.PreviousToken))
                digests.Add(Digest(settings.PreviousToken));
            m_tokenDigests = digests.ToArray();

            m_routes = new Dictionary<string, Func<JsonElement?, AccountServiceAnswer>>(StringComparer.Ordinal)
            {
                [Prefix + "signup/options"] = SignUpOptions,
                [Prefix + "terms/current"] = TermsCurrent,
            };
            if (signUp != null)
                m_routes[Prefix + "signup/create"] = signUp.Create;
            if (applications != null)
            {
                m_routes[Prefix + "signup/apply"] = applications.Apply;
                m_routes[Prefix + "signup/status"] = applications.Status;
            }
            // The browser session (ADR 0051 decision 10, brief 123 item C4 stage 1): present only when the login service issues sign-in tokens. The caller holds the channel's token, which is all these routes ask: a session value is the
            // proof of who the browser is, and the service holds nothing a caller could use to pose as a resident.
            if (webSessions != null)
            {
                m_routes[Prefix + "session/exchange"] = webSessions.Exchange;
                m_routes[Prefix + "session/check"] = webSessions.Check;
                m_routes[Prefix + "session/end"] = webSessions.End;
                // The pages ask whether the sign-in page works (it names no one), so that they show the link and the form only then.
                m_routes[Prefix + "session/options"] = webSessions.Options;
            }
            // The sign-in page (ADR 0051, the note of 2026-12-15, item C6): given only while [WebSession] sign_in_page is on, as the other session routes are given only with the browser session.
            if (webSessions != null && signIn != null)
            {
                m_routes[Prefix + "session/sign-in"] = signIn.SignIn;
                m_routes[Prefix + "session/sign-in-code"] = signIn.SignInCode;
            }

            // The resident calls (ADR 0051 decision 11, brief 123 item C4 stage 3; review M2 of item C1). Each takes the resident from the browser session's value in the call and asks the password again for a change: a holder
            // of this channel's token alone acts as no resident, because no field of a call names an account. They are given only with the browser session, which is what finds the account of a session value.
            if (invites != null)
                m_routes[Prefix + "account/invites"] = invites.Handle;
            if (accountTerms != null)
                m_routes[Prefix + "account/terms"] = accountTerms.Handle;
            if (accountPassword != null)
                m_routes[Prefix + "account/password"] = accountPassword.Handle;
            // The second factor (ADR 0051 decision 12, item C5): given only while the switch is on and the browser session is, because it too takes the resident from the session's value.
            if (accountTwoFactor != null)
                m_routes[Prefix + "account/two-factor"] = accountTwoFactor.Handle;
            // Password reset by the resident (ADR 0051 decision 9, item C3): given only while a channel is configured. The caller holds the channel's token and the code an operator gave the resident, which is all the call asks.
            if (passwordReset != null)
                m_routes[Prefix + "password-reset/redeem"] = passwordReset.Redeem;
        }

        /// <summary>True when there is a token, so the routes are served.</summary>
        public bool Enabled { get; }

        /// <summary>Adds the routes to the server. False, and nothing registered, when no token is configured.</summary>
        public bool Register(BaseHttpServer server)
        {
            if (!Enabled)
                return false;

            server.AddStreamHandler(new Handler(this, server));
            return true;
        }

        private static byte[] Digest(string value)
        {
            return SHA256.HashData(Encoding.UTF8.GetBytes(value ?? String.Empty));
        }

        /// <summary>True when the request carries exactly one <c>Authorization: Bearer</c> header with the token or the previous one. Compared by digest in fixed time, whatever the header was.</summary>
        private bool Authorized(NameValueCollection headers)
        {
            string[] values = headers?.GetValues("Authorization");
            string header = values != null && values.Length == 1 ? values[0] : null;
            const string Scheme = "Bearer ";
            bool wellFormed = header != null && header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);
            string presented = wellFormed ? header.Substring(Scheme.Length) : String.Empty;
            byte[] presentedDigest = Digest(presented);

            bool equal = false;
            foreach (byte[] expected in m_tokenDigests)
                equal |= CryptographicOperations.FixedTimeEquals(expected, presentedDigest);
            return wellFormed && presented.Length > 0 && equal;
        }

        private void NoteRefusal(OSHttpRequest request)
        {
            Interlocked.Increment(ref m_refused);
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastReport);
            if (now - last >= RefusalReportEvery.TotalMilliseconds && Interlocked.CompareExchange(ref m_lastReport, now, last) == last)
            {
                long count = Interlocked.Exchange(ref m_refused, 0);
                m_log.WarnFormat("[ACCOUNT SERVICE]: {0} call(s) refused because the token was missing or wrong; the latest was from {1}. The grid pages' [AccountService] token must match this server's.", count, request.RemoteIPEndPoint);
            }
        }

        // The routes

        private AccountServiceAnswer SignUpOptions(JsonElement? body)
        {
            // The modes in force, in their own order. Closed is an answer, not a failure: an empty list. With approval in force the page also needs to know whether to ask for a note (ADR 0051 decision 6.1);
            // no other mode's answer carries the key, so what a page of the earlier stages reads has not changed.
            IReadOnlyList<string> modes = m_modes.Current;
            Dictionary<string, object> fields = new Dictionary<string, object> { ["modes"] = modes };
            if (modes.Contains(SignUpModes.Approval))
                fields["ask_note"] = m_askNote;
            // The same for the terms box (ADR 0051 decision 8.3): the key is there only while sign-up asks for the terms, so what a page of the earlier stages reads has not changed.
            if (m_terms != null && m_terms.AtSignUp)
                fields["terms"] = true;
            return AccountServiceAnswer.Ok(fields);
        }

        private AccountServiceAnswer TermsCurrent(JsonElement? body)
        {
            // Where the terms are asked and which version is in force: what a page shows or hides on, the same for every caller (it names no account). A grid with no terms says no to both and has no version.
            Dictionary<string, object> fields = new Dictionary<string, object>
            {
                ["signup"] = m_terms != null && m_terms.AtSignUp,
                ["login"] = m_terms != null && m_terms.AtLogin,
            };
            string version = m_terms?.Version;
            if (version != null)
                fields["version"] = version;
            return AccountServiceAnswer.Ok(fields);
        }

        private sealed class Handler : BaseStreamHandler, IGuardedStreamHandler
        {
            private readonly AccountServiceRoutes m_owner;
            private readonly BaseHttpServer m_server;

            public Handler(AccountServiceRoutes owner, BaseHttpServer server)
                : base("POST", Prefix, "account-service", "The account service routes")
            {
                m_owner = owner;
                m_server = server;
                MetricsRoute = "account-service";
            }

            public override string ContentType
            {
                get { return "application/json"; }
            }

            public override byte[] Handle(string path, Stream request, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
            {
                // The credential first, from the headers, whatever the body is and whichever route this is. A call that does not have it gets the server's own 404, the answer of a path that is not there: this
                // port is the viewers' login port, and a stranger must not be able to tell by a status, a body or a header that the account service is on (review L5). Nothing is set on the response before it
                // is known who asks, so no header of the service's own (a content type, a challenge) is in that answer.
                if (!m_owner.Authorized(httpRequest.Headers))
                {
                    m_owner.NoteRefusal(httpRequest);
                    return BaseHttpServer.SendPlainNotFound(httpResponse);
                }

                httpResponse.ContentType = "application/json";

                // The path is the whole request target, query included: the route is one exact path, so a longer one or one with a query is not there.
                if (!m_owner.m_routes.TryGetValue(path ?? String.Empty, out Func<JsonElement?, AccountServiceAnswer> route))
                    return m_server.SendHTML404(httpResponse);

                if (!RestStreamHandler.TryReadBounded(request, httpRequest.ContentLength, RequestBytes, out string text))
                    return Answer(httpResponse, new AccountServiceAnswer(413, "too_large", null));

                JsonElement? body = null;
                if (!String.IsNullOrWhiteSpace(text))
                {
                    try
                    {
                        using JsonDocument document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
                        if (document.RootElement.ValueKind != JsonValueKind.Object)
                            return Answer(httpResponse, new AccountServiceAnswer(400, "bad_request", null));
                        body = document.RootElement.Clone();
                    }
                    catch (JsonException)
                    {
                        // The text of the failure carries the input: say only that it was not JSON.
                        return Answer(httpResponse, new AccountServiceAnswer(400, "bad_request", null));
                    }
                }

                try
                {
                    return Answer(httpResponse, route(body));
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.ErrorFormat("[ACCOUNT SERVICE]: A call failed with {0}", e.GetType().Name);
                    return Answer(httpResponse, new AccountServiceAnswer(500, "error", null));
                }
            }

            private static byte[] Answer(OSHttpResponse response, AccountServiceAnswer answer)
            {
                response.StatusCode = answer.Status;
                byte[] bytes = answer.ToUtf8();
                response.ContentLength64 = bytes.Length;
                return bytes;
            }
        }
    }

    /// <summary>What a route of the account service answers: a status, an <c>outcome</c> word from the route's fixed list, and the route's own fields.</summary>
    public sealed class AccountServiceAnswer
    {
        public AccountServiceAnswer(int status, string outcome, IReadOnlyDictionary<string, object> fields)
        {
            Status = status;
            Outcome = outcome;
            Fields = fields;
        }

        public int Status { get; }

        public string Outcome { get; }

        public IReadOnlyDictionary<string, object> Fields { get; }

        public static AccountServiceAnswer Ok(IReadOnlyDictionary<string, object> fields)
        {
            return new AccountServiceAnswer(200, "ok", fields);
        }

        public byte[] ToUtf8()
        {
            using MemoryStream stream = new MemoryStream();
            using (Utf8JsonWriter writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("outcome", Outcome);
                if (Fields != null)
                {
                    foreach (KeyValuePair<string, object> field in Fields)
                    {
                        writer.WritePropertyName(field.Key);
                        JsonSerializer.Serialize(writer, field.Value);
                    }
                }
                writer.WriteEndObject();
            }
            return stream.ToArray();
        }
    }
}

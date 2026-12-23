using System;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using log4net;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>
    /// The viewer login's metrics (ADR 0038, docs/metrics.md, the <c>Halcyon.Login</c> meter): one count and one duration per attempt, by
    /// outcome, and a count of logouts. The outcome is one of the fixed list below, the reasons <see cref="LoginService"/> already
    /// distinguishes; never a name, an address or free text. Emitted by whichever process runs the login: the user server in a grid, the
    /// simulator standing alone.
    /// </summary>
    public static class LoginMetrics
    {
        public const string MeterName = "Halcyon.Login";

        /// <summary>The login was accepted and a response with the start location went back.</summary>
        public const string Success = "success";
        /// <summary>The request did not carry the name and password a login needs.</summary>
        public const string BadRequest = "bad_request";
        /// <summary>The address is banned.</summary>
        public const string IpBanned = "ip_banned";
        /// <summary>The viewer is on the blacklist.</summary>
        public const string ViewerBlocked = "viewer_blocked";
        /// <summary>Too many logins were already being checked (<c>[Security] login_max_pending</c>).</summary>
        public const string Busy = "busy";
        /// <summary>The login came from an address that already held its share of the pending logins (<c>[Security] login_max_pending_per_address</c>); another address would have got a slot.</summary>
        public const string BusyAddress = "busy_address";
        /// <summary>Refused by the login throttle before the password was looked at.</summary>
        public const string Throttled = "throttled";
        /// <summary>No such account, or the wrong password.</summary>
        public const string BadCredentials = "bad_credentials";
        /// <summary>The account's password must be reset before it can log in.</summary>
        public const string PasswordResetRequired = "password_reset_required";
        /// <summary>The account's level is below the grid's minimum login level (logins are restricted).</summary>
        public const string Blocked = "blocked";
        /// <summary>The account is already logged in (or a login of the same name is being checked) and could not be reset.</summary>
        public const string AlreadyLoggedIn = "already_logged_in";
        /// <summary>The inventory service could not give the agent's inventory.</summary>
        public const string InventoryFailed = "inventory_failed";
        /// <summary>No region could take the agent.</summary>
        public const string RegionUnavailable = "region_unavailable";
        /// <summary>The password was right, the terms are asked at login (<c>[Terms] require</c> holds <c>login</c>) and the account has not accepted the current version: answered with the reason <c>tos</c> (ADR 0051 decision 13).</summary>
        public const string TermsRequired = "terms_required";
        /// <summary>The password was right, the account has a second factor and no code or remembered computer came with it: answered with the challenge (<c>mfa_challenge</c>, ADR 0051 decision 13).</summary>
        public const string SecondFactorRequired = "second_factor_required";
        /// <summary>The password was right and the code (or recovery code) sent was wrong: answered with the challenge again; the wrong code is counted against the guess limits.</summary>
        public const string SecondFactorFailed = "second_factor_failed";
        /// <summary>The guess limits refused the second factor (this address's or this account's): answered <c>mfa_locked</c>.</summary>
        public const string SecondFactorLocked = "second_factor_locked";
        /// <summary>Anything else: an exception while logging in.</summary>
        public const string Error = "error";

        private static readonly ILog m_log = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
        private static int s_complainedAttempts;
        private static int s_complainedLogouts;

        private static readonly Meter Meter = new Meter(MeterName, typeof(LoginMetrics).Assembly.GetName().Version?.ToString());

        // Tag lists made once per outcome, so a login allocates nothing for its attributes.
        private static readonly string[] Outcomes =
        {
            Success, BadRequest, IpBanned, ViewerBlocked, Busy, BusyAddress, Throttled, BadCredentials, PasswordResetRequired, Blocked, AlreadyLoggedIn,
            InventoryFailed, RegionUnavailable, TermsRequired, SecondFactorRequired, SecondFactorFailed, SecondFactorLocked, Error,
        };

        private static readonly TagList[] OutcomeTags = Array.ConvertAll(Outcomes, outcome => new TagList { { "halcyon.outcome", outcome } });

        public static readonly Counter<long> Attempts = Meter.CreateCounter<long>(
            "halcyon.login.attempts", "{attempt}", "Viewer login attempts, by outcome");

        /// <summary>Seconds, from 5 ms to 10 s: a login does database work, and a failure is delayed on purpose.</summary>
        public static readonly Histogram<double> Duration = Meter.CreateHistogram<double>(
            "halcyon.login.duration", "s", "How long a login attempt took, by outcome", null,
            new InstrumentAdvice<double> { HistogramBucketBoundaries = new double[] { 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10 } });

        /// <summary>
        /// The outcomes of a sign-up attempt, a fixed list: <c>created</c> (an account was made), <c>closed</c> (the modes in force have no way to make an account), <c>busy</c> (a throttle, the hash gate or the counters),
        /// <c>name_unavailable</c> (a name in use, a look-alike or a reserved name), <c>bad_name</c>, <c>bad_password</c>, <c>bad_code</c> (an invitation code that cannot be used, whatever the reason), <c>terms_required</c> (the terms are asked at sign-up and the box was not ticked), <c>bad_request</c> and <c>error</c>.
        /// </summary>
        public static readonly string[] SignUpOutcomes = { "created", "closed", "busy", "name_unavailable", "bad_name", "bad_password", "bad_code", "terms_required", "bad_request", "error" };

        private static readonly TagList[] SignUpTags = Array.ConvertAll(SignUpOutcomes, outcome => new TagList { { "halcyon.outcome", outcome } });

        private static int s_complainedSignUps;

        public static readonly Counter<long> SignUps = Meter.CreateCounter<long>(
            "halcyon.signup.attempts", "{attempt}", "Sign-up attempts, by outcome");

        /// <summary>
        /// The outcomes of <c>password-reset/redeem</c>, a fixed list (ADR 0051 decision 18): <c>reset</c> (the password was set), <c>refused</c> (every other reason a resident cannot be told apart: an unknown name, a wrong, ended or
        /// missing code, a blocked account, a try over a limit), <c>bad_new_password</c>, <c>busy</c> (the hash gate or the counters), <c>unavailable</c> (a lookup or the store of codes could not answer), <c>bad_request</c> and <c>error</c>.
        /// </summary>
        public static readonly string[] PasswordResetOutcomes = { "reset", "refused", "bad_new_password", "busy", "unavailable", "bad_request", "error" };

        private static readonly TagList[] PasswordResetTags = Array.ConvertAll(PasswordResetOutcomes, outcome => new TagList { { "halcyon.outcome", outcome } });

        private static int s_complainedPasswordResets;

        public static readonly Counter<long> PasswordResets = Meter.CreateCounter<long>(
            "halcyon.passwordreset.attempts", "{attempt}", "Password reset redeems, by outcome");

        /// <summary>
        /// The outcomes of <c>signup/apply</c> and <c>signup/status</c>, a fixed list (ADR 0051 decision 18): <c>applied</c>, <c>closed</c> (approval is not a mode in force), <c>busy</c> (a throttle or counters that could not answer),
        /// <c>full</c> (the queue is at its cap), <c>name_unavailable</c>, <c>bad_name</c>, <c>bad_request</c>, <c>error</c>, and for a status call <c>waiting</c>, <c>approved</c> and <c>not_approved</c> (a rejected, a lapsed and an
        /// unknown code alike).
        /// </summary>
        public static readonly string[] ApplicationOutcomes = { "applied", "closed", "busy", "full", "name_unavailable", "bad_name", "bad_request", "error", "waiting", "approved", "not_approved" };

        private static readonly TagList[] ApplicationTags = Array.ConvertAll(ApplicationOutcomes, outcome => new TagList { { "halcyon.outcome", outcome } });

        private static int s_complainedApplications;

        public static readonly Counter<long> Applications = Meter.CreateCounter<long>(
            "halcyon.signup.applications", "{call}", "Calls of the approval queue (signup/apply and signup/status), by outcome");

        /// <summary>
        /// Counts one call of the approval queue under an outcome of <see cref="ApplicationOutcomes"/>; a word that is not on the list is counted as <c>error</c>, so no name, note, code or address can become an attribute.
        /// Never throws (see <see cref="Record"/>).
        /// </summary>
        public static void RecordApplication(string outcome)
        {
            try
            {
                int index = Array.IndexOf(ApplicationOutcomes, outcome);
                if (index < 0)
                    index = Array.IndexOf(ApplicationOutcomes, "error");
                Applications.Add(1, ApplicationTags[index]);
            }
            catch (Exception e)
            {
                if (System.Threading.Interlocked.Exchange(ref s_complainedApplications, 1) == 0)
                    m_log.DebugFormat("[METRICS]: Counting an application call failed ({0}).", e.GetType().Name);
            }
        }

        private static int s_complainedWebSessions;

        /// <summary>
        /// The outcomes of the browser session's calls, a fixed list (ADR 0051 decision 18): <c>issued</c> and <c>not_issued</c> (a login answered without the token: the switch is off, a condition is unmet or the store is away), <c>exchanged</c>,
        /// <c>replayed</c> (a second exchange of a token, which ended the session the first made), <c>refused</c> (an unknown, expired or malformed token, or a login session that is not the account's current one), <c>checked</c> and
        /// <c>no_session</c> (a check of a session that is not good), <c>ended</c>, <c>error</c>, and the sign-in page's <c>page_signed_in</c> (a session made by a sign-in on the pages) and <c>page_refused</c> (a sign-in that was refused, whatever the reason).
        /// </summary>
        public static readonly string[] WebSessionOutcomes = { "issued", "not_issued", "exchanged", "replayed", "refused", "checked", "no_session", "ended", "error", "page_signed_in", "page_refused" };

        private static readonly TagList[] WebSessionTags = Array.ConvertAll(WebSessionOutcomes, outcome => new TagList { { "halcyon.outcome", outcome } });

        public static readonly Counter<long> WebSessions = Meter.CreateCounter<long>(
            "halcyon.websession.calls", "{call}", "Calls of the sign-in token and the browser session, by outcome");

        /// <summary>
        /// Counts one call of the browser session under an outcome of <see cref="WebSessionOutcomes"/>; a word that is not on the list is counted as <c>error</c>, so no account, address, token or session can become an attribute.
        /// Never throws (see <see cref="Record"/>).
        /// </summary>
        public static void RecordWebSession(string outcome)
        {
            try
            {
                int index = Array.IndexOf(WebSessionOutcomes, outcome);
                if (index < 0)
                    index = Array.IndexOf(WebSessionOutcomes, "error");
                WebSessions.Add(1, WebSessionTags[index]);
            }
            catch (Exception e)
            {
                if (System.Threading.Interlocked.Exchange(ref s_complainedWebSessions, 1) == 0)
                    m_log.DebugFormat("[METRICS]: Counting a browser session call failed ({0}).", e.GetType().Name);
            }
        }

        /// <summary>
        /// The outcomes of a website's password check (ADR 0052 point 4), a fixed list: <c>good</c> (a recovery code spent counts as good), <c>second_factor</c> (a right password and a missing or wrong code), <c>refused</c> (every other reason about
        /// the account, said alike on purpose, and a field no visitor typed) and <c>unavailable</c> (an account or a second factor that could not be read).
        /// </summary>
        public static readonly string[] CredentialOutcomes = { "good", "second_factor", "refused", "unavailable" };

        private static readonly TagList[] CredentialTags = Array.ConvertAll(CredentialOutcomes, outcome => new TagList { { "halcyon.outcome", outcome } });

        private static int s_complainedCredentials;

        public static readonly Counter<long> CredentialChecks = Meter.CreateCounter<long>(
            "halcyon.credentials.checks", "{check}", "Password checks of a website's account jobs, by outcome");

        /// <summary>
        /// Counts one password check under an outcome of <see cref="CredentialOutcomes"/>; a word that is not on the list is counted as <c>unavailable</c> (it is our fault, never a resident's), so no name, address, id or code
        /// can become an attribute. Never throws (see <see cref="Record"/>).
        /// </summary>
        public static void RecordCredentialCheck(string outcome)
        {
            try
            {
                int index = Array.IndexOf(CredentialOutcomes, outcome);
                if (index < 0)
                    index = Array.IndexOf(CredentialOutcomes, "unavailable");
                CredentialChecks.Add(1, CredentialTags[index]);
            }
            catch (Exception e)
            {
                if (System.Threading.Interlocked.Exchange(ref s_complainedCredentials, 1) == 0)
                    m_log.DebugFormat("[METRICS]: Counting a password check failed ({0}).", e.GetType().Name);
            }
        }

        public static readonly Counter<long> Logouts = Meter.CreateCounter<long>(
            "halcyon.logouts", "{logout}", "Agents logged off");

        /// <summary>
        /// Counts one sign-up attempt (<c>signup/create</c> of the account service, ADR 0051 decision 18) under an outcome of <see cref="SignUpOutcomes"/>; a word that is not on the list is counted as <c>error</c>, so no name,
        /// address or free text can become an attribute. Never throws (see <see cref="Record"/>).
        /// </summary>
        public static void RecordSignUp(string outcome)
        {
            try
            {
                int index = Array.IndexOf(SignUpOutcomes, outcome);
                if (index < 0)
                    index = Array.IndexOf(SignUpOutcomes, "error");
                SignUps.Add(1, SignUpTags[index]);
            }
            catch (Exception e)
            {
                if (System.Threading.Interlocked.Exchange(ref s_complainedSignUps, 1) == 0)
                    m_log.DebugFormat("[METRICS]: Counting a sign-up failed ({0}).", e.GetType().Name);
            }
        }

        /// <summary>
        /// Counts one redeem of a password reset code (<c>password-reset/redeem</c> of the account service, ADR 0051 decision 18) under an outcome of <see cref="PasswordResetOutcomes"/>; a word that is not on the list is counted
        /// as <c>error</c>, so no name, address or code can become an attribute. Never throws (see <see cref="Record"/>).
        /// </summary>
        public static void RecordPasswordReset(string outcome)
        {
            try
            {
                int index = Array.IndexOf(PasswordResetOutcomes, outcome);
                if (index < 0)
                    index = Array.IndexOf(PasswordResetOutcomes, "error");
                PasswordResets.Add(1, PasswordResetTags[index]);
            }
            catch (Exception e)
            {
                if (System.Threading.Interlocked.Exchange(ref s_complainedPasswordResets, 1) == 0)
                    m_log.DebugFormat("[METRICS]: Counting a password reset failed ({0}).", e.GetType().Name);
            }
        }

        /// <summary>Takes the time a login started.</summary>
        public static long Begin()
        {
            return Stopwatch.GetTimestamp();
        }

        /// <summary>Records an attempt: its outcome (one of the constants above) and how long it took.</summary>
        /// <remarks>Never throws: a metrics fault (a listener that throws) must not replace a login's answer. Logged once, at debug level.</remarks>
        public static void Record(string outcome, long startTimestamp)
        {
            try
            {
                int index = Array.IndexOf(Outcomes, outcome);
                if (index < 0)
                    index = Array.IndexOf(Outcomes, Error);

                TagList tags = OutcomeTags[index];
                Attempts.Add(1, tags);
                Duration.Record(Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds, tags);
            }
            catch (Exception e)
            {
                if (System.Threading.Interlocked.Exchange(ref s_complainedAttempts, 1) == 0)
                    m_log.DebugFormat("[METRICS]: Recording a login failed ({0}).", e.GetType().Name);
            }
        }

        /// <summary>Counts a logout. Never throws (see <see cref="Record"/>).</summary>
        public static void Logout()
        {
            try
            {
                Logouts.Add(1);
            }
            catch (Exception e)
            {
                if (System.Threading.Interlocked.Exchange(ref s_complainedLogouts, 1) == 0)
                    m_log.DebugFormat("[METRICS]: Counting a logout failed ({0}).", e.GetType().Name);
            }
        }
    }
}

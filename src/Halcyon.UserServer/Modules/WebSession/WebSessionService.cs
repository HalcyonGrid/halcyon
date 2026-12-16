using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using Halcyon.SharedStore;
using LibreMetaverse;
using log4net;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// The sign-in token and the browser session (ADR 0051 decision 10, brief 123 item C4 stage 1), in the login service. A successful login may carry <c>openid_url</c> and a one-use <c>openid_token</c>
    /// (<see cref="Issue"/>, as <see cref="IWebSignInIssuer"/>); the grid pages post the token to <c>session/exchange</c> and get a session value and an anti-forgery value, send the session value in the
    /// <c>halcyon_session</c> cookie (not a <c>__Host-</c> one: the viewer sets the cookie itself, from the name and value alone) and ask <c>session/check</c> on every page, and <c>session/end</c> on sign-out. The store keeps only the SHA-256 of the token and of the session value. A session is good only while its record
    /// exists, is younger than <c>max_hours</c>, its login session is still the account's current, online one (one read of the agents row per check) and the account's stored password is still the one it was made under and the account is not blocked or deleted (one read of the account's row per check): a new login, a log-off, a password change by anyone or a block ends it without anyone being told, and it is of the generation of sessions this process read from its store (a start with the switch off raises the stored one: <see cref="LoadGeneration"/>).
    /// <para>
    /// Nothing here ever logs, returns or throws a token, a session value or a hash of either, or anything a stranger typed. A shared store that cannot be reached is a refusal (<c>no_session</c>), never a session.
    /// </para>
    /// </summary>
    public sealed class WebSessionService : IWebSignInIssuer, IWebSessionEnder
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly TimeSpan AwayLogEvery = TimeSpan.FromMinutes(1);

        private readonly WebSessionSettings m_settings;
        private readonly IWebSessionStore m_store;
        private readonly UserProfileManager m_users;
        private readonly WebSessionPreconditions m_preconditions;
        private readonly TimeProvider m_time;
        private readonly IThrottleCounters m_counters;
        private long m_lastAwayLogMs = Int64.MinValue;

        public WebSessionService(WebSessionSettings settings, IWebSessionStore store, UserProfileManager users, WebSessionPreconditions preconditions, TimeProvider time = null, IThrottleCounters counters = null)
        {
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            m_users = users ?? throw new ArgumentNullException(nameof(users));
            m_preconditions = preconditions ?? throw new ArgumentNullException(nameof(preconditions));
            m_time = time ?? TimeProvider.System;
            m_counters = counters;
        }

        /// <summary>The refused exchanges one address may make in <see cref="RefusedExchangeWindow"/>: a viewer makes one good post a login, so a few refusals are a login that was superseded, and many are someone trying values.</summary>
        public const int RefusedExchangesPerAddress = 30;

        /// <summary>How long a refused exchange counts against its address.</summary>
        public static readonly TimeSpan RefusedExchangeWindow = TimeSpan.FromMinutes(10);

        private const string RefusedKeyPrefix = "websession:refused:";

        // The sign-in token

        /// <summary>The token of a successful login, or null when the switch is off, a condition is not met (said once in the log) or the store cannot take it. Never throws for want of the store.</summary>
        public WebSignIn Issue(UUID account, UUID loginSession)
        {
            if (!m_settings.Enabled)
                return null;
            if (m_preconditions.Problem() != null)
            {
                LoginMetrics.RecordWebSession("not_issued");
                return null;
            }

            string value = WebSessionRules.NewValue();
            try
            {
                m_store.PutSignIn(WebSessionRules.Hash(value), account.Guid, loginSession.Guid, TimeSpan.FromSeconds(m_settings.SignInTokenSeconds));
            }
            catch (SharedStoreUnavailableException)
            {
                SayStoreAway("a sign-in token could not be kept, so logins carry none");
                LoginMetrics.RecordWebSession("not_issued");
                return null;
            }
            catch (InvalidOperationException)
            {
                // The in-memory store is full: a flood of logins. The login goes on without a token.
                SayStoreAway("the in-memory store of sign-in tokens is full, so logins carry none");
                LoginMetrics.RecordWebSession("not_issued");
                return null;
            }

            LoginMetrics.RecordWebSession("issued");
            return new WebSignIn(m_preconditions.SessionUrl, "token=" + value);
        }

        // The generation

        private long m_generation = -1;

        /// <summary>
        /// The generation the sessions of this process are made and judged under: read from the store the first time it is needed, and kept (a start of another user server with the switch off raises the stored one; this
        /// process goes on with the one it read, and a restart reads the new one). Throws when it cannot be read, and the next call tries again: while it cannot be read no session is made and none is served (review L3 of item C4).
        /// </summary>
        private long Generation()
        {
            long kept = System.Threading.Interlocked.Read(ref m_generation);
            if (kept >= 0)
                return kept;
            long read = m_store.ReadGeneration();
            System.Threading.Interlocked.CompareExchange(ref m_generation, read, -1);
            return System.Threading.Interlocked.Read(ref m_generation);
        }

        private long m_pageGeneration = -1;

        /// <summary>
        /// The generation of the sessions the sign-in page makes, read and kept as <see cref="Generation"/> is (a user server that starts with the page off raises the stored one, so a page session made before is no session
        /// when the page is switched on again). Throws when it cannot be read; no page session is made or served until a read works.
        /// </summary>
        private long PageGeneration()
        {
            long kept = System.Threading.Interlocked.Read(ref m_pageGeneration);
            if (kept >= 0)
                return kept;
            long read = m_store.ReadPageGeneration();
            System.Threading.Interlocked.CompareExchange(ref m_pageGeneration, read, -1);
            return System.Threading.Interlocked.Read(ref m_pageGeneration);
        }

        /// <summary>
        /// Reads the generation now, at start-up, so that a store that cannot be asked is said in the log at once and not at the first login. False when it could not be read; the next call that needs it tries again, so there is no
        /// separate retry: no session is made or served until a read works.
        /// </summary>
        public bool LoadGeneration()
        {
            try
            {
                Generation();
                if (m_settings.SignInPage)
                    PageGeneration();
                return true;
            }
            catch (SharedStoreUnavailableException)
            {
                SayStoreAway("the generation of the sessions could not be read, so no session is made or served until it can be");
                return false;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[WEBSESSION]: The generation of the sessions could not be read ({0}), so no session is made or served until it can be.", e.GetType().Name);
                return false;
            }
        }

        // The routes

        /// <summary><c>session/exchange</c>: <c>{"token": "..."}</c> for <c>{"session": "...", "anti_forgery": "..."}</c>, once; anything else is <c>no_session</c>.</summary>
        public AccountServiceAnswer Exchange(JsonElement? body)
        {
            if (!Text(body, "token", out string token))
                return BadRequest();

            // The visitor's address, as the pages work it out: refused exchanges are counted by it, so that made-up values cost the store nothing once an address has tried enough of them (review L6 of item C4).
            // A body with none, or one that is no address, is counted under the one nameless address, which is no way past the limit.
            string address = "unknown";
            if (body.Value.TryGetProperty("address", out JsonElement addressText) && addressText.ValueKind == JsonValueKind.String && IPAddress.TryParse(addressText.GetString(), out IPAddress parsed))
                address = LoginThrottle.AddressPart(parsed);
            string key = RefusedKeyPrefix + address;

            if (m_counters != null && m_settings.Enabled && RefusalsOf(key) >= RefusedExchangesPerAddress)
                return Refused("refused");

            AccountServiceAnswer answer = ExchangeCore(token);
            if (m_counters != null && answer.Outcome == "no_session")
                CountRefusal(key);
            return answer;
        }

        private long RefusalsOf(string key)
        {
            try
            {
                return m_counters.GetAsync(key).GetAwaiter().GetResult();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                SayStoreAway("the counters of refused exchanges could not be read, so exchanges are not limited by address (" + e.GetType().Name + ")");
                return 0;
            }
        }

        private void CountRefusal(string key)
        {
            try
            {
                m_counters.IncrementAsync(key, RefusedExchangeWindow).GetAwaiter().GetResult();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                SayStoreAway("the counters of refused exchanges could not be written, so exchanges are not limited by address (" + e.GetType().Name + ")");
            }
        }

        private AccountServiceAnswer ExchangeCore(string token)
        {
            if (!m_settings.Enabled || !WebSessionRules.LooksLikeValue(token) || m_preconditions.Problem() != null)
                return Refused("refused");

            try
            {
                // Before the token is taken: a store that cannot say what generation the sessions are in must not use a token up.
                long generation = Generation();
                string session = WebSessionRules.NewValue();
                string sessionHash = WebSessionRules.Hash(session);
                string tokenHash = WebSessionRules.Hash(token);
                SignInTake take = m_store.TakeSignIn(tokenHash, sessionHash, TimeSpan.FromSeconds(m_settings.SignInTokenSeconds));
                if (take.Outcome == SignInTakeOutcome.Replayed)
                {
                    // One line, so that an operator sees when a token was used twice: no token, no session, no account (review L8 of item C4).
                    m_log.Warn("[WEBSESSION]: A sign-in token was posted twice; the session the first post made is ended.");
                    return Refused("replayed");
                }
                if (take.Outcome != SignInTakeOutcome.Taken)
                    return Refused("refused");

                // A token of the viewer is always for a login session: the nil id is what a session made by the sign-in page has, and a token that names it makes no session.
                if (take.LoginSession == WebSessionRules.PageLogin)
                    return Refused("refused");

                // The login the token was issued to must still be the account's current, online one: a login since, or a log-off, has made it a token of a dead session.
                if (!IsCurrent(take.Account, take.LoginSession))
                    return Refused("refused");

                // The account as the storage has it now, past the profile cache: a blocked or deleted account gets no session, and the fingerprint of its password is what the session is checked against (review M2 of item C4).
                UserProfileData profile = m_users.GetUserProfileFromStorage(new UUID(take.Account));
                if (profile == null || WebSessionRules.IsBlockedOrDeleted(profile))
                    return Refused("refused");

                string antiForgery = WebSessionRules.NewValue();
                WebSessionRecord record = new WebSessionRecord(take.Account, take.LoginSession, antiForgery, m_time.GetUtcNow().ToUnixTimeSeconds(), WebSessionRules.AccountFingerprint(profile), generation);
                if (!m_store.OpenSession(tokenHash, sessionHash, record, TimeSpan.FromHours(m_settings.MaxHours)))
                    return Refused("refused");

                LoginMetrics.RecordWebSession("exchanged");
                return AccountServiceAnswer.Ok(new Dictionary<string, object> { ["session"] = session, ["anti_forgery"] = antiForgery });
            }
            catch (SharedStoreUnavailableException)
            {
                SayStoreAway("a sign-in token could not be exchanged");
                return Refused("error");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[WEBSESSION]: A sign-in token could not be exchanged ({0}).", e.GetType().Name);
                return Refused("error");
            }
        }

        /// <summary><c>session/check</c>: <c>{"session": "..."}</c> for who the session is, or <c>no_session</c>. Fails closed: whatever cannot be read is no session.</summary>
        public AccountServiceAnswer Check(JsonElement? body)
        {
            if (!Text(body, "session", out string session))
                return BadRequest();

            ResidentSession resident = Identify(session, out bool failed);
            if (resident == null)
                return Refused(failed ? "error" : "no_session");

            LoginMetrics.RecordWebSession("checked");
            return AccountServiceAnswer.Ok(new Dictionary<string, object>
            {
                ["account"] = resident.Account.ToString("D"),
                ["name"] = NameOf(resident.Profile),
                ["anti_forgery"] = resident.AntiForgery,
            });
        }

        /// <summary>
        /// Who a session value belongs to, or null when it belongs to no one: unknown, ended, older than <c>max_hours</c>, of a login session that is no longer the account's current, online one, an account that is gone, a
        /// switch that is off or a store that cannot be read. This is the one way the account service learns <b>which resident a call is for</b> (the resident calls of <see cref="AccountCaller"/>): a call never names its account.
        /// Counts the outcome as a check does.
        /// </summary>
        public ResidentSession Identify(string session)
        {
            return Identify(session, out _);
        }

        /// <summary>As <see cref="Identify(string)"/>, and says whether the answer is "no one" because something could not be read (the store, the agents row) and not because the session is not good.</summary>
        private ResidentSession Identify(string session, out bool failed)
        {
            failed = false;
            if (!m_settings.Enabled || !WebSessionRules.LooksLikeValue(session))
                return null;

            try
            {
                string hash = WebSessionRules.Hash(session);
                if (m_preconditions.Problem(out bool regionOnPagesHost) != null)
                {
                    // A condition that is not met hides every session. A region that was found on the pages' host ends them (a guard that clears again must not bring them back); a regions table that merely could
                    // not be read, or another condition, does not: the session is good again when the condition is (review L3 of item C4).
                    if (regionOnPagesHost)
                        m_store.EndSession(hash);
                    return null;
                }

                WebSessionRecord record = m_store.FindSession(hash);
                if (record == null)
                    return null;

                // A session of another generation was made before a start with the switch off: it is no session, and it is ended so that nothing brings it back.
                if (record.Generation != Generation())
                {
                    m_store.EndSession(hash);
                    return null;
                }

                // A session older than max_hours is over, whatever the store still holds (the setting may have been lowered).
                if (m_time.GetUtcNow().ToUnixTimeSeconds() >= record.Created + m_settings.MaxHours * 3600L)
                {
                    m_store.EndSession(hash);
                    return null;
                }

                if (record.Kind == WebSessionKind.Page)
                {
                    // A session the sign-in page made is bound to no login session: it does not end with a viewer's log-off or a new login, and it works with no viewer online. It is good only while the page is on,
                    // and a start with the page off ended it (the page generation).
                    if (!m_settings.SignInPage || record.PageGeneration != PageGeneration())
                    {
                        m_store.EndSession(hash);
                        return null;
                    }
                }
                else if (!IsCurrent(record.Account, record.LoginSession))
                {
                    m_store.EndSession(hash);
                    return null;
                }

                // The account's row as the storage has it now: the profile cache lives for minutes and would not show a password changed by the toolkit, a block or a delete. A session ends when the password is not
                // the one it was made under, or the account is blocked or gone: this does not depend on any ending hook having reached the store (review M2 of item C4).
                UserProfileData profile = m_users.GetUserProfileFromStorage(new UUID(record.Account));
                if (profile == null || WebSessionRules.IsBlockedOrDeleted(profile) || !String.Equals(WebSessionRules.AccountFingerprint(profile), record.Fingerprint, StringComparison.Ordinal))
                {
                    m_store.EndSession(hash);
                    return null;
                }

                // A session the sign-in page made is not good while the grid's login level is above the account's (review L5 of item C6): an operator who closes the grid by raising the level shuts the pages' sessions too. It is not
                // ended, so it is good again when the level is lowered. A session of a viewer's token needs a current, online login session, which the closing log-off ended.
                if (record.Kind == WebSessionKind.Page && LoginLevelAllows != null && !LoginLevelAllows(profile))
                    return null;

                return new ResidentSession(record.Account, profile, record.AntiForgery);
            }
            catch (SharedStoreUnavailableException)
            {
                SayStoreAway("a session could not be checked");
                failed = true;
                return null;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[WEBSESSION]: A session could not be checked ({0}).", e.GetType().Name);
                failed = true;
                return null;
            }
        }

        /// <summary><c>session/end</c>: <c>{"session": "..."}</c>; <c>ok</c> whether or not there was one. A store that cannot be reached is the route table's <c>500 error</c>: the browser's cookie is cleared by the pages either way, and the session ends at its life.</summary>
        public AccountServiceAnswer End(JsonElement? body)
        {
            if (!Text(body, "session", out string session))
                return BadRequest();

            if (m_settings.Enabled && WebSessionRules.LooksLikeValue(session))
            {
                m_store.EndSession(WebSessionRules.Hash(session));
                LoginMetrics.RecordWebSession("ended");
            }
            return AccountServiceAnswer.Ok(null);
        }

        // The sign-in page (ADR 0051 decision 10, the note of 2026-12-15, brief 123 item C6)

        /// <summary>Whether the grid's login level lets an account in now (<see cref="LoginService.LoginLevelAllows"/>), asked live; a page session is good only while it does. Unset (a test with no host) it is taken as allowed.</summary>
        public Func<UserProfileData, bool> LoginLevelAllows { get; set; }

        /// <summary>
        /// Whether the viewer login's throttle is on (<c>[Security] throttle_viewer_logins</c>), asked live. The sign-in page counts its tries in that throttle, so a public password form with none would be unlimited by address and
        /// account (review L1 of item C6): the page is off while it is not. Unset (a test with no host) it is taken as on.
        /// </summary>
        public Func<bool> LoginThrottleIsOn { get; set; }

        /// <summary>Whether the sign-in page works now: its switch and the browser session's are on, the viewer login's throttle is on and every condition of decision 10.8 holds.</summary>
        public bool SignInIsOn()
        {
            return m_settings.Enabled && m_settings.SignInPage && (LoginThrottleIsOn == null || LoginThrottleIsOn()) && m_preconditions.Problem() == null;
        }

        /// <summary><c>session/options</c>: <c>{"sign_in": true}</c> while the sign-in page works, otherwise false. The pages ask it to know whether to show their link and the form; it names no one.</summary>
        public AccountServiceAnswer Options(JsonElement? body)
        {
            return AccountServiceAnswer.Ok(new Dictionary<string, object> { ["sign_in"] = SignInIsOn() });
        }

        /// <summary>
        /// Makes the session of a resident who has signed in on the pages (<see cref="WebSessionKind.Page"/>): a fresh random value for the cookie and a fresh anti-forgery value, whatever cookie the browser held, so there is no fixation.
        /// The account's row is read from storage now (past the cache) for the fingerprint of its password. Null when the sign-in page is not on, the account is blocked or gone, or the store cannot take it (said in the log).
        /// </summary>
        public (string Session, string AntiForgery)? OpenPageSession(Guid account)
        {
            if (!SignInIsOn())
                return null;

            try
            {
                long generation = Generation();
                long pageGeneration = PageGeneration();
                UserProfileData profile = m_users.GetUserProfileFromStorage(new UUID(account));
                if (profile == null || WebSessionRules.IsBlockedOrDeleted(profile))
                    return null;

                string session = WebSessionRules.NewValue();
                string antiForgery = WebSessionRules.NewValue();
                WebSessionRecord record = new WebSessionRecord(account, WebSessionRules.PageLogin, antiForgery, m_time.GetUtcNow().ToUnixTimeSeconds(), WebSessionRules.AccountFingerprint(profile), generation, WebSessionKind.Page, pageGeneration);
                m_store.OpenPageSession(WebSessionRules.Hash(session), record, TimeSpan.FromHours(m_settings.MaxHours));
                LoginMetrics.RecordWebSession("page_signed_in");
                return (session, antiForgery);
            }
            catch (SharedStoreUnavailableException)
            {
                SayStoreAway("a sign-in on the page could not be given a session");
                return null;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[WEBSESSION]: A sign-in on the page could not be given a session ({0}).", e.GetType().Name);
                return null;
            }
        }

        /// <summary>The step between a right password and the second factor, bound to the browser that is given it (<paramref name="binding"/>, see <see cref="SignInStep.Binding"/>): kept for <see cref="WebSessionRules.SignInStepLife"/>, returned as the value the page carries. Null when the store cannot take it.</summary>
        public string PutSignInStep(Guid account, int tries, string binding)
        {
            try
            {
                string value = WebSessionRules.NewValue();
                m_store.PutSignInStep(WebSessionRules.Hash(value), account, tries, binding, WebSessionRules.SignInStepLife);
                return value;
            }
            catch (Exception e) when (e is SharedStoreUnavailableException || e is InvalidOperationException)
            {
                SayStoreAway("a sign-in step could not be kept");
                return null;
            }
        }

        /// <summary>Takes a step once. Null for a value that is not a step, has lapsed or was taken, and for a store that cannot answer (said in the log).</summary>
        public SignInStep? TakeSignInStep(string value, out bool failed)
        {
            failed = false;
            if (!WebSessionRules.LooksLikeValue(value))
                return null;
            try
            {
                return m_store.TakeSignInStep(WebSessionRules.Hash(value));
            }
            catch (SharedStoreUnavailableException)
            {
                SayStoreAway("a sign-in step could not be taken");
                failed = true;
                return null;
            }
        }

        // Ending from elsewhere

        /// <summary>The login session ended (a log-off, a new login): the sessions made from it end. Never throws; says so in the log when the store could not be reached.</summary>
        public void EndLoginSession(UUID account, UUID loginSession)
        {
            // The nil id is no login session (a session of the sign-in page has it), so a call that names it ends nothing.
            if (loginSession == UUID.Zero)
                return;
            try
            {
                m_store.EndLoginSession(account.Guid, loginSession.Guid);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                SayStoreAway("the browser sessions of a login session could not be ended, and they stand until the check of the login session ends them (" + e.GetType().Name + ")");
            }
        }

        /// <summary>Ends every session of the account and says how many ended (0 when the store could not be reached, which is said in the log).</summary>
        public int EndAccount(UUID account)
        {
            try
            {
                int ended = m_store.EndAccount(account.Guid);
                if (ended > 0)
                    LoginMetrics.RecordWebSession("ended");
                return ended;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                SayStoreAway("the browser sessions of an account could not be ended and may still stand (" + e.GetType().Name + ")");
                return 0;
            }
        }

        /// <summary>
        /// Ends every session of the account but the one with this value (the browser that is changing the account's second factor), and says how many ended (L2 of the C5 review). Never throws: 0 when the store
        /// could not be reached, which is said in the log; the caller's change stands.
        /// </summary>
        public int EndOtherSessions(UUID account, string keepSession)
        {
            try
            {
                string keep = WebSessionRules.LooksLikeValue(keepSession) ? WebSessionRules.Hash(keepSession) : null;
                int ended = m_store.EndAccountExcept(account.Guid, keep);
                if (ended > 0)
                    LoginMetrics.RecordWebSession("ended");
                return ended;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                SayStoreAway("the other browser sessions of an account could not be ended and may still stand (" + e.GetType().Name + ")");
                return 0;
            }
        }

        /// <summary>
        /// Ends every session of the account and says how many ended, and <b>throws</b> when the store cannot be reached: the operator's route (<c>DELETE /v1/users/{id}/web-sessions</c>) must say "they may still stand"
        /// rather than "none".
        /// </summary>
        public int EndAccountStrict(UUID account)
        {
            int ended = m_store.EndAccount(account.Guid);
            if (ended > 0)
                LoginMetrics.RecordWebSession("ended");
            return ended;
        }

        // Helpers

        private bool IsCurrent(Guid account, Guid loginSession)
        {
            UserAgentData agent = m_users.ReadAgentSession(new UUID(account));
            return agent != null && agent.SessionID.Guid == loginSession && agent.AgentOnline;
        }

        private static string NameOf(UserProfileData profile)
        {
            string last = profile.SurName;
            return String.IsNullOrEmpty(last) || String.Equals(last, AccountRules.SingleNameLastName, StringComparison.OrdinalIgnoreCase) ? profile.FirstName : profile.FirstName + " " + profile.SurName;
        }

        private static AccountServiceAnswer BadRequest()
        {
            return new AccountServiceAnswer(400, "bad_request", null);
        }

        private static AccountServiceAnswer Refused(string metric)
        {
            LoginMetrics.RecordWebSession(metric);
            return new AccountServiceAnswer(200, "no_session", null);
        }

        /// <summary>A string property; false (a bad request) when it is absent, null or not a string.</summary>
        private static bool Text(JsonElement? body, string name, out string value)
        {
            value = null;
            if (body == null || body.Value.ValueKind != JsonValueKind.Object || !body.Value.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
                return false;
            value = element.GetString();
            return value != null;
        }

        /// <summary>One line when the shared store cannot be reached, at most once a minute, naming the store and the thing that was not done; never an id.</summary>
        private void SayStoreAway(string what)
        {
            long now = m_time.GetUtcNow().ToUnixTimeMilliseconds();
            long last = System.Threading.Interlocked.Read(ref m_lastAwayLogMs);
            if (last != Int64.MinValue && now - last < AwayLogEvery.TotalMilliseconds && now >= last)
                return;
            System.Threading.Interlocked.Exchange(ref m_lastAwayLogMs, now);
            m_log.WarnFormat("[WEBSESSION]: The shared store could not take the call: {0}.", what);
        }
    }
}

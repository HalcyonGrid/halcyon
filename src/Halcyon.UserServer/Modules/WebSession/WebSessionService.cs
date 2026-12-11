using System;
using System.Collections.Generic;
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
    /// (<see cref="Issue"/>, as <see cref="IWebSignInIssuer"/>); the grid pages post the token to <c>session/exchange</c> and get a session value and an anti-forgery value, send the session value in a
    /// <c>__Host-</c> cookie and ask <c>session/check</c> on every page, and <c>session/end</c> on sign-out. The store keeps only the SHA-256 of the token and of the session value. A session is good only while its record
    /// exists, is younger than <c>max_hours</c>, and its login session is still the account's current, online one (one read of the agents row per check): a new login, a log-off or a block ends it without anyone being told.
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
        private long m_lastAwayLogMs = Int64.MinValue;

        public WebSessionService(WebSessionSettings settings, IWebSessionStore store, UserProfileManager users, WebSessionPreconditions preconditions, TimeProvider time = null)
        {
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            m_users = users ?? throw new ArgumentNullException(nameof(users));
            m_preconditions = preconditions ?? throw new ArgumentNullException(nameof(preconditions));
            m_time = time ?? TimeProvider.System;
        }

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

        // The routes

        /// <summary><c>session/exchange</c>: <c>{"token": "..."}</c> for <c>{"session": "...", "anti_forgery": "..."}</c>, once; anything else is <c>no_session</c>.</summary>
        public AccountServiceAnswer Exchange(JsonElement? body)
        {
            if (!Text(body, "token", out string token))
                return BadRequest();

            if (!m_settings.Enabled || !WebSessionRules.LooksLikeValue(token) || m_preconditions.Problem() != null)
                return Refused("refused");

            try
            {
                string session = WebSessionRules.NewValue();
                string sessionHash = WebSessionRules.Hash(session);
                string tokenHash = WebSessionRules.Hash(token);
                SignInTake take = m_store.TakeSignIn(tokenHash, sessionHash, TimeSpan.FromSeconds(m_settings.SignInTokenSeconds));
                if (take.Outcome == SignInTakeOutcome.Replayed)
                    return Refused("replayed");
                if (take.Outcome != SignInTakeOutcome.Taken)
                    return Refused("refused");

                // The login the token was issued to must still be the account's current, online one: a login since, or a log-off, has made it a token of a dead session.
                if (!IsCurrent(take.Account, take.LoginSession))
                    return Refused("refused");

                string antiForgery = WebSessionRules.NewValue();
                WebSessionRecord record = new WebSessionRecord(take.Account, take.LoginSession, antiForgery, m_time.GetUtcNow().ToUnixTimeSeconds());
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
            if (!m_settings.Enabled || !WebSessionRules.LooksLikeValue(session) || m_preconditions.Problem() != null)
                return null;

            try
            {
                string hash = WebSessionRules.Hash(session);
                WebSessionRecord record = m_store.FindSession(hash);
                if (record == null)
                    return null;

                // A session older than max_hours is over, whatever the store still holds (the setting may have been lowered).
                if (m_time.GetUtcNow().ToUnixTimeSeconds() >= record.Created + m_settings.MaxHours * 3600L)
                {
                    m_store.EndSession(hash);
                    return null;
                }

                if (!IsCurrent(record.Account, record.LoginSession))
                {
                    m_store.EndSession(hash);
                    return null;
                }

                UserProfileData profile = m_users.GetUserProfile(new UUID(record.Account), false);
                return profile == null ? null : new ResidentSession(record.Account, profile, record.AntiForgery);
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

        // Ending from elsewhere

        /// <summary>The login session ended (a log-off, a new login): the sessions made from it end. Never throws; says so in the log when the store could not be reached.</summary>
        public void EndLoginSession(UUID account, UUID loginSession)
        {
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

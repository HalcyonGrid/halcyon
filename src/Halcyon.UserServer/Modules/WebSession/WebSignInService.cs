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
using log4net;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>session/sign-in</c> and <c>session/sign-in-code</c> of the account service (ADR 0051 decision 10, the note of 2026-12-15, brief 123 item C6): a resident signs in from any browser, on the grid pages, with the account's name and
    /// password, and a second step asks a code or a recovery code where the account has two-factor login confirmed. The pages ask; the user server decides, as it does for everything about an account.
    /// <list type="bullet">
    /// <item><b>The password is the viewer login's</b> (<see cref="LoginService.CheckSignInPassword"/>): the same gate, the same counters by account and by address, so tries on the page and in the viewer add up; an unknown name, a wrong
    /// password, a blocked or deleted account, a login the grid's level refuses, a try the throttle refuses, a gate that is full and an account that could not be looked up are <b>one answer, <c>refused</c></b>, after the time of a password check
    /// (a name, password or code past its bound, or an empty first name, is answered <c>refused</c> at once: no resident typed it, and a hash for it would be time spent outside the gate and the throttle).
    /// What the pages say for it is one sentence. The name is read as the login reads it (<see cref="AccountRules.NormalizeName"/>, a single name stored as <c>Resident</c>).</item>
    /// <item><b>The second step is not reachable without the first.</b> A right password for an account with two-factor login gives <c>second_factor</c> and a <c>step</c>: 32 random bytes the store keeps as their SHA-256 with the account and
    /// the tries left and the <b>binding</b> to the browser it was given to (the pages send the SHA-256 of that browser's form cookie with both calls; a step posted with another binding is spent and refused as a made-up one), read and deleted in one step and good for <see cref="WebSessionRules.SignInStepLife"/>. It holds no password. <c>session/sign-in-code</c> takes the step and a code; a wrong code gives a new step with one try fewer
    /// (<see cref="WebSessionRules.SignInStepTries"/> in all), every other reason is <c>refused</c> and ends the chain. The code is checked by the viewer login's own second-factor check (<see cref="AccountTwoFactor.Verify"/>), so its counters, its
    /// limits and its lock are shared with the viewer; <b>a remembered computer is not honoured here</b> (the browser is not the viewer's computer) and none is made.</item>
    /// <item><b>The session</b> is made by <see cref="WebSessionService.OpenPageSession"/>: a new random value (no fixation) of kind <see cref="WebSessionKind.Page"/>. Signing in does not need the current terms accepted (the account page shows the box).</item>
    /// <item>A call that carries no fields is the pages' question "is this on?", answered <c>400 bad_request</c> before anything is read; <c>closed</c> when the sign-in page is not on.</item>
    /// </list>
    /// Nothing a visitor typed, no password, code, step or session is ever logged or returned in an error.
    /// </summary>
    public sealed class WebSignInService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The longest name part and password the service looks at: a call with more is refused as any wrong one is. The pages bound their fields the same.</summary>
        public const int NameBound = 64;

        public const int PasswordBound = 256;

        /// <summary>The longest code or recovery code: a recovery code is 16 characters, a code 6, and spaces and dashes are forgiven.</summary>
        public const int CodeBound = 64;

        /// <summary>The refused steps one address may make in <see cref="RefusedStepWindow"/>: a real visitor takes the step it was given, so a made-up value costs a count and the limit shuts the store off from guesses.</summary>
        public const int RefusedStepsPerAddress = 30;

        public static readonly TimeSpan RefusedStepWindow = TimeSpan.FromMinutes(10);

        private const string RefusedStepPrefix = "websignin:refused:";

        private readonly WebSessionService m_sessions;
        private readonly UserProfileManager m_users;
        private readonly LoginService m_login;
        private readonly AccountTwoFactor m_twoFactor;
        private readonly IThrottleCounters m_counters;

        /// <param name="twoFactor">The second factor when this copy has the switch on; null when it has not (an account with a confirmed one is then refused, <see cref="LoginService.SecondFactorForSignIn"/>).</param>
        public WebSignInService(WebSessionService sessions, UserProfileManager users, LoginService login, AccountTwoFactor twoFactor, IThrottleCounters counters = null)
        {
            m_sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
            m_users = users ?? throw new ArgumentNullException(nameof(users));
            m_login = login ?? throw new ArgumentNullException(nameof(login));
            m_twoFactor = twoFactor;
            m_counters = counters;
        }

        /// <summary><c>session/sign-in</c>: <c>{"first", "last", "password", "address", "bind"}</c> for <c>ok</c> with <c>session</c> and <c>anti_forgery</c>, <c>second_factor</c> with <c>step</c>, <c>refused</c>, or <c>closed</c>.</summary>
        public AccountServiceAnswer SignIn(JsonElement? body)
        {
            if (IsTheQuestion(body))
                return new AccountServiceAnswer(400, "bad_request", null);
            if (!Text(body, "first", out string firstTyped) || !Text(body, "last", out string lastTyped) || !Text(body, "password", out string password) || !Binding(body, out string binding))
                return new AccountServiceAnswer(400, "bad_request", null);
            if (!m_sessions.SignInIsOn())
                return Closed();

            IPAddress address = AddressOf(body);

            // A name or a password that no real form holds is answered `refused` at once: no resident could have typed it, so the time says nothing about any account, and a hash here would be the caller's way
            // to make the server spend time outside the gate and the throttle (review M1 of item C6).
            string first = AccountRules.NormalizeName(firstTyped);
            string last = AccountRules.NormalizeName(lastTyped);
            if (String.IsNullOrEmpty(first) || last == null || first.Length > NameBound || last.Length > NameBound || password.Length > PasswordBound)
                return Refused();

            SignInPasswordResult result = m_login.CheckSignInPassword(first, AccountRules.StoredLastName(last), password, address, out UserProfileData account);
            if (result != SignInPasswordResult.Good)
            {
                // The rows a right password makes the answer read (the account's, then the second factor's) cost a little time that a wrong one does not: one read of a row that is not there is spent here, so a timer
                // learns a little less (review L8 of item C6). Only the account's row: it is the read every right password makes; the answer is the same whatever it finds.
                SpendTheReadOfARow();
                return Refused();
            }

            // The rest of what a viewer login refuses, after a right password, answered as every other refusal is. The account's row as the storage has it now: the cache lives for minutes.
            UserProfileData fresh;
            try
            {
                fresh = m_users.GetUserProfileFromStorage(account.ID);
            }
            catch (AccountLookupFailedException)
            {
                m_log.Warn("[WEBSESSION]: The account of a sign-in on the pages could not be read after its password passed; the sign-in is refused.");
                return Refused();
            }
            if (fresh == null || WebSessionRules.IsBlockedOrDeleted(fresh) || !m_login.LoginLevelAllows(fresh))
                return Refused();

            switch (m_login.SecondFactorForSignIn(fresh))
            {
                case SignInSecondFactor.None:
                    return OpenSession(fresh.ID.Guid);
                case SignInSecondFactor.Required:
                    string step = m_sessions.PutSignInStep(fresh.ID.Guid, WebSessionRules.SignInStepTries, binding);
                    if (step == null)
                        return new AccountServiceAnswer(500, "error", null);
                    return new AccountServiceAnswer(200, "second_factor", new Dictionary<string, object> { ["step"] = step });
                default:
                    return Refused();
            }
        }

        /// <summary><c>session/sign-in-code</c>: <c>{"step", "code", "address", "bind"}</c> for <c>ok</c> with <c>session</c> and <c>anti_forgery</c>, <c>second_factor</c> with a new <c>step</c> (a wrong code, with tries left), or <c>refused</c>.</summary>
        public AccountServiceAnswer SignInCode(JsonElement? body)
        {
            if (!Text(body, "step", out string stepValue) || !Text(body, "code", out string code) || !Binding(body, out string binding))
                return new AccountServiceAnswer(400, "bad_request", null);
            if (!m_sessions.SignInIsOn())
                return Closed();

            IPAddress address = AddressOf(body);
            string refusedKey = RefusedStepPrefix + LoginThrottle.AddressPart(address);
            if (m_counters != null && Count(refusedKey) >= RefusedStepsPerAddress)
                return Refused();

            SignInStep? taken = m_sessions.TakeSignInStep(stepValue, out bool failed);
            if (failed)
                return new AccountServiceAnswer(500, "error", null);
            if (taken == null)
            {
                // Made up, lapsed or used: counted against the address, and answered as any refusal is.
                if (m_counters != null)
                    CountOne(refusedKey);
                return Refused();
            }

            // A step belongs to the browser it was given to (review L3 of item C6): one posted from another is no step, counted and answered as a made-up one. It is spent either way.
            if (!SameBinding(taken.Value.Binding, binding))
            {
                if (m_counters != null)
                    CountOne(refusedKey);
                return Refused();
            }

            UserProfileData account;
            try
            {
                account = m_users.GetUserProfileFromStorage(new LibreMetaverse.UUID(taken.Value.Account));
            }
            catch (AccountLookupFailedException)
            {
                m_log.Warn("[WEBSESSION]: The account of a sign-in on the pages could not be read at its second step; the sign-in is refused.");
                return Refused();
            }
            if (account == null || WebSessionRules.IsBlockedOrDeleted(account) || !m_login.LoginLevelAllows(account) || m_login.SecondFactorForSignIn(account) != SignInSecondFactor.Required || m_twoFactor == null)
                return Refused();

            // A code of any length goes to the check, an empty or an over-long one too: it cannot be right, but it is a wrong code like any other and counts toward the pair and account limits and the lock (review L4 of item C6).
            CodeCheck check = m_twoFactor.Verify(account.ID.Guid, code, address);
            switch (check.Outcome)
            {
                case CodeOutcome.Accepted:
                    return OpenSession(account.ID.Guid);
                case CodeOutcome.AcceptedRecovery:
                    // Said in the log as the viewer login says it, by id: a recovery code is spent, and the resident should make new ones.
                    m_log.InfoFormat("[WEBSESSION]: Account {0} signed in on the pages with a recovery code.", account.ID.Guid);
                    return OpenSession(account.ID.Guid);
                case CodeOutcome.Wrong:
                    return RefusedOrAgain(taken.Value, "bad_code");
                case CodeOutcome.Locked:
                case CodeOutcome.AddressRefused:
                    m_log.WarnFormat("[WEBSESSION]: Refusing the second factor of account {0} on the pages: too many wrong codes.", account.ID.Guid);
                    return Refused();
                default:
                    // NotOn (turned off between two reads: nothing is let in on a guess that it stays so), Unreadable and Unavailable.
                    m_log.ErrorFormat("[WEBSESSION]: The second factor of account {0} could not be checked on the pages ({1}); the sign-in is refused.", account.ID.Guid, check.Outcome);
                    return Refused();
            }
        }

        /// <summary>The id of no account: a read for it finds nothing, and costs the storage the lookup a real one does.</summary>
        private static readonly LibreMetaverse.UUID NoAccount = new LibreMetaverse.UUID("00000000-0000-0000-0000-000000000001");

        private void SpendTheReadOfARow()
        {
            try
            {
                m_users.GetUserProfileFromStorage(NoAccount);
            }
            catch (AccountLookupFailedException)
            {
                // Nothing depends on it.
            }
        }

        private AccountServiceAnswer RefusedOrAgain(SignInStep step, string why)
        {
            if (step.Tries <= 1)
                return Refused();
            string next = m_sessions.PutSignInStep(step.Account, step.Tries - 1, step.Binding);
            if (next == null)
                return new AccountServiceAnswer(500, "error", null);
            LoginMetrics.RecordWebSession("page_refused");
            return new AccountServiceAnswer(200, "second_factor", new Dictionary<string, object> { ["step"] = next });
        }

        private AccountServiceAnswer OpenSession(Guid account)
        {
            (string Session, string AntiForgery)? opened = m_sessions.OpenPageSession(account);
            if (opened == null)
                return Refused();
            return AccountServiceAnswer.Ok(new Dictionary<string, object> { ["session"] = opened.Value.Session, ["anti_forgery"] = opened.Value.AntiForgery });
        }

        private static AccountServiceAnswer Refused()
        {
            LoginMetrics.RecordWebSession("page_refused");
            return new AccountServiceAnswer(200, "refused", null);
        }

        private static AccountServiceAnswer Closed()
        {
            return new AccountServiceAnswer(200, "closed", null);
        }

        private static bool IsTheQuestion(JsonElement? body)
        {
            if (body == null || body.Value.ValueKind != JsonValueKind.Object)
                return false;
            foreach (JsonProperty _ in body.Value.EnumerateObject())
                return false;
            return true;
        }

        /// <summary>The visitor's address as the pages worked it out. A missing one, or one that is no address, is counted as none, which is no way past a limit.</summary>
        private static IPAddress AddressOf(JsonElement? body)
        {
            if (body != null && body.Value.ValueKind == JsonValueKind.Object && body.Value.TryGetProperty("address", out JsonElement text) && text.ValueKind == JsonValueKind.String && IPAddress.TryParse(text.GetString(), out IPAddress parsed))
                return parsed;
            return IPAddress.None;
        }

        private long Count(string key)
        {
            try
            {
                return m_counters.GetAsync(key).GetAwaiter().GetResult();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[WEBSESSION]: The counters of refused sign-in steps could not be read, so they are not limited by address ({0}).", e.GetType().Name);
                return 0;
            }
        }

        private void CountOne(string key)
        {
            try
            {
                m_counters.IncrementAsync(key, RefusedStepWindow).GetAwaiter().GetResult();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[WEBSESSION]: The counters of refused sign-in steps could not be written, so they are not limited by address ({0}).", e.GetType().Name);
            }
        }

        /// <summary>The browser binding the pages send with both calls: the SHA-256 of the form cookie, in 64 lower-case hex digits. Anything else is a bad request, as a missing field is.</summary>
        private static bool Binding(JsonElement? body, out string binding)
        {
            return Text(body, "bind", out binding) && WebSessionRules.LooksLikeHash(binding);
        }

        private static bool SameBinding(string stored, string given)
        {
            return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(stored ?? String.Empty), System.Text.Encoding.ASCII.GetBytes(given ?? String.Empty));
        }

        private static bool Text(JsonElement? body, string name, out string value)
        {
            value = null;
            if (body == null || body.Value.ValueKind != JsonValueKind.Object || !body.Value.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.String)
                return false;
            value = element.GetString();
            return value != null;
        }
    }
}

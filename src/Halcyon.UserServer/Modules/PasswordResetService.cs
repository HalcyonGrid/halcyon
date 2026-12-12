using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using LibreMetaverse;
using log4net;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>password-reset/redeem</c> of the account service (ADR 0051 decisions 7 and 9, brief 123 item C3 stage 1, and the C3 security review's fixes): a resident who has the code an operator made for them sets a new password.
    /// The new password is hashed <b>first</b>, then <see cref="PasswordResetStore.Redeem"/> does everything that must happen together in <b>one transaction</b>: the code is checked, the issuer's take-over check is run again
    /// (the operator may no longer take the account over), the five password columns are written and the web login key cleared, the remembered computers are deleted (whatever this copy's two-factor switch says) and the code is
    /// deleted. A block or a delete that lands first wins, a failure leaves the code and the old password as they were. After the commit the account's cached profile, admin API tokens and browser sessions end and its viewer session
    /// is logged off. Two-factor login stays on (a lost authenticator is the operator's other reset). The answer is one of
    /// <list type="bullet">
    /// <item><c>ok</c>: the password was set and the code is used up.</item>
    /// <item><c>refused</c>: every other reason there is, <b>in one class, after the same work</b>: an unknown name, a wrong, malformed, ended or missing code, a blocked account, an account with an in-world god level, a try over
    /// the address's limit, an issuer who may no longer take the account over, a code another call used a moment before. Each pays the time of one hash (the dummy verification a login for an unknown name pays,
    /// <see cref="UserProfileManager.AuthenticateUnknownAccount"/>, or the hash of the new password where the code looked right), the code is compared in fixed time, and the answer is the same bytes, so that nothing tells a
    /// stranger whether the name exists, has a code, or came close.</item>
    /// <item><c>bad_new_password</c>: the new password breaks the rule of a password (<see cref="AccountRules.IsValidPassword"/>). The one refusal told apart: it is decided <b>first</b>, from the password alone, so it says
    /// nothing about the name or the code (were it decided after the code, a guesser could learn that a code is right without using it up), it uses up nothing and counts no try.</item>
    /// <item><c>busy</c> (the hash gate is full, or the address counter cannot answer: nothing was looked at), <c>unavailable</c> (<c>503</c>: an account lookup or the store of codes could not answer: never "no such account", and
    /// nothing is counted), <c>bad_request</c> (<c>400</c>) and <c>error</c> (<c>500</c>: the transaction failed, so the password and the code are as they were).</item>
    /// </list>
    /// <b>The limits</b> are wrong tries an hour. <b>The address's limit</b> (<see cref="PasswordResetSettings.AttemptsPerAddressPerHour"/>) is read before the code is looked at and refuses every try from the address, a right code too: it
    /// bounds the work one address can ask for. <b>The account's limit</b> (<see cref="PasswordResetSettings.AttemptsPerAccountPerHour"/>) <b>refuses only a wrong code</b>, which is refused anyway: a stranger's wrong tries at a name
    /// cannot keep its resident from using the right code (review M1 of item C3), so the limit's effect is that a wrong try over it is counted like any other and the try that reaches it is <b>logged for the operator</b> (the
    /// account's id, never a name or an address). Every call does the same work whatever the counters say (review L3): the lookup, one read of the store, the compare, one hash. An account is counted by its id (an unknown name by a
    /// hash of the name with case and accents folded, as the database folds them, so that the counters tell nothing either); the counters never hold a name or an address. Making or cancelling a code clears the account's counter
    /// (<see cref="PasswordResetIssuer"/>). Nothing a stranger typed is logged: not a name, not a password, not a code, not an address. The log has the id of the account that was reset and the type of a failure.
    /// </summary>
    public sealed class PasswordResetService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const string AddressKeyPrefix = "pwreset:addr:";
        public const string AccountKeyPrefix = "pwreset:acct:";

        /// <summary>What the viewer is told when a reset logs it off.</summary>
        public const string LogOffMessage = "Your password was reset. Please log in again.";

        public static readonly TimeSpan Window = TimeSpan.FromHours(1);

        private static readonly TimeSpan ReportEvery = TimeSpan.FromMinutes(1);

        private readonly UserProfileManager m_users;
        private readonly PasswordResetStore m_store;
        private readonly PasswordResetSettings m_settings;
        private readonly IThrottleCounters m_counters;
        private readonly LoginGate m_gate;
        private readonly Func<Guid, bool> m_logOff;
        private long m_lastReport = Environment.TickCount64 - (long)ReportEvery.TotalMilliseconds;

        /// <param name="logOff">Logs the account's viewer session off after a reset (true when it was told; <c>user log-off</c> does the same); null when there is nothing to tell. A failure is logged and never undoes the reset.</param>
        public PasswordResetService(UserProfileManager users, PasswordResetStore store, PasswordResetSettings settings, IThrottleCounters counters, LoginGate gate, Func<Guid, bool> logOff = null)
        {
            m_users = users ?? throw new ArgumentNullException(nameof(users));
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_counters = counters ?? throw new ArgumentNullException(nameof(counters));
            m_gate = gate ?? throw new ArgumentNullException(nameof(gate));
            m_logOff = logOff;
        }

        /// <summary>The counter key of an existing account's wrong tries: a hash of its id.</summary>
        public static string AccountKeyOf(Guid account)
        {
            return AccountKeyPrefix + Hash("u:" + account.ToString("N"));
        }

        /// <summary>
        /// The counter key of the wrong tries at a name no account has: a hash of the name folded as the database folds a name it compares (case, and the accents: <c>José</c> and <c>jose</c> are one name to
        /// <c>utf8mb4_unicode_520_ci</c>), so that the spellings of an unknown name share one counter as the spellings of a known name do. A residue stays for characters the database folds and this does not; nothing observable
        /// depends on it (a try at a name over the limit is refused as any wrong try is).
        /// </summary>
        public static string AccountKeyOfName(string first, string last)
        {
            return AccountKeyPrefix + Hash("n:" + Fold(first) + "." + Fold(last));
        }

        private static string Fold(string name)
        {
            if (String.IsNullOrEmpty(name))
                return String.Empty;

            string decomposed;
            try
            {
                decomposed = name.Normalize(NormalizationForm.FormD);
            }
            catch (ArgumentException)
            {
                return name.ToLowerInvariant();   // an unpaired surrogate: no account can have it, and nothing is lost by keeping it as it is
            }

            StringBuilder folded = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    folded.Append(c);
            }

            return folded.ToString().ToLowerInvariant();
        }

        private static string Hash(string source)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source))).ToLowerInvariant();
        }

        /// <summary>The route <c>password-reset/redeem</c>: the call is synchronous, as the user server's handlers are; the counters are awaited here.</summary>
        public AccountServiceAnswer Redeem(JsonElement? body)
        {
            AccountServiceAnswer answer = RedeemAsync(body).GetAwaiter().GetResult();

            // A body with no fields is the grid pages' question "is password reset on?" (stage 1 has no options route: the route's presence is the answer). It is answered as any malformed call is, before anything is read,
            // and is not an attempt, so every view of the page does not count as one.
            if (!IsTheQuestion(body))
                LoginMetrics.RecordPasswordReset(answer.Outcome == "ok" ? "reset" : answer.Outcome);
            return answer;
        }

        private static bool IsTheQuestion(JsonElement? body)
        {
            return body != null && body.Value.ValueKind == JsonValueKind.Object && !body.Value.EnumerateObject().Any();
        }

        private async Task<AccountServiceAnswer> RedeemAsync(JsonElement? body)
        {
            if (!ReadFields(body, out string firstTyped, out string lastTyped, out string code, out string newPassword, out string addressText))
                return new AccountServiceAnswer(400, "bad_request", null);

            // First, from the password alone: it says nothing of the name or the code, uses up nothing and counts no try.
            if (!AccountRules.IsValidPassword(newPassword))
                return Decided("bad_new_password");

            IPAddress address = IPAddress.TryParse(addressText, out IPAddress parsed) ? parsed : null;
            string part = LoginThrottle.AddressPart(address);

            using (IDisposable slot = m_gate.TryEnter(address, out GateRefusal refusal))
            {
                if (slot == null)
                {
                    ReportGate(refusal);
                    return Decided("busy");
                }

                long addressTries;
                try
                {
                    addressTries = await m_counters.GetAsync(AddressKeyPrefix + part).ConfigureAwait(false);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    ReportCounters(e);
                    return Decided("busy");
                }

                // Over the address's limit: refused with no read of the account or the code.
                if (addressTries >= m_settings.AttemptsPerAddressPerHour)
                    return Refused();

                string first = AccountRules.NormalizeName(firstTyped);
                string last = AccountRules.NormalizeName(lastTyped);
                UserProfileData account = null;
                if (!String.IsNullOrEmpty(first) && last != null)
                {
                    try
                    {
                        account = m_users.ReadUserProfile(first, AccountRules.StoredLastName(last), true);
                    }
                    catch (AccountLookupFailedException)
                    {
                        // Never "no such account", and nothing is counted: the resident may try again.
                        ReportStore("the account lookup");
                        return new AccountServiceAnswer(503, "unavailable", null);
                    }
                }

                string accountKey = account != null ? AccountKeyOf(account.ID.Guid) : AccountKeyOfName(first, last);

                // Every call asks the store once, whether the account is there or not, whatever the counters say: the work does not tell.
                ResetCodeRow row;
                try
                {
                    row = m_store.Find(account != null ? account.ID.Guid : Guid.Empty);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    ReportStore("the store of codes", e);
                    return new AccountServiceAnswer(503, "unavailable", null);
                }

                bool matches = PasswordResetCodes.Matches(row?.CodeHash, code);
                bool usable = account != null && row != null && matches && row.Expires > row.Now && !PasswordVerifier.IsBlocked(account) && account.GodLevel == 0;
                if (usable)
                    return SetThePassword(account, row, newPassword);

                await CountAWrongTryAsync(AddressKeyPrefix + part, accountKey, account).ConfigureAwait(false);
                return Refused();
            }
        }

        private AccountServiceAnswer SetThePassword(UserProfileData account, ResetCodeRow row, string newPassword)
        {
            // The hash is made first and outside the transaction, so that no lock is held for the length of a hash.
            string hash2;
            string placeholder;
            try
            {
                m_users.Passwords.HashNewPassword(newPassword, out hash2, out placeholder);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[PASSWORD-RESET]: The new password of account {0} could not be hashed ({1}).", account.ID, e.GetType().Name);
                return new AccountServiceAnswer(500, "error", null);
            }

            bool done;
            try
            {
                done = m_store.Redeem(account.ID.Guid, row.CodeHash, hash2, placeholder);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // Rolled back: the code and the old password stand, and the resident may try again.
                m_log.ErrorFormat("[PASSWORD-RESET]: The new password of account {0} could not be stored ({1}); the code is as it was.", account.ID, e.GetType().Name);
                return new AccountServiceAnswer(500, "error", null);
            }

            // Refused by the transaction: another call used the code a moment ago, a block or a delete came first, or the issuer may no longer take the account over. The hash above was this call's one; not counted as a guess.
            if (!done)
                return Decided("refused");

            EndWhatTheOldPasswordOpened(account.ID);
            m_log.InfoFormat("[PASSWORD-RESET]: The password of account {0} was reset with an operator's code.", account.ID);
            return new AccountServiceAnswer(200, "ok", null);
        }

        // The password is stored; whoever held the old one may hold a cached profile, a token, a browser session or a viewer session from it. A failure here is logged, by type, and never undoes the reset.
        private void EndWhatTheOldPasswordOpened(UUID account)
        {
            try
            {
                m_users.ForgetProfile(account);
                PrincipalInvalidation.User(account, "password reset");
                WebSessionEnding.Account(account, "password reset");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[PASSWORD-RESET]: The sessions of account {0} could not all be ended after its password was reset ({1}); the operator can revoke its tokens.", account, e.GetType().Name);
            }

            if (m_logOff == null)
                return;
            try
            {
                m_logOff(account.Guid);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[PASSWORD-RESET]: Account {0} could not be logged off the grid after its password was reset ({1}); the operator can run `user log-off`.", account, e.GetType().Name);
            }
        }

        /// <summary>The one refusal: the dummy verification's one hash, then the one answer.</summary>
        private AccountServiceAnswer Refused()
        {
            m_users.AuthenticateUnknownAccount();
            return Decided("refused");
        }

        private async Task CountAWrongTryAsync(string addressKey, string accountKey, UserProfileData account)
        {
            try
            {
                await m_counters.IncrementAsync(addressKey, Window).ConfigureAwait(false);
                (long tries, _) = await m_counters.IncrementAsync(accountKey, Window).ConfigureAwait(false);

                // The account's limit refuses nothing (a wrong code is refused anyway); what it does is tell the operator, once, when an account has been tried that often in an hour. Never a name or an address.
                if (account != null && tries == m_settings.AttemptsPerAccountPerHour)
                    m_log.WarnFormat("[PASSWORD-RESET]: Account {0} has had {1} wrong password reset tries in an hour. If its resident did not make them, someone is guessing at the account's name; the right code still works.", account.ID, tries);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                ReportCounters(e);
            }
        }

        private static AccountServiceAnswer Decided(string outcome)
        {
            return new AccountServiceAnswer(200, outcome, null);
        }

        private void ReportGate(GateRefusal refusal)
        {
            if (refusal == GateRefusal.AddressShare)
            {
                if (m_gate.ShouldLogShareRefusal(out long skipped))
                    m_log.WarnFormat("[PASSWORD-RESET]: Refusing a password reset: its address already has {0} logins being checked, its share of the {1} the server checks at once ({2} more refused since the last of these lines).", m_gate.PerAddress, m_gate.Capacity, skipped);
            }
            else
            {
                Report("[PASSWORD-RESET]: Refusing a password reset: " + m_gate.Capacity + " logins are already being checked.");
            }
        }

        private void ReportCounters(Exception e)
        {
            Report("[PASSWORD-RESET]: The password reset counters could not be used (" + e.GetType().Name + "); password reset answers busy until they can. With a shared store, check that it is reachable and that the user server's store user may use the throttle keys.");
        }

        private void ReportStore(string what, Exception e = null)
        {
            Report("[PASSWORD-RESET]: " + Char.ToUpperInvariant(what[0]) + what.Substring(1) + " could not answer" + (e != null ? " (" + e.GetType().Name + ")" : String.Empty) + "; password reset answers unavailable until it can.");
        }

        // At most one line a minute for a fault that repeats with every call.
        private void Report(string line)
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastReport);
            if (now - last >= ReportEvery.TotalMilliseconds && Interlocked.CompareExchange(ref m_lastReport, now, last) == last)
                m_log.Warn(line);
        }

        /// <summary>
        /// The body's fields: <c>new_password</c> is a string and required; <c>first</c>, <c>last</c>, <c>code</c> and <c>address</c> are strings or absent (null counts as absent). Anything else is not a call this contract
        /// makes. Nothing here repeats a value.
        /// </summary>
        private static bool ReadFields(JsonElement? body, out string first, out string last, out string code, out string newPassword, out string address)
        {
            first = last = code = newPassword = address = String.Empty;
            if (body == null || body.Value.ValueKind != JsonValueKind.Object)
                return false;

            JsonElement root = body.Value;
            if (!root.TryGetProperty("new_password", out JsonElement password) || password.ValueKind != JsonValueKind.String)
                return false;
            newPassword = password.GetString() ?? String.Empty;

            return TryString(root, "first", out first) && TryString(root, "last", out last) && TryString(root, "code", out code) && TryString(root, "address", out address);
        }

        private static bool TryString(JsonElement root, string name, out string value)
        {
            value = String.Empty;
            if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            if (element.ValueKind != JsonValueKind.String)
                return false;
            value = element.GetString() ?? String.Empty;
            return true;
        }
    }
}

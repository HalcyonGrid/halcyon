using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using Halcyon.Framework.Communications.Services;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>account/two-factor</c> of the account service (ADR 0051 decisions 11 and 12, brief 123 item C5 stage 1): what the account page calls to turn two-factor login on and off. The call is <c>{"action", "session",
    /// "address", "password", "code", "id"}</c>: <b>the resident is the account the session value belongs to</b> (<see cref="AccountCaller"/>), no field of the body names an account, and what a change asks is: the password
    /// again (through the login's gate and throttle) and, to turn off or to make new recovery codes, a code as well (a recovery code does for one).
    /// <list type="bullet">
    /// <item><c>status</c>: <c>ok</c> with <c>state</c> (<c>off</c>, <c>pending</c> or <c>on</c>), <c>recovery_codes_left</c> (counting only the codes a key the server holds can check), <c>computers</c> and, only when above zero, <c>recovery_codes_lost</c> (unused codes made under a key that was changed away from and removed). Asks nothing; never a key.</item>
    /// <item><c>begin</c> (password): <c>ok</c> with <c>secret</c> (the key in base32, shown this once), <c>digits</c> and <c>period</c>; a key begun earlier and not confirmed is replaced. <c>already_on</c> when it is on.</item>
    /// <item><c>confirm</c> (a code of the new key; no password, because nothing is on until it): <c>ok</c> with <c>recovery_codes</c> (ten, shown this once); <c>not_pending</c>; <c>bad_code</c>.</item>
    /// <item><c>turn_off</c> and <c>new_recovery_codes</c> (password, then a code): <c>ok</c> (the latter with <c>recovery_codes</c>); <c>not_on</c>.</item>
    /// <item><c>computers</c>: <c>ok</c> with the remembered computers (<c>id</c>, <c>viewer</c>, <c>created</c>, <c>expires</c>, <c>last_used</c>; never a hash). <c>forget</c> (password, <c>id</c>): <c>ok</c> or <c>not_found</c>. <c>forget_all</c> (password): <c>ok</c> with <c>forgotten</c>.</item>
    /// <item>Decided answers: <c>no_session</c>, <c>bad_password</c>, <c>bad_code</c>, <c>locked</c> (with <c>retry_after</c>, seconds: the address has had too many wrong codes, or the account's second factor is locked), <c>unavailable</c> (the key file cannot read the account's key, or the counters are away: nothing changed, and it is never read as "off"). A body that is not a call of this route is <c>400 bad_request</c>.</item>
    /// <item>A key, a code, a recovery code or a password is never in a log line or an exception.</item>
    /// </list>
    /// </summary>
    public sealed class AccountTwoFactorService
    {
        private readonly AccountCaller m_caller;
        private readonly AccountTwoFactor m_twoFactor;

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private readonly Func<LibreMetaverse.UUID, string, int> m_endOtherSessions;

        /// <param name="endOtherSessions">Ends every browser session of an account but the one whose value is given (L2 of the C5 review); null: none is ended.</param>
        public AccountTwoFactorService(AccountCaller caller, AccountTwoFactor twoFactor, Func<LibreMetaverse.UUID, string, int> endOtherSessions = null)
        {
            m_endOtherSessions = endOtherSessions;
            m_caller = caller ?? throw new ArgumentNullException(nameof(caller));
            m_twoFactor = twoFactor ?? throw new ArgumentNullException(nameof(twoFactor));
        }

        public AccountServiceAnswer Handle(JsonElement? body)
        {
            if (body == null || body.Value.ValueKind != JsonValueKind.Object || !body.Value.TryGetProperty("action", out JsonElement actionElement) || actionElement.ValueKind != JsonValueKind.String)
                return BadRequest();
            string action = actionElement.GetString();
            if (!Actions.Contains(action))
                return BadRequest();

            AccountServiceAnswer refusal = m_caller.Identify(body, out ResidentSession resident);
            if (refusal != null)
                return refusal;

            // What costs nothing comes before what does: a body of the wrong shape is refused before a password try is counted.
            string code = null;
            if (action == "confirm" || action == "turn_off" || action == "new_recovery_codes")
            {
                if (!TryString(body.Value, "code", out code) || code == null)
                    return BadRequest();
            }
            Guid computer = Guid.Empty;
            if (action == "forget" && (!TryString(body.Value, "id", out string id) || id == null || !Guid.TryParse(id, out computer)))
                return BadRequest();

            Guid user = resident.Account;
            IPAddress address = AddressOf(body.Value);
            switch (action)
            {
                case "status":
                    return Status(user);
                case "computers":
                    return Computers(user);
                case "confirm":
                    return Confirm(user, code, address, body.Value);
            }

            refusal = m_caller.AskAgain(body, resident);
            if (refusal != null)
                return refusal;

            switch (action)
            {
                case "begin":
                    return Begin(user);
                case "turn_off":
                    return TurnOff(user, code, address);
                case "new_recovery_codes":
                    return NewRecoveryCodes(user, code, address);
                case "forget":
                    return m_twoFactor.ForgetComputer(user, computer) ? AccountServiceAnswer.Ok(null) : new AccountServiceAnswer(200, "not_found", null);
                default:
                    return AccountServiceAnswer.Ok(new Dictionary<string, object> { ["forgotten"] = m_twoFactor.ForgetComputers(user) });
            }
        }

        private static readonly HashSet<string> Actions = new HashSet<string>(StringComparer.Ordinal)
        {
            "status", "begin", "confirm", "turn_off", "new_recovery_codes", "computers", "forget", "forget_all",
        };

        private static AccountServiceAnswer BadRequest()
        {
            return new AccountServiceAnswer(400, "bad_request", null);
        }

        private static bool TryString(JsonElement root, string name, out string value)
        {
            value = null;
            if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            if (element.ValueKind != JsonValueKind.String)
                return false;
            value = element.GetString();
            return true;
        }

        private static IPAddress AddressOf(JsonElement body)
        {
            if (body.TryGetProperty("address", out JsonElement text) && text.ValueKind == JsonValueKind.String && IPAddress.TryParse(text.GetString(), out IPAddress parsed))
                return parsed;
            return IPAddress.None;
        }

        /// <summary>
        /// Asks the resident's code (or a recovery code) for an account whose second factor is on: null when it is right (and spent), otherwise the answer to give. Used by the calls of this route and by
        /// <c>account/password</c>, so that every place that asks a code asks it through the same limits.
        /// </summary>
        public static AccountServiceAnswer AskCode(AccountTwoFactor twoFactor, Guid user, string code, IPAddress address)
        {
            CodeCheck check = twoFactor.Verify(user, code, address);
            switch (check.Outcome)
            {
                case CodeOutcome.Accepted:
                case CodeOutcome.AcceptedRecovery:
                    return null;
                case CodeOutcome.Wrong:
                    return new AccountServiceAnswer(200, "bad_code", null);
                case CodeOutcome.Locked:
                case CodeOutcome.AddressRefused:
                    return Locked(check.RetryAfter);
                default:
                    // Not on is handled by the caller before it asks; the rest (the key cannot be read, the counters are away) is "not now", never "off".
                    return new AccountServiceAnswer(200, "unavailable", null);
            }
        }

        private static AccountServiceAnswer Locked(TimeSpan retryAfter)
        {
            return new AccountServiceAnswer(200, "locked", new Dictionary<string, object> { ["retry_after"] = (int)Math.Max(1, Math.Ceiling(retryAfter.TotalSeconds)) });
        }

        private AccountServiceAnswer Status(Guid user)
        {
            TwoFactorStatus status = m_twoFactor.Status(user);
            string state = status.State == TwoFactorState.On ? "on" : status.State == TwoFactorState.Pending ? "pending" : "off";
            Dictionary<string, object> fields = new Dictionary<string, object>
            {
                ["state"] = state,
                ["recovery_codes_left"] = status.RecoveryCodesLeft,
                ["computers"] = status.Computers,
            };

            // Said only when there are some, so the answer of a grid whose key was never changed is the one it always was.
            if (status.RecoveryCodesLost > 0)
                fields["recovery_codes_lost"] = status.RecoveryCodesLost;

            return AccountServiceAnswer.Ok(fields);
        }

        private AccountServiceAnswer Begin(Guid user)
        {
            if (m_twoFactor.Begin(user, out string secret) == BeginOutcome.AlreadyOn)
                return new AccountServiceAnswer(200, "already_on", null);

            return AccountServiceAnswer.Ok(new Dictionary<string, object> { ["secret"] = secret, ["digits"] = Halcyon.Security.Totp.Digits, ["period"] = Halcyon.Security.Totp.PeriodSeconds });
        }

        // Turning it on ends what the account was let in with before it had a second factor (L2 of the C5 review), as a password change does: every other browser session, and every admin API token. Someone who held
        // a session or a token of the account cannot go on holding it past the point at which the resident asked for more. The browser that confirmed stays signed in, because it is showing the recovery codes. Best
        // effort: the second factor is on already, and a store that cannot be reached is said in the log, by type.
        private void EndWhatTheAccountWasLetInWith(Guid user, JsonElement body)
        {
            try
            {
                if (m_endOtherSessions != null && TryString(body, "session", out string session))
                    m_endOtherSessions(new LibreMetaverse.UUID(user), session);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[ACCOUNT SERVICE]: The other browser sessions of an account that turned on two-factor login could not be ended ({0}).", e.GetType().Name);
            }

            Halcyon.Security.PrincipalInvalidation.User(new LibreMetaverse.UUID(user), "two-factor login turned on");
        }

        private AccountServiceAnswer Confirm(Guid user, string code, IPAddress address, JsonElement body)
        {
            ConfirmOutcome outcome = m_twoFactor.Confirm(user, code, address, out string[] recoveryCodes);
            switch (outcome)
            {
                case ConfirmOutcome.Confirmed:
                    EndWhatTheAccountWasLetInWith(user, body);
                    return AccountServiceAnswer.Ok(new Dictionary<string, object> { ["recovery_codes"] = recoveryCodes });
                case ConfirmOutcome.NotPending:
                    return new AccountServiceAnswer(200, "not_pending", null);
                case ConfirmOutcome.Wrong:
                    return new AccountServiceAnswer(200, "bad_code", null);
                case ConfirmOutcome.Locked:
                case ConfirmOutcome.AddressRefused:
                    // A refusal's time is in the row or the counter; the answer says there is one without a time the page could not use better.
                    return Locked(TimeSpan.FromMinutes(15));
                default:
                    return new AccountServiceAnswer(200, "unavailable", null);
            }
        }

        private AccountServiceAnswer TurnOff(Guid user, string code, IPAddress address)
        {
            if (!m_twoFactor.IsOn(user))
                return new AccountServiceAnswer(200, "not_on", null);

            AccountServiceAnswer refusal = AskCode(m_twoFactor, user, code, address);
            if (refusal != null)
                return refusal;

            m_twoFactor.TurnOff(user);
            return AccountServiceAnswer.Ok(null);
        }

        private AccountServiceAnswer NewRecoveryCodes(Guid user, string code, IPAddress address)
        {
            if (!m_twoFactor.IsOn(user))
                return new AccountServiceAnswer(200, "not_on", null);

            AccountServiceAnswer refusal = AskCode(m_twoFactor, user, code, address);
            if (refusal != null)
                return refusal;

            string[] fresh = m_twoFactor.NewRecoveryCodes(user);
            return fresh == null ? new AccountServiceAnswer(200, "not_on", null) : AccountServiceAnswer.Ok(new Dictionary<string, object> { ["recovery_codes"] = fresh });
        }

        private AccountServiceAnswer Computers(Guid user)
        {
            return AccountServiceAnswer.Ok(new Dictionary<string, object>
            {
                ["computers"] = m_twoFactor.Computers(user).Select(c => new Dictionary<string, object>
                {
                    ["id"] = c.Id.ToString("D"),
                    ["viewer"] = c.Viewer,
                    ["created"] = c.Created,
                    ["expires"] = c.Expires,
                    ["last_used"] = c.LastUsed,
                }).ToList(),
            });
        }
    }
}

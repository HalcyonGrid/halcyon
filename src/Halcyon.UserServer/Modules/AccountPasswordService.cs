using System;
using System.Net;
using System.Text.Json;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using LibreMetaverse;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>account/password</c> of the account service (ADR 0051 decision 11, brief 123 item C4 stage 3): a resident changes its own password on the account page. The call is <c>{"session", "address", "password",
    /// "new_password"}</c>: the resident is the account the session belongs to (<see cref="AccountCaller"/>), the current password is asked again through the login's gate and throttle, and the new one follows the rules
    /// of an account (<see cref="AccountRules.IsValidPassword"/>). The change is the user data layer's <b>one password path</b> (<see cref="UserProfileManager.ResetUserPassword(UUID, string)"/>): the five columns
    /// and the web login key in one statement, the account's admin tokens and every browser session ended, this one too. An account with two-factor login on (item C5) is asked a code as well (<c>code</c>: a code of its
    /// authenticator or a recovery code), after the password and through the same limits as a login's code; an account with none, or a key begun and not confirmed, is asked nothing more.
    /// <list type="bullet">
    /// <item><c>ok</c>; <c>no_session</c>; <c>bad_password</c> (wrong, empty, or a try the throttle refuses); <c>code_required</c>, <c>bad_code</c>, <c>locked</c> (with <c>retry_after</c>) and <c>unavailable</c> for the code of an account with two-factor login on (nothing changed); <c>bad_new_password</c> (checked first: it costs nothing and counts no try); <c>busy</c> (the hash gate is full:
    /// the new password was not hashed and nothing changed); <c>400 bad_request</c> for a body that is not a call of this route. A store that did not take the password is <c>500 error</c>, and nothing changed.</item>
    /// <item>Neither password is ever in an answer, a log line or an exception.</item>
    /// </list>
    /// </summary>
    public sealed class AccountPasswordService
    {
        private readonly AccountCaller m_caller;
        private readonly UserProfileManager m_users;
        private readonly LoginGate m_gate;
        private readonly AccountTwoFactor m_twoFactor;

        /// <param name="twoFactor">The second factor, or null when the grid has none: then no code is asked.</param>
        public AccountPasswordService(AccountCaller caller, UserProfileManager users, LoginGate gate, AccountTwoFactor twoFactor = null)
        {
            m_twoFactor = twoFactor;
            m_caller = caller ?? throw new ArgumentNullException(nameof(caller));
            m_users = users ?? throw new ArgumentNullException(nameof(users));
            m_gate = gate ?? throw new ArgumentNullException(nameof(gate));
        }

        public AccountServiceAnswer Handle(JsonElement? body)
        {
            if (body == null || body.Value.ValueKind != JsonValueKind.Object || !body.Value.TryGetProperty("new_password", out JsonElement next) || next.ValueKind != JsonValueKind.String)
                return new AccountServiceAnswer(400, "bad_request", null);

            // A code of the wrong type is a body that is not a call of this route, answered before anything is counted (null is no code).
            string code = null;
            if (body.Value.TryGetProperty("code", out JsonElement codeElement) && codeElement.ValueKind != JsonValueKind.Null)
            {
                if (codeElement.ValueKind != JsonValueKind.String)
                    return new AccountServiceAnswer(400, "bad_request", null);
                code = codeElement.GetString();
            }

            AccountServiceAnswer refusal = m_caller.Identify(body, out ResidentSession resident);
            if (refusal != null)
                return refusal;

            // What costs nothing comes before what does: a new password that breaks the rules is refused before a try is counted or a hash is paid for.
            string newPassword = next.GetString();
            if (!AccountRules.IsValidPassword(newPassword))
                return new AccountServiceAnswer(200, "bad_new_password", null);

            refusal = m_caller.AskAgain(body, resident);
            if (refusal != null)
                return refusal;

            IPAddress address = IPAddress.None;
            if (body.Value.TryGetProperty("address", out JsonElement text) && text.ValueKind == JsonValueKind.String && IPAddress.TryParse(text.GetString(), out IPAddress parsed))
                address = parsed;

            // The second factor after the password, so that a wrong password counts no code try; before the hash is paid for and before anything changes.
            if (m_twoFactor != null && m_twoFactor.IsOn(resident.Account))
            {
                if (String.IsNullOrEmpty(code))
                    return new AccountServiceAnswer(200, "code_required", null);
                refusal = AccountTwoFactorService.AskCode(m_twoFactor, resident.Account, code, address);
                if (refusal != null)
                    return refusal;
            }

            // The new password costs one hash: a slot of the same gate a login's check takes, so a flood of changes cannot starve the logins.
            IDisposable slot = m_gate.TryEnter(address, out _);
            if (slot == null)
                return new AccountServiceAnswer(200, "busy", null);

            bool stored;
            try
            {
                stored = m_users.ResetUserPassword(new UUID(resident.Account), newPassword);
            }
            finally
            {
                slot.Dispose();
            }

            // The layer has logged the failure, naming no password. Nothing changed, so no session ended.
            return stored ? AccountServiceAnswer.Ok(null) : new AccountServiceAnswer(500, "error", null);
        }
    }
}

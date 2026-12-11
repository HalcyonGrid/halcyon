using System;
using System.Net;
using System.Text.Json;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Security;
using LibreMetaverse;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>account/password</c> of the account service (ADR 0051 decision 11, brief 123 item C4 stage 3): a resident changes its own password on the account page. The call is <c>{"session", "address", "password",
    /// "new_password"}</c>: the resident is the account the session belongs to (<see cref="AccountCaller"/>), the current password is asked again through the login's gate and throttle, and the new one follows the rules
    /// of an account (<see cref="AccountRules.IsValidPassword"/>). The change is the user data layer's <b>one password path</b> (<see cref="UserProfileManager.ResetUserPassword(UUID, string)"/>): the five columns
    /// and the web login key in one statement, the account's admin tokens and every browser session ended, this one too. Two-factor login (item C5) has not merged, so no code is asked.
    /// <list type="bullet">
    /// <item><c>ok</c>; <c>no_session</c>; <c>bad_password</c> (wrong, empty, or a try the throttle refuses); <c>bad_new_password</c> (checked first: it costs nothing and counts no try); <c>busy</c> (the hash gate is full:
    /// the new password was not hashed and nothing changed); <c>400 bad_request</c> for a body that is not a call of this route. A store that did not take the password is <c>500 error</c>, and nothing changed.</item>
    /// <item>Neither password is ever in an answer, a log line or an exception.</item>
    /// </list>
    /// </summary>
    public sealed class AccountPasswordService
    {
        private readonly AccountCaller m_caller;
        private readonly UserProfileManager m_users;
        private readonly LoginGate m_gate;

        public AccountPasswordService(AccountCaller caller, UserProfileManager users, LoginGate gate)
        {
            m_caller = caller ?? throw new ArgumentNullException(nameof(caller));
            m_users = users ?? throw new ArgumentNullException(nameof(users));
            m_gate = gate ?? throw new ArgumentNullException(nameof(gate));
        }

        public AccountServiceAnswer Handle(JsonElement? body)
        {
            if (body == null || body.Value.ValueKind != JsonValueKind.Object || !body.Value.TryGetProperty("new_password", out JsonElement next) || next.ValueKind != JsonValueKind.String)
                return new AccountServiceAnswer(400, "bad_request", null);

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

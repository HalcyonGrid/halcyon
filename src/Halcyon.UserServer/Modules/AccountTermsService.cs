using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using LibreMetaverse;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>account/terms</c> of the account service (ADR 0051 decisions 8.7 and 11, handoff brief 123 item C2): what the account page (item C4) calls to show the terms an account accepted and to let it accept the current
    /// version. <b>Nothing registers this service as a route in this release</b>, as with <see cref="AccountInviteService"/> (review M2): it takes the resident from the call's <c>user_id</c> and proves nothing, which is only
    /// right behind a caller that has the resident's session and the password asked again, and the signed-in browser stage (C4 stage 3) is that caller. The call is
    /// <c>{"action": "list"|"accept", "user_id": "..."}</c>; the caller has already proved who the resident is.
    /// <list type="bullet">
    /// <item><c>list</c>: <c>ok</c> with the version in force (absent when none), <c>accepted_current</c> and <c>history</c>, every version accepted newest first with <c>accepted</c> (seconds since the epoch) and <c>via</c> (<c>sign-up</c>, <c>login</c>, <c>account-page</c>).</item>
    /// <item><c>accept</c>: records the current version with <c>via</c> 3 (accepting twice keeps the first time) and answers <c>ok</c> with the version; <c>no_terms</c> when there is no version to accept.</item>
    /// <item>An account that is not there is <c>not_found</c> (nothing is recorded for an id nobody has). A body that is not a call of this route is <c>400 bad_request</c> and nothing of it is echoed. A store that fails is the route table's <c>500 error</c>.</item>
    /// </list>
    /// </summary>
    public sealed class AccountTermsService
    {
        private readonly UserProfileManager m_users;
        private readonly AccountTerms m_terms;

        public AccountTermsService(UserProfileManager users, AccountTerms terms)
        {
            m_users = users ?? throw new ArgumentNullException(nameof(users));
            m_terms = terms ?? throw new ArgumentNullException(nameof(terms));
        }

        public AccountServiceAnswer Handle(JsonElement? body)
        {
            if (body == null || !Text(body.Value, "action", out string action) || !Text(body.Value, "user_id", out string userText) || action == null || userText == null
                || !Guid.TryParseExact(userText, "D", out Guid user))
            {
                return BadRequest();
            }

            switch (action)
            {
                case "list": return List(user);
                case "accept": return Accept(user);
                default: return BadRequest();
            }
        }

        private static AccountServiceAnswer BadRequest()
        {
            return new AccountServiceAnswer(400, "bad_request", null);
        }

        /// <summary>A string property: false when it is there and is not a string; null when absent or null.</summary>
        private static bool Text(JsonElement root, string name, out string value)
        {
            value = null;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            if (element.ValueKind != JsonValueKind.String)
                return false;
            value = element.GetString();
            return true;
        }

        private bool Exists(Guid user)
        {
            return m_users.GetUserProfile(new UUID(user), false) != null;
        }

        private AccountServiceAnswer List(Guid user)
        {
            if (!Exists(user))
                return new AccountServiceAnswer(200, "not_found", null);

            string version = m_terms.Version;
            Dictionary<string, object> fields = new Dictionary<string, object>();
            if (version != null)
                fields["version"] = version;
            fields["accepted_current"] = version != null && m_terms.HasAccepted(user);
            fields["history"] = m_terms.History(user).Select(a => new Dictionary<string, object>
            {
                ["version"] = a.Version,
                ["accepted"] = a.Accepted,
                ["via"] = TermsRules.ViaWord(a.Via),
            }).ToList();
            return AccountServiceAnswer.Ok(fields);
        }

        private AccountServiceAnswer Accept(Guid user)
        {
            if (!Exists(user))
                return new AccountServiceAnswer(200, "not_found", null);

            string version = m_terms.Version;
            if (version == null)
                return new AccountServiceAnswer(200, "no_terms", null);

            m_terms.Record(user, TermsRules.ViaAccountPage);
            return AccountServiceAnswer.Ok(new Dictionary<string, object> { ["version"] = version });
        }
    }
}

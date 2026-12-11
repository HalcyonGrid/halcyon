using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>account/terms</c> of the account service (ADR 0051 decisions 8.7 and 11, handoff brief 123 items C2 and C4 stage 3): what the account page calls to show the terms an account accepted and to let it accept the current
    /// version. The call is <c>{"action": "list"|"accept", "session": "...", "address": "...", "password": "...", "version": "..."}</c>: <b>the resident is the account the session value belongs to</b> (<see cref="AccountCaller"/>), no
    /// field of the body names an account (review M2 of item C1), and accepting asks the password again (through the login throttle); listing asks none.
    /// <list type="bullet">
    /// <item><c>list</c>: <c>ok</c> with the version in force (absent when none), <c>accepted_current</c> and <c>history</c>, every version accepted newest first with <c>accepted</c> (seconds since the epoch) and <c>via</c> (<c>sign-up</c>, <c>login</c>, <c>account-page</c>).</item>
    /// <item><c>accept</c>: <c>version</c> is the version the resident saw (required; a body without one is <c>400</c>); another one than the version in force now is <c>stale</c>, answered before the password is asked and recording nothing. Otherwise records the current version with <c>via</c> 3 (accepting twice keeps the first time) and answers <c>ok</c> with the version; <c>no_terms</c> when there is no version to accept.</item>
    /// <item><c>no_session</c> and <c>bad_password</c> are decided answers. A body that is not a call of this route is <c>400 bad_request</c> and nothing of it is echoed. A store that fails is the route table's <c>500 error</c>.</item>
    /// </list>
    /// </summary>
    public sealed class AccountTermsService
    {
        private readonly AccountCaller m_caller;
        private readonly AccountTerms m_terms;

        public AccountTermsService(AccountCaller caller, AccountTerms terms)
        {
            m_caller = caller ?? throw new ArgumentNullException(nameof(caller));
            m_terms = terms ?? throw new ArgumentNullException(nameof(terms));
        }

        public AccountServiceAnswer Handle(JsonElement? body)
        {
            if (body == null || !Text(body.Value, "action", out string action) || action == null || (action != "list" && action != "accept"))
                return BadRequest();

            AccountServiceAnswer refusal = m_caller.Identify(body, out ResidentSession resident);
            if (refusal != null)
                return refusal;

            if (action == "list")
                return List(resident.Account);

            // The version the resident saw on the page: accepting is a deliberate act on a version, so a different one in force now is "stale" and nothing is recorded (review L7 of item C4). Said before the password is
            // asked, so a form that is out of date costs no try.
            if (!Text(body.Value, "version", out string seen) || seen == null)
                return BadRequest();
            string current = m_terms.Version;
            if (current != null && !String.Equals(seen, current, StringComparison.Ordinal))
                return new AccountServiceAnswer(200, "stale", null);

            refusal = m_caller.AskAgain(body, resident);
            return refusal ?? Accept(resident.Account);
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

        private AccountServiceAnswer List(Guid user)
        {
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
            string version = m_terms.Version;
            if (version == null)
                return new AccountServiceAnswer(200, "no_terms", null);

            m_terms.Record(user, TermsRules.ViaAccountPage);
            return AccountServiceAnswer.Ok(new Dictionary<string, object> { ["version"] = version });
        }
    }
}

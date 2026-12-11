using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using LibreMetaverse;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>account/invites</c> of the account service (ADR 0051 decisions 5.4, 5.5 and 11, handoff brief 123 items C1 stage 3 and C4 stage 3): what the account page calls so that a resident can make, list, revoke and clear the
    /// codes it made. The call is <c>{"action": "make"|"list"|"revoke"|"clear", "session": "...", "address": "...", "password": "...", ...}</c>. <b>The resident is the account the session value belongs to</b>
    /// (<see cref="AccountCaller"/>); no field of the body names an account, so a holder of the channel's token alone acts as no resident (review M2 of item C1). <c>make</c>, <c>revoke</c> and <c>clear</c> ask the
    /// password again; <c>list</c> asks none.
    /// <list type="bullet">
    /// <item>Off unless <see cref="SignUpSettings.ResidentInvites"/> says how many unused codes a resident may hold at once (the default, 0, is off): <c>disabled</c>. An account must be <see cref="SignUpSettings.ResidentInviteMinAccountDays"/>
    /// days old: <c>too_new</c>. A resident at its limit: <c>limit</c>; a code that was used, revoked or has ended is not held, so it frees its slot.</item>
    /// <item>A resident's code is <b>single-use and for no name</b>, whatever the call says; the lifetime may be chosen from one hour to none (<c>lifetime_hours</c>, <c>no_expiry</c>), the label (<c>label</c>) is the resident's.</item>
    /// <item>A resident reaches only the codes it made: another's code is <c>not_found</c>, not forbidden, so nobody learns which ids exist. Revoking an ended code is <c>ended</c>, clearing a code that can still be
    /// used is <c>still_usable</c>; a cleared code takes its record of uses with it.</item>
    /// <item>A code is in the answer to <c>make</c> once and nowhere else: not in a list, not in a log. The answers say <c>200</c> for every refusal that was decided (<c>no_session</c> and <c>bad_password</c> among them); a body that is not a call of this route is <c>400 bad_request</c>
    /// and nothing of it is echoed. A store that fails is the route table's <c>500 error</c>, which logs the type of the failure and nothing else.</item>
    /// </list>
    /// </summary>
    public sealed class AccountInviteService
    {
        private const int ListLimit = 100;

        private readonly AccountCaller m_caller;
        private readonly SignUpInviteStore m_invites;
        private readonly SignUpSettings m_settings;
        private readonly Func<long> m_now;

        public AccountInviteService(AccountCaller caller, SignUpInviteStore invites, SignUpSettings settings, Func<long> now = null)
        {
            m_caller = caller ?? throw new ArgumentNullException(nameof(caller));
            m_invites = invites ?? throw new ArgumentNullException(nameof(invites));
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }

        public AccountServiceAnswer Handle(JsonElement? body)
        {
            if (body == null || body.Value.ValueKind != JsonValueKind.Object || !Text(body.Value, "action", out string action) || action == null)
                return BadRequest();

            // What is wrong with the call itself is told before anyone is asked who the resident is; what the call is for is the session's, and the password is asked for a change only.
            switch (action)
            {
                case "make":
                    if (!Whole(body.Value, "lifetime_hours", out int? hours) || !Switch(body.Value, "no_expiry", out bool noExpiry) || !Text(body.Value, "label", out string label))
                        return BadRequest();
                    return Resident(body, true, resident => Make(resident, hours, noExpiry, label));
                case "list":
                    return Resident(body, false, resident => List(resident));
                case "revoke":
                case "clear":
                    if (!Text(body.Value, "id", out string idText) || idText == null || !Guid.TryParseExact(idText, "D", out Guid id))
                        return BadRequest();
                    return Resident(body, true, resident => Revoke(resident, id, action == "clear"));
                default:
                    return BadRequest();
            }
        }

        private AccountServiceAnswer Resident(JsonElement? body, bool asksAgain, Func<ResidentSession, AccountServiceAnswer> act)
        {
            AccountServiceAnswer refusal = m_caller.Identify(body, out ResidentSession resident);
            if (refusal != null)
                return refusal;

            // A grid that serves no resident codes says so before it spends a try of the password.
            if (asksAgain && m_settings.ResidentInvites <= 0)
                return Decided("disabled");

            if (asksAgain)
            {
                refusal = m_caller.AskAgain(body, resident);
                if (refusal != null)
                    return refusal;
            }

            return act(resident);
        }

        private static AccountServiceAnswer BadRequest()
        {
            return new AccountServiceAnswer(400, "bad_request", null);
        }

        private static AccountServiceAnswer Decided(string outcome)
        {
            return new AccountServiceAnswer(200, outcome, null);
        }

        /// <summary>A string property: false when it is there and is not a string; null when absent or null.</summary>
        private static bool Text(JsonElement root, string name, out string value)
        {
            value = null;
            if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            if (element.ValueKind != JsonValueKind.String)
                return false;
            value = element.GetString();
            return true;
        }

        private static bool Whole(JsonElement root, string name, out int? value)
        {
            value = null;
            if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out int number))
                return false;
            value = number;
            return true;
        }

        private static bool Switch(JsonElement root, string name, out bool value)
        {
            value = false;
            if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            if (element.ValueKind != JsonValueKind.True && element.ValueKind != JsonValueKind.False)
                return false;
            value = element.GetBoolean();
            return true;
        }

        private AccountServiceAnswer Make(ResidentSession resident, int? hours, bool noExpiry, string label)
        {
            Guid user = resident.Account;
            long now = m_now();
            if (now - resident.Profile.Created < m_settings.ResidentInviteMinAccountDays * 86400L)
                return Decided("too_new");

            // Single-use and for no name, whatever the call says: only the lifetime and the label are the resident's to choose. The limit is checked by the store in the same statement that makes the code, so two calls at
            // once cannot both pass it (review L7).
            IssuedInvite made = InviteIssuing.Issue(m_invites, user, new InviteRequest { LifetimeHours = hours, NoExpiry = noExpiry, Label = label }, now, m_settings.ResidentInvites);
            switch (made.Outcome)
            {
                case InviteIssueOutcome.Issued:
                    return new AccountServiceAnswer(200, "ok", new Dictionary<string, object>
                    {
                        ["id"] = made.Id.ToString("D"),
                        ["code"] = made.Code,
                        ["created"] = made.Created,
                        ["expires"] = made.Expires,
                        ["max_uses"] = made.MaxUses ?? 1,
                        ["label"] = made.Label,
                    });
                case InviteIssueOutcome.BadLifetime:
                    return Decided("bad_lifetime");
                case InviteIssueOutcome.LimitReached:
                    return Decided("limit");
                default:
                    return Decided("bad_label");
            }
        }

        private AccountServiceAnswer List(ResidentSession resident)
        {
            Guid user = resident.Account;
            InvitePage page = m_invites.List(new InviteFilter(InviteStateFilter.All, user), ListLimit, null);
            List<Dictionary<string, object>> invites = page.Items.Select(r => new Dictionary<string, object>
            {
                ["id"] = r.Id.ToString("D"),
                ["label"] = r.Label,
                ["state"] = InviteStates.Word(r.State),
                ["created"] = r.Created,
                ["expires"] = r.Expires,
                ["uses"] = r.Uses,
                ["max_uses"] = r.MaxUses ?? 1,
            }).ToList();
            return new AccountServiceAnswer(200, "ok", new Dictionary<string, object>
            {
                ["allowed"] = m_settings.ResidentInvites > 0,
                ["limit"] = m_settings.ResidentInvites,
                ["held"] = m_invites.HeldBy(user),
                ["invites"] = invites,
            });
        }

        private AccountServiceAnswer Revoke(ResidentSession resident, Guid id, bool clear)
        {
            Guid user = resident.Account;
            if (clear)
            {
                switch (m_invites.ClearOne(id, user))
                {
                    case InviteClearResult.Cleared: return Decided("ok");
                    case InviteClearResult.StillUsable: return Decided("still_usable");
                    default: return Decided("not_found");
                }
            }

            switch (m_invites.Revoke(id, user))
            {
                case InviteRevokeResult.Revoked: return Decided("ok");
                case InviteRevokeResult.AlreadyEnded: return Decided("ended");
                default: return Decided("not_found");
            }
        }
    }
}

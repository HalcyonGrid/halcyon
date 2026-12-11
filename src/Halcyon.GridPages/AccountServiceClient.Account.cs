using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.GridPages
{
    /// <summary>One version of the terms the account accepted: the version, when (seconds since the epoch) and by which way (<c>sign-up</c>, <c>login</c>, <c>account-page</c>).</summary>
    internal sealed record TermsEntry(string Version, long Accepted, string Via);

    /// <summary>What <c>account/terms</c> answered to a list: <c>ok</c> with the version in force (empty when there is none), whether the account accepted it and the history; or <c>unavailable</c>.</summary>
    internal sealed record TermsAnswer(string Outcome, string Version, bool AcceptedCurrent, IReadOnlyList<TermsEntry> History)
    {
        public static readonly TermsAnswer Unavailable = new TermsAnswer("unavailable", String.Empty, false, Array.Empty<TermsEntry>());
    }

    /// <summary>One invitation code of the resident, as the list gives it: never the code itself, only its id (for the revoke and clear forms), its label, its state word and its dates (seconds since the epoch, 0 for no end).</summary>
    internal sealed record InviteEntry(string Id, string Label, string State, long Created, long Expires, int Uses, int MaxUses);

    /// <summary>What <c>account/invites</c> answered to a list: <c>ok</c> with whether residents' codes are served at all, how many may be held and the codes; or <c>unavailable</c>.</summary>
    internal sealed record InviteListAnswer(string Outcome, bool Allowed, int Limit, int Held, IReadOnlyList<InviteEntry> Invites)
    {
        public static readonly InviteListAnswer Unavailable = new InviteListAnswer("unavailable", false, 0, 0, Array.Empty<InviteEntry>());
    }

    /// <summary>
    /// What a call that changes something answered: a word from the contract's list (<see cref="AccountServiceClient.ChangeOutcomes"/>), or <c>unavailable</c> for any failure to get one. <see cref="Code"/> and
    /// <see cref="Expires"/> are set for a code just made, and only then.
    /// </summary>
    internal sealed record ChangeAnswer(string Outcome, string Code, long Expires, int RetryAfter = 0)
    {
        public static readonly ChangeAnswer Unavailable = new ChangeAnswer("unavailable", String.Empty, 0);
    }

    /// <summary>
    /// The calls of the account page (ADR 0051 decision 11, brief 123 item C4 stage 3). Every one carries the browser's session value and no account: the user server finds the resident from the session. A call that changes
    /// something carries the visitor's address and the password the resident typed again, which the user server counts as it counts a login's. Neither is ever logged. Any failure to get a usable answer is <c>unavailable</c>.
    /// </summary>
    internal sealed partial class AccountServiceClient
    {
        public const string TermsPath = "/account-service/v1/account/terms";
        public const string InvitesPath = "/account-service/v1/account/invites";
        public const string PasswordPath = "/account-service/v1/account/password";

        /// <summary>The words a change may be answered with; any other word, <c>error</c> and <c>bad_request</c> included, is no answer.</summary>
        public static readonly string[] ChangeOutcomes =
        {
            "ok", "no_session", "bad_password", "busy", "bad_new_password", "limit", "too_new", "disabled", "bad_lifetime", "bad_label", "not_found", "still_usable", "ended", "no_terms", "stale",
            // The password form of an account that has two-factor login on (account/password asks a code after the password).
            "code_required", "bad_code", "locked", "unavailable",
        };

        private static readonly string[] InviteStateWords = { "live", "partly_used", "used_up", "expired", "revoked" };

        /// <summary>The terms the account accepted and the version in force (<c>account/terms</c>, <c>list</c>).</summary>
        public async Task<TermsAnswer> ListTermsAsync(string session, CancellationToken cancel)
        {
            if (!Configured)
                return TermsAnswer.Unavailable;

            (byte[] body, string failure) = await CallAsync(TermsPath, JsonSerializer.Serialize(new Dictionary<string, string> { ["action"] = "list", ["session"] = session ?? String.Empty }), cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (TryParseTerms(body, out TermsAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            Report(failure, "the account page leaves out the terms");
            return TermsAnswer.Unavailable;
        }

        /// <summary>The resident's invitation codes (<c>account/invites</c>, <c>list</c>).</summary>
        public async Task<InviteListAnswer> ListInvitesAsync(string session, CancellationToken cancel)
        {
            if (!Configured)
                return InviteListAnswer.Unavailable;

            (byte[] body, string failure) = await CallAsync(InvitesPath, JsonSerializer.Serialize(new Dictionary<string, string> { ["action"] = "list", ["session"] = session ?? String.Empty }), cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (TryParseInvites(body, out InviteListAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            Report(failure, "the account page leaves out the invitation codes");
            return InviteListAnswer.Unavailable;
        }

        /// <summary>Accepts the terms in force (<c>account/terms</c>, <c>accept</c>): <paramref name="version"/> is the version the page showed, and the service answers <c>stale</c> when another one is in force now.</summary>
        public Task<ChangeAnswer> AcceptTermsAsync(string session, string address, string password, string version, CancellationToken cancel)
        {
            return ChangeAsync(TermsPath, new Dictionary<string, object> { ["action"] = "accept", ["version"] = version }, session, address, password, cancel);
        }

        /// <summary>Makes a code (<c>account/invites</c>, <c>make</c>): the lifetime in whole hours, or none for a code with no end; the label as the resident typed it.</summary>
        public Task<ChangeAnswer> MakeInviteAsync(string session, string address, string password, int? lifetimeHours, string label, CancellationToken cancel)
        {
            Dictionary<string, object> fields = new Dictionary<string, object> { ["action"] = "make", ["label"] = label ?? String.Empty };
            if (lifetimeHours == null)
                fields["no_expiry"] = true;
            else
                fields["lifetime_hours"] = lifetimeHours.Value;
            return ChangeAsync(InvitesPath, fields, session, address, password, cancel);
        }

        /// <summary>Revokes (<paramref name="clear"/> false) or clears a code of the resident by its id (<c>account/invites</c>).</summary>
        public Task<ChangeAnswer> EndInviteAsync(string session, string address, string password, string id, bool clear, CancellationToken cancel)
        {
            return ChangeAsync(InvitesPath, new Dictionary<string, object> { ["action"] = clear ? "clear" : "revoke", ["id"] = id }, session, address, password, cancel);
        }

        /// <summary>Changes the password (<c>account/password</c>): the old one is the check, the new one is stored; <paramref name="code"/> is the code of an account that has two-factor login on.</summary>
        public Task<ChangeAnswer> ChangePasswordAsync(string session, string address, string password, string newPassword, string code, CancellationToken cancel)
        {
            Dictionary<string, object> fields = new Dictionary<string, object> { ["new_password"] = newPassword };
            // The code is sent when the resident typed one; the account service asks for it only of an account that has two-factor login on, and ignores it of another.
            if (!String.IsNullOrEmpty(code))
                fields["code"] = code;
            return ChangeAsync(PasswordPath, fields, session, address, password, cancel);
        }

        private async Task<ChangeAnswer> ChangeAsync(string path, Dictionary<string, object> fields, string session, string address, string password, CancellationToken cancel)
        {
            if (!Configured)
                return ChangeAnswer.Unavailable;

            fields["session"] = session ?? String.Empty;
            fields["address"] = address ?? String.Empty;
            fields["password"] = password ?? String.Empty;

            // A change that was made is never retried: the call is made once.
            (byte[] body, string failure) = await CallAsync(path, JsonSerializer.Serialize(fields), cancel).ConfigureAwait(false);
            if (body != null)
            {
                if (TryParseChange(body, out ChangeAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            Report(failure, "a change on the account page could not be made");
            return ChangeAnswer.Unavailable;
        }

        private static bool TryParseChange(byte[] body, out ChangeAnswer answer)
        {
            answer = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String)
                        return false;

                    string word = outcome.GetString();
                    if (Array.IndexOf(ChangeOutcomes, word) < 0)
                        return false;

                    string code = String.Empty;
                    long expires = 0;
                    // Only a make answers with a code; a code that is not in the format of one is no answer, and an answer without one is a change with nothing to show.
                    if (word == "ok" && root.TryGetProperty("code", out JsonElement codeElement))
                    {
                        if (codeElement.ValueKind != JsonValueKind.String || !LooksLikeCode(codeElement.GetString()))
                            return false;
                        code = codeElement.GetString();
                        if (root.TryGetProperty("expires", out JsonElement expiresElement) && !(expiresElement.ValueKind == JsonValueKind.Number && expiresElement.TryGetInt64(out expires) && expires >= 0))
                            return false;
                    }

                    int retry = 0;
                    if (word == "locked")
                        retry = root.TryGetProperty("retry_after", out JsonElement after) && after.ValueKind == JsonValueKind.Number && after.TryGetInt32(out int seconds) && seconds >= 1 && seconds <= 7 * 86400 ? seconds : 900;

                    answer = new ChangeAnswer(word, code, expires, retry);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryParseTerms(byte[] body, out TermsAnswer answer)
        {
            answer = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String)
                        return false;

                    string word = outcome.GetString();
                    if (word == "no_session")
                    {
                        answer = new TermsAnswer("no_session", String.Empty, false, Array.Empty<TermsEntry>());
                        return true;
                    }

                    if (word != "ok")
                        return false;

                    string version = String.Empty;
                    if (root.TryGetProperty("version", out JsonElement versionElement) && !TryString(versionElement, out version))
                        return false;
                    if (!root.TryGetProperty("accepted_current", out JsonElement accepted) || (accepted.ValueKind != JsonValueKind.True && accepted.ValueKind != JsonValueKind.False))
                        return false;
                    if (!root.TryGetProperty("history", out JsonElement history) || history.ValueKind != JsonValueKind.Array)
                        return false;

                    List<TermsEntry> entries = new List<TermsEntry>();
                    foreach (JsonElement entry in history.EnumerateArray())
                    {
                        if (entry.ValueKind != JsonValueKind.Object || !TryText(entry, "version", false, out string entryVersion) || !TryText(entry, "via", false, out string via)
                            || !entry.TryGetProperty("accepted", out JsonElement when) || when.ValueKind != JsonValueKind.Number || !when.TryGetInt64(out long seconds) || seconds < 0)
                        {
                            return false;
                        }
                        entries.Add(new TermsEntry(entryVersion, seconds, via));
                    }

                    answer = new TermsAnswer("ok", version, accepted.ValueKind == JsonValueKind.True, entries);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryParseInvites(byte[] body, out InviteListAnswer answer)
        {
            answer = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String)
                        return false;

                    string word = outcome.GetString();
                    if (word == "no_session")
                    {
                        answer = new InviteListAnswer("no_session", false, 0, 0, Array.Empty<InviteEntry>());
                        return true;
                    }

                    if (word != "ok")
                        return false;

                    if (!root.TryGetProperty("allowed", out JsonElement allowed) || (allowed.ValueKind != JsonValueKind.True && allowed.ValueKind != JsonValueKind.False)
                        || !TryWhole(root, "limit", out int limit) || !TryWhole(root, "held", out int held)
                        || !root.TryGetProperty("invites", out JsonElement invites) || invites.ValueKind != JsonValueKind.Array)
                    {
                        return false;
                    }

                    List<InviteEntry> entries = new List<InviteEntry>();
                    foreach (JsonElement entry in invites.EnumerateArray())
                    {
                        // An id goes into a hidden field of a form and a label into the page, escaped: the id is checked for its shape and the state for the contract's list.
                        if (entry.ValueKind != JsonValueKind.Object || !TryText(entry, "id", false, out string id) || !Guid.TryParseExact(id, "D", out _)
                            || !TryText(entry, "label", true, out string label) || !TryText(entry, "state", false, out string state) || Array.IndexOf(InviteStateWords, state) < 0
                            || !TryLong(entry, "created", out long created) || !TryLong(entry, "expires", out long expires) || !TryWhole(entry, "uses", out int uses) || !TryWhole(entry, "max_uses", out int maxUses))
                        {
                            return false;
                        }
                        entries.Add(new InviteEntry(id, label, state, created, expires, uses, maxUses));
                    }

                    answer = new InviteListAnswer("ok", allowed.ValueKind == JsonValueKind.True, limit, held, entries);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryString(JsonElement element, out string text)
        {
            text = element.ValueKind == JsonValueKind.String ? element.GetString() ?? String.Empty : String.Empty;
            return element.ValueKind == JsonValueKind.String;
        }

        private static bool TryLong(JsonElement root, string key, out long number)
        {
            number = 0;
            return root.TryGetProperty(key, out JsonElement element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out number) && number >= 0;
        }

        private static bool TryWhole(JsonElement root, string key, out int number)
        {
            number = 0;
            return root.TryGetProperty(key, out JsonElement element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out number) && number >= 0;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Halcyon.GridPages
{
    /// <summary>One remembered computer as the list gives it: the row's id (a form field, never a secret), the viewer's name as the viewer sent it, and the day it was remembered and last used (seconds since the epoch, 0 for never used).</summary>
    internal sealed record RememberedComputerEntry(string Id, string Viewer, long Created, long LastUsed);

    /// <summary>
    /// What <c>account/two-factor</c> says about the resident (<c>status</c> and, for an account that has it on, <c>computers</c>): <c>ok</c> with the state (<c>off</c>, <c>pending</c> or <c>on</c>), the recovery codes left (and, when there are some, the number no key can check any more) and the
    /// computers; <c>absent</c> when the user server has no such route (it is not on that grid); <c>no_session</c>; or <c>unavailable</c>.
    /// </summary>
    internal sealed record TwoFactorStatusAnswer(string Outcome, string State, int RecoveryCodesLeft, IReadOnlyList<RememberedComputerEntry> Computers, int RecoveryCodesLost = 0)
    {
        public static readonly TwoFactorStatusAnswer Absent = new TwoFactorStatusAnswer("absent", "off", 0, Array.Empty<RememberedComputerEntry>());

        public static readonly TwoFactorStatusAnswer Unavailable = new TwoFactorStatusAnswer("unavailable", "off", 0, Array.Empty<RememberedComputerEntry>());
    }

    /// <summary>
    /// What a call that changes something about two-factor login answered: a word from the contract's list (<see cref="AccountServiceClient.TwoFactorOutcomes"/>), <c>absent</c> for a grid whose user server has no such route, or
    /// <c>unavailable</c> for any failure to get a usable answer. <see cref="Secret"/> is set for a <c>begin</c> that was answered <c>ok</c> and <see cref="RecoveryCodes"/> for the calls that make them, and only then;
    /// <see cref="RetryAfter"/> (seconds) for <c>locked</c>.
    /// </summary>
    internal sealed record TwoFactorAnswer(string Outcome, string Secret, IReadOnlyList<string> RecoveryCodes, int RetryAfter)
    {
        public static readonly TwoFactorAnswer Absent = new TwoFactorAnswer("absent", String.Empty, Array.Empty<string>(), 0);

        public static readonly TwoFactorAnswer Unavailable = new TwoFactorAnswer("unavailable", String.Empty, Array.Empty<string>(), 0);
    }

    /// <summary>What an <c>ok</c> answer of a change must carry for the page to be able to show the result.</summary>
    internal enum TwoFactorExpects
    {
        Nothing,
        Secret,
        RecoveryCodes,
    }

    /// <summary>
    /// The calls of the two-factor part of the account page (ADR 0051 decisions 11 and 12, brief 123 item C5 stage 3). Every one carries the browser's session value and no account; a call that changes something carries the
    /// visitor's address, and the password and code the resident typed. A key or a recovery code the service answers with is checked for its shape before the page prints it, and is never logged. The route exists only on a user
    /// server with <c>[TwoFactor] enabled</c>: its <c>404</c> is "absent", not a failure, and the pages then show nothing of two-factor login.
    /// </summary>
    internal sealed partial class AccountServiceClient
    {
        public const string TwoFactorPath = "/account-service/v1/account/two-factor";

        /// <summary>The words a two-factor call may be answered with; any other word is no answer.</summary>
        public static readonly string[] TwoFactorOutcomes =
        {
            "ok", "no_session", "bad_password", "bad_code", "locked", "already_on", "not_pending", "not_on", "not_found",
            // The user server could not read the account's key or its counters: nothing changed.
            "unavailable",
        };

        private static readonly string[] TwoFactorStates = { "off", "pending", "on" };

        /// <summary>The most computers a list is read to: the user server keeps ten.</summary>
        private const int MostComputers = 50;

        /// <summary>The state of the resident's two-factor login and, when it is on, the remembered computers.</summary>
        public async Task<TwoFactorStatusAnswer> TwoFactorStatusAsync(string session, CancellationToken cancel)
        {
            if (!Configured)
                return TwoFactorStatusAnswer.Unavailable;

            (byte[] body, string failure) = await CallAsync(TwoFactorPath, JsonSerializer.Serialize(new Dictionary<string, string> { ["action"] = "status", ["session"] = session ?? String.Empty }), cancel).ConfigureAwait(false);
            if (body == null && failure == "status 404")
                return TwoFactorStatusAnswer.Absent;
            if (body != null)
            {
                if (TryParseTwoFactorStatus(body, out TwoFactorStatusAnswer status))
                {
                    if (status.Outcome != "ok" || status.State != "on")
                        return status;

                    (byte[] listBody, string listFailure) = await CallAsync(TwoFactorPath, JsonSerializer.Serialize(new Dictionary<string, string> { ["action"] = "computers", ["session"] = session ?? String.Empty }), cancel).ConfigureAwait(false);
                    if (listBody != null && TryParseComputers(listBody, out IReadOnlyList<RememberedComputerEntry> computers))
                        return status with { Computers = computers };
                    failure = listFailure ?? "answer not understood";
                }
                else
                {
                    failure = "answer not understood";
                }
            }

            Report(failure, "the account page leaves out two-factor login");
            return TwoFactorStatusAnswer.Unavailable;
        }

        /// <summary>Begins two-factor login (<c>begin</c>): the password asked again; the key is in the answer, this once.</summary>
        public Task<TwoFactorAnswer> TwoFactorBeginAsync(string session, string address, string password, CancellationToken cancel)
        {
            return TwoFactorChangeAsync("begin", session, address, password, null, null, TwoFactorExpects.Secret, cancel);
        }

        /// <summary>Confirms it with a code of the new key (<c>confirm</c>): no password, because nothing is on until a code from the key is proved; the recovery codes are in the answer, this once.</summary>
        public Task<TwoFactorAnswer> TwoFactorConfirmAsync(string session, string address, string code, CancellationToken cancel)
        {
            return TwoFactorChangeAsync("confirm", session, address, null, code, null, TwoFactorExpects.RecoveryCodes, cancel);
        }

        /// <summary>Turns it off (<c>turn_off</c>): the password and a code (or a recovery code).</summary>
        public Task<TwoFactorAnswer> TwoFactorTurnOffAsync(string session, string address, string password, string code, CancellationToken cancel)
        {
            return TwoFactorChangeAsync("turn_off", session, address, password, code, null, TwoFactorExpects.Nothing, cancel);
        }

        /// <summary>Makes new recovery codes (<c>new_recovery_codes</c>): the password and a code; the new codes replace all the old and are in the answer, this once.</summary>
        public Task<TwoFactorAnswer> TwoFactorNewRecoveryCodesAsync(string session, string address, string password, string code, CancellationToken cancel)
        {
            return TwoFactorChangeAsync("new_recovery_codes", session, address, password, code, null, TwoFactorExpects.RecoveryCodes, cancel);
        }

        /// <summary>Forgets one remembered computer (<c>forget</c>), by its id: the password.</summary>
        public Task<TwoFactorAnswer> TwoFactorForgetAsync(string session, string address, string password, string id, CancellationToken cancel)
        {
            return TwoFactorChangeAsync("forget", session, address, password, null, id, TwoFactorExpects.Nothing, cancel);
        }

        /// <summary>Forgets every remembered computer (<c>forget_all</c>): the password.</summary>
        public Task<TwoFactorAnswer> TwoFactorForgetAllAsync(string session, string address, string password, CancellationToken cancel)
        {
            return TwoFactorChangeAsync("forget_all", session, address, password, null, null, TwoFactorExpects.Nothing, cancel);
        }

        private async Task<TwoFactorAnswer> TwoFactorChangeAsync(string action, string session, string address, string password, string code, string id, TwoFactorExpects expects, CancellationToken cancel)
        {
            if (!Configured)
                return TwoFactorAnswer.Unavailable;

            Dictionary<string, object> fields = new Dictionary<string, object> { ["action"] = action, ["session"] = session ?? String.Empty, ["address"] = address ?? String.Empty };
            if (password != null)
                fields["password"] = password;
            if (code != null)
                fields["code"] = code;
            if (id != null)
                fields["id"] = id;

            // A change that was made is never retried: the call is made once.
            (byte[] body, string failure) = await CallAsync(TwoFactorPath, JsonSerializer.Serialize(fields), cancel).ConfigureAwait(false);
            if (body == null && failure == "status 404")
                return TwoFactorAnswer.Absent;
            if (body != null)
            {
                if (TryParseTwoFactorChange(body, expects, out TwoFactorAnswer answer))
                    return answer;
                failure = "answer not understood";
            }

            Report(failure, "a change to two-factor login could not be made");
            return TwoFactorAnswer.Unavailable;
        }

        private static bool TryParseTwoFactorChange(byte[] body, TwoFactorExpects expects, out TwoFactorAnswer answer)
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
                    if (Array.IndexOf(TwoFactorOutcomes, word) < 0)
                        return false;

                    string secret = String.Empty;
                    List<string> codes = new List<string>();
                    int retry = 0;
                    if (word == "ok" && expects == TwoFactorExpects.Secret)
                    {
                        // The key goes into the page: only text that is a key is printed.
                        if (!root.TryGetProperty("secret", out JsonElement secretElement) || secretElement.ValueKind != JsonValueKind.String || !TwoFactorPages.IsBase32(secretElement.GetString()))
                            return false;
                        secret = secretElement.GetString();
                    }
                    else if (word == "ok" && expects == TwoFactorExpects.RecoveryCodes)
                    {
                        if (!root.TryGetProperty("recovery_codes", out JsonElement list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() < 1 || list.GetArrayLength() > 20)
                            return false;
                        foreach (JsonElement item in list.EnumerateArray())
                        {
                            // The user server sends each code in four groups joined by dashes (XXXX-XXXX-XXXX-XXXX); the page groups it itself, so only the sixteen characters are kept.
                            string code = item.ValueKind == JsonValueKind.String ? TwoFactorPages.WithoutGrouping(item.GetString()) : null;
                            if (!TwoFactorPages.IsRecoveryCode(code))
                                return false;
                            codes.Add(code);
                        }
                    }
                    else if (word == "locked")
                    {
                        // The wait is the service's, bounded: a day is the longest a lock lasts.
                        retry = root.TryGetProperty("retry_after", out JsonElement after) && after.ValueKind == JsonValueKind.Number && after.TryGetInt32(out int seconds) && seconds >= 1 && seconds <= 7 * 86400 ? seconds : 900;
                    }

                    answer = new TwoFactorAnswer(word, secret, codes, retry);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryParseTwoFactorStatus(byte[] body, out TwoFactorStatusAnswer answer)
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
                        answer = new TwoFactorStatusAnswer("no_session", "off", 0, Array.Empty<RememberedComputerEntry>());
                        return true;
                    }

                    if (word != "ok" || !root.TryGetProperty("state", out JsonElement state) || state.ValueKind != JsonValueKind.String || Array.IndexOf(TwoFactorStates, state.GetString()) < 0
                        || !TryWhole(root, "recovery_codes_left", out int left))
                    {
                        return false;
                    }

                    int lost = 0;
                    if (root.TryGetProperty("recovery_codes_lost", out JsonElement lostElement) && !TryWhole(root, "recovery_codes_lost", out lost))
                        return false;

                    answer = new TwoFactorStatusAnswer("ok", state.GetString(), left, Array.Empty<RememberedComputerEntry>(), lost);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool TryParseComputers(byte[] body, out IReadOnlyList<RememberedComputerEntry> computers)
        {
            computers = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8 }))
                {
                    JsonElement root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("outcome", out JsonElement outcome) || outcome.ValueKind != JsonValueKind.String || outcome.GetString() != "ok"
                        || !root.TryGetProperty("computers", out JsonElement list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MostComputers)
                    {
                        return false;
                    }

                    List<RememberedComputerEntry> entries = new List<RememberedComputerEntry>();
                    foreach (JsonElement entry in list.EnumerateArray())
                    {
                        // The id goes into a hidden field of a form and the viewer's name into the page, escaped: the id is checked for its shape.
                        if (entry.ValueKind != JsonValueKind.Object || !TryText(entry, "id", false, out string id) || !Guid.TryParseExact(id, "D", out _)
                            || !TryText(entry, "viewer", true, out string viewer) || !TryLong(entry, "created", out long created) || !TryLong(entry, "last_used", out long used))
                        {
                            return false;
                        }
                        entries.Add(new RememberedComputerEntry(id, viewer, created, used));
                    }

                    computers = entries;
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}

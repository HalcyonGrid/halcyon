using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using log4net;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>signup/create</c> of the account service (ADR 0051 decisions 3, 4 and 7, brief 123 item C1 stage 2): a resident makes an account from the form the grid pages serve. The account is made by the one function that makes
    /// an account (<see cref="AccountCreation.CreateForSignUp"/>), which gives sign-up no way to ask for the override of a reserved name, to set an email address or a start region.
    /// <list type="bullet">
    /// <item>It works only while <c>open</c> is one of the modes in force (<see cref="SignUpModesSetting"/>, read at each call so that a change through the admin API holds at once on every copy within the cache life). With
    /// no other way in this stage, any other set of modes answers <c>closed</c>, and nothing is counted: nothing was attempted.</item>
    /// <item><b>The throttles</b> (decision 7) are counted in <see cref="IThrottleCounters"/>: the shared store when the grid has one, this process's memory when it has not, under the <c>throttle</c> namespace. They are checked
    /// <b>before</b> a hash is paid for. Every post counts toward the address's hour (<see cref="SignUpSettings.PostsPerAddressPerHour"/>, key <c>signup:post:&lt;address&gt;</c>), so a flood of failures is limited as much as a flood of
    /// successes; the accounts made count toward the address's day (<c>signup:acct:&lt;address&gt;</c>) and the grid's hour (<c>signup:grid</c>), and only an account made counts, so a mistyped name never uses up a day. The address
    /// is the one the grid pages sent (the browser's, which they took from a trusted proxy's header or the connection): an IPv4 address whole, an IPv6 one by its first 64 bits (<see cref="LoginThrottle.AddressPart"/>); none or an
    /// unreadable one is the one address <c>unknown</c>, which every such call shares. A count past a limit is <c>busy</c>. Counters that cannot answer are <c>busy</c> too: an unauthenticated form never makes an account it could
    /// not count. The accounts' counters are read before and raised after, so a burst can pass them by as many accounts as the login gate has slots (the posts' counter is atomic).</item>
    /// <item>The answer carries a class from a fixed list and never a cause: <c>created</c>, <c>closed</c>, <c>busy</c>, <c>name_unavailable</c> (a name in use, a look-alike and a reserved name alike), <c>bad_first_name</c>,
    /// <c>bad_last_name</c>, <c>bad_password</c>, <c>bad_request</c> and <c>error</c>. A refusal that was decided (every class but the last two) is <c>200</c>: the call worked.</item>
    /// <item>Nothing a stranger typed is logged or counted as an attribute: not a name, not a password, not an address. The log has the id of an account made and the type of a failure.</item>
    /// </list>
    /// </summary>
    public sealed class SignUpService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const string PostKeyPrefix = "signup:post:";
        public const string AccountKeyPrefix = "signup:acct:";
        public const string GridKey = "signup:grid";
        public const string WrongCodeKeyPrefix = "signup:code:";

        public static readonly TimeSpan PostWindow = TimeSpan.FromHours(1);
        public static readonly TimeSpan AccountAddressWindow = TimeSpan.FromHours(24);
        public static readonly TimeSpan AccountGridWindow = TimeSpan.FromHours(1);
        public static readonly TimeSpan WrongCodeWindow = TimeSpan.FromHours(1);

        private static readonly TimeSpan CounterReportEvery = TimeSpan.FromMinutes(1);

        private readonly UserProfileManager m_users;
        private readonly SignUpModesSetting m_modes;
        private readonly SignUpSettings m_settings;
        private readonly IThrottleCounters m_counters;
        private readonly LoginGate m_gate;
        private readonly SignUpInviteStore m_invites;
        private readonly SignUpApplicationStore m_applications;
        private readonly AccountTerms m_terms;
        private long m_lastCounterReport = Environment.TickCount64 - (long)CounterReportEvery.TotalMilliseconds;

        public SignUpService(UserProfileManager users, SignUpModesSetting modes, SignUpSettings settings, IThrottleCounters counters, LoginGate gate, SignUpInviteStore invites = null, SignUpApplicationStore applications = null, AccountTerms terms = null)
        {
            m_users = users ?? throw new ArgumentNullException(nameof(users));
            m_modes = modes ?? throw new ArgumentNullException(nameof(modes));
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_counters = counters ?? throw new ArgumentNullException(nameof(counters));
            m_gate = gate ?? throw new ArgumentNullException(nameof(gate));
            m_invites = invites;
            m_applications = applications;
            m_terms = terms;
        }

        /// <summary>The route <c>signup/create</c>: the call is synchronous, as the user server's handlers are; the counters are awaited here.</summary>
        public AccountServiceAnswer Create(JsonElement? body)
        {
            AccountServiceAnswer answer = CreateAsync(body).GetAwaiter().GetResult();
            LoginMetrics.RecordSignUp(answer.Outcome == "bad_first_name" || answer.Outcome == "bad_last_name" ? "bad_name" : answer.Outcome);
            return answer;
        }

        private async Task<AccountServiceAnswer> CreateAsync(JsonElement? body)
        {
            if (!ReadFields(body, out string first, out string last, out string password, out string addressText, out string code) || !ReadAgreement(body, out bool agreed))
                return new AccountServiceAnswer(400, "bad_request", null);

            // With open in force no one else's word is needed. Without it, a valid invitation code is the way in (ADR 0051 decision 4.1): with no code, or with no table of codes, the form is not an attempt. With
            // approval alone the code must be an approved application's (decision 6.3): an operator said yes to that one name, and an ordinary invitation code says nothing of it. With invite as well, either works.
            IReadOnlyList<string> modes = m_modes.Current;
            bool open = modes.Contains(SignUpModes.Open);
            bool approval = m_invites != null && m_applications != null && modes.Contains(SignUpModes.Approval);
            bool ordinary = m_invites != null && modes.Contains(SignUpModes.Invite);
            bool inviteMode = ordinary || approval;
            bool codeGiven = !String.IsNullOrWhiteSpace(code);
            if (!open && !(inviteMode && codeGiven))
                return Decided("closed");
            bool codeIsTheGate = !open;

            IPAddress address = IPAddress.TryParse(addressText, out IPAddress parsed) ? parsed : null;
            string part = LoginThrottle.AddressPart(address);

            try
            {
                (long count, _) = await m_counters.IncrementAsync(PostKeyPrefix + part, PostWindow).ConfigureAwait(false);
                if (count > m_settings.PostsPerAddressPerHour)
                    return Decided("busy");
                if (await m_counters.GetAsync(AccountKeyPrefix + part).ConfigureAwait(false) >= m_settings.AccountsPerAddressPerDay)
                    return Decided("busy");
                if (await m_counters.GetAsync(GridKey).ConfigureAwait(false) >= m_settings.AccountsPerHour)
                    return Decided("busy");

                // The wrong-code limit is read before the table is: a guesser is refused without a query (ADR 0051 decision 7).
                if (codeIsTheGate && await m_counters.GetAsync(WrongCodeKeyPrefix + part).ConfigureAwait(false) >= m_settings.WrongCodesPerAddressPerHour)
                    return Decided("busy");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                ReportCounters(e);
                return Decided("busy");
            }

            // The rules that cost nothing come before a use is taken (review L8): a post they refuse spends no use, reads no table, and counts no wrong code. They say nothing a stranger could not learn from the form's own
            // rules; whether the name is free is asked later, because that answer is for a holder of a valid code.
            AccountCreationResult form = AccountCreation.CheckFormForSignUp(first, last, password);
            if (form.Outcome != AccountCreationOutcome.Created)
                return FormRefusal(form.Outcome);

            // The terms box (ADR 0051 decision 8.3): with sign-up asking for the terms, no account is made without it, and nothing is paid for or taken before this is known: no hash, no use of a code.
            bool askTerms = m_terms != null && m_terms.AtSignUp && m_terms.Version != null;
            if (askTerms && !agreed)
                return Decided("terms_required");

            Guid? invite = null;
            if (inviteMode && codeGiven)
            {
                bool failed = false;
                try
                {
                    invite = TakeTheUse(code, first, last, !ordinary);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    // The type only: a message may quote a statement.
                    m_log.ErrorFormat("[SIGN-UP]: The table of invitation codes could not be used ({0}); sign-up by code is unavailable until it can.", e.GetType().Name);
                    failed = true;
                }

                if (failed)
                    return new AccountServiceAnswer(500, "error", null);
                if (invite == null && codeIsTheGate)
                {
                    await CountTheWrongCodeAsync(part).ConfigureAwait(false);
                    return Decided("bad_code");
                }
            }

            AccountCreationResult made = AccountCreation.CreateForSignUp(m_users, first, last, password, m_gate, address);
            if (invite != null)
            {
                if (made.Outcome == AccountCreationOutcome.Created)
                {
                    RecordTheUse(invite.Value, made.Id.Guid);
                    EndTheApplication(invite.Value);
                }
                else if ((made.Outcome == AccountCreationOutcome.NameInUse || made.Outcome == AccountCreationOutcome.NameUnavailable) && EndTheApplication(invite.Value))
                {
                    // The name was taken after an operator said yes to it: that yes is spent, and the code is not given back.
                }
                else if (made.Outcome == AccountCreationOutcome.Failed && made.AccountMayExist)
                {
                    // The account's row may be there: the use stays taken, so that a single-use code cannot make a second account (review L8). An operator can see the use and the account.
                }
                else
                {
                    // No account row was made: the use goes back.
                    GiveTheUseBack(invite.Value);
                }
            }

            switch (made.Outcome)
            {
                case AccountCreationOutcome.Created:
                    await CountTheAccountAsync(part).ConfigureAwait(false);
                    m_log.InfoFormat("[SIGN-UP]: An account was made by sign-up ({0}{1}).", made.Id, made.InventoryCreated ? String.Empty : ", its inventory is pending");
                    if (askTerms)
                        RecordTheAcceptance(made.Id.Guid);
                    return new AccountServiceAnswer(200, "created", new Dictionary<string, object>
                    {
                        ["first"] = made.FirstName,
                        ["last"] = made.LastName,
                        ["name"] = String.Equals(made.LastName, AccountRules.SingleNameLastName, StringComparison.Ordinal) ? made.FirstName : made.FirstName + " " + made.LastName,
                    });
                case AccountCreationOutcome.BadFirstName:
                    return Decided("bad_first_name");
                case AccountCreationOutcome.BadLastName:
                    return Decided("bad_last_name");
                case AccountCreationOutcome.BadPassword:
                    return Decided("bad_password");
                case AccountCreationOutcome.NameInUse:
                case AccountCreationOutcome.NameUnavailable:
                    return Decided("name_unavailable");
                case AccountCreationOutcome.Busy:
                    return Decided("busy");
                default:
                    return new AccountServiceAnswer(500, "error", null);
            }
        }

        /// <summary>
        /// Records the acceptance that came with the account (<see cref="TermsRules.ViaSignUp"/>). The account exists, so a store that cannot take the row does not unmake it: the log has the id and the type of the failure,
        /// and where the terms are also asked at login the account is asked once more at its first login.
        /// </summary>
        private void RecordTheAcceptance(Guid account)
        {
            try
            {
                m_terms.Record(account, TermsRules.ViaSignUp);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[SIGN-UP]: The acceptance of the terms of the account {0} could not be recorded ({1}).", account, e.GetType().Name);
            }
        }

        /// <summary>
        /// Takes one use of the code, in one conditional statement of the store, or null for any code that cannot be used: one that cannot be a code, one nobody made, one used up, expired or revoked, and one for another name,
        /// all alike. The name is compared as an account would be stored (composed, a first name alone being the placeholder last name).
        /// </summary>
        private Guid? TakeTheUse(string typed, string first, string last, bool applicationOnly)
        {
            if (!InviteCodes.TryNormalise(typed, out string normalised))
                return null;

            // With approval alone only an approved application's code is one (it has to be waiting no longer, and not to have lapsed: a read ignores a lapsed row).
            if (applicationOnly)
            {
                ApplicationRow application = m_applications.FindByCodeHash(InviteCodes.Hash(normalised));
                if (application == null || application.State != ApplicationState.Approved)
                    return null;
            }

            string forFirst = AccountRules.NormalizeName(first) ?? String.Empty;
            string typedLast = AccountRules.NormalizeName(last);
            string forLast = typedLast == null && !String.IsNullOrEmpty(last) ? String.Empty : AccountRules.StoredLastName(typedLast);
            return m_invites.TryUse(InviteCodes.Hash(normalised), forFirst, forLast);
        }

        /// <summary>Deletes the application whose code was used, if the code was one: an application is deleted when it is finished, or when its name is lost. True when there was one. Never throws: the account exists or is refused as it was.</summary>
        private bool EndTheApplication(Guid invite)
        {
            if (m_applications == null)
                return false;

            try
            {
                return m_applications.Delete(invite);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[SIGN-UP]: The application of code {0} could not be deleted ({1}); the sweep removes it when it lapses.", invite, e.GetType().Name);
                return false;
            }
        }

        private void RecordTheUse(Guid invite, Guid user)
        {
            try
            {
                m_invites.RecordUse(invite, user);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[SIGN-UP]: The use of invitation code {0} by account {1} could not be recorded ({2}); the account exists.", invite, user, e.GetType().Name);
            }
        }

        private void GiveTheUseBack(Guid invite)
        {
            try
            {
                m_invites.GiveBack(invite);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[SIGN-UP]: A use of invitation code {0} could not be given back ({1}); the code shows one use more than it made.", invite, e.GetType().Name);
            }
        }

        private async Task CountTheWrongCodeAsync(string part)
        {
            try
            {
                await m_counters.IncrementAsync(WrongCodeKeyPrefix + part, WrongCodeWindow).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                ReportCounters(e);
            }
        }

        private async Task CountTheAccountAsync(string part)
        {
            try
            {
                await m_counters.IncrementAsync(AccountKeyPrefix + part, AccountAddressWindow).ConfigureAwait(false);
                await m_counters.IncrementAsync(GridKey, AccountGridWindow).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The account exists; the next call's counters say what they can.
                ReportCounters(e);
            }
        }

        private void ReportCounters(Exception e)
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastCounterReport);
            if (now - last >= CounterReportEvery.TotalMilliseconds && Interlocked.CompareExchange(ref m_lastCounterReport, now, last) == last)
                m_log.WarnFormat("[SIGN-UP]: The sign-up counters could not be used ({0}); sign-up answers busy until they can. With a shared store, check that it is reachable and that the user server's store user may use the throttle keys.", e.GetType().Name);
        }

        private static AccountServiceAnswer Decided(string outcome)
        {
            return new AccountServiceAnswer(200, outcome, null);
        }

        /// <summary>The class a refusal of the form's rules is answered with (the same words the creation answers with).</summary>
        private static AccountServiceAnswer FormRefusal(AccountCreationOutcome outcome)
        {
            switch (outcome)
            {
                case AccountCreationOutcome.BadFirstName: return Decided("bad_first_name");
                case AccountCreationOutcome.BadLastName: return Decided("bad_last_name");
                default: return Decided("bad_password");
            }
        }

        /// <summary>
        /// The body's fields: each a string or absent (null counts as absent). Anything else is not a call this contract makes. A name or a password that is absent is the empty one, which the account function refuses by
        /// its class; nothing here repeats a value.
        /// </summary>
        private static bool ReadFields(JsonElement? body, out string first, out string last, out string password, out string address, out string code)
        {
            first = last = password = address = code = String.Empty;
            if (body == null)
                return true;

            JsonElement root = body.Value;
            return TryString(root, "first", out first) && TryString(root, "last", out last) && TryString(root, "password", out password) && TryString(root, "address", out address) && TryString(root, "code", out code);
        }

        /// <summary><c>agree_to_terms</c>: a JSON <c>true</c> or <c>false</c> or absent (false). Anything else is not a call this contract makes.</summary>
        private static bool ReadAgreement(JsonElement? body, out bool agreed)
        {
            agreed = false;
            if (body == null || !body.Value.TryGetProperty("agree_to_terms", out JsonElement element) || element.ValueKind == JsonValueKind.Null)
                return true;
            if (element.ValueKind != JsonValueKind.True && element.ValueKind != JsonValueKind.False)
                return false;
            agreed = element.GetBoolean();
            return true;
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

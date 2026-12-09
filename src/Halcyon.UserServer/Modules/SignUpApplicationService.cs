using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Names;
using Halcyon.Security;
using log4net;

namespace Halcyon.Grid.UserServer.Modules
{
    /// <summary>
    /// <c>signup/apply</c> and <c>signup/status</c> of the account service (ADR 0051 decision 6, brief 123 item C1 stage 4): the approval queue. Both work only while <c>approval</c> is one of the modes in force; without it the
    /// answer is <c>closed</c> and nothing is counted.
    /// <list type="bullet">
    /// <item><b>Applying</b> stores a name, a note and the hash of a code (<see cref="SignUpApplicationStore"/>): no password, no address, and no account (the <c>users</c> table is not touched). The name is checked at once by the
    /// rules of an account (<see cref="AccountCreation.CheckNameForSignUp"/>, which gives no way to the override of a reserved name), and two live applications cannot hold a name or a look-alike. The answer is <c>applied</c> with
    /// the code (shown once, never stored), <c>full</c> when the queue is at its cap, one of the name classes of <c>signup/create</c>, <c>busy</c> or <c>error</c>. Every post counts toward the address's hour (the key of
    /// <c>signup/create</c>); a stored application counts toward the address's day (<c>signup:apply:&lt;address&gt;</c>).</item>
    /// <item><b>Status</b> takes the code and says <c>waiting</c>, <c>approved</c> (with the name) or <c>not_approved</c>, which is one class, one body, for a rejected, a lapsed, a withdrawn and an unknown code. A code that is
    /// not waiting or approved counts as a wrong code of the address (the key of <c>signup/create</c>), checked before the table is read.</item>
    /// <item>Nothing a stranger typed is logged: not a name, a note, a code or an address. The log has the type of a failure.</item>
    /// </list>
    /// </summary>
    public sealed class SignUpApplicationService
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public const string ApplyKeyPrefix = "signup:apply:";

        /// <summary>The counter of applications stored on the whole grid in an hour (review M1; <c>[SignUp] applications_per_hour</c>), the counterpart of <see cref="SignUpService.GridKey"/>.</summary>
        public const string ApplyGridKey = "signup:apply-grid";

        public static readonly TimeSpan ApplyGridWindow = TimeSpan.FromHours(1);

        /// <summary>The note's bound, in characters (ADR 0051 decision 6.1).</summary>
        public const int NoteLimit = 500;

        public static readonly TimeSpan ApplyAddressWindow = TimeSpan.FromHours(24);

        private static readonly TimeSpan CounterReportEvery = TimeSpan.FromMinutes(1);

        private readonly UserProfileManager m_users;
        private readonly SignUpModesSetting m_modes;
        private readonly SignUpSettings m_settings;
        private readonly IThrottleCounters m_counters;
        private readonly SignUpApplicationStore m_applications;
        private readonly SignUpInviteStore m_invites;
        private long m_lastCounterReport = Environment.TickCount64 - (long)CounterReportEvery.TotalMilliseconds;

        public SignUpApplicationService(UserProfileManager users, SignUpModesSetting modes, SignUpSettings settings, IThrottleCounters counters, SignUpApplicationStore applications, SignUpInviteStore invites)
        {
            m_users = users ?? throw new ArgumentNullException(nameof(users));
            m_modes = modes ?? throw new ArgumentNullException(nameof(modes));
            m_settings = settings ?? throw new ArgumentNullException(nameof(settings));
            m_counters = counters ?? throw new ArgumentNullException(nameof(counters));
            m_applications = applications ?? throw new ArgumentNullException(nameof(applications));
            m_invites = invites ?? throw new ArgumentNullException(nameof(invites));
        }

        /// <summary>The route <c>signup/apply</c>.</summary>
        public AccountServiceAnswer Apply(JsonElement? body)
        {
            AccountServiceAnswer answer = ApplyAsync(body).GetAwaiter().GetResult();
            LoginMetrics.RecordApplication(answer.Outcome == "bad_first_name" || answer.Outcome == "bad_last_name" ? "bad_name" : answer.Outcome);
            return answer;
        }

        /// <summary>The route <c>signup/status</c>.</summary>
        public AccountServiceAnswer Status(JsonElement? body)
        {
            AccountServiceAnswer answer = StatusAsync(body).GetAwaiter().GetResult();
            LoginMetrics.RecordApplication(answer.Outcome);
            return answer;
        }

        private async Task<AccountServiceAnswer> ApplyAsync(JsonElement? body)
        {
            if (!ReadFields(body, out string first, out string last, out string note, out string addressText, out _))
                return new AccountServiceAnswer(400, "bad_request", null);
            if (!m_modes.Current.Contains(SignUpModes.Approval))
                return Decided("closed");

            IPAddress address = IPAddress.TryParse(addressText, out IPAddress parsed) ? parsed : null;
            string part = LoginThrottle.AddressPart(address);

            try
            {
                (long count, _) = await m_counters.IncrementAsync(SignUpService.PostKeyPrefix + part, SignUpService.PostWindow).ConfigureAwait(false);
                if (count > m_settings.PostsPerAddressPerHour)
                    return Decided("busy");
                if (await m_counters.GetAsync(ApplyKeyPrefix + part).ConfigureAwait(false) >= m_settings.ApplicationsPerAddressPerDay)
                    return Decided("busy");
                // The whole grid's hour, before the name is checked or anything is read or written: many addresses (an IPv6 /56 is 256 of the /64s the counters use) cannot fill the queue faster than this.
                if (await m_counters.GetAsync(ApplyGridKey).ConfigureAwait(false) >= m_settings.ApplicationsPerHour)
                    return Decided("busy");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                ReportCounters(e);
                return Decided("busy");
            }

            AccountCreationResult checkedName = AccountCreation.CheckNameForSignUp(m_users, first, last);
            switch (checkedName.Outcome)
            {
                case AccountCreationOutcome.Created:
                    break;
                case AccountCreationOutcome.BadFirstName:
                    return Decided("bad_first_name");
                case AccountCreationOutcome.BadLastName:
                    return Decided("bad_last_name");
                case AccountCreationOutcome.NameInUse:
                case AccountCreationOutcome.NameUnavailable:
                    return Decided("name_unavailable");
                default:
                    return new AccountServiceAnswer(500, "error", null);
            }

            string code = InviteCodes.Generate();
            InviteCodes.TryNormalise(code, out string normalised);
            string[] keys = ConfusableSkeleton.Keys(AccountRules.CanonicalUserName(checkedName.FirstName, checkedName.LastName)).Select(MySQLNameStore.HashOf).ToArray();
            string storedNote = m_settings.AskNote ? TextLimits.TruncateCodePoints(note ?? String.Empty, NoteLimit) : String.Empty;
            NewApplication application = new NewApplication(Guid.NewGuid(), InviteCodes.Hash(normalised), checkedName.FirstName, checkedName.LastName, keys[0], keys[keys.Length - 1], storedNote, m_settings.ApplicationDays * 86400L);

            ApplicationApplyResult stored;
            try
            {
                stored = m_applications.Apply(application, m_settings.ApplicationsPendingMax);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: a message may quote a statement, and a statement may hold a name or a note.
                m_log.ErrorFormat("[SIGN-UP]: The table of applications could not be used ({0}); applying is unavailable until it can.", e.GetType().Name);
                return new AccountServiceAnswer(500, "error", null);
            }

            switch (stored)
            {
                case ApplicationApplyResult.Stored:
                    await CountTheApplicationAsync(part).ConfigureAwait(false);
                    m_log.InfoFormat("[SIGN-UP]: An application was stored ({0}).", application.Id);
                    return new AccountServiceAnswer(200, "applied", new Dictionary<string, object>
                    {
                        ["code"] = code,
                        ["days"] = m_settings.ApplicationDays,
                    });
                case ApplicationApplyResult.NameHeld:
                    return Decided("name_unavailable");
                default:
                    return Decided("full");
            }
        }

        private async Task<AccountServiceAnswer> StatusAsync(JsonElement? body)
        {
            if (!ReadFields(body, out _, out _, out _, out string addressText, out string typed))
                return new AccountServiceAnswer(400, "bad_request", null);
            if (!m_modes.Current.Contains(SignUpModes.Approval))
                return Decided("closed");

            IPAddress address = IPAddress.TryParse(addressText, out IPAddress parsed) ? parsed : null;
            string part = LoginThrottle.AddressPart(address);

            try
            {
                // The wrong-code limit comes before the table is read: a guesser is refused without a query (ADR 0051 decision 7).
                if (await m_counters.GetAsync(SignUpService.WrongCodeKeyPrefix + part).ConfigureAwait(false) >= m_settings.WrongCodesPerAddressPerHour)
                    return Decided("busy");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                ReportCounters(e);
                return Decided("busy");
            }

            ApplicationRow row = null;
            InviteRow invite = null;
            if (InviteCodes.TryNormalise(typed, out string normalised))
            {
                try
                {
                    row = m_applications.FindByCodeHash(InviteCodes.Hash(normalised));
                    if (row != null && row.State == ApplicationState.Approved)
                        invite = m_invites.Find(row.Id);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    m_log.ErrorFormat("[SIGN-UP]: The table of applications could not be used ({0}); asking after an application is unavailable until it can.", e.GetType().Name);
                    return new AccountServiceAnswer(500, "error", null);
                }
            }

            if (row != null && row.State == ApplicationState.Waiting)
                return Decided("waiting");
            if (row != null && row.State == ApplicationState.Approved && invite != null && InviteStates.CanBeUsed(invite.State))
            {
                string name = String.Equals(row.LastName, AccountRules.SingleNameLastName, StringComparison.Ordinal) ? row.FirstName : row.FirstName + " " + row.LastName;
                return new AccountServiceAnswer(200, "approved", new Dictionary<string, object>
                {
                    ["first"] = row.FirstName,
                    ["last"] = String.Equals(row.LastName, AccountRules.SingleNameLastName, StringComparison.Ordinal) ? String.Empty : row.LastName,
                    ["name"] = name,
                });
            }

            // Rejected, lapsed, withdrawn and unknown are one answer; each is a wrong code of this address.
            try
            {
                await m_counters.IncrementAsync(SignUpService.WrongCodeKeyPrefix + part, SignUpService.WrongCodeWindow).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                ReportCounters(e);
            }

            return Decided("not_approved");
        }

        private async Task CountTheApplicationAsync(string part)
        {
            try
            {
                await m_counters.IncrementAsync(ApplyKeyPrefix + part, ApplyAddressWindow).ConfigureAwait(false);
                await m_counters.IncrementAsync(ApplyGridKey, ApplyGridWindow).ConfigureAwait(false);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The application is stored; the next call's counters say what they can.
                ReportCounters(e);
            }
        }

        private void ReportCounters(Exception e)
        {
            long now = Environment.TickCount64;
            long last = Interlocked.Read(ref m_lastCounterReport);
            if (now - last >= CounterReportEvery.TotalMilliseconds && Interlocked.CompareExchange(ref m_lastCounterReport, now, last) == last)
                m_log.WarnFormat("[SIGN-UP]: The sign-up counters could not be used ({0}); applying answers busy until they can. With a shared store, check that it is reachable and that the user server's store user may use the throttle keys.", e.GetType().Name);
        }

        private static AccountServiceAnswer Decided(string outcome)
        {
            return new AccountServiceAnswer(200, outcome, null);
        }

        /// <summary>The body's fields: each a string or absent (null counts as absent); anything else is not a call this contract makes.</summary>
        private static bool ReadFields(JsonElement? body, out string first, out string last, out string note, out string address, out string code)
        {
            first = last = note = address = code = String.Empty;
            if (body == null)
                return true;

            JsonElement root = body.Value;
            return TryString(root, "first", out first) && TryString(root, "last", out last) && TryString(root, "note", out note) && TryString(root, "address", out address) && TryString(root, "code", out code);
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

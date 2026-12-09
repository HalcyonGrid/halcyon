using System;
using System.Globalization;
using System.Text;
using Halcyon.Data.MySQL;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>What a maker asks for when it makes a code (ADR 0051 decision 5.2): anything left out is the default, one use and one week.</summary>
    public sealed class InviteRequest
    {
        /// <summary>The number of uses, 1 or more; null is 1 (<see cref="Unlimited"/> overrides it).</summary>
        public int? MaxUses { get; init; }

        /// <summary>No limit on the number of uses (a group invite); <c>max_uses</c> is then NULL.</summary>
        public bool Unlimited { get; init; }

        /// <summary>How long the code lasts, in hours, 1 or more with no upper limit; null is <see cref="InviteIssuing.DefaultLifetimeHours"/> (<see cref="NoExpiry"/> overrides it).</summary>
        public int? LifetimeHours { get; init; }

        /// <summary>The code never ends.</summary>
        public bool NoExpiry { get; init; }

        public string Label { get; init; }

        /// <summary>Only an account of this name may be made with the code (with <see cref="ForLast"/>; a first name alone is a single-name account).</summary>
        public string ForFirst { get; init; }

        public string ForLast { get; init; }
    }

    public enum InviteIssueOutcome
    {
        Issued,
        BadUses,
        BadLifetime,
        BadLabel,
        BadName,
        /// <summary>The maker already holds its limit of unused codes that can still be used (only with a limit given to <see cref="InviteIssuing.Issue"/>).</summary>
        LimitReached,
    }

    /// <summary>The result of making a code: the code itself is here once, in its display form, and nowhere else.</summary>
    public sealed record IssuedInvite(InviteIssueOutcome Outcome, Guid Id, string Code, long Created, long Expires, int? MaxUses, string Label, string ForFirst = "", string ForLast = "");

    /// <summary>The one way a code is made, for an operator's route and a resident's account page alike: validated, generated, stored by its hash.</summary>
    public static class InviteIssuing
    {
        public const int DefaultLifetimeHours = 168;
        public const int MaxUsesLimit = 1000000;
        public const int MaxLabelLength = 64;

        /// <summary>
        /// Makes a code: validates what was asked (nothing is stored for a request that is refused), generates the code, stores only its hash and returns the code once. <paramref name="now"/> is the clock the caller
        /// uses (seconds since the epoch). The lifetime has no upper limit; a lifetime so long that it passes the end of time is the longest there is, not an error.
        /// </summary>
        /// <param name="heldLimit">When given, the code is stored only if the maker holds fewer than this many unused codes that can still be used, in one conditional statement of the store (a resident's limit); otherwise <see cref="InviteIssueOutcome.LimitReached"/> and nothing is stored.</param>
        public static IssuedInvite Issue(SignUpInviteStore store, Guid createdBy, InviteRequest request, long now, int? heldLimit = null)
        {
            if (store == null)
                throw new ArgumentNullException(nameof(store));
            request ??= new InviteRequest();

            if (request.Unlimited && request.MaxUses != null)
                return Refused(InviteIssueOutcome.BadUses);
            if (request.MaxUses != null && (request.MaxUses.Value < 1 || request.MaxUses.Value > MaxUsesLimit))
                return Refused(InviteIssueOutcome.BadUses);
            int? maxUses = request.Unlimited ? null : request.MaxUses ?? 1;

            if (request.NoExpiry && request.LifetimeHours != null)
                return Refused(InviteIssueOutcome.BadLifetime);
            if (request.LifetimeHours != null && request.LifetimeHours.Value < 1)
                return Refused(InviteIssueOutcome.BadLifetime);
            long expires = request.NoExpiry ? 0 : now + (request.LifetimeHours ?? DefaultLifetimeHours) * 3600L;

            string label = (request.Label ?? String.Empty).Trim();
            if (!ValidLabel(label))
                return Refused(InviteIssueOutcome.BadLabel);

            string forFirst = String.Empty;
            string forLast = String.Empty;
            if (request.ForFirst != null || request.ForLast != null)
            {
                if (!BoundName(request.ForFirst, request.ForLast, out forFirst, out forLast))
                    return Refused(InviteIssueOutcome.BadName);
            }

            string code = InviteCodes.Generate();
            InviteCodes.TryNormalise(code, out string normalised);
            Guid id = Guid.NewGuid();
            NewInvite invite = new NewInvite(id, InviteCodes.Hash(normalised), createdBy, now, expires, maxUses, label, forFirst, forLast);
            if (heldLimit == null)
                store.Make(invite);
            else if (!store.MakeWithinLimit(invite, heldLimit.Value))
                return Refused(InviteIssueOutcome.LimitReached);
            return new IssuedInvite(InviteIssueOutcome.Issued, id, code, now, expires, maxUses, label, forFirst, forLast);
        }

        /// <summary>
        /// Turns an approved application's code into an invitation for that one name (ADR 0051 decision 6.3): the invitation has the application's id (so that finishing the account finds the application), the hash of the
        /// application's code (so that the applicant's code is the invitation: no code is made or told), one use, the name an account would be stored with, and <paramref name="lifetimeSeconds"/> from <paramref name="now"/>
        /// to be used in. Nothing else makes an invitation row. The result has no code: the code is the applicant's.
        /// </summary>
        public static IssuedInvite IssueForApplication(SignUpInviteStore store, Guid createdBy, Guid applicationId, string codeHash, string first, string last, long now, long lifetimeSeconds)
        {
            if (store == null)
                throw new ArgumentNullException(nameof(store));
            if (String.IsNullOrEmpty(codeHash) || lifetimeSeconds < 1)
                return Refused(InviteIssueOutcome.BadLifetime);
            if (!BoundName(first, last == AccountRules.SingleNameLastName ? String.Empty : last, out string forFirst, out string forLast))
                return Refused(InviteIssueOutcome.BadName);

            long expires = now + lifetimeSeconds;
            store.Make(new NewInvite(applicationId, codeHash, createdBy, now, expires, 1, ApplicationLabel, forFirst, forLast));
            return new IssuedInvite(InviteIssueOutcome.Issued, applicationId, null, now, expires, 1, ApplicationLabel, forFirst, forLast);
        }

        /// <summary>The label an invitation made from an application has in an operator's list of codes.</summary>
        public const string ApplicationLabel = "application";

        private static IssuedInvite Refused(InviteIssueOutcome outcome)
        {
            return new IssuedInvite(outcome, Guid.Empty, null, 0, 0, null, null);
        }

        /// <summary>A label is one line of at most 64 characters (code points) with no control character.</summary>
        private static bool ValidLabel(string label)
        {
            int count = 0;
            for (int i = 0; i < label.Length;)
            {
                if (!Rune.TryGetRuneAt(label, i, out Rune rune))
                    return false;
                i += rune.Utf16SequenceLength;
                count++;
                UnicodeCategory category = Rune.GetUnicodeCategory(rune);
                if (category == UnicodeCategory.Control || category == UnicodeCategory.Format || category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator
                    || category == UnicodeCategory.Surrogate || category == UnicodeCategory.OtherNotAssigned || category == UnicodeCategory.PrivateUse)
                {
                    return false;
                }
            }

            return count <= MaxLabelLength;
        }

        /// <summary>
        /// The name as an account would have it: composed, a first name alone being the placeholder last name. A last name without a first name, a name no account could have and a last name that is the placeholder
        /// in other letters are refused.
        /// </summary>
        private static bool BoundName(string first, string last, out string forFirst, out string forLast)
        {
            forFirst = forLast = String.Empty;
            if (String.IsNullOrEmpty(first))
                return false;

            string firstName = AccountRules.NormalizeName(first);
            if (!AccountRules.IsValidFirstName(firstName))
                return false;
            string typedLast = AccountRules.NormalizeName(last);
            if (typedLast == null && !String.IsNullOrEmpty(last))
                return false;
            string lastName = AccountRules.StoredLastName(typedLast);
            if (!AccountRules.IsValidName(lastName) || AccountRules.IsResidentLookalike(lastName))
                return false;

            forFirst = firstName;
            forLast = lastName;
            return true;
        }
    }
}

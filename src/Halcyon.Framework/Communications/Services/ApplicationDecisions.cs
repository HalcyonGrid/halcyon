using System;
using System.Collections.Generic;
using Halcyon.Data.MySQL;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>What an operator's approval or rejection came to.</summary>
    public enum ApplicationDecision
    {
        /// <summary>The application changed state now.</summary>
        Decided,
        /// <summary>It was in that state already: nothing changed (approving twice is safe).</summary>
        AlreadyDecided,
        /// <summary>The application was decided the other way already.</summary>
        Conflict,
        /// <summary>No such application, or it lapsed.</summary>
        NotFound,
    }

    /// <summary>How many applications a bulk rejection rejected, and how many invitations of those it revoked (one an approval that stopped half way had made).</summary>
    public sealed record ApplicationRejectCount(int Rejected, int InvitationsRevoked);

    /// <summary>
    /// What an operator does with an application (ADR 0051 decision 6, brief 123 item C1 stage 4). <b>Approving turns the application's code into an invitation for that one name</b> through
    /// <see cref="InviteIssuing.IssueForApplication"/>, the one way an invitation is made, and then marks the application approved with one conditional update; the invitation is made first, so that an application is
    /// never approved without one, and a crash between the two is mended by approving again (the invitation has the application's id, so it is found, not made twice). Rejecting makes nothing.
    /// </summary>
    public static class ApplicationDecisions
    {
        /// <summary>How long a rejected application is kept (ADR 0051 decision 16): it holds its name against another application for as long.</summary>
        public const int RejectedKeepDays = 7;

        /// <param name="applicationDays">How long the applicant may finish after the approval (<c>[SignUp] application_days</c>).</param>
        /// <param name="now">The caller's clock, seconds since the epoch: the invitation's lifetime starts here.</param>
        public static ApplicationDecision Approve(SignUpApplicationStore applications, SignUpInviteStore invites, Guid id, Guid by, int applicationDays, long now)
        {
            if (applications == null)
                throw new ArgumentNullException(nameof(applications));
            if (invites == null)
                throw new ArgumentNullException(nameof(invites));

            ApplicationRow row = applications.Find(id);
            if (row == null)
                return ApplicationDecision.NotFound;
            if (row.State == ApplicationState.Rejected)
                return ApplicationDecision.Conflict;
            if (row.State == ApplicationState.Approved)
                return ApplicationDecision.AlreadyDecided;

            string hash = applications.CodeHashOf(id);
            if (hash == null)
                return ApplicationDecision.NotFound;

            long keep = applicationDays * 86400L;
            MakeTheInvitation(invites, id, by, hash, row, now, keep);

            switch (applications.Approve(id, by, keep))
            {
                case ApplicationDecideResult.Decided:
                    return ApplicationDecision.Decided;
                case ApplicationDecideResult.AlreadyDecided:
                    return ApplicationDecision.AlreadyDecided;
                case ApplicationDecideResult.NotFound:
                    // It lapsed or was deleted while this ran: the invitation outlives nothing that matters, but is not left usable.
                    invites.Revoke(id, null);
                    return ApplicationDecision.NotFound;
                default:
                    // An operator rejected it at the same moment: the rejection stands and its code buys nothing.
                    invites.Revoke(id, null);
                    return ApplicationDecision.Conflict;
            }
        }

        private static void MakeTheInvitation(SignUpInviteStore invites, Guid id, Guid by, string hash, ApplicationRow row, long now, long keep)
        {
            try
            {
                IssuedInvite issued = InviteIssuing.IssueForApplication(invites, by, id, hash, row.FirstName, row.LastName, now, keep);
                if (issued.Outcome != InviteIssueOutcome.Issued)
                    throw new InvalidOperationException("The name of an application is not one an invitation can be for.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException) && invites.Find(id) != null)
            {
                // The invitation is there already: an earlier approval made it and stopped before it marked the application. That is the job done.
                _ = e;
            }
        }

        /// <summary>How many applications one batch of a bulk rejection takes (and how many invitations one batch revokes).</summary>
        private const int BulkBatch = 500;

        /// <summary>
        /// Rejects every waiting application the filter names, a batch at a time, and revokes whatever invitations those applications had (an approval that stopped half way makes one). Only
        /// <see cref="ApplicationStateFilter.Waiting"/> can be rejected: the bulk action never turns an approved application into a rejected one. Safe to repeat and safe on several copies at once.
        /// </summary>
        /// <exception cref="ArgumentException">The filter's state is not waiting.</exception>
        public static ApplicationRejectCount RejectMany(SignUpApplicationStore applications, SignUpInviteStore invites, ApplicationFilter filter, Guid by)
        {
            if (applications == null)
                throw new ArgumentNullException(nameof(applications));
            if (invites == null)
                throw new ArgumentNullException(nameof(invites));
            if (filter == null)
                throw new ArgumentNullException(nameof(filter));
            if (filter.State != ApplicationStateFilter.Waiting)
                throw new ArgumentException("Only waiting applications can be rejected.", nameof(filter));

            int rejected = 0;
            int revoked = 0;
            while (true)
            {
                IReadOnlyList<Guid> batch = applications.RejectWaiting(filter, by, RejectedKeepDays * 86400L, BulkBatch);
                if (batch.Count == 0)
                    break;
                rejected += batch.Count;
                revoked += invites.RevokeMany(batch);
                if (batch.Count < BulkBatch)
                    break;
            }

            return new ApplicationRejectCount(rejected, revoked);
        }

        /// <summary>
        /// Rejects one application and revokes the invitation an approval of it may have made (an approval that stopped between its two steps leaves a code that works for that name; the rejection ends it). The
        /// revoke is a conditional statement and safe to repeat, and it also follows an <see cref="ApplicationDecision.AlreadyDecided"/>, so that repeating the rejection mends a stop between its two steps.
        /// </summary>
        public static ApplicationDecision Reject(SignUpApplicationStore applications, SignUpInviteStore invites, Guid id, Guid by)
        {
            if (applications == null)
                throw new ArgumentNullException(nameof(applications));
            if (invites == null)
                throw new ArgumentNullException(nameof(invites));

            switch (applications.Reject(id, by, RejectedKeepDays * 86400L))
            {
                case ApplicationDecideResult.Decided:
                    invites.Revoke(id, null);
                    return ApplicationDecision.Decided;
                case ApplicationDecideResult.AlreadyDecided:
                    invites.Revoke(id, null);
                    return ApplicationDecision.AlreadyDecided;
                case ApplicationDecideResult.NotFound:
                    return ApplicationDecision.NotFound;
                default:
                    return ApplicationDecision.Conflict;
            }
        }
    }
}

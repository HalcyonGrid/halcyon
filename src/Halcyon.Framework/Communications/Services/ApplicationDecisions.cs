using System;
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

        public static ApplicationDecision Reject(SignUpApplicationStore applications, Guid id, Guid by)
        {
            if (applications == null)
                throw new ArgumentNullException(nameof(applications));

            switch (applications.Reject(id, by, RejectedKeepDays * 86400L))
            {
                case ApplicationDecideResult.Decided:
                    return ApplicationDecision.Decided;
                case ApplicationDecideResult.AlreadyDecided:
                    return ApplicationDecision.AlreadyDecided;
                case ApplicationDecideResult.NotFound:
                    return ApplicationDecision.NotFound;
                default:
                    return ApplicationDecision.Conflict;
            }
        }
    }
}

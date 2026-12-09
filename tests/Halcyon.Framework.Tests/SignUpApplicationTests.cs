using System;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Names;
using Halcyon.Security;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The approval queue's rules that do not need a user server (ADR 0051 decision 6, brief 123 item C1 stage 4): the name check an application asks for is the rules of the one function that makes an account, and
    /// approving turns the application's code into an invitation for that one name through <see cref="InviteIssuing"/> (the one way a code is made) and no other write. Approving twice is safe; a decision the other way is a conflict.
    /// </summary>
    [TestFixture]
    public class SignUpApplicationTests
    {
        private const long Now = 1800000000;

        private MemoryApplicationStore m_applications;
        private MemoryInviteStore m_invites;
        private readonly Guid m_operator = Guid.NewGuid();

        [SetUp]
        public void Make()
        {
            m_applications = new MemoryApplicationStore { Now = Now };
            m_invites = new MemoryInviteStore { Now = Now };
        }

        private static string HashOf(string code)
        {
            InviteCodes.TryNormalise(code, out string normalised);
            return InviteCodes.Hash(normalised);
        }

        private (Guid Id, string Code) Apply(string first = "Alice", string last = "Jones")
        {
            Guid id = Guid.NewGuid();
            string code = InviteCodes.Generate();
            Assert.That(m_applications.Apply(new NewApplication(id, HashOf(code), first, last, "ka-" + first, "kb-" + first, "a note", 14 * 86400), 500), Is.EqualTo(ApplicationApplyResult.Stored));
            return (id, code);
        }

        // The name check

        private FakeAccountUsers Users(Action<FakeAccountUsers> adjust = null)
        {
            FakeAccountUsers users = new FakeAccountUsers { Passwords = new PasswordVerifier(new Argon2idHasher()) };
            users.Names = new NameGuard(new MemoryNameStore(), new NamePolicySettings { Mode = ConfusablesMode.Refuse });
            adjust?.Invoke(users);
            return users;
        }

        [Test]
        public void ANameThatCouldBeTakenIsFreeAndComesBackAsItWouldBeStored()
        {
            FakeAccountUsers users = Users();

            AccountCreationResult result = AccountCreation.CheckNameForSignUp(users, "Alice", "Jones");

            Assert.That(result.Outcome, Is.EqualTo(AccountCreationOutcome.Created), "free: nothing is made");
            Assert.That((result.FirstName, result.LastName), Is.EqualTo(("Alice", "Jones")));
            Assert.That(users.Calls, Is.Empty, "nothing was made");
        }

        [Test]
        public void ASingleNameIsStoredWithThePlaceholderLastName()
        {
            AccountCreationResult result = AccountCreation.CheckNameForSignUp(Users(), "Alice", "");

            Assert.That((result.Outcome, result.FirstName, result.LastName), Is.EqualTo((AccountCreationOutcome.Created, "Alice", AccountRules.SingleNameLastName)));
        }

        [TestCase("", "Jones", AccountCreationOutcome.BadFirstName)]
        [TestCase("Al ice", "Jones", AccountCreationOutcome.BadFirstName)]
        [TestCase("Alice", "Jo nes", AccountCreationOutcome.BadLastName)]
        [TestCase("Alice", "Rеsident", AccountCreationOutcome.BadLastName)]   // a Cyrillic e: a look-alike of the placeholder
        public void ABadNameIsRefusedByTheRulesOfTheOneFunction(string first, string last, AccountCreationOutcome expected)
        {
            Assert.That(AccountCreation.CheckNameForSignUp(Users(), first, last).Outcome, Is.EqualTo(expected));
        }

        [Test]
        public void ANameInUseAndALookAlikeAreRefused()
        {
            FakeAccountUsers users = Users(u => u.Taken.Add(FakeAccountUsers.Key("Alice", "Jones")));

            Assert.That(AccountCreation.CheckNameForSignUp(users, "alice", "jones").Outcome, Is.EqualTo(AccountCreationOutcome.NameInUse));
            // The name guard refuses a name whose skeleton another account holds.
            users.Names.Admit(NameSet.Account, AccountRules.CanonicalUserName("Carol", "Jones"), Guid.NewGuid().ToString());
            Assert.That(AccountCreation.CheckNameForSignUp(users, "Car\u043el", "Jones").Outcome, Is.EqualTo(AccountCreationOutcome.NameUnavailable));
        }

        [Test]
        public void TheCheckClaimsNothingAndCostsNoHash()
        {
            Argon2idHasher hasher = new Argon2idHasher();
            FakeAccountUsers users = Users(u => u.Passwords = new PasswordVerifier(hasher));

            AccountCreation.CheckNameForSignUp(users, "Alice", "Jones");
            AccountCreation.CheckNameForSignUp(users, "Alice", "Jones");

            Assert.That(hasher.Computations, Is.EqualTo(0));
            Assert.That(users.Names.Check(NameSet.Account, AccountRules.CanonicalUserName("Alice", "Jones"), null), Is.EqualTo(NameVerdict.Allowed), "a name only asked about is still free");
        }

        // The invitation an approval makes

        [Test]
        public void TheInvitationHasTheApplicationsCodeAndIdForThatOneNameAndOneUse()
        {
            (Guid id, string code) = Apply("Alice", "Jones");

            IssuedInvite issued = InviteIssuing.IssueForApplication(m_invites, m_operator, id, HashOf(code), "Alice", "Jones", Now, 14 * 86400L);

            Assert.That(issued.Outcome, Is.EqualTo(InviteIssueOutcome.Issued));
            Assert.That(issued.Code, Is.Null, "the code is the applicant's: nobody is told it here");
            InviteRow row = m_invites.Find(id);
            Assert.That((row.MaxUses, row.Uses, row.ForFirst, row.ForLast, row.CreatedBy, row.Expires), Is.EqualTo(((int?)1, 0, "Alice", "Jones", m_operator, Now + 14 * 86400L)));
            Assert.That(m_invites.TryUse(HashOf(code), "Alice", "Jones"), Is.EqualTo(id), "the code the applicant holds is the invitation");
        }

        [Test]
        public void TheInvitationServesNoOtherName()
        {
            (Guid id, string code) = Apply("Alice", "Jones");
            InviteIssuing.IssueForApplication(m_invites, m_operator, id, HashOf(code), "Alice", "Jones", Now, 14 * 86400L);

            Assert.That(m_invites.TryUse(HashOf(code), "Mallory", "Jones"), Is.Null);
            Assert.That(m_invites.TryUse(HashOf(code), "Alice", "Smith"), Is.Null);
        }

        [Test]
        public void ASingleNamesInvitationIsBoundToThePlaceholderLastName()
        {
            (Guid id, string code) = Apply("Alice", AccountRules.SingleNameLastName);

            InviteIssuing.IssueForApplication(m_invites, m_operator, id, HashOf(code), "Alice", AccountRules.SingleNameLastName, Now, 86400L);

            Assert.That(m_invites.Find(id).ForLast, Is.EqualTo(AccountRules.SingleNameLastName));
            Assert.That(m_invites.TryUse(HashOf(code), "Alice", AccountRules.SingleNameLastName), Is.EqualTo(id));
        }

        // Approving and rejecting

        [Test]
        public void ApprovingMakesTheInvitationAndMarksTheApplication()
        {
            (Guid id, string code) = Apply();

            ApplicationDecision decision = ApplicationDecisions.Approve(m_applications, m_invites, id, m_operator, 14, Now);

            Assert.That(decision, Is.EqualTo(ApplicationDecision.Decided));
            ApplicationRow row = m_applications.Find(id);
            Assert.That((row.State, row.DecidedBy, row.Decided), Is.EqualTo((ApplicationState.Approved, (Guid?)m_operator, Now)));
            Assert.That(row.Expires, Is.EqualTo(Now + 14 * 86400L), "an approved application may be finished for as long again");
            Assert.That(m_invites.TryUse(HashOf(code), "Alice", "Jones"), Is.EqualTo(id));
            Assert.That(m_invites.Find(id).CreatedBy, Is.EqualTo(m_operator));
        }

        [Test]
        public void ApprovingTwiceIsSafeAndMakesOneInvitation()
        {
            (Guid id, _) = Apply();

            Assert.That(ApplicationDecisions.Approve(m_applications, m_invites, id, m_operator, 14, Now), Is.EqualTo(ApplicationDecision.Decided));
            Assert.That(ApplicationDecisions.Approve(m_applications, m_invites, id, Guid.NewGuid(), 14, Now), Is.EqualTo(ApplicationDecision.AlreadyDecided));

            Assert.That(m_invites.Count, Is.EqualTo(1));
            Assert.That(m_applications.Find(id).DecidedBy, Is.EqualTo(m_operator), "the first decision stands");
        }

        [Test]
        public void ApprovingAfterACrashBetweenTheInvitationAndTheMarkFinishesTheJob()
        {
            (Guid id, string code) = Apply();
            InviteIssuing.IssueForApplication(m_invites, m_operator, id, HashOf(code), "Alice", "Jones", Now, 14 * 86400L);

            ApplicationDecision decision = ApplicationDecisions.Approve(m_applications, m_invites, id, m_operator, 14, Now);

            Assert.That(decision, Is.EqualTo(ApplicationDecision.Decided));
            Assert.That((m_invites.Count, m_applications.Find(id).State), Is.EqualTo((1, ApplicationState.Approved)));
        }

        [Test]
        public void RejectingMarksItAndMakesNoInvitation()
        {
            (Guid id, string code) = Apply();

            Assert.That(ApplicationDecisions.Reject(m_applications, m_invites, id, m_operator), Is.EqualTo(ApplicationDecision.Decided));

            ApplicationRow row = m_applications.Find(id);
            Assert.That((row.State, row.DecidedBy), Is.EqualTo((ApplicationState.Rejected, (Guid?)m_operator)));
            Assert.That(row.Expires, Is.EqualTo(Now + ApplicationDecisions.RejectedKeepDays * 86400L), "a rejected one is kept 7 days");
            Assert.That(m_invites.Count, Is.EqualTo(0));
            Assert.That(ApplicationDecisions.Reject(m_applications, m_invites, id, m_operator), Is.EqualTo(ApplicationDecision.AlreadyDecided));
            Assert.That(code, Is.Not.Empty);
        }

        [Test]
        public void RejectingAlsoRevokesAnInvitationAnApprovalThatStoppedHalfWayLeft()
        {
            // Review L2: an approval makes the invitation first and marks the application second; if it stopped between, the rejection must not leave a usable invitation (an ordinary invite is accepted in the invite + approval modes).
            (Guid id, string code) = Apply();
            InviteIssuing.IssueForApplication(m_invites, m_operator, id, HashOf(code), "Alice", "Jones", Now, 14 * 86400L);

            Assert.That(ApplicationDecisions.Reject(m_applications, m_invites, id, m_operator), Is.EqualTo(ApplicationDecision.Decided));

            Assert.That(m_invites.Find(id).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(m_invites.TryUse(HashOf(code), "Alice", "Jones"), Is.Null, "its code buys nothing");
        }

        [Test]
        public void RejectingTwiceRepairsAnInvitationThatSurvivedTheFirstRejection()
        {
            // The two statements are not one transaction, so a stop between them is mended by doing it again: a repeat revokes too.
            (Guid id, string code) = Apply();
            InviteIssuing.IssueForApplication(m_invites, m_operator, id, HashOf(code), "Alice", "Jones", Now, 14 * 86400L);
            m_applications.Reject(id, m_operator, ApplicationDecisions.RejectedKeepDays * 86400L);   // the rejection reached the applications and stopped there

            Assert.That(ApplicationDecisions.Reject(m_applications, m_invites, id, m_operator), Is.EqualTo(ApplicationDecision.AlreadyDecided));

            Assert.That(m_invites.Find(id).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(ApplicationDecisions.Reject(m_applications, m_invites, id, m_operator), Is.EqualTo(ApplicationDecision.AlreadyDecided), "and again is harmless");
        }

        [Test]
        public void RejectingAnApplicationWithNoInvitationTouchesNoInvitation()
        {
            (Guid id, _) = Apply("Alice", "Jones");
            (Guid other, string otherCode) = Apply("Bob", "Jones");
            ApplicationDecisions.Approve(m_applications, m_invites, other, m_operator, 14, Now);

            ApplicationDecisions.Reject(m_applications, m_invites, id, m_operator);

            Assert.That(m_invites.Count, Is.EqualTo(1));
            Assert.That(m_invites.Find(other).State, Is.EqualTo(InviteState.Live), "another application's invitation is not touched");
            Assert.That(otherCode, Is.Not.Empty);
        }

        [Test]
        public void ARejectionThatLostToAnApprovalLeavesTheApprovedInvitationUsable()
        {
            (Guid id, string code) = Apply();
            ApplicationDecisions.Approve(m_applications, m_invites, id, m_operator, 14, Now);

            Assert.That(ApplicationDecisions.Reject(m_applications, m_invites, id, m_operator), Is.EqualTo(ApplicationDecision.Conflict));

            Assert.That(m_invites.Find(id).State, Is.EqualTo(InviteState.Live), "the approval stands");
            Assert.That(m_invites.TryUse(HashOf(code), "Alice", "Jones"), Is.EqualTo(id));
        }

        // Rejecting in bulk (review M1)

        private (Guid Id, string Code) ApplyAt(string first, long applied)
        {
            long was = m_applications.Now;
            m_applications.Now = applied;
            try
            {
                return Apply(first, "Jones");
            }
            finally
            {
                m_applications.Now = was;
            }
        }

        [Test]
        public void ABulkRejectionRejectsTheWaitingOnesTheFilterNamesAndNoOthers()
        {
            (Guid a, _) = ApplyAt("Alice", Now - 300);
            (Guid b, _) = ApplyAt("Bob", Now - 200);
            (Guid c, _) = ApplyAt("Carol", Now - 100);
            (Guid approved, _) = ApplyAt("Dora", Now - 250);
            ApplicationDecisions.Approve(m_applications, m_invites, approved, m_operator, 14, Now);

            ApplicationRejectCount count = ApplicationDecisions.RejectMany(m_applications, m_invites, new ApplicationFilter(ApplicationStateFilter.Waiting, AppliedBefore: Now - 150), m_operator);

            Assert.That((count.Rejected, count.InvitationsRevoked), Is.EqualTo((2, 0)));
            Assert.That((m_applications.Find(a).State, m_applications.Find(b).State, m_applications.Find(c).State, m_applications.Find(approved).State),
                Is.EqualTo((ApplicationState.Rejected, ApplicationState.Rejected, ApplicationState.Waiting, ApplicationState.Approved)));
            Assert.That(m_applications.Find(a).DecidedBy, Is.EqualTo((Guid?)m_operator));
            Assert.That(m_applications.Find(a).Expires, Is.EqualTo(Now + ApplicationDecisions.RejectedKeepDays * 86400L), "kept seven days, as a single rejection");
            Assert.That(m_invites.Find(approved).State, Is.EqualTo(InviteState.Live), "an approved application and its invitation are not touched");
        }

        [Test]
        public void ABulkRejectionAfterATimeAndBetweenTwoTimes()
        {
            (Guid a, _) = ApplyAt("Alice", Now - 300);
            (Guid b, _) = ApplyAt("Bob", Now - 200);
            (Guid c, _) = ApplyAt("Carol", Now - 100);

            ApplicationDecisions.RejectMany(m_applications, m_invites, new ApplicationFilter(ApplicationStateFilter.Waiting, AppliedBefore: Now - 150, AppliedAfter: Now - 250), m_operator);

            Assert.That((m_applications.Find(a).State, m_applications.Find(b).State, m_applications.Find(c).State), Is.EqualTo((ApplicationState.Waiting, ApplicationState.Rejected, ApplicationState.Waiting)));
        }

        [Test]
        public void ABulkRejectionAlsoRevokesTheInvitationsOfApplicationsAnApprovalLeftHalfDone()
        {
            (Guid half, string code) = Apply("Alice", "Jones");
            (Guid plain, _) = Apply("Bob", "Jones");
            InviteIssuing.IssueForApplication(m_invites, m_operator, half, HashOf(code), "Alice", "Jones", Now, 14 * 86400L);

            ApplicationRejectCount count = ApplicationDecisions.RejectMany(m_applications, m_invites, new ApplicationFilter(ApplicationStateFilter.Waiting), m_operator);

            Assert.That((count.Rejected, count.InvitationsRevoked), Is.EqualTo((2, 1)));
            Assert.That(m_invites.Find(half).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(m_applications.Find(plain).State, Is.EqualTo(ApplicationState.Rejected));
        }

        [Test]
        public void ABulkRejectionIsSafeToRepeatAndCountsNothingTheSecondTime()
        {
            Apply("Alice", "Jones");
            Apply("Bob", "Jones");
            ApplicationFilter filter = new ApplicationFilter(ApplicationStateFilter.Waiting);

            Assert.That(ApplicationDecisions.RejectMany(m_applications, m_invites, filter, m_operator).Rejected, Is.EqualTo(2));
            Assert.That(ApplicationDecisions.RejectMany(m_applications, m_invites, filter, m_operator).Rejected, Is.EqualTo(0));
        }

        [Test]
        public void ABulkRejectionNeedsAWaitingState()
        {
            Apply("Alice", "Jones");

            foreach (ApplicationStateFilter state in new[] { ApplicationStateFilter.All, ApplicationStateFilter.Approved, ApplicationStateFilter.Rejected })
                Assert.Throws<ArgumentException>(() => ApplicationDecisions.RejectMany(m_applications, m_invites, new ApplicationFilter(state), m_operator), state.ToString());

            Assert.That(m_applications.PendingCount(), Is.EqualTo(1), "nothing was rejected");
        }

        [Test]
        public void ADecisionTheOtherWayIsAConflictAndChangesNothing()
        {
            (Guid approved, _) = Apply("Alice", "Jones");
            (Guid rejected, _) = Apply("Bob", "Jones");
            ApplicationDecisions.Approve(m_applications, m_invites, approved, m_operator, 14, Now);
            ApplicationDecisions.Reject(m_applications, m_invites, rejected, m_operator);

            Assert.That(ApplicationDecisions.Reject(m_applications, m_invites, approved, m_operator), Is.EqualTo(ApplicationDecision.Conflict));
            Assert.That(ApplicationDecisions.Approve(m_applications, m_invites, rejected, m_operator, 14, Now), Is.EqualTo(ApplicationDecision.Conflict));

            Assert.That((m_applications.Find(approved).State, m_applications.Find(rejected).State), Is.EqualTo((ApplicationState.Approved, ApplicationState.Rejected)));
            Assert.That(m_invites.Count, Is.EqualTo(1), "a rejected application never gets an invitation");
        }

        [Test]
        public void AnUnknownAndALapsedApplicationAreNotFound()
        {
            (Guid lapsed, _) = Apply();
            m_applications.Lapse(lapsed);

            Assert.That(ApplicationDecisions.Approve(m_applications, m_invites, Guid.NewGuid(), m_operator, 14, Now), Is.EqualTo(ApplicationDecision.NotFound));
            Assert.That(ApplicationDecisions.Approve(m_applications, m_invites, lapsed, m_operator, 14, Now), Is.EqualTo(ApplicationDecision.NotFound));
            Assert.That(ApplicationDecisions.Reject(m_applications, m_invites, lapsed, m_operator), Is.EqualTo(ApplicationDecision.NotFound));
            Assert.That(m_invites.Count, Is.EqualTo(0));
        }

        [Test]
        public void AFailedInvitationLeavesTheApplicationWaiting()
        {
            (Guid id, _) = Apply();
            m_invites.Fails = new InvalidOperationException("the database is away");

            Assert.Throws<InvalidOperationException>(() => ApplicationDecisions.Approve(m_applications, m_invites, id, m_operator, 14, Now));

            Assert.That(m_applications.Find(id).State, Is.EqualTo(ApplicationState.Waiting), "no invitation, so not approved: an operator tries again");
        }
    }
}

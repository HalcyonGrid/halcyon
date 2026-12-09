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

            Assert.That(ApplicationDecisions.Reject(m_applications, id, m_operator), Is.EqualTo(ApplicationDecision.Decided));

            ApplicationRow row = m_applications.Find(id);
            Assert.That((row.State, row.DecidedBy), Is.EqualTo((ApplicationState.Rejected, (Guid?)m_operator)));
            Assert.That(row.Expires, Is.EqualTo(Now + ApplicationDecisions.RejectedKeepDays * 86400L), "a rejected one is kept 7 days");
            Assert.That(m_invites.Count, Is.EqualTo(0));
            Assert.That(ApplicationDecisions.Reject(m_applications, id, m_operator), Is.EqualTo(ApplicationDecision.AlreadyDecided));
            Assert.That(code, Is.Not.Empty);
        }

        [Test]
        public void ADecisionTheOtherWayIsAConflictAndChangesNothing()
        {
            (Guid approved, _) = Apply("Alice", "Jones");
            (Guid rejected, _) = Apply("Bob", "Jones");
            ApplicationDecisions.Approve(m_applications, m_invites, approved, m_operator, 14, Now);
            ApplicationDecisions.Reject(m_applications, rejected, m_operator);

            Assert.That(ApplicationDecisions.Reject(m_applications, approved, m_operator), Is.EqualTo(ApplicationDecision.Conflict));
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
            Assert.That(ApplicationDecisions.Reject(m_applications, lapsed, m_operator), Is.EqualTo(ApplicationDecision.NotFound));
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

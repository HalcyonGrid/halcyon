using System;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// Making a code, for an operator's route and a resident's page alike (ADR 0051 decision 5.2, owner 2026-12-08): one use and one week unless said otherwise, a number of uses or unlimited, a lifetime from one hour with no
    /// upper limit or none at all, an optional label, an optional name the code is for. The code is returned once; the store gets its hash and nothing it could be read back from.
    /// </summary>
    [TestFixture]
    public class InviteIssuingTests
    {
        private const long Now = 1800000000;
        private MemoryInviteStore m_store;
        private readonly Guid m_maker = Guid.NewGuid();

        [SetUp]
        public void SetUp()
        {
            m_store = new MemoryInviteStore { Now = Now };
        }

        private InviteRow Only()
        {
            return m_store.List(new InviteFilter(InviteStateFilter.All), 10, null).Items.Single();
        }

        [Test]
        public void WithNothingSaidACodeHasOneUseAndLastsOneWeek()
        {
            IssuedInvite made = InviteIssuing.Issue(m_store, m_maker, new InviteRequest(), Now);

            Assert.That(made.Outcome, Is.EqualTo(InviteIssueOutcome.Issued));
            Assert.That((made.MaxUses, made.Expires, made.Created), Is.EqualTo(((int?)1, Now + 7 * 86400, Now)));
            InviteRow row = Only();
            Assert.That((row.MaxUses, row.Expires, row.Uses, row.CreatedBy, row.State), Is.EqualTo(((int?)1, Now + 7 * 86400, 0, m_maker, InviteState.Live)));
            Assert.That(InviteIssuing.DefaultLifetimeHours, Is.EqualTo(168));
        }

        [Test]
        public void TheCodeIsGivenOnceInItsDisplayFormAndTheStoreHoldsOnlyItsHash()
        {
            IssuedInvite made = InviteIssuing.Issue(m_store, m_maker, new InviteRequest { Label = "launch party" }, Now);

            Assert.That(made.Code, Does.Match("^[0-9A-Z]{5}(-[0-9A-Z]{5}){3}$"));
            InviteCodes.TryNormalise(made.Code, out string normalised);
            Assert.That(m_store.TryUse(InviteCodes.Hash(normalised), String.Empty, String.Empty), Is.EqualTo(made.Id), "the stored hash is the hash of the code that was given");
            string everything = m_store.Everything();
            Assert.That(everything, Does.Not.Contain(made.Code).And.Not.Contain(normalised));
            Assert.That(everything, Does.Contain(InviteCodes.Hash(normalised)));
        }

        [Test]
        public void TwoCodesAreTwoCodes()
        {
            string a = InviteIssuing.Issue(m_store, m_maker, new InviteRequest(), Now).Code;
            string b = InviteIssuing.Issue(m_store, m_maker, new InviteRequest(), Now).Code;

            Assert.That(a, Is.Not.EqualTo(b));
            Assert.That(m_store.Count, Is.EqualTo(2));
        }

        [TestCase(1, 1)]
        [TestCase(5, 5)]
        [TestCase(InviteIssuing.MaxUsesLimit, InviteIssuing.MaxUsesLimit)]
        public void ACodeMayHaveAnyNumberOfUses(int asked, int stored)
        {
            IssuedInvite made = InviteIssuing.Issue(m_store, m_maker, new InviteRequest { MaxUses = asked }, Now);

            Assert.That(made.MaxUses, Is.EqualTo(stored));
            Assert.That(Only().MaxUses, Is.EqualTo(stored));
        }

        [Test]
        public void UnlimitedUsesIsNull()
        {
            IssuedInvite made = InviteIssuing.Issue(m_store, m_maker, new InviteRequest { Unlimited = true }, Now);

            Assert.That(made.Outcome, Is.EqualTo(InviteIssueOutcome.Issued));
            Assert.That(made.MaxUses, Is.Null);
            Assert.That(Only().MaxUses, Is.Null);
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(InviteIssuing.MaxUsesLimit + 1)]
        public void ANumberOfUsesThatIsNotPositiveOrIsAbsurdIsRefused(int uses)
        {
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { MaxUses = uses }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.BadUses));
            Assert.That(m_store.Count, Is.EqualTo(0));
        }

        [Test]
        public void ANumberAndUnlimitedTogetherContradictEachOther()
        {
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { MaxUses = 3, Unlimited = true }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.BadUses));
            Assert.That(m_store.Count, Is.EqualTo(0));
        }

        [TestCase(1, 3600L)]
        [TestCase(24, 86400L)]
        [TestCase(24 * 365 * 5, 24 * 365 * 5 * 3600L)]
        [TestCase(int.MaxValue, int.MaxValue * 3600L, Description = "there is no upper limit")]
        public void ALifetimeIsFromOneHourWithNoUpperLimit(int hours, long seconds)
        {
            IssuedInvite made = InviteIssuing.Issue(m_store, m_maker, new InviteRequest { LifetimeHours = hours }, Now);

            Assert.That(made.Outcome, Is.EqualTo(InviteIssueOutcome.Issued));
            Assert.That(made.Expires, Is.EqualTo(Now + seconds));
            Assert.That(Only().Expires, Is.EqualTo(Now + seconds));
        }

        [Test]
        public void NoExpiryIsZeroAndTheCodeNeverEnds()
        {
            IssuedInvite made = InviteIssuing.Issue(m_store, m_maker, new InviteRequest { NoExpiry = true }, Now);

            Assert.That(made.Expires, Is.EqualTo(0));
            m_store.Now = Now + 100L * 365 * 86400;
            Assert.That(Only().State, Is.EqualTo(InviteState.Live));
        }

        [TestCase(0)]
        [TestCase(-5)]
        public void ALifetimeUnderAnHourIsRefused(int hours)
        {
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { LifetimeHours = hours }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.BadLifetime));
            Assert.That(m_store.Count, Is.EqualTo(0));
        }

        [Test]
        public void ALifetimeAndNoExpiryTogetherContradictEachOther()
        {
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { LifetimeHours = 5, NoExpiry = true }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.BadLifetime));
        }

        [Test]
        public void ALabelIsTrimmedAndAtMostSixtyFourCharactersOfOneLine()
        {
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { Label = "  Spring friends  " }, Now).Label, Is.EqualTo("Spring friends"));
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { Label = new string('x', 64) }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.Issued));
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { Label = new string('x', 65) }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.BadLabel));
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { Label = "two\nlines" }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.BadLabel));
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { Label = "tab\there" }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.BadLabel));
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { Label = "友達 🎉" }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.Issued), "any script, and an emoji counts as one character");
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest(), Now).Label, Is.EqualTo(String.Empty));
        }

        [Test]
        public void ACodeForANameStoresTheNameAsAnAccountWouldHaveIt()
        {
            InviteIssuing.Issue(m_store, m_maker, new InviteRequest { ForFirst = "José", ForLast = "Müller" }, Now);   // typed decomposed

            InviteRow row = Only();
            Assert.That((row.ForFirst, row.ForLast), Is.EqualTo(("José", "Müller")), "composed");
        }

        [Test]
        public void ACodeForAFirstNameAloneIsForASingleNameAccount()
        {
            InviteIssuing.Issue(m_store, m_maker, new InviteRequest { ForFirst = "Bob" }, Now);

            Assert.That((Only().ForFirst, Only().ForLast), Is.EqualTo(("Bob", "Resident")));
        }

        [TestCase("A B", null)]
        [TestCase("Alice", "J:ones")]
        [TestCase("Alice", "resident")]
        [TestCase(null, "Jones")]
        [TestCase("", "Jones")]
        public void ANameThatNoAccountCouldHaveIsRefused(string first, string last)
        {
            Assert.That(InviteIssuing.Issue(m_store, m_maker, new InviteRequest { ForFirst = first, ForLast = last }, Now).Outcome, Is.EqualTo(InviteIssueOutcome.BadName));
            Assert.That(m_store.Count, Is.EqualTo(0));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The claim of an account that already holds keys (ADR 0052 point 5, a rename): <see cref="NameGuard.AdmitAdditional"/> claims the new name's keys that the account does not hold, says which it claimed, and a refusal or failure
    /// afterwards releases those keys and no others (<see cref="NameGuard.ReleaseKeys"/>), so the old name's keys stay with the account. The store is the in-memory stand-in; the SQL is <c>NameStoreRenameKeysTests</c>.
    /// </summary>
    [TestFixture]
    public class NameGuardAdditionalClaimTests
    {
        private MemoryNameStore m_store;
        private NameGuard m_guard;

        [SetUp]
        public void Make()
        {
            m_store = new MemoryNameStore();
            m_guard = new NameGuard(m_store, new NamePolicySettings { Mode = ConfusablesMode.Refuse });
        }

        private static string Id()
        {
            return Guid.NewGuid().ToString("D");
        }

        private IReadOnlyList<string> Owners(string name)
        {
            return m_store.OwnersOf(NameSet.Account, ConfusableSkeleton.Keys(name));
        }

        [Test]
        public void ANewNameIsClaimedAndTheKeysItClaimedAreReturnedAndTheOldNamesKeysStayWithTheOwner()
        {
            string owner = Id();
            Assert.That(m_guard.Admit(NameSet.Account, "Olga", owner), Is.EqualTo(NameVerdict.Allowed));

            NameVerdict verdict = m_guard.AdmitAdditional(NameSet.Account, "Marta", owner, out IReadOnlyList<string> claimed);

            Assert.That(verdict, Is.EqualTo(NameVerdict.Allowed));
            Assert.That(claimed, Is.Not.Empty);
            Assert.That(claimed, Is.EquivalentTo(ConfusableSkeleton.Keys("Marta").Select(MySQLNameStore.HashOf).Distinct()));
            Assert.That(Owners("Olga"), Is.EqualTo(new[] { owner }), "the old name's keys are the account's still");
            Assert.That(Owners("Marta"), Is.EqualTo(new[] { owner }));
        }

        [Test]
        public void ANameThatLooksLikeTheOwnersOwnOldNameIsAllowedAndClaimsOnlyWhatIsNew()
        {
            string owner = Id();
            Assert.That(m_guard.Admit(NameSet.Account, "Olga", owner), Is.EqualTo(NameVerdict.Allowed));

            // A Cyrillic capital O for the first letter: every key it has is a key Olga has.
            NameVerdict verdict = m_guard.AdmitAdditional(NameSet.Account, "\u041Elga", owner, out IReadOnlyList<string> claimed);

            Assert.That(verdict, Is.EqualTo(NameVerdict.Allowed), "an account is no look-alike of itself");
            Assert.That(claimed, Is.Empty, "nothing was new, so nothing is this request's to release");
        }

        [Test]
        public void ANameThatLooksLikeAnotherAccountsIsRefusedAndClaimsNothing()
        {
            string other = Id(), owner = Id();
            m_guard.Admit(NameSet.Account, "Bob", other);
            m_guard.Admit(NameSet.Account, "Olga", owner);

            NameVerdict verdict = m_guard.AdmitAdditional(NameSet.Account, "B0b", owner, out IReadOnlyList<string> claimed);

            Assert.That(verdict, Is.EqualTo(NameVerdict.Lookalike));
            Assert.That(claimed, Is.Empty);
            Assert.That(Owners("Bob"), Is.EqualTo(new[] { other }));
            Assert.That(Owners("Olga"), Is.EqualTo(new[] { owner }));
        }

        [Test]
        public void AReservedNameIsRefusedUnlessTheOverrideIsGivenAndThenItsKeysAreClaimed()
        {
            string owner = Id();
            m_store.AddPattern("*halcyon*", Guid.Empty, out _);

            Assert.That(m_guard.AdmitAdditional(NameSet.Account, "Halcyonic", owner, out IReadOnlyList<string> none), Is.EqualTo(NameVerdict.Reserved));
            Assert.That(none, Is.Empty);

            Assert.That(m_guard.AdmitAdditional(NameSet.Account, "Halcyonic", owner, out IReadOnlyList<string> claimed, allowReserved: true), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(claimed, Is.Not.Empty);
        }

        [Test]
        public void ReleasingKeysFreesOnlyTheKeysGivenAndOnlyThatOwnersAndLeavesTheOldNamesKeys()
        {
            string owner = Id(), other = Id();
            m_guard.Admit(NameSet.Account, "Olga", owner);
            m_guard.Admit(NameSet.Account, "Zed", other);
            m_guard.AdmitAdditional(NameSet.Account, "Marta", owner, out IReadOnlyList<string> claimed);

            m_guard.ReleaseKeys(NameSet.Account, owner, claimed);

            Assert.That(Owners("Marta"), Is.Empty, "this request's keys are free again");
            Assert.That(Owners("Olga"), Is.EqualTo(new[] { owner }), "the old name's keys stay");
            Assert.That(Owners("Zed"), Is.EqualTo(new[] { other }), "another account's keys are not touched");
            Assert.That(m_guard.Admit(NameSet.Account, "Marta", other), Is.EqualTo(NameVerdict.Allowed), "and the name can be taken by another account now");
        }

        [Test]
        public void ReleasingAKeyAnotherOwnerHoldsReleasesNothing()
        {
            string owner = Id(), other = Id();
            m_guard.Admit(NameSet.Account, "Zed", other);

            m_guard.ReleaseKeys(NameSet.Account, owner, ConfusableSkeleton.Keys("Zed").Select(MySQLNameStore.HashOf).ToList());

            Assert.That(Owners("Zed"), Is.EqualTo(new[] { other }));
        }

        [Test]
        public void WithTheCheckOffNothingIsClaimedOrReleased()
        {
            NameGuard off = new NameGuard(m_store, new NamePolicySettings { Mode = ConfusablesMode.Off });

            Assert.That(off.AdmitAdditional(NameSet.Account, "Marta", Id(), out IReadOnlyList<string> claimed), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(claimed, Is.Empty);
            Assert.That(Owners("Marta"), Is.Empty);
            Assert.DoesNotThrow(() => off.ReleaseKeys(NameSet.Account, Id(), claimed));
        }

        [Test]
        public void InWarnModeALookalikeIsAllowedAndClaimsNothing()
        {
            NameGuard warn = new NameGuard(m_store, new NamePolicySettings { Mode = ConfusablesMode.Warn });
            string other = Id();
            warn.Admit(NameSet.Account, "Bob", other);

            Assert.That(warn.AdmitAdditional(NameSet.Account, "B0b", Id(), out IReadOnlyList<string> claimed), Is.EqualTo(NameVerdict.Lookalike));
            Assert.That(warn.Refuses(NameVerdict.Lookalike), Is.False);
            Assert.That(claimed, Is.Empty, "the key is another's");
        }

        [TestCase("Jane", "Doe", "Jane", "Doe")]
        [TestCase("Jane", null, "Jane", "Resident")]
        [TestCase("Jane", "", "Jane", "Resident")]
        public void TheNamesOfAnAccountChangeAreReadAsANewAccountsAre(string typedFirst, string typedLast, string first, string last)
        {
            AccountCreationOutcome outcome = AccountCreation.ReadNames(typedFirst, typedLast, out string readFirst, out string readLast);

            Assert.That(outcome, Is.EqualTo(AccountCreationOutcome.Created));
            Assert.That(readFirst, Is.EqualTo(first));
            Assert.That(readLast, Is.EqualTo(last));
        }

        [Test]
        public void ANameIsComposedToNfc()
        {
            Assert.That(AccountCreation.ReadNames("Jose\u0301", "Garci\u0301a", out string first, out string last), Is.EqualTo(AccountCreationOutcome.Created));
            Assert.That(first, Is.EqualTo("Jos\u00E9"));
            Assert.That(last, Is.EqualTo("Garc\u00EDa"));
        }

        [TestCase(null, "Doe", AccountCreationOutcome.BadFirstName)]
        [TestCase("", "Doe", AccountCreationOutcome.BadFirstName)]
        [TestCase("Ja ne", "Doe", AccountCreationOutcome.BadFirstName)]
        [TestCase("Ja:ne", "Doe", AccountCreationOutcome.BadFirstName)]
        [TestCase("Jane", "Do:e", AccountCreationOutcome.BadLastName)]
        [TestCase("Jane", "resident", AccountCreationOutcome.BadLastName)]
        [TestCase("Jane", "RESIDENT", AccountCreationOutcome.BadLastName)]
        public void ANameTheRulesRefuseIsOneOfTheTwoBadNameOutcomes(string first, string last, AccountCreationOutcome expected)
        {
            Assert.That(AccountCreation.ReadNames(first, last, out _, out _), Is.EqualTo(expected));
        }

        [Test]
        public void ANameOfThirtyThreeCharactersIsABadName()
        {
            Assert.That(AccountCreation.ReadNames(new string('a', 33), null, out _, out _), Is.EqualTo(AccountCreationOutcome.BadFirstName));
            Assert.That(AccountCreation.ReadNames("Jane", new string('a', 33), out _, out _), Is.EqualTo(AccountCreationOutcome.BadLastName));
            Assert.That(AccountCreation.ReadNames(new string('a', 32), new string('b', 32), out _, out _), Is.EqualTo(AccountCreationOutcome.Created));
        }
    }
}

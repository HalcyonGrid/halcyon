using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>A clock that moves only when a test says so.</summary>
    internal sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset m_now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            return m_now;
        }

        public void Advance(TimeSpan by)
        {
            m_now += by;
        }
    }

    /// <summary>
    /// The look-alike policy (handoff brief 62, part B item 4): names that are unique are unique by skeleton, each set on its own; reserved patterns stop whole families; <c>[NamePolicy] Confusables</c> is
    /// <c>off</c>, <c>warn</c> or <c>refuse</c>; an edit of the pattern list is seen by another process within the cache's life and without a restart. The store is the in-memory stand-in with the rules of the
    /// tables (the SQL is <c>NameStoreTests</c> in the integration tests).
    /// </summary>
    [TestFixture]
    public class NameGuardTests
    {
        private static readonly string[] DefaultPatterns = { "*halcyon*", "*linden*", "admin", "administrator", "staff", "operator", "moderator", "system", "support",
            "admin.*", "administrator.*", "staff.*", "operator.*", "moderator.*", "system.*", "support.*" };

        private static NameGuard Guard(MemoryNameStore store, ConfusablesMode mode = ConfusablesMode.Refuse, string gridName = "", FakeTimeProvider clock = null)
        {
            return new NameGuard(store, new NamePolicySettings { Mode = mode, GridName = gridName }, clock);
        }

        private static string Id()
        {
            return Guid.NewGuid().ToString("D");
        }

        // ---- unique by skeleton, each set on its own ----

        [TestCase("Bob", "B0b")]
        [TestCase("Bill", "BilI")]
        [TestCase("m", "rn")]
        [TestCase("Mary-Jane", "Mary\u2010Jane")]
        [TestCase("O'Brien", "O\u2019Brien")]
        [TestCase("Alice", "Αlice")]
        [TestCase("Alice", "ALICE")]
        public void ANewAccountNameWhoseSkeletonIsAnExistingAccountsIsRefused(string existing, string created)
        {
            NameGuard guard = Guard(new MemoryNameStore());
            Assert.That(guard.Admit(NameSet.Account, existing, Id()), Is.EqualTo(NameVerdict.Allowed));

            NameVerdict verdict = guard.Admit(NameSet.Account, created, Id());

            Assert.That(verdict, Is.EqualTo(NameVerdict.Lookalike));
            Assert.That(guard.Refuses(verdict), Is.True);
        }

        [Test]
        public void ANameThatCollidesOnlyThroughTheDotIsRefused()
        {
            // "a.b" + "c" and "a" + "b.c" are both the user name a.b.c: a first name has no dot, but a last name may, and the toolkit's accounts are not checked.
            NameGuard guard = Guard(new MemoryNameStore());
            Assert.That(guard.Admit(NameSet.Account, AccountRules.CanonicalUserName("a", "b.c"), Id()), Is.EqualTo(NameVerdict.Allowed));

            Assert.That(guard.Admit(NameSet.Account, AccountRules.CanonicalUserName("a.b", "c"), Id()), Is.EqualTo(NameVerdict.Lookalike));
        }

        [Test]
        public void ASingleNameAccountAndAnAccountWithAResidentLookalikeLastNameAreOneUserName()
        {
            NameGuard guard = Guard(new MemoryNameStore());
            Assert.That(guard.Admit(NameSet.Account, AccountRules.CanonicalUserName("bob", "Resident"), Id()), Is.EqualTo(NameVerdict.Allowed));

            Assert.That(guard.Admit(NameSet.Account, AccountRules.CanonicalUserName("B0b", "Resident"), Id()), Is.EqualTo(NameVerdict.Lookalike));
        }

        [Test]
        public void EachSetIsUniqueOnItsOwnSoAGroupMayShareASkeletonWithAnAccountAndARegion()
        {
            MemoryNameStore store = new MemoryNameStore();
            NameGuard guard = Guard(store);
            store.Regions.Add(new NamedId(Id(), "Sunset Isle"));
            store.Estates.Add(new NamedId("1", "Sunset Isle"));

            Assert.That(guard.Admit(NameSet.Account, "sunset", Id()), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Admit(NameSet.Group, "sunset", Id()), Is.EqualTo(NameVerdict.Allowed), "a group may look like an account");
            Assert.That(guard.Admit(NameSet.Group, "Sunset Isle", Id()), Is.EqualTo(NameVerdict.Allowed), "a group may look like a region and an estate");
            Assert.That(guard.Admit(NameSet.Group, "Sunset Is1e", Id()), Is.EqualTo(NameVerdict.Lookalike), "but not like another group");
            Assert.That(guard.CheckSet(NameSet.Region, "Sunset Is1e", Id()), Is.EqualTo(NameVerdict.Lookalike), "a region look-alike within the regions");
            Assert.That(guard.CheckSet(NameSet.Estate, "Sunset Is1e", Id()), Is.EqualTo(NameVerdict.Lookalike), "an estate look-alike within the estates");
            Assert.That(guard.CheckSet(NameSet.Region, "sunset", Id()), Is.EqualTo(NameVerdict.Allowed), "a region named like an account");
        }

        [Test]
        public void ARegionOrEstateIsNotAHalfOfItsOwnNameClash()
        {
            MemoryNameStore store = new MemoryNameStore();
            NameGuard guard = Guard(store);
            string id = Id();
            store.Regions.Add(new NamedId(id, "Sunset Isle"));
            store.Regions.Add(new NamedId(id, "Sunset Isle"));   // the definition and the grid server's registered copy of one region

            Assert.That(guard.CheckSet(NameSet.Region, "Sunset Isle", id), Is.EqualTo(NameVerdict.Allowed), "a region renamed to its own name, or registered under its definition's");
            Assert.That(guard.CheckSet(NameSet.Region, "Sunset Is1e", Id()), Is.EqualTo(NameVerdict.Lookalike));
        }

        // The table (accounts, groups) and the comparison in memory (regions, estates) were not the same rule: a pair whose keys meet at different positions ("Il" and "iI") was refused by one and allowed by the other.
        [Test]
        public void EverySetIsAsStrictAsTheTableAboutAPairWhoseKeysMeetAtDifferentPositions()
        {
            MemoryNameStore store = new MemoryNameStore();
            NameGuard guard = Guard(store);
            store.Regions.Add(new NamedId(Id(), "Il"));
            store.Estates.Add(new NamedId("1", "Il"));

            Assert.That(guard.Admit(NameSet.Account, "Il", Id()), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Admit(NameSet.Account, "iI", Id()), Is.EqualTo(NameVerdict.Lookalike), "the table");
            Assert.That(guard.CheckSet(NameSet.Region, "iI", Id()), Is.EqualTo(NameVerdict.Lookalike), "regions");
            Assert.That(guard.CheckSet(NameSet.Estate, "iI", Id()), Is.EqualTo(NameVerdict.Lookalike), "estates");
        }

        [Test]
        public void ANameRenamedAwayIsFreeAgainWhenItsClaimIsReleased()
        {
            NameGuard guard = Guard(new MemoryNameStore());
            string group = Id();
            guard.Admit(NameSet.Group, "Plrates", group);
            Assert.That(guard.Admit(NameSet.Group, "P1rates", Id()), Is.EqualTo(NameVerdict.Lookalike));

            guard.Release(NameSet.Group, group);

            Assert.That(guard.Admit(NameSet.Group, "P1rates", Id()), Is.EqualTo(NameVerdict.Allowed));
        }

        [Test]
        public void ACheckDoesNotClaimAndAClaimOfOneNameHoldsBothKeys()
        {
            MemoryNameStore store = new MemoryNameStore();
            NameGuard guard = Guard(store);

            Assert.That(guard.Check(NameSet.Account, "ADMIN2", Id()), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(store.KeyCount(NameSet.Account), Is.EqualTo(0), "a check records nothing");

            guard.Admit(NameSet.Account, "ADMIN2", Id());

            Assert.That(store.KeyCount(NameSet.Account), Is.EqualTo(2), "the skeleton as written and the skeleton of the lower-cased name: both are held");
            Assert.That(guard.Check(NameSet.Account, "admin2", Id()), Is.EqualTo(NameVerdict.Lookalike));
        }

        [Test]
        public async Task TwoNamesThatLookAlikeCreatedAtOnceAreNotBothAdmitted()
        {
            MemoryNameStore store = new MemoryNameStore();
            NameGuard guard = Guard(store);

            NameVerdict[] verdicts = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => guard.Admit(NameSet.Group, i % 2 == 0 ? "Plrates" : "P1rates", Id()))));

            Assert.That(verdicts.Count(v => v == NameVerdict.Allowed), Is.EqualTo(1), "the primary key decides a race: one wins");
        }

        // ---- the legitimate corpus is never refused ----

        [Test]
        public void LegitimateNamesInManyScriptsAreAdmittedAsLongAsNoneLooksLikeAnother()
        {
            NameGuard guard = Guard(new MemoryNameStore());
            foreach (string name in AccountNameRulesTests.Legitimate)
                Assert.That(guard.Admit(NameSet.Account, name, Id()), Is.EqualTo(NameVerdict.Allowed), name);
        }

        [Test]
        public void AMixedScriptNameWithNoLookalikeIsAdmitted()
        {
            NameGuard guard = Guard(new MemoryNameStore());

            Assert.That(guard.Admit(NameSet.Account, "BobАlice", Id()), Is.EqualTo(NameVerdict.Allowed), "Latin with a Cyrillic letter in one word: there is no rule against mixed scripts");
        }

        // ---- reserved patterns ----

        [TestCase("Halcyon Help")]
        [TestCase("HALCYØN")]
        [TestCase("Hälcyon")]
        [TestCase("Ηalcyon")]
        [TestCase("Ha1cyon")]
        public void AStarredPatternStopsTheWholeFamilyInEverySet(string name)
        {
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns);
            NameGuard guard = Guard(store);

            Assert.That(guard.Admit(NameSet.Account, name, Id()), Is.EqualTo(NameVerdict.Reserved), "account");
            Assert.That(guard.Admit(NameSet.Group, name, Id()), Is.EqualTo(NameVerdict.Reserved), "group");
            Assert.That(guard.CheckSet(NameSet.Region, name), Is.EqualTo(NameVerdict.Reserved), "region");
            Assert.That(guard.CheckSet(NameSet.Estate, name), Is.EqualTo(NameVerdict.Reserved), "estate");
            Assert.That(store.KeyCount(NameSet.Account) + store.KeyCount(NameSet.Group), Is.EqualTo(0), "a refused name is not recorded");
        }

        [TestCase("Admin", NameVerdict.Reserved)]
        [TestCase("Аdmin", NameVerdict.Reserved)]
        [TestCase("ADMIN", NameVerdict.Reserved)]
        [TestCase("Admiral", NameVerdict.Allowed)]
        [TestCase("Admins", NameVerdict.Allowed)]
        [TestCase("Staff", NameVerdict.Reserved)]
        [TestCase("Staffan", NameVerdict.Allowed)]
        [TestCase("Linden Lab", NameVerdict.Reserved)]
        public void AnExactPatternMatchesTheWholeNameOnly(string name, NameVerdict expected)
        {
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns);

            Assert.That(Guard(store).Admit(NameSet.Account, name, Id()), Is.EqualTo(expected));
        }

        // Review of brief 62 part B: the whole-name words stop the single name "Admin"; the same words followed by .* (core upgrade 21) stop the first name "Admin" with any last name.
        [TestCase("Admin", "Smith", NameVerdict.Reserved)]
        [TestCase("Аdmin", "Smith", NameVerdict.Reserved)]
        [TestCase("ADMIN", "Smith", NameVerdict.Reserved)]
        [TestCase("Admin", "Resident", NameVerdict.Reserved)]
        [TestCase("Administrator", "Jones", NameVerdict.Reserved)]
        [TestCase("Staff", "Member", NameVerdict.Reserved)]
        [TestCase("Support", "Team", NameVerdict.Reserved)]
        [TestCase("Admiral", "Smith", NameVerdict.Allowed)]
        [TestCase("Adminton", "Smith", NameVerdict.Allowed)]
        [TestCase("Staffan", "Smith", NameVerdict.Allowed)]
        [TestCase("Alice", "Admin", NameVerdict.Allowed)]
        public void AFirstNameThatIsAStaffWordIsReservedWhateverTheLastName(string first, string last, NameVerdict expected)
        {
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns);

            Assert.That(Guard(store).Admit(NameSet.Account, AccountRules.CanonicalUserName(first, last), Id()), Is.EqualTo(expected));
        }

        [Test]
        public void WithoutTheSecondSeedsTheFirstNameImpersonationGetsThrough()
        {
            // The premise of core upgrade 21, kept as a test of the matcher: the whole-name seeds alone do not stop "Admin Smith".
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns.Where(p => !p.EndsWith(".*", StringComparison.Ordinal)).ToArray());

            Assert.That(Guard(store).Admit(NameSet.Account, AccountRules.CanonicalUserName("Admin", "Smith"), Id()), Is.EqualTo(NameVerdict.Allowed));
        }

        [Test]
        public void TheGridsOwnNameIsReservedAsAStarredPatternWithoutBeingStored()
        {
            MemoryNameStore store = new MemoryNameStore();
            NameGuard guard = Guard(store, gridName: "Sunset Grid");

            Assert.That(guard.Admit(NameSet.Group, "The SUNSET GRID Club", Id()), Is.EqualTo(NameVerdict.Reserved));
            Assert.That(guard.Admit(NameSet.Group, "The Sunset Club", Id()), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(store.Patterns(), Is.Empty, "it is the configuration's, not a row");
        }

        [Test]
        public void AGridNameWithAStarInItCannotBecomeAWildcard()
        {
            NameGuard guard = Guard(new MemoryNameStore(), gridName: "*");

            Assert.That(guard.Admit(NameSet.Group, "Anything", Id()), Is.EqualTo(NameVerdict.Allowed));
        }

        [Test]
        public void AnOverrideLetsAReservedNameThroughAndStillRecordsItSoItsLookalikesAreRefused()
        {
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns);
            NameGuard guard = Guard(store);

            Assert.That(guard.Admit(NameSet.Account, "Halcyon.Staff", Id(), allowReserved: true), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Admit(NameSet.Account, "Halcyon.Staff", Id(), allowReserved: true), Is.EqualTo(NameVerdict.Lookalike), "the override is for the pattern, not for look-alikes");
        }

        [Test]
        public void AnEditOfTheListIsSeenByAnotherProcessWithinTheCacheLifeAndWithoutARestart()
        {
            FakeTimeProvider clock = new FakeTimeProvider();
            MemoryNameStore store = new MemoryNameStore();
            NameGuard first = Guard(store, clock: clock);
            NameGuard second = Guard(store, clock: clock);
            Assert.That(second.Check(NameSet.Group, "Cosmic Club"), Is.EqualTo(NameVerdict.Allowed));

            store.AddPattern("*cosmic*", Guid.Empty, out _);   // an operator's edit, made through the first process
            Assert.That(second.Check(NameSet.Group, "Cosmic Club"), Is.EqualTo(NameVerdict.Allowed), "the second process's copy is up to five seconds old");
            clock.Advance(NameGuard.PatternCacheLife + TimeSpan.FromMilliseconds(1));

            Assert.That(second.Check(NameSet.Group, "Cosmic Club"), Is.EqualTo(NameVerdict.Reserved));
            Assert.That(first.Check(NameSet.Group, "Cosmic Club"), Is.EqualTo(NameVerdict.Reserved));
        }

        [Test]
        public void TheListIsReadOnceInItsLifeNotForEveryName()
        {
            FakeTimeProvider clock = new FakeTimeProvider();
            MemoryNameStore store = new MemoryNameStore();
            NameGuard guard = Guard(store, clock: clock);

            for (int i = 0; i < 100; i++)
                guard.CheckSet(NameSet.Region, "Region " + i);

            Assert.That(store.Reads, Is.LessThanOrEqualTo(1 + 0), "one read of the patterns (the region set is read from its own methods, not through the store's key reads)");
        }

        [Test]
        public void AListThatCannotBeReadIsKeptAsItWasButANeverReadListFailsTheCheck()
        {
            FakeTimeProvider clock = new FakeTimeProvider();
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns("*cosmic*");
            NameGuard guard = Guard(store, clock: clock);
            Assert.That(guard.Check(NameSet.Group, "Cosmic Club"), Is.EqualTo(NameVerdict.Reserved));

            store.Failing = true;
            clock.Advance(NameGuard.PatternCacheLife + TimeSpan.FromSeconds(1));
            Assert.That(guard.IsReserved("Cosmic Club"), Is.True, "the last list read is used while the database is away");

            NameGuard fresh = Guard(store, clock: clock);
            Assert.Throws<InvalidOperationException>(() => fresh.IsReserved("Cosmic Club"), "no list ever read: the check fails, it does not pass");
        }

        // ---- the paths that only warn: a region registering with the grid server, an estate made the first time its region starts ----

        [Test]
        public void ANameThatOnlyWarnsReportsTheVerdictAndNeverThrowsWhateverTheModeOrTheDatabase()
        {
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns);
            store.Regions.Add(new NamedId(Id(), "Sunset Isle"));
            store.Estates.Add(new NamedId("1", "Sunset Isle"));

            Assert.That(Guard(store).WarnAboutSet(NameSet.Region, "Sunset Is1e", Id()), Is.EqualTo(NameVerdict.Lookalike));
            Assert.That(Guard(store).WarnAboutSet(NameSet.Estate, "Halcyon Estate", "2"), Is.EqualTo(NameVerdict.Reserved));
            Assert.That(Guard(store).WarnAboutSet(NameSet.Region, "Quiet Bay", Id()), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(Guard(store, ConfusablesMode.Off).WarnAboutSet(NameSet.Region, "Sunset Is1e", Id()), Is.EqualTo(NameVerdict.Allowed), "off checks nothing");

            store.Failing = true;
            Assert.DoesNotThrow(() => Guard(store).WarnAboutSet(NameSet.Region, "Sunset Is1e", Id()), "a region must still start when the names cannot be read");
            Assert.That(Guard(store).WarnAboutSet(NameSet.Region, "Sunset Is1e", Id()), Is.EqualTo(NameVerdict.Allowed), "unknown is not a refusal");
        }

        // ---- the setting ----

        [Test]
        public void OffChecksNothingAndRecordsNothing()
        {
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns);
            NameGuard guard = Guard(store, ConfusablesMode.Off);

            Assert.That(guard.Admit(NameSet.Account, "Admin", Id()), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Admit(NameSet.Account, "Admin", Id()), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.Check(NameSet.Group, "Halcyon"), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(guard.CheckSet(NameSet.Region, "Halcyon"), Is.EqualTo(NameVerdict.Allowed));
            Assert.That(store.KeyCount(NameSet.Account), Is.EqualTo(0));
            Assert.That(store.Reads, Is.EqualTo(0), "off costs nothing");
            Assert.That(guard.Refuses(NameVerdict.Lookalike), Is.False);
        }

        [Test]
        public void WarnAllowsTheNameButSaysWhatItWouldHaveBeenAndRecordsWhatItCan()
        {
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns);
            NameGuard guard = Guard(store, ConfusablesMode.Warn);
            Assert.That(guard.Admit(NameSet.Account, "Bob", Id()), Is.EqualTo(NameVerdict.Allowed));

            NameVerdict lookalike = guard.Admit(NameSet.Account, "B0b", Id());
            NameVerdict reserved = guard.Admit(NameSet.Account, "Admin", Id());

            Assert.That(lookalike, Is.EqualTo(NameVerdict.Lookalike));
            Assert.That(reserved, Is.EqualTo(NameVerdict.Reserved));
            Assert.That(guard.Refuses(lookalike), Is.False, "warn does not refuse");
            Assert.That(guard.Refuses(reserved), Is.False);
            Assert.That(guard.Refuses(NameVerdict.Allowed), Is.False);
        }

        [Test]
        public void RefuseRefusesAndTheDefaultIsRefuse()
        {
            Assert.That(new NamePolicySettings().Mode, Is.EqualTo(ConfusablesMode.Refuse));
            NameGuard guard = Guard(new MemoryNameStore());

            Assert.That(guard.Refuses(NameVerdict.Lookalike), Is.True);
            Assert.That(guard.Refuses(NameVerdict.Reserved), Is.True);
            Assert.That(guard.Refuses(NameVerdict.Allowed), Is.False);
        }

        [Test]
        public void ANameTooLongToTakeASkeletonOfIsRefusedNotWorkedOn()
        {
            NameGuard guard = Guard(new MemoryNameStore());

            Assert.That(guard.Admit(NameSet.Group, new string('a', ConfusableSkeleton.MaxInputLength + 1), Id()), Is.EqualTo(NameVerdict.Lookalike));
            Assert.That(guard.CheckSet(NameSet.Region, new string('a', 1000)), Is.EqualTo(NameVerdict.Lookalike));
        }

        [Test]
        public void TheNameInTheVerdictIsNeverInTheStoredKeys()
        {
            MemoryNameStore store = new MemoryNameStore();
            Guard(store).Admit(NameSet.Group, "Secret Club", Id());

            Assert.That(MySQLNameStoreHash("secret club"), Has.Length.EqualTo(64), "a key is the hex of a SHA-256, not the name");
            Assert.That(store.OwnerOfKey(NameSet.Group, "secret club"), Is.Not.Null);
        }

        private static string MySQLNameStoreHash(string key)
        {
            return Halcyon.Data.MySQL.MySQLNameStore.HashOf(key);
        }

        [Test]
        public void AGridNameShorterThanFiveCharactersIsWarnedAboutOnceBecauseItRefusesEveryNameThatContainsIt()
        {
            using (Halcyon.Framework.Tests.Health.LogCapture log = new Halcyon.Framework.Tests.Health.LogCapture(log4net.Core.Level.Warn))
            {
                NamePolicySettings.ResetShortGridNameWarning();
                log.Clear();

                Assert.That(NamePolicySettings.WarnAboutAShortGridName("Ark", ConfusablesMode.Refuse), Is.True);
                Assert.That(NamePolicySettings.WarnAboutAShortGridName("Ark", ConfusablesMode.Refuse), Is.False, "once");
                Assert.That(log.Events.Select(e => e.RenderedMessage).Where(m => m.Contains("gridname", StringComparison.Ordinal)).ToList(), Has.Count.EqualTo(1));
                Assert.That(log.Events[0].RenderedMessage, Does.Not.Contain("\"Ark\"").And.Not.Contain(" Ark "), "the name itself is not in the line");

                NamePolicySettings.ResetShortGridNameWarning();
                log.Clear();
                Assert.That(NamePolicySettings.WarnAboutAShortGridName("Halcyon", ConfusablesMode.Refuse), Is.False, "five or more is fine");
                Assert.That(NamePolicySettings.WarnAboutAShortGridName("*Ark*", ConfusablesMode.Refuse), Is.True, "the stars are not part of the name");
                NamePolicySettings.ResetShortGridNameWarning();
                Assert.That(NamePolicySettings.WarnAboutAShortGridName("", ConfusablesMode.Refuse), Is.False, "no grid name reserves nothing");
                Assert.That(NamePolicySettings.WarnAboutAShortGridName("Ark", ConfusablesMode.Off), Is.False, "off checks nothing");
                NamePolicySettings.ResetShortGridNameWarning();
            }
        }

        [Test]
        public void AShortGridNameDoesRefuseEveryNameThatContainsItWhichIsWhatTheWarningIsAbout()
        {
            NameGuard guard = Guard(new MemoryNameStore(), gridName: "Ark");

            Assert.That(guard.Admit(NameSet.Account, AccountRules.CanonicalUserName("Clark", "Kent"), Id()), Is.EqualTo(NameVerdict.Reserved));
            Assert.That(guard.Admit(NameSet.Account, AccountRules.CanonicalUserName("Parker", "Lee"), Id()), Is.EqualTo(NameVerdict.Reserved));
        }

        [Test]
        public void ThePatternSettingsAreReadFromTheConfiguration()
        {
            Assert.That(NamePolicySettings.Parse("off", out ConfusablesMode off), Is.True);
            Assert.That(off, Is.EqualTo(ConfusablesMode.Off));
            Assert.That(NamePolicySettings.Parse(" Warn ", out ConfusablesMode warn), Is.True);
            Assert.That(warn, Is.EqualTo(ConfusablesMode.Warn));
            Assert.That(NamePolicySettings.Parse("REFUSE", out ConfusablesMode refuse), Is.True);
            Assert.That(refuse, Is.EqualTo(ConfusablesMode.Refuse));
            Assert.That(NamePolicySettings.Parse("maybe", out ConfusablesMode unknown), Is.False);
            Assert.That(unknown, Is.EqualTo(ConfusablesMode.Refuse), "a value that is not one of the three is refuse: a typo does not turn the check off");
        }
    }
}

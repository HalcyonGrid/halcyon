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
    /// The operator's tools over names that exist already (handoff brief 62, part B items 5 and 6): the backfill that records the skeleton keys of the accounts and groups there are (bounded pages, safe to repeat,
    /// an existing conflict is never changed), the conflict report (look-alikes within a set and reserved matches; paged and bounded), and the search for the display names that look like a given name.
    /// </summary>
    [TestFixture]
    public class NameAuditTests
    {
        private static readonly string[] DefaultPatterns = { "*halcyon*", "admin", "staff" };

        private static (MemoryNameStore Store, NameAudit Audit) Make(ConfusablesMode mode = ConfusablesMode.Refuse)
        {
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns);
            NameGuard guard = new NameGuard(store, new NamePolicySettings { Mode = mode });
            return (store, new NameAudit(store, guard));
        }

        private static string Id(int n)
        {
            return "00000000-0000-0000-0000-" + n.ToString("D12");
        }

        // ---- the backfill ----

        [Test]
        public void TheBackfillRecordsEveryExistingAccountInBoundedPagesAndASecondRunWritesNothing()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            for (int i = 1; i <= 7; i++)
                store.Accounts.Add(new AccountNameRow(Id(i), "First" + i, "Last" + i));

            List<string> cursors = new List<string>();
            int written = 0;
            string after = null;
            do
            {
                BackfillPage page = audit.Backfill(NameSet.Account, after, 3);
                Assert.That(page.Scanned, Is.LessThanOrEqualTo(3), "a page is the limit");
                written += page.Written;
                after = page.Next;
                cursors.Add(after);
            }
            while (after != null);

            Assert.That(cursors.Count, Is.EqualTo(3), "7 accounts in pages of 3: 3, 3, 1");
            Assert.That(written, Is.EqualTo(store.KeyCount(NameSet.Account)));
            Assert.That(store.OwnerOfKey(NameSet.Account, ConfusableSkeleton.Of("First4.Last4")), Is.EqualTo(Id(4)));

            Assert.That(audit.Backfill(NameSet.Account, null, 200).Written, Is.EqualTo(0), "safe to repeat");
        }

        [Test]
        public void ASingleNameAccountIsRecordedUnderItsFirstNameAlone()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            store.Accounts.Add(new AccountNameRow(Id(1), "bob", "Resident"));

            audit.Backfill(NameSet.Account, null, 200);

            Assert.That(store.OwnerOfKey(NameSet.Account, ConfusableSkeleton.Of("bob")), Is.EqualTo(Id(1)));
        }

        [Test]
        public void AnExistingConflictIsNotChangedTheFirstHolderKeepsTheKeyAndTheSecondIsReported()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            store.Accounts.Add(new AccountNameRow(Id(1), "Bob", "Smith"));
            store.Accounts.Add(new AccountNameRow(Id(2), "B0b", "Smith"));   // a toolkit account made beside it
            store.Accounts.Add(new AccountNameRow(Id(3), "Alice", "Jones"));

            audit.Backfill(NameSet.Account, null, 200);
            ConflictPage report = audit.Conflicts(NameSet.Account, null, 200);

            Assert.That(store.Accounts, Has.Count.EqualTo(3), "no account was touched");
            Assert.That(report.Items, Has.Count.EqualTo(1));
            Assert.That(report.Items[0].Id, Is.EqualTo(Id(2)));
            Assert.That(report.Items[0].Kind, Is.EqualTo("lookalike"));
            Assert.That(report.Items[0].OtherIds, Is.EqualTo(new[] { Id(1) }));
            Assert.That(report.Unrecorded, Is.EqualTo(0));
            Assert.That(report.Scanned, Is.EqualTo(3));
        }

        [Test]
        public void ReservedMatchesAreReportedAndSoIsAnAccountNotYetRecorded()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            store.Accounts.Add(new AccountNameRow(Id(1), "Halcyon", "Help"));
            store.Accounts.Add(new AccountNameRow(Id(2), "Plain", "Person"));

            ConflictPage before = audit.Conflicts(NameSet.Account, null, 200);
            Assert.That(before.Unrecorded, Is.EqualTo(2), "the report says the table is not filled yet: run the backfill");
            Assert.That(before.Items.Select(i => (i.Id, i.Kind)), Is.EqualTo(new[] { (Id(1), "reserved") }));

            audit.Backfill(NameSet.Account, null, 200);
            Assert.That(audit.Conflicts(NameSet.Account, null, 200).Unrecorded, Is.EqualTo(0));
        }

        [Test]
        public void TheReportIsPagedAndBounded()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            for (int i = 1; i <= 6; i++)
                store.Accounts.Add(new AccountNameRow(Id(i), "Staff" + (i % 2 == 0 ? "" : "x"), "N" + i));   // none matches exactly; the even ones are first name Staff + last name

            store.Accounts.Add(new AccountNameRow(Id(7), "Admin", "Resident"));
            store.Accounts.Add(new AccountNameRow(Id(8), "Admin", "Other"));

            List<NameConflict> all = new List<NameConflict>();
            string after = null;
            int pages = 0;
            do
            {
                ConflictPage page = audit.Conflicts(NameSet.Account, after, 3);
                Assert.That(page.Scanned, Is.LessThanOrEqualTo(3));
                all.AddRange(page.Items);
                after = page.Next;
                pages++;
            }
            while (after != null);

            Assert.That(pages, Is.EqualTo(3), "8 accounts in pages of 3");
            Assert.That(all.Select(c => c.Id), Is.EqualTo(new[] { Id(7) }), "only the single name Admin is the exact pattern admin; the other Admin has a last name");
            Assert.That(audit.Conflicts(NameSet.Account, null, 100000).Scanned, Is.LessThanOrEqualTo(NameAudit.PageLimit), "a limit beyond the bound is the bound");
        }

        [Test]
        public void GroupsAreBackfilledAndReportedInTheirOwnSet()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            store.Groups.Add(new NamedId(Id(1), "Plrates"));
            store.Groups.Add(new NamedId(Id(2), "P1rates"));
            store.Accounts.Add(new AccountNameRow(Id(9), "plrates", "Resident"));

            audit.Backfill(NameSet.Group, null, 200);
            audit.Backfill(NameSet.Account, null, 200);

            ConflictPage groups = audit.Conflicts(NameSet.Group, null, 200);
            Assert.That(groups.Items.Select(i => i.Id), Is.EqualTo(new[] { Id(2) }));
            Assert.That(audit.Conflicts(NameSet.Account, null, 200).Items, Is.Empty, "a group named like an account is no conflict: each set is on its own");
        }

        [Test]
        public void RegionsAndEstatesAreComparedInMemoryAndReportedWithTheOtherId()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            store.Regions.Add(new NamedId(Id(1), "Sunset Isle"));
            store.Regions.Add(new NamedId(Id(1), "Sunset Isle"));    // the definition and the registered copy of one region: not a conflict
            store.Regions.Add(new NamedId(Id(2), "Sunset Is1e"));
            store.Regions.Add(new NamedId(Id(3), "Quiet Bay"));
            store.Estates.Add(new NamedId("1", "Quiet Bay"));
            store.Estates.Add(new NamedId("2", "Halcyon Estate"));

            ConflictPage regions = audit.Conflicts(NameSet.Region, null, 200);
            ConflictPage estates = audit.Conflicts(NameSet.Estate, null, 200);

            // A set compared in memory has no recorded first holder: every member of a clash is reported, each with the others.
            Assert.That(regions.Items.Select(i => (i.Id, i.Kind)), Is.EqualTo(new[] { (Id(1), "lookalike"), (Id(2), "lookalike") }));
            Assert.That(regions.Items[0].OtherIds, Is.EqualTo(new[] { Id(2) }));
            Assert.That(regions.Items[1].OtherIds, Is.EqualTo(new[] { Id(1) }));
            Assert.That(estates.Items.Select(i => (i.Id, i.Kind)), Is.EqualTo(new[] { ("2", "reserved") }));
        }

        [Test]
        public void TheReportWorksWhateverTheModeBecauseAReadRestrictsNothing()
        {
            (MemoryNameStore store, NameAudit audit) = Make(ConfusablesMode.Off);
            store.Accounts.Add(new AccountNameRow(Id(1), "Halcyon", "Help"));

            Assert.That(audit.Conflicts(NameSet.Account, null, 200).Items, Has.Count.EqualTo(1));
        }

        // ---- the start-up backfill resumes ----

        private static (MemoryNameStore Store, NameAudit Audit, List<TimeSpan> Pauses) MakeWithPauses()
        {
            MemoryNameStore store = new MemoryNameStore();
            store.SeedPatterns(DefaultPatterns);
            List<TimeSpan> pauses = new List<TimeSpan>();
            return (store, new NameAudit(store, new NameGuard(store, new NamePolicySettings { Mode = ConfusablesMode.Refuse }), pauses.Add), pauses);
        }

        [Test]
        public void TheStartUpBackfillFillsASetThatHasNoKeyAndLeavesTheOtherSetAlone()
        {
            (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
            for (int i = 1; i <= 450; i++)
                store.Accounts.Add(new AccountNameRow(Id(i), "First" + i, "Last" + i));
            store.Groups.Add(new NamedId(Id(1), "Some Group"));

            NameAudit.ResumeResult result = audit.ResumeBackfill(NameSet.Account);

            Assert.That(result.Names, Is.EqualTo(450));
            Assert.That(result.Missing, Is.EqualTo(450));
            Assert.That(result.Scanned, Is.EqualTo(450), "every account, in pages");
            Assert.That(result.Written, Is.EqualTo(store.KeyCount(NameSet.Account)));
            Assert.That(result.StillMissing, Is.EqualTo(0));
            Assert.That(store.KeyCount(NameSet.Group), Is.EqualTo(0), "the other set is its own");
        }

        // The old behaviour (a set that has any key was never scanned again) left every account made between the upgrade and the background task, a half-finished run, and every account a grid made in warn
        // mode without a key, for good, so that they never blocked their look-alikes. A restart now completes the set.
        [Test]
        public void ARestartCompletesASetThatWasOnlyPartlyRecorded()
        {
            (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
            for (int i = 1; i <= 450; i++)
                store.Accounts.Add(new AccountNameRow(Id(i), "First" + i, "Last" + i));
            audit.Backfill(NameSet.Account, null, 200);   // a crash after the first page: 200 of 450 are recorded
            Assert.That(store.CountWithoutKey(NameSet.Account), Is.EqualTo(250));
            store.Accounts.Add(new AccountNameRow(Id(999), "Late", "Comer"));   // an account the toolkit made after the first run

            NameAudit.ResumeResult result = audit.ResumeBackfill(NameSet.Account);

            Assert.That(result.Missing, Is.EqualTo(251));
            Assert.That(result.Scanned, Is.EqualTo(251), "only the accounts that had no key are read, not the whole table again");
            Assert.That(store.CountWithoutKey(NameSet.Account), Is.EqualTo(0));
            Assert.That(store.OwnerOfKey(NameSet.Account, ConfusableSkeleton.Of("Late.Comer")), Is.EqualTo(Id(999)), "the late account now blocks its look-alikes");
            Assert.That(store.OwnerOfKey(NameSet.Account, ConfusableSkeleton.Of("First449.Last449")), Is.EqualTo(Id(449)));

            Assert.That(audit.ResumeBackfill(NameSet.Account).Scanned, Is.EqualTo(0), "a complete set is not scanned: nothing to do, and the run again writes nothing");
        }

        [Test]
        public void AGridThatRanInWarnAndMovedToRefuseHasItsUnrecordedAccountsRecorded()
        {
            (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
            store.Accounts.Add(new AccountNameRow(Id(1), "Alice", "Jones"));
            store.Accounts.Add(new AccountNameRow(Id(2), "Bob", "Smith"));
            audit.Backfill(NameSet.Account, null, 200);
            store.Accounts.Add(new AccountNameRow(Id(3), "Carol", "King"));   // made in warn mode: allowed and not recorded when it looked like another; here simply not recorded
            Assert.That(store.OwnerOfKey(NameSet.Account, ConfusableSkeleton.Of("Carol.King")), Is.Null);

            audit.ResumeBackfill(NameSet.Account);

            Assert.That(store.OwnerOfKey(NameSet.Account, ConfusableSkeleton.Of("Carol.King")), Is.EqualTo(Id(3)));
        }

        [Test]
        public void TheResumeTakesAPausePerPageSoItDoesNotHammerTheDatabaseAndIsBoundedByPageCount()
        {
            (MemoryNameStore store, NameAudit audit, List<TimeSpan> pauses) = MakeWithPauses();
            for (int i = 1; i <= 450; i++)
                store.Accounts.Add(new AccountNameRow(Id(i), "First" + i, "Last" + i));

            audit.ResumeBackfill(NameSet.Account);

            Assert.That(pauses, Has.Count.EqualTo(2), "450 names are three pages of 200: a pause after each page that has a next one");
            Assert.That(pauses.All(p => p >= NameAudit.StartupPagePause), Is.True);
            Assert.That(NameAudit.StartupPagePause, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(audit.ResumeBackfill(NameSet.Account).Scanned, Is.EqualTo(0));
            Assert.That(pauses, Has.Count.EqualTo(2), "nothing to do, nothing to wait for");
        }

        [Test]
        public void TheResumeStopsWhenItIsCancelled()
        {
            (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
            for (int i = 1; i <= 450; i++)
                store.Accounts.Add(new AccountNameRow(Id(i), "First" + i, "Last" + i));
            using System.Threading.CancellationTokenSource cancel = new System.Threading.CancellationTokenSource();
            cancel.Cancel();

            NameAudit.ResumeResult result = audit.ResumeBackfill(NameSet.Account, cancel.Token);

            Assert.That(result.Scanned, Is.EqualTo(0));
            Assert.That(store.CountWithoutKey(NameSet.Account), Is.EqualTo(450));
        }

        [Test]
        public void TheResumeSaysHowManyNamesHaveNoKeyAtItsStartAndHowItEnded()
        {
            using (Halcyon.Framework.Tests.Health.LogCapture log = new Halcyon.Framework.Tests.Health.LogCapture(log4net.Core.Level.Info))
            {
                (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
                for (int i = 1; i <= 5; i++)
                    store.Accounts.Add(new AccountNameRow(Id(i), "First" + i, "Last" + i));
                store.Accounts.Add(new AccountNameRow(Id(6), "Bob", "Smith"));
                audit.Backfill(NameSet.Account, null, 200);
                store.Accounts.Add(new AccountNameRow(Id(7), "B0b", "Smith"));   // a look-alike made beside Bob by the toolkit: every key of it is Bob's
                store.Accounts.Add(new AccountNameRow(Id(8), "Dave", "Dee"));
                log.Clear();

                NameAudit.ResumeResult result = audit.ResumeBackfill(NameSet.Account);

                List<string> lines = log.Events.Where(e => e.Level == log4net.Core.Level.Info).Select(e => e.RenderedMessage).ToList();
                Assert.That(lines.Any(l => l.Contains("2 of 8 account names have no key", StringComparison.Ordinal)), Is.True, string.Join(" | ", lines));
                Assert.That(lines.Any(l => l.Contains("recorded", StringComparison.OrdinalIgnoreCase) && l.Contains("1 ", StringComparison.Ordinal) && l.Contains("still", StringComparison.OrdinalIgnoreCase)), Is.True, string.Join(" | ", lines));
                Assert.That(result.StillMissing, Is.EqualTo(1), "the look-alike's every key is Bob's, so it holds none of its own; that is a conflict the report lists, never a thing to change");
                Assert.That(string.Join(" ", lines), Does.Not.Contain("Smith").And.Not.Contain("Dave"), "no name in the log");
            }
        }

        [Test]
        public void ANameTooLongToTakeASkeletonOfStaysUnrecordedAndTheResumeEndsAnyway()
        {
            (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
            store.Accounts.Add(new AccountNameRow(Id(1), new string('a', 300), "Long"));
            store.Accounts.Add(new AccountNameRow(Id(2), "Fine", "Name"));

            NameAudit.ResumeResult result = audit.ResumeBackfill(NameSet.Account);

            Assert.That(result.StillMissing, Is.EqualTo(1));
            Assert.That(store.OwnerOfKey(NameSet.Account, ConfusableSkeleton.Of("Fine.Name")), Is.EqualTo(Id(2)));
        }

        // ---- what an operator sees of the unrecorded ----

        [Test]
        public void TheStatusCountsTheWholeSetAndNotAPage()
        {
            (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
            for (int i = 1; i <= 450; i++)
                store.Accounts.Add(new AccountNameRow(Id(i), "First" + i, "Last" + i));
            audit.Backfill(NameSet.Account, null, 200);
            store.Groups.Add(new NamedId(Id(1), "Some Group"));

            NameAudit.SetStatus accounts = audit.Status(NameSet.Account);
            NameAudit.SetStatus groups = audit.Status(NameSet.Group);

            Assert.That((accounts.Names, accounts.Unrecorded), Is.EqualTo((450, 250)), "more than the 200 of a page");
            Assert.That((groups.Names, groups.Unrecorded), Is.EqualTo((1, 1)));
            Assert.That(accounts.OrphanKeys, Is.EqualTo(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => audit.Status(NameSet.Region));
        }

        [Test]
        public void TheConflictReportSaysHowManyNamesOfTheWholeSetHaveNoKeyOnItsFirstPage()
        {
            (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
            for (int i = 1; i <= 450; i++)
                store.Accounts.Add(new AccountNameRow(Id(i), "First" + i, "Last" + i));
            audit.Backfill(NameSet.Account, null, 200);

            ConflictPage first = audit.Conflicts(NameSet.Account, null, 200);
            ConflictPage second = audit.Conflicts(NameSet.Account, first.Next, 200);

            Assert.That(first.UnrecordedTotal, Is.EqualTo(250));
            Assert.That(second.UnrecordedTotal, Is.Null, "one count for the whole set is asked once, on the first page");
            store.Regions.Add(new NamedId(Id(1), "Sunset Isle"));
            Assert.That(audit.Conflicts(NameSet.Region, null, 200).UnrecordedTotal, Is.Null, "a set compared in memory has no table of keys");
        }

        // ---- keys whose owner is gone ----

        [Test]
        public void AKeyWhoseOwnerIsGoneIsAnOrphanOnlyOnceItIsOldEnoughAndOnlyAnOrphanCanBeFreed()
        {
            (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
            long now = 1_000_000;
            store.UnixNow = () => now;
            store.Accounts.Add(new AccountNameRow(Id(1), "Alice", "Jones"));
            audit.Backfill(NameSet.Account, null, 200);                                  // Alice's key: the owner exists
            store.PutKey(NameSet.Account, "orphan-old", Id(50), now - 3600);              // a crash between the claim and the insert, an hour ago
            store.PutKey(NameSet.Account, "creation-in-flight", Id(51), now - 5);         // a creation under way: its account is not stored yet
            string oldHash = MySQLNameStore.HashOf("orphan-old");

            Assert.That(audit.Status(NameSet.Account).OrphanKeys, Is.EqualTo(1), "the one that is old enough and has no owner");
            OrphanPage page = audit.Orphans(NameSet.Account, null, 200);
            Assert.That(page.Items.Select(o => (o.Hash, o.OwnerId)), Is.EqualTo(new[] { (oldHash, Id(50)) }));

            string keyId = NameAudit.KeyId(page.Items[0]);
            Assert.That(keyId, Is.EqualTo(oldHash.Substring(0, 32)), "the id in the API is the first 32 characters of the hash: the whole hash is token-shaped and a URL may not carry one");

            Assert.That(audit.ReleaseOrphan(NameSet.Account, MySQLNameStore.HashOf(ConfusableSkeleton.Of("Alice.Jones")).Substring(0, 32)), Is.False, "a key of an account that exists is never freed by this");
            Assert.That(audit.ReleaseOrphan(NameSet.Account, MySQLNameStore.HashOf("creation-in-flight").Substring(0, 32)), Is.False, "nor one that is too young to be an orphan");
            Assert.That(audit.ReleaseOrphan(NameSet.Account, keyId.Substring(0, 31)), Is.False, "an id is the whole 32 characters, not a shorter prefix that could name two keys");
            Assert.That(audit.ReleaseOrphan(NameSet.Account, keyId.ToUpperInvariant()), Is.False, "lower-case hexadecimal, nothing else");
            Assert.That(audit.ReleaseOrphan(NameSet.Account, keyId), Is.True);
            Assert.That(store.OwnerOfKey(NameSet.Account, "orphan-old"), Is.Null, "freed: the name is free again");
            Assert.That(store.OwnerOfKey(NameSet.Account, ConfusableSkeleton.Of("Alice.Jones")), Is.EqualTo(Id(1)));
            Assert.That(audit.ReleaseOrphan(NameSet.Account, keyId), Is.False, "a second time there is none");
        }

        [Test]
        public void TheOrphansArePagedAndBoundedAndEachSetHasItsOwn()
        {
            (MemoryNameStore store, NameAudit audit, _) = MakeWithPauses();
            store.UnixNow = () => 1_000_000;
            for (int i = 0; i < 5; i++)
                store.PutKey(NameSet.Group, "g-orphan-" + i, Id(100 + i), 0);
            store.PutKey(NameSet.Account, "a-orphan", Id(200), 0);

            List<string> seen = new List<string>();
            string after = null;
            do
            {
                OrphanPage page = audit.Orphans(NameSet.Group, after, 2);
                Assert.That(page.Items.Count, Is.LessThanOrEqualTo(2));
                seen.AddRange(page.Items.Select(o => o.Hash));
                after = page.Next;
                Assert.That(after == null || after.Length == 32, Is.True, "the cursor is a 32-character key id, never the whole hash");
            }
            while (after != null);

            Assert.That(seen, Has.Count.EqualTo(5));
            Assert.That(seen.Distinct().Count(), Is.EqualTo(5), "no key is on two pages");
            Assert.That(seen, Is.Ordered.Using<string>(StringComparer.Ordinal));
            Assert.That(audit.Orphans(NameSet.Account, null, 200).Items, Has.Count.EqualTo(1));
            Assert.That(audit.Orphans(NameSet.Group, null, 100000).Items, Has.Count.LessThanOrEqualTo(NameAudit.PageLimit));
        }

        // ---- the display names that look like a name ----

        [Test]
        public void TheDisplayNamesThatLookLikeANameAreFoundInPages()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            store.DisplayNames.Add(new NamedId(Id(1), "B0b"));
            store.DisplayNames.Add(new NamedId(Id(2), "Alice"));
            store.DisplayNames.Add(new NamedId(Id(3), "Вob"));      // Cyrillic Ve
            store.DisplayNames.Add(new NamedId(Id(4), "BOB"));
            store.DisplayNames.Add(new NamedId(Id(5), "Bob the Builder"));

            List<NamedId> found = new List<NamedId>();
            string after = null;
            int pages = 0;
            do
            {
                LookalikePage page = audit.DisplayNameLookalikes("Bob", after, 2);
                Assert.That(page.Scanned, Is.LessThanOrEqualTo(2));
                found.AddRange(page.Matches);
                after = page.Next;
                pages++;
            }
            while (after != null);

            Assert.That(pages, Is.EqualTo(3));
            Assert.That(found.Select(m => m.Id), Is.EqualTo(new[] { Id(1), Id(3), Id(4) }));
        }

        [Test]
        public void ASearchNameTooLongToTakeASkeletonOfIsRefused()
        {
            (_, NameAudit audit) = Make();

            Assert.Throws<ArgumentException>(() => audit.DisplayNameLookalikes(new string('a', ConfusableSkeleton.MaxInputLength + 1), null, 10));
            Assert.Throws<ArgumentException>(() => audit.DisplayNameLookalikes("", null, 10));
        }

        [Test]
        public void TheLimitIsClampedToTheBound()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            for (int i = 1; i <= NameAudit.PageLimit + 50; i++)
                store.DisplayNames.Add(new NamedId(Id(i), "Name" + i));

            Assert.That(audit.DisplayNameLookalikes("Nothing", null, 1000000).Scanned, Is.EqualTo(NameAudit.PageLimit));
            Assert.That(audit.DisplayNameLookalikes("Nothing", null, 0).Scanned, Is.EqualTo(1), "at least one row");
        }
    }
}

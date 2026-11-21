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

        [Test]
        public void TheStartUpBackfillFillsASetThatHasNoKeyAndLeavesOneThatHasAlone()
        {
            (MemoryNameStore store, NameAudit audit) = Make();
            for (int i = 1; i <= 450; i++)
                store.Accounts.Add(new AccountNameRow(Id(i), "First" + i, "Last" + i));
            store.Groups.Add(new NamedId(Id(1), "Some Group"));

            (int scanned, int written) = audit.BackfillWhenEmpty(NameSet.Account);

            Assert.That(scanned, Is.EqualTo(450), "every account, in pages");
            Assert.That(written, Is.EqualTo(store.KeyCount(NameSet.Account)));
            Assert.That(store.KeyCount(NameSet.Group), Is.EqualTo(0), "the other set is its own");

            store.Accounts.Add(new AccountNameRow(Id(999), "Late", "Comer"));   // an account the toolkit made after the first run
            Assert.That(audit.BackfillWhenEmpty(NameSet.Account), Is.EqualTo((0, 0)), "a set that has keys is not scanned again at every start: halcyon-admin names backfill does it");
            Assert.That(store.OwnerOfKey(NameSet.Account, ConfusableSkeleton.Of("Late.Comer")), Is.Null);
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

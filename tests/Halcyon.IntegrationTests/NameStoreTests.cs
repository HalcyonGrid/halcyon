using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Names;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The look-alike name tables of core upgrade 20 (handoff brief 62, part B) through <see cref="MySQLNameStore"/> against the real MySQL the integration tests share: the primary key that settles a race,
    /// the explicit check, the seeded reserved list, the paged reads of the names, and that the name columns the backfill reads are the ones the upgrade left (users and osgroup are not changed).
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class NameStoreTests
    {
        private MySQLNameStore m_store;
        private readonly List<string> m_owners = new List<string>();
        private readonly List<long> m_patterns = new List<long>();

        [SetUp]
        public void SetUp()
        {
            m_store = new MySQLNameStore(HalcyonDatabase.CoreConnectionString);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string owner in m_owners)
                Sql("DELETE FROM name_skeletons WHERE owner_id = '" + owner + "'");
            foreach (long id in m_patterns)
                Sql("DELETE FROM reserved_name_patterns WHERE id = " + id);
            Sql("DELETE FROM osgroup WHERE GroupID LIKE 'ffffffff-%'");
        }

        private string Owner()
        {
            string id = Guid.NewGuid().ToString("D");
            m_owners.Add(id);
            return id;
        }

        private static string Key()
        {
            return "key-" + Guid.NewGuid().ToString("N");
        }

        private static void Sql(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        private static string Scalar(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        [Test]
        public void ANameIsClaimedOnceAndTheSecondOwnerOfAKeyIsRefusedByThePrimaryKey()
        {
            string a = Key(), b = Key(), first = Owner(), second = Owner();

            Assert.That(m_store.TryClaim(NameSet.Group, new[] { a, b }, first), Is.True);
            Assert.That(m_store.TryClaim(NameSet.Group, new[] { b }, second), Is.False, "the key is the first owner's");
            Assert.That(m_store.TryClaim(NameSet.Group, new[] { Key(), a }, second), Is.False, "all or none: one key of two is held, so the other is not recorded either");
            Assert.That(Scalar("SELECT COUNT(*) FROM name_skeletons WHERE owner_id = '" + second + "'"), Is.EqualTo("0"));
            Assert.That(m_store.TryClaim(NameSet.Account, new[] { a }, second), Is.True, "each set is its own");
        }

        [Test]
        public void TheExplicitCheckSeesAnotherOwnersKeyAndNotItsOwn()
        {
            string key = Key(), owner = Owner(), other = Owner();
            m_store.TryClaim(NameSet.Account, new[] { key }, owner);

            Assert.That(m_store.IsHeldByAnother(NameSet.Account, new[] { key }, other), Is.True);
            Assert.That(m_store.IsHeldByAnother(NameSet.Account, new[] { key }, owner), Is.False);
            Assert.That(m_store.IsHeldByAnother(NameSet.Group, new[] { key }, other), Is.False);
            Assert.That(m_store.OwnersOf(NameSet.Account, new[] { key, Key() }), Is.EqualTo(new[] { owner }));
        }

        [Test]
        public void AKeyIsAHashSoNoNameIsStoredAndASkeletonOfAnyLengthFits()
        {
            string owner = Owner();
            string skeleton = new string('x', ConfusableSkeleton.MaxInputLength * 8) + "\U0001D400";

            Assert.That(m_store.TryClaim(NameSet.Group, new[] { skeleton }, owner), Is.True);
            Assert.That(Scalar("SELECT skeleton_hash FROM name_skeletons WHERE owner_id = '" + owner + "'"), Is.EqualTo(MySQLNameStore.HashOf(skeleton)).And.Length.EqualTo(64));
        }

        [Test]
        public void TheKeysAreCaseSensitiveHexSoOnlyTheSkeletonDecidesAndNotTheColumnsCollation()
        {
            string owner = Owner(), other = Owner();
            // Two keys whose hashes differ are two rows, however alike the keys read: the table's collation never merges two skeletons.
            Assert.That(m_store.TryClaim(NameSet.Group, new[] { "café-" + owner }, owner), Is.True);
            Assert.That(m_store.TryClaim(NameSet.Group, new[] { "cafe-" + owner }, other), Is.True);
        }

        [Test]
        public async Task ManyCreationsOfOneKeyAtOnceLeaveExactlyOneOwner()
        {
            string key = Key();
            string[] owners = Enumerable.Range(0, 12).Select(_ => Owner()).ToArray();

            bool[] results = await Task.WhenAll(owners.Select(o => Task.Run(() => m_store.TryClaim(NameSet.Account, new[] { key }, o))));

            Assert.That(results.Count(r => r), Is.EqualTo(1));
            Assert.That(Scalar("SELECT COUNT(*) FROM name_skeletons WHERE skeleton_hash = '" + MySQLNameStore.HashOf(key) + "'"), Is.EqualTo("1"));
        }

        [Test]
        public void ReleaseForgetsAnOwnersKeysAndSeedKeepsTheFirstHolder()
        {
            string key = Key(), first = Owner(), second = Owner();

            Assert.That(m_store.Seed(NameSet.Account, new[] { new KeyValuePair<string, string[]>(first, new[] { key }) }), Is.EqualTo(1));
            Assert.That(m_store.Seed(NameSet.Account, new[] { new KeyValuePair<string, string[]>(second, new[] { key }) }), Is.EqualTo(0), "INSERT IGNORE: the first holder keeps it");
            Assert.That(m_store.OwnersOf(NameSet.Account, new[] { key }), Is.EqualTo(new[] { first }));
            Assert.That(m_store.HasKeys(NameSet.Account), Is.True);

            m_store.Release(NameSet.Account, first);
            Assert.That(m_store.OwnersOf(NameSet.Account, new[] { key }), Is.Empty);
        }

        [Test]
        public void TheSeededListIsTheDefaultOneAndAPatternIsAddedOnceAndRemovedById()
        {
            IReadOnlyList<StoredPattern> list = m_store.Patterns();
            Assert.That(list.Select(p => p.Pattern), Is.SupersetOf(new[] { "*halcyon*", "*linden*", "admin", "administrator", "staff", "operator", "moderator", "system", "support" }));

            string pattern = "*" + Guid.NewGuid().ToString("N").Substring(0, 12) + "*";
            Assert.That(m_store.AddPattern(pattern, Guid.NewGuid(), out long id), Is.EqualTo(AddPatternOutcome.Added));
            m_patterns.Add(id);
            Assert.That(id, Is.GreaterThan(0));
            Assert.That(m_store.AddPattern(pattern.ToUpperInvariant(), Guid.NewGuid(), out _), Is.EqualTo(AddPatternOutcome.Duplicate), "the column's collation ignores case");
            Assert.That(m_store.Patterns().Select(p => p.Id), Does.Contain(id));

            Assert.That(m_store.RemovePattern(id), Is.True);
            Assert.That(m_store.RemovePattern(id), Is.False);
        }

        [Test]
        public void APatternWithAnyCharacterIsStoredAsItIs()
        {
            string pattern = "*Аdmîn-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "\U0001D400*";

            Assert.That(m_store.AddPattern(pattern, Guid.Empty, out long id), Is.EqualTo(AddPatternOutcome.Added));
            m_patterns.Add(id);

            Assert.That(m_store.Patterns().Single(p => p.Id == id).Pattern, Is.EqualTo(pattern));
        }

        [Test]
        public void TheListStopsAtItsLimit()
        {
            int have = m_store.Patterns().Count;
            List<long> added = new List<long>();
            try
            {
                for (int i = have; i < ReservedNamePatterns.MaxPatterns; i++)
                {
                    Assert.That(m_store.AddPattern("fill-" + i + "-" + Guid.NewGuid().ToString("N").Substring(0, 6), Guid.Empty, out long id), Is.EqualTo(AddPatternOutcome.Added));
                    added.Add(id);
                }

                Assert.That(m_store.AddPattern("one-too-many", Guid.Empty, out _), Is.EqualTo(AddPatternOutcome.ListFull));
            }
            finally
            {
                foreach (long id in added)
                    m_store.RemovePattern(id);
            }
        }

        [Test]
        public void TheNamesAreReadInPagesInIdOrderAfterACursor()
        {
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            for (int i = 1; i <= 5; i++)
                Halcyon.IntegrationTests.OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Page" + i, "Жан" + suffix, "a long enough password", "page" + i + "-" + suffix + "@example.org");
            for (int i = 1; i <= 3; i++)
                Sql("INSERT INTO osgroup (GroupID, Name, Charter, InsigniaID, FounderID, MembershipFee, OpenEnrollment, ShowInList, AllowPublish, MaturePublish, OwnerRoleID) VALUES ('ffffffff-0000-0000-0000-" + i.ToString("D12") + "', 'Group Ж" + i + "', '', '', '', 0, '0', 0, 0, 0, '')");

            IReadOnlyList<AccountNameRow> first = m_store.AccountsAfter(null, 3);
            IReadOnlyList<AccountNameRow> second = m_store.AccountsAfter(first[first.Count - 1].Id, 3);
            Assert.That(first, Has.Count.EqualTo(3));
            Assert.That(first.Select(a => a.Id).ToList(), Is.Ordered.Using<string>(StringComparer.Ordinal));
            Assert.That(second.Select(a => a.Id).Intersect(first.Select(a => a.Id)), Is.Empty, "a page starts after the cursor");
            Assert.That(m_store.AccountsAfter(null, 100000).Count, Is.LessThanOrEqualTo(MySQLNameStore.MaxBatch), "a limit beyond the bound is the bound");

            // Any script comes back as it was stored: walk the pages until the account made above is met.
            AccountNameRow found = null;
            string after = null;
            for (int pages = 0; pages < 1000 && found == null; pages++)
            {
                IReadOnlyList<AccountNameRow> page = m_store.AccountsAfter(after, MySQLNameStore.MaxBatch);
                found = page.FirstOrDefault(a => a.LastName == "Жан" + suffix);
                if (page.Count < MySQLNameStore.MaxBatch)
                    break;
                after = page[page.Count - 1].Id;
            }

            Assert.That(found, Is.Not.Null);

            IReadOnlyList<NamedId> groups = m_store.GroupsAfter("ffffffff-0000-0000-0000-000000000001", 5);
            Assert.That(groups.Select(g => g.Name), Is.EqualTo(new[] { "Group Ж2", "Group Ж3" }));
        }

        // ---- names that hold no key (the resumed backfill), keys that hold no name (orphans), and a deadlock ----

        private static string GroupId(int n)
        {
            return "ffffffff-1111-0000-0000-" + n.ToString("D12");
        }

        private static void InsertGroup(string id, string name)
        {
            Sql("INSERT INTO osgroup (GroupID, Name, Charter, InsigniaID, FounderID, MembershipFee, OpenEnrollment, ShowInList, AllowPublish, MaturePublish, OwnerRoleID) VALUES ('" + id + "', '" + name + "', '', '', '', 0, '0', 0, 0, 0, '')");
        }

        [Test]
        public void ANameThatHoldsNoKeyOfItsOwnIsCountedAndPagedAndOneThatHoldsOneIsNot()
        {
            // The statements join osgroup.GroupID (three-byte utf8) with name_skeletons.owner_id (utf8mb4): a mixed-collation comparison that must work.
            int before = m_store.CountWithoutKey(NameSet.Group);
            for (int i = 1; i <= 3; i++)
                InsertGroup(GroupId(i), "Resume Group " + i);
            m_owners.AddRange(Enumerable.Range(1, 3).Select(GroupId));

            Assert.That(m_store.CountWithoutKey(NameSet.Group), Is.EqualTo(before + 3));
            Assert.That(m_store.GroupsWithoutKeyAfter("ffffffff-1110", 500).Where(g => g.Id.StartsWith("ffffffff-1111", StringComparison.Ordinal)).Select(g => g.Id), Is.EqualTo(Enumerable.Range(1, 3).Select(GroupId)));

            Assert.That(m_store.Seed(NameSet.Group, new[] { new KeyValuePair<string, string[]>(GroupId(2), new[] { Key(), Key() }) }), Is.EqualTo(2));

            Assert.That(m_store.CountWithoutKey(NameSet.Group), Is.EqualTo(before + 2));
            Assert.That(m_store.GroupsWithoutKeyAfter("ffffffff-1110", 500).Where(g => g.Id.StartsWith("ffffffff-1111", StringComparison.Ordinal)).Select(g => g.Id), Is.EqualTo(new[] { GroupId(1), GroupId(3) }), "the one with a key is not read again");
            Assert.That(m_store.CountNames(NameSet.Group), Is.GreaterThanOrEqualTo(3));
        }

        [Test]
        public void AnAccountThatHoldsNoKeyOfItsOwnIsCountedAndPaged()
        {
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            Halcyon.IntegrationTests.OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Resume", "Ж" + suffix, "a long enough password", "resume-" + suffix + "@example.org");
            int before = m_store.CountWithoutKey(NameSet.Account);

            AccountNameRow found = null;
            string after = null;
            for (int pages = 0; pages < 1000 && found == null; pages++)
            {
                IReadOnlyList<AccountNameRow> page = m_store.AccountsWithoutKeyAfter(after, MySQLNameStore.MaxBatch);
                found = page.FirstOrDefault(a => a.LastName == "Ж" + suffix);
                if (page.Count < MySQLNameStore.MaxBatch)
                    break;
                after = page[page.Count - 1].Id;
            }

            Assert.That(found, Is.Not.Null, "an account with no key is in the pages of those that have none");
            Assert.That(before, Is.GreaterThanOrEqualTo(1));
            m_owners.Add(found.Id);
            Assert.That(m_store.Seed(NameSet.Account, new[] { new KeyValuePair<string, string[]>(found.Id, new[] { Key() }) }), Is.EqualTo(1));
            Assert.That(m_store.CountWithoutKey(NameSet.Account), Is.EqualTo(before - 1));
            Assert.That(m_store.CountNames(NameSet.Account), Is.GreaterThanOrEqualTo(1));
        }

        private static void PutKey(NameSet set, string owner, long ageSeconds)
        {
            Sql("INSERT INTO name_skeletons (name_set, skeleton_hash, owner_id, recorded) VALUES (" + (int)set + ", '" + MySQLNameStore.HashOf(Key()) + "', '" + owner + "', UNIX_TIMESTAMP() - " + ageSeconds + ")");
        }

        [Test]
        public void AKeyWhoseOwnerIsGoneIsAnOrphanOnceItIsOldAndOnlyAnOrphanIsFreed()
        {
            string gone = Owner(), young = Owner(), live = GroupId(9);
            InsertGroup(live, "Orphan Test Live Group");
            m_owners.Add(live);
            int before = m_store.CountOrphanKeys(NameSet.Group);

            PutKey(NameSet.Group, gone, 3600);                                      // the owner never existed: a crash between the claim and the insert, an hour ago
            PutKey(NameSet.Group, young, 5);                                        // a creation that is under way
            PutKey(NameSet.Group, live, 3600);                                      // a group that exists
            string goneHash = Scalar("SELECT skeleton_hash FROM name_skeletons WHERE owner_id = '" + gone + "'");
            string liveHash = Scalar("SELECT skeleton_hash FROM name_skeletons WHERE owner_id = '" + live + "'");

            Assert.That(m_store.CountOrphanKeys(NameSet.Group), Is.EqualTo(before + 1), "the old one with no owner; not the young one, not the one of the group that exists");
            IReadOnlyList<OrphanKey> orphans = m_store.OrphanKeysAfter(NameSet.Group, null, 500);
            Assert.That(orphans.Select(o => o.OwnerId), Does.Contain(gone).And.Not.Contain(young).And.Not.Contain(live));
            Assert.That(orphans.First(o => o.OwnerId == gone).Hash, Is.EqualTo(goneHash));
            Assert.That(m_store.OrphanKeysAfter(NameSet.Account, null, 500).Select(o => o.OwnerId), Does.Not.Contain(gone), "the other set's keys are its own");

            Assert.That(m_store.ReleaseOrphan(NameSet.Group, liveHash.Substring(0, 32)), Is.False, "a key of a group that exists is never freed");
            Assert.That(m_store.ReleaseOrphan(NameSet.Group, MySQLNameStore.HashOf("no such key").Substring(0, 32)), Is.False);
            Assert.That(m_store.ReleaseOrphan(NameSet.Group, goneHash.Substring(0, 31)), Is.False, "a shorter prefix is not an id");
            Assert.That(m_store.ReleaseOrphan(NameSet.Group, "%"), Is.False, "nothing that is not hexadecimal reaches the LIKE");
            Assert.That(m_store.ReleaseOrphan(NameSet.Group, goneHash.Substring(0, 32)), Is.True, "named by the first 32 characters of its hash");
            Assert.That(Scalar("SELECT COUNT(*) FROM name_skeletons WHERE owner_id IN ('" + gone + "', '" + live + "')"), Is.EqualTo("1"), "only the orphan was deleted");
            Assert.That(m_store.ReleaseOrphan(NameSet.Group, goneHash.Substring(0, 32)), Is.False, "a second time there is none");
        }

        [Test]
        public void AnAccountKeyWhoseAccountWasDeletedIsAnOrphanToo()
        {
            string gone = Owner();
            PutKey(NameSet.Account, gone, 3600);

            Assert.That(m_store.OrphanKeysAfter(NameSet.Account, null, 500).Select(o => o.OwnerId), Does.Contain(gone));
            Assert.That(m_store.ReleaseOrphan(NameSet.Account, Scalar("SELECT skeleton_hash FROM name_skeletons WHERE owner_id = '" + gone + "'")), Is.True);
        }

        // A deadlock between two multi-row inserts is MySQL's error 1213: the victim wrote nothing and is run once more. A trigger that signals the error is the deadlock, for the owner of the test only.
        private static IDisposable DeadlockForTheFirst(int failures, string owner, out string counterTable)
        {
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            string table = "name_deadlock_attempts_" + suffix;
            string trigger = "name_deadlock_" + suffix;
            counterTable = table;
            Sql("CREATE TABLE " + table + " (n INT) ENGINE=MyISAM");
            Sql("CREATE TRIGGER " + trigger + " BEFORE INSERT ON name_skeletons FOR EACH ROW " +
                "BEGIN IF NEW.owner_id = '" + owner + "' THEN INSERT INTO " + table + " VALUES (1); " +
                "IF (SELECT COUNT(*) FROM " + table + ") <= " + failures + " THEN SIGNAL SQLSTATE '40001' SET MYSQL_ERRNO = 1213, MESSAGE_TEXT = 'Deadlock found when trying to get lock'; END IF; END IF; END");
            return new Cleanup(() =>
            {
                Sql("DROP TRIGGER IF EXISTS " + trigger);
                Sql("DROP TABLE IF EXISTS " + table);
            });
        }

        private sealed class Cleanup : IDisposable
        {
            private readonly Action m_action;

            public Cleanup(Action action)
            {
                m_action = action;
            }

            public void Dispose()
            {
                m_action();
            }
        }

        // The data layer (MySQLSimpleDB) runs a statement outside a transaction again, after a wait of 3 to 6 seconds, when MySQL chose it as a deadlock's victim: this pins what the name store relies on.
        [Test]
        public void AClaimThatWasTheVictimOfADeadlockIsRunAgainByTheDataLayerAndSucceeds()
        {
            string owner = Owner();
            using (DeadlockForTheFirst(1, owner, out string counter))
            {
                Assert.That(m_store.TryClaim(NameSet.Group, new[] { Key(), Key() }, owner), Is.True);
                Assert.That(Scalar("SELECT COUNT(*) FROM " + counter), Is.EqualTo("3"), "the first statement failed on its first row, the retry inserted both");
                Assert.That(Scalar("SELECT COUNT(*) FROM name_skeletons WHERE owner_id = '" + owner + "'"), Is.EqualTo("2"));
            }
        }

        [Test]
        public void ADuplicateIsTheAnswerNoAndNotAnError()
        {
            string key = Key();
            Assert.That(m_store.TryClaim(NameSet.Group, new[] { key }, Owner()), Is.True);
            Assert.That(m_store.TryClaim(NameSet.Group, new[] { key }, Owner()), Is.False);
        }

        [Test]
        public async Task ManyClaimsOfOverlappingKeysInDifferentOrdersAtOnceNeverLeaveAHalfRecordedNameOrAnError()
        {
            string[] shared = Enumerable.Range(0, 4).Select(_ => Key()).ToArray();
            string[] owners = Enumerable.Range(0, 16).Select(_ => Owner()).ToArray();

            // Every task claims the same four keys, half of them given in the reverse order: statements that wrote them in the order given could lock against each other.
            bool[] results = await Task.WhenAll(owners.Select((o, i) => Task.Run(() => m_store.TryClaim(NameSet.Group, i % 2 == 0 ? shared : shared.Reverse().ToArray(), o))));

            Assert.That(results.Count(r => r), Is.EqualTo(1), "one owner holds the name; the rest are refused, all or none, and none raised");
            Assert.That(Scalar("SELECT COUNT(*) FROM name_skeletons WHERE owner_id IN ('" + string.Join("', '", owners) + "')"), Is.EqualTo("4"));
        }

        [Test]
        public void TheRegionAndEstateNamesAreReadForTheInMemoryComparison()
        {
            Assert.That(m_store.RegionNames(), Is.Not.Null);
            Assert.That(m_store.EstateNames(), Is.Not.Null);
        }
    }
}

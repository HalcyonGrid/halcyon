using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Names;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The two statements a rename adds to <see cref="MySQLNameStore"/> (ADR 0052 point 5) against the real MySQL: <c>ClaimNew</c> records the keys an owner does not hold yet, all or none, and says which it recorded;
    /// <c>ReleaseKeys</c> deletes those keys of that owner and no others.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class NameStoreRenameKeysTests
    {
        private MySQLNameStore m_store;
        private readonly List<string> m_owners = new List<string>();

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
        }

        private string Owner()
        {
            string id = Guid.NewGuid().ToString("D");
            m_owners.Add(id);
            return id;
        }

        private static string[] Keys(int count = 2)
        {
            return Enumerable.Range(0, count).Select(_ => "key-" + Guid.NewGuid().ToString("N")).ToArray();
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

        private IReadOnlyList<string> Held(string owner, IEnumerable<string> keys)
        {
            return keys.Where(k => m_store.OwnersOf(NameSet.Account, new[] { k }).Contains(owner)).ToList();
        }

        [Test]
        public void ClaimNewRecordsAllTheKeysOfAnOwnerThatHoldsNoneAndReturnsTheirHashes()
        {
            string owner = Owner();
            string[] keys = Keys(3);

            bool claimed = m_store.ClaimNew(NameSet.Account, keys, owner, out IReadOnlyList<string> hashes);

            Assert.That(claimed, Is.True);
            Assert.That(hashes, Is.EquivalentTo(keys.Select(MySQLNameStore.HashOf)));
            Assert.That(Held(owner, keys), Is.EquivalentTo(keys));
        }

        [Test]
        public void ClaimNewRecordsOnlyTheKeysTheOwnerDoesNotHoldAndSaysWhichThoseAre()
        {
            string owner = Owner();
            string[] old = Keys(2);
            Assert.That(m_store.TryClaim(NameSet.Account, old, owner), Is.True);
            string[] fresh = Keys(2);

            bool claimed = m_store.ClaimNew(NameSet.Account, old.Concat(fresh).ToArray(), owner, out IReadOnlyList<string> hashes);

            Assert.That(claimed, Is.True, "a key the owner holds is no clash");
            Assert.That(hashes, Is.EquivalentTo(fresh.Select(MySQLNameStore.HashOf)), "only the new keys are this request's");
            Assert.That(Held(owner, old.Concat(fresh)), Has.Count.EqualTo(4));
        }

        [Test]
        public void ClaimNewOfKeysTheOwnerHoldsAlreadyClaimsNothingAndSucceeds()
        {
            string owner = Owner();
            string[] old = Keys(2);
            m_store.TryClaim(NameSet.Account, old, owner);

            Assert.That(m_store.ClaimNew(NameSet.Account, old, owner, out IReadOnlyList<string> hashes), Is.True);
            Assert.That(hashes, Is.Empty);
        }

        [Test]
        public void ClaimNewFailsAndRecordsNothingWhenAnotherOwnerHoldsOneOfTheKeys()
        {
            string other = Owner(), owner = Owner();
            string[] taken = Keys(1);
            m_store.TryClaim(NameSet.Account, taken, other);
            string[] fresh = Keys(2);

            bool claimed = m_store.ClaimNew(NameSet.Account, fresh.Concat(taken).ToArray(), owner, out IReadOnlyList<string> hashes);

            Assert.That(claimed, Is.False);
            Assert.That(hashes, Is.Empty);
            Assert.That(Held(owner, fresh), Is.Empty, "all or none: the keys that were free were not recorded");
            Assert.That(Held(other, taken), Is.EquivalentTo(taken));
        }

        [Test]
        public void ReleaseKeysDeletesTheGivenKeysOfThatOwnerAndNothingElse()
        {
            string owner = Owner(), other = Owner();
            string[] old = Keys(2), fresh = Keys(2), others = Keys(1);
            m_store.TryClaim(NameSet.Account, old, owner);
            m_store.ClaimNew(NameSet.Account, fresh, owner, out IReadOnlyList<string> hashes);
            m_store.TryClaim(NameSet.Account, others, other);

            // Asked to release the other owner's key as well: it is not the owner's, so it stays.
            m_store.ReleaseKeys(NameSet.Account, owner, hashes.Concat(others.Select(MySQLNameStore.HashOf)).ToList());

            Assert.That(Held(owner, fresh), Is.Empty);
            Assert.That(Held(owner, old), Is.EquivalentTo(old), "the old name's keys stay");
            Assert.That(Held(other, others), Is.EquivalentTo(others));
        }

        [Test]
        public void ReleaseKeysOfNoKeysDoesNothing()
        {
            string owner = Owner();
            string[] old = Keys(1);
            m_store.TryClaim(NameSet.Account, old, owner);

            Assert.DoesNotThrow(() => m_store.ReleaseKeys(NameSet.Account, owner, Array.Empty<string>()));
            Assert.That(Held(owner, old), Is.EquivalentTo(old));
        }
    }
}

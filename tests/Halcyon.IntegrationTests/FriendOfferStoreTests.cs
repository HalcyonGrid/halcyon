using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.SimpleDB;
using Halcyon.Region.CoreModules.Avatar.Friends;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The pending friendship offers (handoff brief 20 session B item 3, <c>docs/invitations.md</c>), against the real MySQL the integration tests share: an offer is answered once, only by the account
    /// it was made to, never after it has expired, and a recipient cannot be buried under offers. Every rule is one conditional statement, so regions that race are decided by the database.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class FriendOfferStoreTests
    {
        private const int Week = 7 * 86400;
        private FriendOfferStore m_store;
        private UUID m_alice, m_bob, m_mallory;

        [SetUp]
        public void SetUp()
        {
            m_store = new FriendOfferStore(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
            m_alice = UUID.Random();
            m_bob = UUID.Random();
            m_mallory = UUID.Random();
        }

        [TearDown]
        public void TearDown()
        {
            string ids = "'" + m_alice + "','" + m_bob + "','" + m_mallory + "'";
            Sql("DELETE FROM friend_offers WHERE to_agent_id IN (" + ids + ") OR from_agent_id IN (" + ids + ")");
        }

        private static long Number(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    return Convert.ToInt64(command.ExecuteScalar());
            }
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

        [Test]
        public void TheTableIsThereAfterTheUpgrade()
        {
            Assert.That(m_store.TableExists(), Is.True);
        }

        [Test]
        public void AnOfferIsAnsweredOnceByTheAccountItWasMadeTo()
        {
            m_store.Record(m_alice, m_bob, Week, 200);

            Assert.That(m_store.TryTake(m_bob, m_alice, Week), Is.True, "the invitee answers");
            Assert.That(m_store.TryTake(m_bob, m_alice, Week), Is.False, "replay: the offer is gone");
        }

        [Test]
        public void AnotherAccountCannotAnswerAnOfferThatWasNotMadeToIt()
        {
            m_store.Record(m_alice, m_bob, Week, 200);

            Assert.That(m_store.TryTake(m_mallory, m_alice, Week), Is.False, "Mallory has no offer from Alice");
            Assert.That(m_store.TryTake(m_alice, m_bob, Week), Is.False, "an offer is not a friendship both ways: Alice has no offer from Bob");
            Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE to_agent_id = '" + m_bob + "' AND from_agent_id = '" + m_alice + "'"), Is.EqualTo(1), "Bob's offer is still there for Bob");
            Assert.That(m_store.TryTake(m_bob, m_alice, Week), Is.True);
        }

        [Test]
        public void AnAnswerWithNoOfferIsRefused()
        {
            Assert.That(m_store.TryTake(m_bob, m_alice, Week), Is.False);
            Assert.That(m_store.TryTake(m_bob, m_bob, Week), Is.False, "nobody befriends themselves");
            Assert.That(m_store.TryTake(m_bob, UUID.Zero, Week), Is.False);
        }

        [Test]
        public void AnOfferOlderThanItsLifeIsNotAnOffer()
        {
            m_store.Record(m_alice, m_bob, Week, 200);
            Sql("UPDATE friend_offers SET offered_at = UNIX_TIMESTAMP() - " + (Week + 60) + " WHERE to_agent_id = '" + m_bob + "'");

            Assert.That(m_store.TryTake(m_bob, m_alice, Week), Is.False, "expired");
            Assert.That(m_store.DeleteExpired(Week, 500), Is.GreaterThanOrEqualTo(1));
            Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE to_agent_id = '" + m_bob + "'"), Is.EqualTo(0), "the purge removed it");
        }

        [Test]
        public void AnotherOfferFromTheSameAccountRenewsTheFirstAndIsStillAnsweredOnce()
        {
            m_store.Record(m_alice, m_bob, Week, 200);
            Sql("UPDATE friend_offers SET offered_at = UNIX_TIMESTAMP() - " + (Week - 60) + " WHERE to_agent_id = '" + m_bob + "'");
            m_store.Record(m_alice, m_bob, Week, 200);

            Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE to_agent_id = '" + m_bob + "'"), Is.EqualTo(1), "one row");
            Assert.That(Number("SELECT UNIX_TIMESTAMP() - offered_at FROM friend_offers WHERE to_agent_id = '" + m_bob + "'"), Is.LessThan(30), "renewed");
            Assert.That(m_store.TryTake(m_bob, m_alice, Week), Is.True);
            Assert.That(m_store.TryTake(m_bob, m_alice, Week), Is.False);
        }

        [Test]
        public void SixteenAnswersAtTheSameMomentHaveExactlyOneWinner()
        {
            for (int round = 0; round < 5; round++)
            {
                UUID from = UUID.Random(), to = UUID.Random();
                m_store.Record(from, to, Week, 200);
                using (ManualResetEventSlim go = new ManualResetEventSlim())
                {
                    Task<bool>[] attempts = Enumerable.Range(0, 16).Select(i => Task.Factory.StartNew(() =>
                    {
                        go.Wait();
                        return m_store.TryTake(to, from, Week);
                    }, TaskCreationOptions.LongRunning)).ToArray();

                    go.Set();
                    Task.WaitAll(attempts);
                    Assert.That(attempts.Count(a => a.Result), Is.EqualTo(1), "round " + round + ": one winner");
                }
            }
        }

        [Test]
        public void ARecipientHoldsAtMostTheCapAndTheOldestGoes()
        {
            UUID[] senders = Enumerable.Range(0, 3).Select(_ => UUID.Random()).ToArray();
            try
            {
                foreach (UUID sender in senders)
                    m_store.Record(sender, m_bob, Week, 3);
                // Record stamps with the database's clock in whole seconds; make the order unambiguous: senders[0] is the oldest.
                for (int i = 0; i < senders.Length; i++)
                    Sql("UPDATE friend_offers SET offered_at = UNIX_TIMESTAMP() - " + (100 - i) + " WHERE to_agent_id = '" + m_bob + "' AND from_agent_id = '" + senders[i] + "'");
                m_store.Record(m_alice, m_bob, Week, 3);

                Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE to_agent_id = '" + m_bob + "'"), Is.EqualTo(3), "the cap holds");
                Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE to_agent_id = '" + m_bob + "' AND from_agent_id = '" + m_alice + "'"), Is.EqualTo(1), "the new offer is there");
                Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE to_agent_id = '" + m_bob + "' AND from_agent_id = '" + senders[0] + "'"), Is.EqualTo(0), "the oldest went");
            }
            finally
            {
                foreach (UUID sender in senders)
                    Sql("DELETE FROM friend_offers WHERE from_agent_id = '" + sender + "'");
            }
        }

        [Test]
        public void OneAccountHasAtMostTheCapOffersOutstandingSoRandomRecipientsCannotFillTheTable()
        {
            UUID[] recipients = Enumerable.Range(0, 4).Select(_ => UUID.Random()).ToArray();
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    m_store.Record(m_mallory, recipients[i], Week, 3);
                    Sql("UPDATE friend_offers SET offered_at = UNIX_TIMESTAMP() - " + (100 - i) + " WHERE from_agent_id = '" + m_mallory + "' AND to_agent_id = '" + recipients[i] + "'");
                }
                m_store.Record(m_mallory, recipients[3], Week, 3);

                Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE from_agent_id = '" + m_mallory + "'"), Is.EqualTo(3), "the cap holds for the sender");
                Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE from_agent_id = '" + m_mallory + "' AND to_agent_id = '" + recipients[0] + "'"), Is.EqualTo(0), "the sender's oldest went");
                Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE from_agent_id = '" + m_mallory + "' AND to_agent_id = '" + recipients[3] + "'"), Is.EqualTo(1), "the new one is there");
            }
            finally
            {
                foreach (UUID r in recipients)
                    Sql("DELETE FROM friend_offers WHERE to_agent_id = '" + r + "'");
            }
        }

        [Test]
        public void AnOfferToOneselfOrFromNobodyIsNotRecorded()
        {
            m_store.Record(m_alice, m_alice, Week, 200);
            m_store.Record(UUID.Zero, m_bob, Week, 200);
            m_store.Record(m_alice, UUID.Zero, Week, 200);

            Assert.That(Number("SELECT COUNT(*) FROM friend_offers WHERE to_agent_id IN ('" + m_alice + "', '" + m_bob + "', '" + UUID.Zero + "')"), Is.EqualTo(0));
        }
    }
}

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.SimpleDB;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Regions share one table and race on it (brief 20 session A review, item 9): every write is one conditional statement, so of any number of changes made at the same moment from one account exactly
    /// one wins, and the rest are told it did not happen. Against the real MySQL the integration tests share.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class DisplayNameStoreRaceTests
    {
        private DisplayNameStore m_store;
        private readonly UUID m_agent = UUID.Random();

        [SetUp]
        public void SetUp()
        {
            m_store = new DisplayNameStore(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
        }

        [TearDown]
        public void TearDown()
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("DELETE FROM display_names WHERE agent_id = '" + m_agent + "'", connection))
                    command.ExecuteNonQuery();
            }
        }

        [Test]
        public void SixteenChangesAtTheSameMomentFromOneAccountHaveExactlyOneWinner()
        {
            for (int round = 0; round < 5; round++)
            {
                UUID agent = UUID.Random();
                using (ManualResetEventSlim go = new ManualResetEventSlim())
                {
                    Task<bool>[] attempts = Enumerable.Range(0, 16).Select(i => Task.Factory.StartNew(() =>
                    {
                        go.Wait();
                        return m_store.TrySet(agent, string.Empty, "Name " + i, 7 * 86400);
                    }, TaskCreationOptions.LongRunning)).ToArray();

                    go.Set();
                    Task.WaitAll(attempts);

                    Assert.That(attempts.Count(a => a.Result), Is.EqualTo(1), "round " + round + ": one winner");
                    using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
                    {
                        connection.Open();
                        using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM display_names WHERE agent_id = '" + agent + "' AND display_name LIKE 'Name %' AND next_change_at > UNIX_TIMESTAMP()", connection))
                            Assert.That(Convert.ToInt64(command.ExecuteScalar()), Is.EqualTo(1), "one row, written once, with the wait running");
                        using (MySqlCommand command = new MySqlCommand("DELETE FROM display_names WHERE agent_id = '" + agent + "'", connection))
                            command.ExecuteNonQuery();
                    }
                }
            }
        }

        [Test]
        public void ASecondChangeInsideTheWaitIsNotWrittenAndAResetStillIs()
        {
            Assert.That(m_store.TrySet(m_agent, string.Empty, "First", 7 * 86400), Is.True);
            Assert.That(m_store.TrySet(m_agent, "First", "Second", 7 * 86400), Is.False, "the wait is not over");
            Assert.That(m_store.TryReset(m_agent, "First"), Is.True);
            Assert.That(m_store.TryReset(m_agent, "First"), Is.False, "the name it expected is gone");
        }
    }
}

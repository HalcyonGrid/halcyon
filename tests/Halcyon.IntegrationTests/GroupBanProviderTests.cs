using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data.SimpleDB;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A group's ban list in the groups provider (handoff brief 20 session B item 5, <c>docs/groups.md</c> "The ban list"), against the real MySQL the integration tests share: an account is banned
    /// from a group once, a group holds at most the limit it is given however many bans race for the last places, a ban is lifted once, one group's bans are not another's, and a banned account is
    /// not added to the group by any path that adds members.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class GroupBanProviderTests
    {
        private NativeGroupDataProvider m_provider;
        private UUID m_group, m_other, m_by;

        [SetUp]
        public void SetUp()
        {
            m_provider = new NativeGroupDataProvider(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
            m_group = UUID.Random();
            m_other = UUID.Random();
            m_by = UUID.Random();
        }

        [TearDown]
        public void TearDown()
        {
            Sql("DELETE FROM group_bans WHERE group_id IN ('" + m_group + "', '" + m_other + "')");
            Sql("DELETE FROM osgroupmembership WHERE GroupID IN ('" + m_group + "', '" + m_other + "')");
            Sql("DELETE FROM osgrouprolemembership WHERE GroupID IN ('" + m_group + "', '" + m_other + "')");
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

        private static long Number(string sql)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    return Convert.ToInt64(command.ExecuteScalar());
            }
        }

        [Test]
        public void TheTableIsThereAfterTheUpgrade()
        {
            Assert.That(m_provider.GroupBansAvailable(), Is.True);
        }

        [Test]
        public void ABanIsListedWithItsDateAndIsPerGroup()
        {
            UUID agent = UUID.Random();
            Assert.That(m_provider.AddGroupBan(m_group, agent, m_by, 500), Is.EqualTo(GroupBanResult.Added));

            Assert.That(m_provider.IsAgentBanned(m_group, agent), Is.True);
            Assert.That(m_provider.IsAgentBanned(m_other, agent), Is.False, "banned from one group, not from another");
            GroupBanEntry entry = m_provider.GetGroupBans(m_group).Single();
            Assert.That(entry.AgentID, Is.EqualTo(agent));
            Assert.That(Math.Abs(entry.BannedAt - DateTimeOffset.UtcNow.ToUnixTimeSeconds()), Is.LessThan(30));
            Assert.That(m_provider.GetGroupBans(m_other), Is.Empty);
        }

        [Test]
        public void AnAccountIsBannedOnceAndALiftedBanIsLiftedOnce()
        {
            UUID agent = UUID.Random();
            Assert.That(m_provider.AddGroupBan(m_group, agent, m_by, 500), Is.EqualTo(GroupBanResult.Added));
            Assert.That(m_provider.AddGroupBan(m_group, agent, m_by, 500), Is.EqualTo(GroupBanResult.AlreadyBanned));
            Assert.That(m_provider.GetGroupBans(m_group), Has.Count.EqualTo(1));

            Assert.That(m_provider.RemoveGroupBan(m_group, agent), Is.True);
            Assert.That(m_provider.RemoveGroupBan(m_group, agent), Is.False, "already lifted");
            Assert.That(m_provider.IsAgentBanned(m_group, agent), Is.False);
        }

        [Test]
        public void AGroupHoldsAtMostTheLimit()
        {
            for (int i = 0; i < 3; i++)
                Assert.That(m_provider.AddGroupBan(m_group, UUID.Random(), m_by, 3), Is.EqualTo(GroupBanResult.Added));

            Assert.That(m_provider.AddGroupBan(m_group, UUID.Random(), m_by, 3), Is.EqualTo(GroupBanResult.ListFull));
            Assert.That(m_provider.GetGroupBans(m_group), Has.Count.EqualTo(3));
        }

        [Test]
        public void TwentyBansAtTheSameMomentForFivePlacesFillFiveAndNoMore()
        {
            for (int round = 0; round < 3; round++)
            {
                UUID group = UUID.Random();
                try
                {
                    using (ManualResetEventSlim go = new ManualResetEventSlim())
                    {
                        Task<GroupBanResult>[] attempts = Enumerable.Range(0, 20).Select(i => Task.Factory.StartNew(() =>
                        {
                            go.Wait();
                            return m_provider.AddGroupBan(group, UUID.Random(), m_by, 5);
                        }, TaskCreationOptions.LongRunning)).ToArray();

                        go.Set();
                        Task.WaitAll(attempts);

                        Assert.That(attempts.Count(a => a.Result == GroupBanResult.Added), Is.EqualTo(5), "round " + round);
                        Assert.That(m_provider.GetGroupBans(group), Has.Count.EqualTo(5), "round " + round + ": the limit is exact");
                    }
                }
                finally
                {
                    Sql("DELETE FROM group_bans WHERE group_id = '" + group + "'");
                }
            }
        }

        [Test]
        public void TenBansForFivePlacesWithTheCountAndTheInsertPulledApartStillFillFiveBecauseOfTheLock()
        {
            // The window between the count and the insert is made 150 ms wide: without the named lock on the group every attempt counts before any inserts and all ten are added.
            m_provider.BetweenBanCountAndInsert = () => Thread.Sleep(150);
            using (ManualResetEventSlim go = new ManualResetEventSlim())
            {
                Task<GroupBanResult>[] attempts = Enumerable.Range(0, 10).Select(i => Task.Factory.StartNew(() =>
                {
                    go.Wait();
                    return m_provider.AddGroupBan(m_group, UUID.Random(), m_by, 5);
                }, TaskCreationOptions.LongRunning)).ToArray();

                go.Set();
                Task.WaitAll(attempts);

                Assert.That(attempts.Count(a => a.Result == GroupBanResult.Added), Is.EqualTo(5), "exactly the places there were");
                Assert.That(attempts.Count(a => a.Result == GroupBanResult.ListFull), Is.EqualTo(5));
                Assert.That(m_provider.GetGroupBans(m_group), Has.Count.EqualTo(5));
            }
        }

        [Test]
        public void ABannedAccountIsNotAddedToTheGroupByAnyPathThatAddsMembers()
        {
            UUID banned = UUID.Random(), fine = UUID.Random();
            m_provider.AddGroupBan(m_group, banned, m_by, 500);

            Assert.That(m_provider.AddAgentToGroup(new GroupRequestID { AgentID = banned }, banned, m_group, UUID.Zero, true), Is.False, "not even by an invitation that skips the checks");
            Assert.That(Number("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = '" + m_group + "' AND AgentID = '" + banned + "'"), Is.EqualTo(0));

            Assert.That(m_provider.AddAgentToGroup(new GroupRequestID { AgentID = fine }, fine, m_group, UUID.Zero, true), Is.True, "and an account that is not banned still is");
            Assert.That(Number("SELECT COUNT(*) FROM osgroupmembership WHERE GroupID = '" + m_group + "' AND AgentID = '" + fine + "'"), Is.EqualTo(1));
        }
    }
}

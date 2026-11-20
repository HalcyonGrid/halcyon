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
    /// An invitation is answered once (review of brief 20 session B, finding 6d), against the real MySQL the integration tests share: <c>TakeAgentToGroupInvite</c> is one conditional delete, so of any
    /// number of answers made at the same moment exactly one wins and the others find nothing; an invitation that was taken and could not be honoured is put back, and never over a newer one.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class GroupInvitationProviderTests
    {
        private NativeGroupDataProvider m_provider;
        private UUID m_group, m_agent, m_invite;

        [SetUp]
        public void SetUp()
        {
            m_provider = new NativeGroupDataProvider(new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
            m_group = UUID.Random();
            m_agent = UUID.Random();
            m_invite = UUID.Random();
            Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES ('" + m_invite + "', '" + m_group + "', '" + UUID.Zero + "', '" + m_agent + "')");
        }

        [TearDown]
        public void TearDown()
        {
            Sql("DELETE FROM osgroupinvite WHERE GroupID = '" + m_group + "'");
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

        private long Invitations()
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM osgroupinvite WHERE GroupID = '" + m_group + "'", connection))
                    return Convert.ToInt64(command.ExecuteScalar());
            }
        }

        private GroupInviteInfo Invite()
        {
            return new GroupInviteInfo { GroupID = m_group, AgentID = m_agent, InviteID = m_invite, RoleID = UUID.Zero };
        }

        [Test]
        public void SixteenAnswersAtTheSameMomentHaveExactlyOneWinner()
        {
            for (int round = 0; round < 3; round++)
            {
                UUID invite = UUID.Random(), group = UUID.Random();
                Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES ('" + invite + "', '" + group + "', '" + UUID.Zero + "', '" + m_agent + "')");
                try
                {
                    using (ManualResetEventSlim go = new ManualResetEventSlim())
                    {
                        Task<bool>[] answers = Enumerable.Range(0, 16).Select(i => Task.Factory.StartNew(() =>
                        {
                            go.Wait();
                            return m_provider.TakeAgentToGroupInvite(new GroupRequestID(), invite);
                        }, TaskCreationOptions.LongRunning)).ToArray();

                        go.Set();
                        Task.WaitAll(answers);

                        Assert.That(answers.Count(a => a.Result), Is.EqualTo(1), "round " + round);
                    }
                }
                finally
                {
                    Sql("DELETE FROM osgroupinvite WHERE GroupID = '" + group + "'");
                }
            }
        }

        [Test]
        public void AnInvitationThatWasTakenIsGoneAndAnInvitationThatIsNotThereIsNotTaken()
        {
            Assert.That(m_provider.TakeAgentToGroupInvite(new GroupRequestID(), m_invite), Is.True);
            Assert.That(Invitations(), Is.EqualTo(0));
            Assert.That(m_provider.TakeAgentToGroupInvite(new GroupRequestID(), m_invite), Is.False, "the second answer finds nothing");
            Assert.That(m_provider.TakeAgentToGroupInvite(new GroupRequestID(), UUID.Random()), Is.False);
        }

        [Test]
        public void AnInvitationThatCouldNotBeHonouredIsPutBackAndAnsweredOnceMore()
        {
            Assert.That(m_provider.TakeAgentToGroupInvite(new GroupRequestID(), m_invite), Is.True);

            m_provider.RestoreAgentToGroupInvite(Invite());

            Assert.That(Invitations(), Is.EqualTo(1));
            Assert.That(m_provider.GetAgentInviteToGroup(new GroupRequestID(), m_agent, m_group).InviteID, Is.EqualTo(m_invite));
            Assert.That(m_provider.TakeAgentToGroupInvite(new GroupRequestID(), m_invite), Is.True, "and it can be answered again");
        }

        [Test]
        public void ARestoredInvitationNeitherReplacesANewerOneNorIsInsertedTwice()
        {
            Assert.That(m_provider.TakeAgentToGroupInvite(new GroupRequestID(), m_invite), Is.True);
            UUID newer = UUID.Random();
            Sql("INSERT INTO osgroupinvite (InviteID, GroupID, RoleID, AgentID) VALUES ('" + newer + "', '" + m_group + "', '" + UUID.Zero + "', '" + m_agent + "')");

            m_provider.RestoreAgentToGroupInvite(Invite());

            Assert.That(Invitations(), Is.EqualTo(1), "the group holds one invitation for an agent");
            Assert.That(m_provider.GetAgentInviteToGroup(new GroupRequestID(), m_agent, m_group).InviteID, Is.EqualTo(newer), "the newer one stands");

            Sql("DELETE FROM osgroupinvite WHERE InviteID = '" + newer + "'");
            m_provider.RestoreAgentToGroupInvite(Invite());
            m_provider.RestoreAgentToGroupInvite(Invite());
            Assert.That(Invitations(), Is.EqualTo(1), "a restore twice is one row");
        }
    }
}

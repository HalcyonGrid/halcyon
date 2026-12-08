using System;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.IntegrationTests.OperatorTooling;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Writing where an agent is, against the real MySQL: <c>UPDATE agents SET currentRegion, currentHandle (and agentOnline) WHERE UUID = ? AND sessionID = ?</c>, named columns, nothing else of the row. A login that
    /// commits between a read of the session and the write survives; a late call for an old session changes nothing of the new row; a manager that remembers agents (a region's) is left with no stale row.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class LocationSessionDataTests
    {
        private static MySQLUserData s_users;

        private sealed class TestUserManager : UserProfileManager
        {
            public TestUserManager(UserDataCaching caching) : base(null, caching)
            {
                AddPlugin(s_users);
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        [OneTimeSetUp]
        public void OpenUserData()
        {
            s_users = new MySQLUserData();
            s_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        private static UUID Register()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            return WebsiteAccountTests.RegisterLikeTheWebsite("Loc", last, "location-test-pw", "loc-" + last + "@example.org");
        }

        private static UserAgentData Login(UUID user, bool online = true)
        {
            UserAgentData row = new UserAgentData
            {
                ProfileID = user,
                SessionID = UUID.Random(),
                SecureSessionID = UUID.Random(),
                AgentIP = "10.1.2.3",
                AgentPort = 9000,
                AgentOnline = online,
                LoginTime = 1700000000,
                LogoutTime = 0,
                Region = UUID.Random(),
                Handle = 1099511628032000UL,
                Position = new Vector3(1f, 2f, 3f),
                LookAt = new Vector3(0f, 1f, 0f),
            };
            s_users.AddNewUserAgent(row);
            return row;
        }

        private static void AssertUnchangedExceptLocation(UserAgentData read, UserAgentData row)
        {
            Assert.That(read.SessionID, Is.EqualTo(row.SessionID));
            Assert.That(read.SecureSessionID, Is.EqualTo(row.SecureSessionID));
            Assert.That(read.AgentIP, Is.EqualTo("10.1.2.3"));
            Assert.That(read.AgentPort, Is.EqualTo(9000u));
            Assert.That(read.LoginTime, Is.EqualTo(1700000000));
            Assert.That(read.LogoutTime, Is.EqualTo(0));
            Assert.That(read.Position, Is.EqualTo(row.Position));
            Assert.That(read.LookAt, Is.EqualTo(row.LookAt));
        }

        [Test]
        public void TheCurrentSessionGetsItsRegionAndHandleAndTheOnlineMarkAndNothingElseOfTheRowChanges()
        {
            UUID account = Register();
            UserAgentData row = Login(account, online: false);
            UUID region = UUID.Random();

            Assert.That(s_users.UpdateAgentLocation(account, row.SessionID, region, 1099511629056000UL, markOnline: true), Is.True);

            UserAgentData read = s_users.ReadAgentByUUID(account);
            Assert.That(read.Region, Is.EqualTo(region));
            Assert.That(read.Handle, Is.EqualTo(1099511629056000UL));
            Assert.That(read.AgentOnline, Is.True);
            AssertUnchangedExceptLocation(read, row);
        }

        [Test]
        public void WithoutTheOnlineMarkTheStoredMarkIsKept()
        {
            UUID account = Register();
            UserAgentData offline = Login(account, online: false);
            Assert.That(s_users.UpdateAgentLocation(account, offline.SessionID, UUID.Random(), 5, markOnline: false), Is.True);
            Assert.That(s_users.ReadAgentByUUID(account).AgentOnline, Is.False, "update_user_current_region never marks an agent online");

            UUID other = Register();
            UserAgentData online = Login(other, online: true);
            Assert.That(s_users.UpdateAgentLocation(other, online.SessionID, UUID.Random(), 5, markOnline: false), Is.True);
            Assert.That(s_users.ReadAgentByUUID(other).AgentOnline, Is.True);
        }

        [Test]
        public void ALocationOfAnOldSessionAfterANewLoginChangesNothingOfTheNewRow()
        {
            UUID account = Register();
            UserAgentData old = Login(account);
            UserAgentData newer = Login(account);

            Assert.That(s_users.UpdateAgentLocation(account, old.SessionID, UUID.Random(), 5, markOnline: true), Is.False, "no row matched: the old session is not the current one");

            UserAgentData read = s_users.ReadAgentByUUID(account);
            Assert.That(read.Region, Is.EqualTo(newer.Region));
            Assert.That(read.Handle, Is.EqualTo(newer.Handle));
            Assert.That(read.AgentOnline, Is.True);
            AssertUnchangedExceptLocation(read, newer);
        }

        [Test]
        public void ALoginThatCommitsBetweenTheReadOfTheSessionAndTheWriteIsNotOverwritten()
        {
            UUID account = Register();
            Login(account, online: false);
            TestUserManager copy = new TestUserManager(UserDataCaching.UserServer(0));
            UserAgentData read = copy.GetUserProfile(account, true).CurrentAgent;   // the call reads the row ...
            UserAgentData newer = Login(account);                                  // ... a login commits ...

            bool matched = copy.UpdateAgentLocation(account, read.SessionID, UUID.Random(), 5, markOnline: true);   // ... and then the write

            Assert.That(matched, Is.False);
            UserAgentData after = s_users.ReadAgentByUUID(account);
            Assert.That(after.SessionID, Is.EqualTo(newer.SessionID), "the new login's session id is still the row's");
            Assert.That(after.SecureSessionID, Is.EqualTo(newer.SecureSessionID));
            Assert.That(after.Region, Is.EqualTo(newer.Region));
            Assert.That(after.Handle, Is.EqualTo(newer.Handle));
            Assert.That(after.AgentOnline, Is.True);
        }

        [Test]
        public void AnAgentWithNoRowMatchesNothingAndMakesNoRow()
        {
            UUID account = Register();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("DELETE FROM agents WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", account.ToString());
                    command.ExecuteNonQuery();
                }
            }

            Assert.That(s_users.UpdateAgentLocation(account, UUID.Random(), UUID.Random(), 5, markOnline: true), Is.False);
            Assert.That(s_users.UpdateAgentLocation(UUID.Random(), UUID.Random(), UUID.Random(), 5, markOnline: false), Is.False);
            Assert.That(s_users.ReadAgentByUUID(account), Is.Null, "no row was made");
        }

        [Test]
        public void ARewriteOfTheSameLocationStillMatches()
        {
            UUID account = Register();
            UserAgentData row = Login(account);
            Assert.That(s_users.UpdateAgentLocation(account, row.SessionID, row.Region, row.Handle, markOnline: true), Is.True, "a row that matched and had nothing to change is a match, not 'stale'");
        }

        [Test]
        public void AManagerThatRemembersAgentsHasNoStaleRowAfterTheWrite()
        {
            UUID account = Register();
            UserAgentData row = Login(account);
            TestUserManager region = new TestUserManager(UserDataCaching.Region);
            UUID moved = UUID.Random();
            Assert.That(region.GetUserAgent(account).Region, Is.EqualTo(row.Region), "the manager remembers the agent where it logged in");

            Assert.That(region.UpdateAgentLocation(account, row.SessionID, moved, 5, markOnline: true), Is.True);

            Assert.That(region.GetUserAgent(account).Region, Is.EqualTo(moved), "the remembered row was dropped, so the next read is the stored one");
        }
    }
}

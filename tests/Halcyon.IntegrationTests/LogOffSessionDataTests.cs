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
    /// A log-off from a region against the real MySQL: it ends one session by one conditional statement and never writes the agent's whole row back. A login that commits between the log-off's read and its
    /// write survives; a log-off of an old session after a new login marks nothing offline; a log-off that did end the session writes where the agent was and the account's last log-in time; a manager
    /// that remembers agents (a region's) is left with no stale row.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class LogOffSessionDataTests
    {
        private static MySQLUserData s_users;

        private sealed class TestUserManager : UserProfileManager
        {
            public Action AfterRead;

            public TestUserManager(UserDataCaching caching) : base(null, caching)
            {
                AddPlugin(s_users);
            }

            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh)
            {
                UserProfileData read = base.GetUserProfile(uuid, forceRefresh);
                Action after = AfterRead;
                AfterRead = null;
                after?.Invoke();
                return read;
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
            return WebsiteAccountTests.RegisterLikeTheWebsite("Lgo", last, "logoff-test-pw", "lgo-" + last + "@example.org");
        }

        private static UserAgentData Login(UUID user)
        {
            UserAgentData row = new UserAgentData
            {
                ProfileID = user,
                SessionID = UUID.Random(),
                SecureSessionID = UUID.Random(),
                AgentIP = "127.0.0.1",
                AgentOnline = true,
                LoginTime = 1700000000,
                Region = UUID.Random(),
                Handle = 1099511628032000UL,
                Position = new Vector3(1f, 2f, 3f),
                LookAt = new Vector3(0f, 1f, 0f),
            };
            s_users.AddNewUserAgent(row);
            return row;
        }

        private static int LastLogin(UUID user)
        {
            return s_users.GetUserByUUID(user).LastLogin;
        }

        [Test]
        public void ALoginThatCommitsBetweenTheReadAndTheWriteIsNotOverwritten()
        {
            UUID account = Register();
            UserAgentData old = Login(account);
            TestUserManager copy = new TestUserManager(UserDataCaching.UserServer(0));
            UserAgentData newer = null;
            copy.AfterRead = () => newer = Login(account);   // the login's commit lands after the log-off's read

            UserProfileManager.LogoffOutcome outcome = copy.LogOffSession(account, UUID.Zero, UUID.Random(), 1099511629056000UL, new Vector3(7f, 8f, 9f), new Vector3(1f, 0f, 0f));

            Assert.That(outcome, Is.EqualTo(UserProfileManager.LogoffOutcome.NotCurrent));
            UserAgentData read = s_users.ReadAgentByUUID(account);
            Assert.That(read.SessionID, Is.EqualTo(newer.SessionID), "the new login's session id is still the row's");
            Assert.That(read.SecureSessionID, Is.EqualTo(newer.SecureSessionID));
            Assert.That(read.AgentOnline, Is.True, "the resident is not marked offline with a dead session");
            Assert.That(read.Handle, Is.EqualTo(newer.Handle));
            Assert.That(read.Position, Is.EqualTo(newer.Position));
            Assert.That(read.SessionID, Is.Not.EqualTo(old.SessionID));
        }

        [Test]
        public void ALogOffOfAnOldSessionAfterANewLoginMarksNothingOffline()
        {
            UUID account = Register();
            UserAgentData old = Login(account);
            UserAgentData newer = Login(account);
            TestUserManager copy = new TestUserManager(UserDataCaching.UserServer(0));
            int lastLogin = LastLogin(account);

            UserProfileManager.LogoffOutcome outcome = copy.LogOffSession(account, old.SessionID, UUID.Random(), 5, new Vector3(7f, 8f, 9f), new Vector3(1f, 0f, 0f));

            Assert.That(outcome, Is.EqualTo(UserProfileManager.LogoffOutcome.NotCurrent));
            UserAgentData read = s_users.ReadAgentByUUID(account);
            Assert.That(read.SessionID, Is.EqualTo(newer.SessionID));
            Assert.That(read.AgentOnline, Is.True);
            Assert.That(read.LogoutTime, Is.EqualTo(0));
            Assert.That(LastLogin(account), Is.EqualTo(lastLogin), "the account's last log-in is not the old session's end");
        }

        [Test]
        public void ALogOffOfTheCurrentSessionWritesWhereTheAgentWasAndTheLastLogIn()
        {
            UUID account = Register();
            UserAgentData row = Login(account);
            TestUserManager copy = new TestUserManager(UserDataCaching.UserServer(0));
            UUID region = UUID.Random();

            UserProfileManager.LogoffOutcome outcome = copy.LogOffSession(account, row.SessionID, region, 1099511629056000UL, new Vector3(7f, 8f, 9f), new Vector3(1f, 0f, 0f));

            Assert.That(outcome, Is.EqualTo(UserProfileManager.LogoffOutcome.Ended));
            UserAgentData read = s_users.ReadAgentByUUID(account);
            Assert.That(read.AgentOnline, Is.False);
            Assert.That(read.LogoutTime, Is.GreaterThan(1700000000));
            Assert.That(read.Region, Is.EqualTo(region));
            Assert.That(read.Handle, Is.EqualTo(1099511629056000UL));
            Assert.That(read.Position, Is.EqualTo(new Vector3(7f, 8f, 9f)));
            Assert.That(read.LookAt, Is.EqualTo(new Vector3(1f, 0f, 0f)));
            Assert.That(read.SessionID, Is.EqualTo(row.SessionID));
            Assert.That(read.SecureSessionID, Is.EqualTo(row.SecureSessionID));
            Assert.That(LastLogin(account), Is.EqualTo(read.LogoutTime), "of the account's row a log-off changes only the last log-in time");
        }

        [Test]
        public void ARegionOfTheEarlierReleaseThatNamesNoSessionEndsTheSessionTheLogOffRead()
        {
            UUID account = Register();
            UserAgentData row = Login(account);
            TestUserManager copy = new TestUserManager(UserDataCaching.UserServer(0));

            copy.LogOffUser(account, UUID.Random(), 1099511629056000UL, new Vector3(7f, 8f, 9f), new Vector3(1f, 0f, 0f));

            UserAgentData read = s_users.ReadAgentByUUID(account);
            Assert.That(read.SessionID, Is.EqualTo(row.SessionID));
            Assert.That(read.AgentOnline, Is.False);
            Assert.That(read.Handle, Is.EqualTo(1099511629056000UL));
        }

        [Test]
        public void AnAccountWithNoAgentRowOrNoAccountWritesNothing()
        {
            UUID account = Register();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("DELETE FROM agents WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", account.ToString());
                    command.ExecuteNonQuery();   // the website made the account with a blank row: an account that never logged in has none
                }
            }
            TestUserManager copy = new TestUserManager(UserDataCaching.UserServer(0));

            Assert.That(copy.LogOffSession(account, UUID.Zero, UUID.Random(), 5, Vector3.Zero, Vector3.Zero), Is.EqualTo(UserProfileManager.LogoffOutcome.NoAgent));
            Assert.That(copy.LogOffSession(UUID.Random(), UUID.Zero, UUID.Random(), 5, Vector3.Zero, Vector3.Zero), Is.EqualTo(UserProfileManager.LogoffOutcome.NoAgent));
            Assert.That(s_users.ReadAgentByUUID(account), Is.Null, "no row was made");
        }

        [Test]
        public void AManagerThatRemembersAgentsHasNoStaleRowAfterTheLogOff()
        {
            UUID account = Register();
            UserAgentData row = Login(account);
            TestUserManager region = new TestUserManager(UserDataCaching.Region);
            Assert.That(region.GetUserAgent(account).AgentOnline, Is.True, "the manager remembers the agent as online");

            region.LogOffSession(account, row.SessionID, UUID.Random(), 5, new Vector3(7f, 8f, 9f), new Vector3(1f, 0f, 0f));

            Assert.That(region.GetUserAgent(account).AgentOnline, Is.False, "the remembered row was dropped, so the next read is the stored one");
        }
    }
}

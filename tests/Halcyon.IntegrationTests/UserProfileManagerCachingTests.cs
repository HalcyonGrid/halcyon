using System;
using Halcyon.IntegrationTests.OperatorTooling;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using OpenSim.Data.MySQL;
using OpenSim.Framework;
using OpenSim.Framework.Communications;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// What a user data manager remembers (brief 35 stage 1): two managers over one MySQL stand for two copies of the user server, or
    /// for two regions. The user server's mode keeps no session and, by default, no profile; a region's mode keeps both for five
    /// minutes as it always has. The slower, whole-process version of the user server cases is UserServerTwoCopyTests.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class UserProfileManagerCachingTests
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

        /// <summary>A clock a test moves by hand, in milliseconds.</summary>
        private sealed class FakeClock
        {
            private ulong m_now = 1000000;
            public ulong Now() { return m_now; }
            public void Advance(int seconds) { m_now += (ulong)seconds * 1000; }
        }

        [OneTimeSetUp]
        public void OpenUserData()
        {
            s_users = new MySQLUserData();
            s_users.Initialize(HalcyonDatabase.CoreConnectionString);
        }

        private static (UUID Id, string First, string Last) Register()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite("Cch", last, "cache-test-pw", "cch-" + last + "@example.org");
            return (id, "Cch", last);
        }

        private static UserAgentData NewSession(UUID user)
        {
            return new UserAgentData
            {
                ProfileID = user,
                SessionID = UUID.Random(),
                SecureSessionID = UUID.Random(),
                AgentIP = "127.0.0.1",
                AgentOnline = true,
                LoginTime = Util.UnixTimeSinceEpoch(),
            };
        }

        private static void SetGodLevel(UUID user, int level)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("UPDATE users SET godLevel = @level WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@level", level);
                    command.Parameters.AddWithValue("@id", user.ToString());
                    command.ExecuteNonQuery();
                }
            }
        }

        // ---- the user server's mode: sessions are never remembered -------------------------------------------------

        [TestCase(0)]
        [TestCase(30)]
        public void InUserServerModeANewSessionIsSeenAtOnceByTheOtherManager(int profileSeconds)
        {
            var account = Register();
            TestUserManager copyA = new TestUserManager(UserDataCaching.UserServer(profileSeconds));
            TestUserManager copyB = new TestUserManager(UserDataCaching.UserServer(profileSeconds));

            UserAgentData one = NewSession(account.Id);
            copyA.AddUserAgent(one);
            Assert.That(copyB.VerifySession(account.Id, one.SessionID), Is.True, "session 1 on the other manager (this fills its caches, if it has any)");

            UserAgentData two = NewSession(account.Id);
            copyA.AddUserAgent(two);

            Assert.That(copyB.VerifySession(account.Id, two.SessionID), Is.True, "session 2, the current one, on the other manager");
            Assert.That(copyB.VerifySession(account.Id, one.SessionID), Is.False, "session 1, now replaced, on the other manager");
        }

        // ---- the region's mode: what a region has always had -----------------------------------------------------

        [Test]
        public void InRegionModeTheOtherManagerServesTheCachedSessionUntilTheLifetimeEnds()
        {
            var account = Register();
            FakeClock clock = new FakeClock();
            TestUserManager writer = new TestUserManager(UserDataCaching.RegionWithClock(clock.Now));
            TestUserManager region = new TestUserManager(UserDataCaching.RegionWithClock(clock.Now));

            UserAgentData one = NewSession(account.Id);
            writer.AddUserAgent(one);
            Assert.That(region.VerifySession(account.Id, one.SessionID), Is.True, "session 1 (fills the region's cache)");

            UserAgentData two = NewSession(account.Id);
            writer.AddUserAgent(two);

            Assert.That(region.VerifySession(account.Id, two.SessionID), Is.False, "a region still serves the agent it cached");
            Assert.That(region.VerifySession(account.Id, one.SessionID), Is.True, "a region still serves the agent it cached");

            clock.Advance(301);

            Assert.That(region.VerifySession(account.Id, two.SessionID), Is.True, "after the five minutes the region reads storage");
            Assert.That(region.VerifySession(account.Id, one.SessionID), Is.False);
        }

        [Test]
        public void ADefaultConstructedManagerIsARegionManager()
        {
            var account = Register();
            TestUserManager writer = new TestUserManager(UserDataCaching.Region);
            UserProfileManager defaulted = new DefaultConstructed();

            UserAgentData one = NewSession(account.Id);
            writer.AddUserAgent(one);
            Assert.That(defaulted.VerifySession(account.Id, one.SessionID), Is.True);

            UserAgentData two = NewSession(account.Id);
            writer.AddUserAgent(two);
            Assert.That(defaulted.VerifySession(account.Id, two.SessionID), Is.False, "the old behaviour of every existing caller is unchanged");
        }

        private sealed class DefaultConstructed : UserProfileManagerForDefaults
        {
        }

        // ---- profiles ------------------------------------------------------------------------------------------

        [Test]
        public void WithNoProfileCacheAChangeMadeByAnotherWriterIsSeenAtOnce()
        {
            var account = Register();
            TestUserManager copy = new TestUserManager(UserDataCaching.UserServer(0));

            Assert.That(copy.GetUserProfile(account.Id).GodLevel, Is.EqualTo(0));
            Assert.That(copy.GetUserProfile(account.First, account.Last).GodLevel, Is.EqualTo(0));
            Assert.That(copy.Key2Name(account.Id, true), Is.EqualTo(string.Empty), "no name is kept to answer a cached-only lookup");

            SetGodLevel(account.Id, 150);

            Assert.That(copy.GetUserProfile(account.Id).GodLevel, Is.EqualTo(150), "by id");
            Assert.That(copy.GetUserProfile(account.First, account.Last).GodLevel, Is.EqualTo(150), "by name");
            Assert.That(copy.Name2Key(account.First, account.Last), Is.EqualTo(account.Id));
        }

        [Test]
        public void WithAProfileCacheAChangeIsSeenAfterAtMostThatManySecondsAndASessionAtOnce()
        {
            var account = Register();
            FakeClock clock = new FakeClock();
            TestUserManager copy = new TestUserManager(UserDataCaching.UserServer(30, clock.Now));
            TestUserManager other = new TestUserManager(UserDataCaching.UserServer(30, clock.Now));

            Assert.That(copy.GetUserProfile(account.Id).GodLevel, Is.EqualTo(0), "fills the cache");
            Assert.That(copy.GetUserProfile(account.First, account.Last).GodLevel, Is.EqualTo(0), "by name, from the cache");
            Assert.That(copy.Key2Name(account.Id, true), Is.EqualTo(account.First + " " + account.Last));

            SetGodLevel(account.Id, 150);
            UserAgentData session = NewSession(account.Id);
            other.AddUserAgent(session);

            clock.Advance(29);
            Assert.That(copy.GetUserProfile(account.Id).GodLevel, Is.EqualTo(0), "within the bound the cached profile is served");
            Assert.That(copy.GetUserProfile(account.First, account.Last).GodLevel, Is.EqualTo(0), "by name, within the bound");
            Assert.That(copy.GetUserProfile(account.Id).CurrentAgent.SessionID, Is.EqualTo(session.SessionID),
                "a session is never from the cache, even under a cached profile");
            Assert.That(copy.VerifySession(account.Id, session.SessionID), Is.True);

            clock.Advance(1);
            Assert.That(copy.GetUserProfile(account.Id).GodLevel, Is.EqualTo(150), "at the bound it is read again");

            SetGodLevel(account.Id, 200);
            clock.Advance(30);
            Assert.That(copy.GetUserProfile(account.First, account.Last).GodLevel, Is.EqualTo(200), "a name lookup past the bound reads storage too");
            Assert.That(copy.Key2Name(account.Id, true), Is.EqualTo(account.First + " " + account.Last), "and refills what it kept");
        }

        [Test]
        public void TheUserServersProfileLifetimeIsBetweenZeroAndSixtySeconds()
        {
            Assert.That(() => UserDataCaching.UserServer(-1), Throws.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(() => UserDataCaching.UserServer(61), Throws.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(UserDataCaching.UserServer(60).ProfileSeconds, Is.EqualTo(60));
            Assert.That(UserDataCaching.UserServer(0).CacheAgents, Is.False);
            Assert.That(UserDataCaching.Region.CacheAgents, Is.True);
            Assert.That(UserDataCaching.Region.ProfileSeconds, Is.EqualTo(300));
        }

        /// <summary>A manager built with the constructor every existing caller uses.</summary>
        private abstract class UserProfileManagerForDefaults : UserProfileManager
        {
            protected UserProfileManagerForDefaults() : base(null)
            {
                AddPlugin(s_users);
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }
    }
}

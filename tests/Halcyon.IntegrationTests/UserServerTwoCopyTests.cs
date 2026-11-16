using System;
using System.Collections;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Framework.Communications.Clients;
using XmlRpcCore;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Two copies of the user server over one MySQL (ADR 0032, docs/scaling.md "The user server", brief 35 stage 1).
    /// A viewer logs in through one copy; a region then asks the other copy whether the session is good. Before
    /// the fix each copy kept the profile and agent it last read for five minutes, so the other copy refused a
    /// new session and kept accepting the old one.
    ///
    /// There is no region in this grid. A login still stores its new session before it looks for a region, so
    /// the login reply is a failure and the session is in the agents table all the same.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class UserServerTwoCopyTests
    {
        private const string Password = "Tw0CopyPw";

        private TestGrid m_grid;
        private string m_urlA;
        private string m_urlB;

        [OneTimeSetUp]
        public async Task StartTwoCopies()
        {
            m_grid = await TestGrid.Start(userServerConsole: true);
            m_urlA = m_grid.LoginUri;

            var second = await m_grid.StartSecondUserServer();
            m_urlB = "http://127.0.0.1:" + second.Port + "/";
        }

        [OneTimeTearDown]
        public void StopEverything()
        {
            m_grid?.Dispose();
            m_grid = null;
        }

        private async Task<(UUID Id, string First, string Last)> NewAccount()
        {
            string last = "Copy" + Guid.NewGuid().ToString("N").Substring(0, 10);
            Guid id = await m_grid.CreateUser("Two", last, Password);
            return (new UUID(id), "Two", last);
        }

        /// <summary>A viewer's login_to_simulator: returns what the user server said, as text for a failure message.</summary>
        private static string LogIn(string url, string first, string last)
        {
            Hashtable data = new Hashtable
            {
                { "first", first },
                { "last", last },
                { "passwd", "$1$" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(Password))).ToLowerInvariant() },
                { "start", "last" },
                { "channel", "UserServerTwoCopyTests" },
                { "version", "1.0" },
                { "platform", "Linux" },
                { "mac", "00:00:00:00:00:00" },
                { "id0", "00000000000000000000000000000000" },
            };
            XmlRpcResponse response = new XmlRpcRequest("login_to_simulator", new ArrayList { data }).Send(url, 60000);
            Hashtable reply = response.Value as Hashtable;
            return reply == null ? "(fault: " + response.FaultString + ")" : "login=" + reply["login"] + " reason=" + reply["reason"] + " message=" + reply["message"];
        }

        private static UUID StoredSession(UUID user)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT sessionID FROM agents WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", user.ToString());
                    object session = command.ExecuteScalar();
                    Assert.That(session, Is.Not.Null, "the login stored no session for " + user);
                    return new UUID(Convert.ToString(session));
                }
            }
        }

        private static void Sql(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach (var p in parameters)
                        command.Parameters.AddWithValue(p.Name, p.Value);
                    command.ExecuteNonQuery();
                }
            }
        }

        private UUID LoginAndReadSession(string url, (UUID Id, string First, string Last) account, out string reply)
        {
            reply = LogIn(url, account.First, account.Last);
            return StoredSession(account.Id);
        }

        /// <summary>The call a region makes (OGS1UserServices.VerifySession).</summary>
        private static bool Verify(string url, UUID user, UUID session)
        {
            return AuthClient.VerifySession(url, user, session);
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task ANewSessionIsValidOnTheOtherCopyAndTheOldOneIsNot(bool loginOnA)
        {
            var account = await NewAccount();
            string login = loginOnA ? m_urlA : m_urlB;
            string other = loginOnA ? m_urlB : m_urlA;

            UUID s1 = LoginAndReadSession(login, account, out string reply1);
            Assert.That(Verify(other, account.Id, s1), Is.True, "session 1 on the other copy (this also fills that copy's caches); login said " + reply1);

            UUID s2 = LoginAndReadSession(login, account, out string reply2);
            Assert.That(s2, Is.Not.EqualTo(s1), "the second login stored a new session; login said " + reply2);

            Assert.That(Verify(other, account.Id, s2), Is.True, "session 2, the current one, on the other copy; login said " + reply2);
            Assert.That(Verify(other, account.Id, s1), Is.False, "session 1, now replaced, on the other copy");
        }

        [Test]
        public async Task TheCopyThatTookTheLoginAgreesWithTheDatabase()
        {
            var account = await NewAccount();

            UUID s1 = LoginAndReadSession(m_urlA, account, out string reply1);
            Assert.That(Verify(m_urlA, account.Id, s1), Is.True, "session 1 on the copy that took the login; login said " + reply1);

            UUID s2 = LoginAndReadSession(m_urlA, account, out string reply2);
            Assert.That(Verify(m_urlA, account.Id, s2), Is.True, "session 2 on the copy that took the login; login said " + reply2);
            Assert.That(Verify(m_urlA, account.Id, s1), Is.False, "session 1 on the copy that took the login");
        }

        [Test]
        public async Task AProfileChangeMadeBehindTheCopysBackIsSeenAtOnce()
        {
            var account = await NewAccount();

            Assert.That(GodLevelAsB(account.Id), Is.EqualTo("0"), "the level before the change (this fills that copy's profile cache)");

            Sql("UPDATE users SET godLevel = 150 WHERE UUID = @id", ("@id", account.Id.ToString()));

            Assert.That(GodLevelAsB(account.Id), Is.EqualTo("150"), "the level after another writer changed it; profile_cache_seconds is 0");
        }

        private string GodLevelAsB(UUID user)
        {
            Hashtable data = new Hashtable { { "avatar_uuid", user.ToString() } };
            XmlRpcResponse response = new XmlRpcRequest("get_user_by_uuid", new ArrayList { data }).Send(m_urlB, 30000);
            Assert.That(response.IsFault, Is.False, response.FaultString);
            return ((Hashtable)response.Value)["god_level"].ToString();
        }
    }
}

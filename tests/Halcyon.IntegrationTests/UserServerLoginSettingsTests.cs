using System;
using System.Collections;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using OpenSim.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Two copies of the user server over one MySQL (ADR 0032 point 4, handoff brief 35 stage 4): the login level and the message of the day are rows of <c>gridsettings</c>,
    /// so an operator who closes the grid on one copy closes it on every copy within the cache life (5 seconds), a copy that restarts keeps what was set, and with no row
    /// the configuration decides. There is no region in most of these tests: a login that is not refused for the level fails for want of a region (reason <c>key</c>), and one that
    /// is refused says <c>presence</c> ("Logins are currently restricted").
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class UserServerLoginSettingsTests
    {
        private const string Password = "Level0Pass";

        private TestGrid m_grid;
        private string m_urlA, m_urlB;
        private Guid m_gm;
        private string m_gmFirst, m_gmLast;

        [OneTimeSetUp]
        public async Task StartTwoCopies()
        {
            Sql("DELETE FROM gridsettings");
            // The regions of the tests before this fixture are gone but their rows are not, and a user server remembers the region it was last told a login goes to:
            // a login that finds a dead region's row here (and the polling below makes many) would still send the message-of-the-day test's login to it.
            UserServerMessageServerRegistryTests.ForgetTheRegionsOfEarlierTests();
            m_grid = await TestGrid.Start(userServerConsole: true);
            m_urlA = m_grid.LoginUri;
            var second = await m_grid.StartSecondUserServer();
            m_urlB = "http://127.0.0.1:" + second.Port + "/";

            m_gmFirst = "Gm";
            m_gmLast = "Level" + Guid.NewGuid().ToString("N").Substring(0, 10);
            m_gm = await m_grid.CreateUser(m_gmFirst, m_gmLast, Password);
            Sql("UPDATE users SET godLevel = 250 WHERE UUID = '" + m_gm + "'");
        }

        [OneTimeTearDown]
        public void StopEverything()
        {
            Sql("DELETE FROM gridsettings");
            m_grid?.Dispose();
            m_grid = null;
            // The region the message-of-the-day test started is gone with its process; its row would block the next test that wants that place.
            UserServerMessageServerRegistryTests.ForgetTheRegionsOfEarlierTests();
        }

        [TearDown]
        public void LeaveTheGridOpen()
        {
            Sql("DELETE FROM gridsettings");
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

        private static string Row(string name)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT value FROM gridsettings WHERE name = @name", connection))
                {
                    command.Parameters.AddWithValue("@name", name);
                    return command.ExecuteScalar() as string;
                }
            }
        }

        private static string Md5(string password)
        {
            return "$1$" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(password))).ToLowerInvariant();
        }

        private async Task<(string First, string Last)> PlainAccount()
        {
            string last = "Plain" + Guid.NewGuid().ToString("N").Substring(0, 10);
            await m_grid.CreateUser("Lv", last, Password);
            return ("Lv", last);
        }

        private static Hashtable LogIn(string url, string first, string last)
        {
            Hashtable data = new Hashtable
            {
                { "first", first },
                { "last", last },
                { "passwd", Md5(Password) },
                { "start", "last" },
                { "channel", "UserServerLoginSettingsTests" },
                { "version", "1.0" },
                { "platform", "Linux" },
                { "mac", "00:00:00:00:00:00" },
                { "id0", "00000000000000000000000000000000" },
            };
            return new XmlRpcRequest("login_to_simulator", new ArrayList { data }).Send(url, 60000).Value as Hashtable;
        }

        /// <summary>Whether the login was refused for the level (the grid is closed to this account).</summary>
        private static bool Restricted(Hashtable reply)
        {
            return reply != null && Equals(reply["reason"], "presence");
        }

        private Hashtable SetLoginParams(string url, int? level, string motd, string password = null, Guid? as_ = null)
        {
            Hashtable data = new Hashtable { { "avatar_uuid", (as_ ?? m_gm).ToString() }, { "password", Md5(password ?? Password) } };
            if (level != null)
                data["login_level"] = level.Value;
            if (motd != null)
                data["login_motd"] = motd;
            return new XmlRpcRequest("set_login_params", new ArrayList { data }).Send(url, 30000).Value as Hashtable ?? new Hashtable();
        }

        /// <summary>Polls a copy until a plain account's login is (or is not) refused for the level; returns how long it took.</summary>
        private static async Task<TimeSpan> Until(string url, string first, string last, bool restricted, TimeSpan within, string what)
        {
            DateTime start = DateTime.UtcNow;
            while (true)
            {
                Hashtable reply = LogIn(url, first, last);
                if (Restricted(reply) == restricted)
                    return DateTime.UtcNow - start;
                if (DateTime.UtcNow - start > within)
                    Assert.Fail(what + ": still " + (restricted ? "open" : "closed") + " after " + within.TotalSeconds + " s; last reply " + reply?["reason"] + " " + reply?["message"]);
                await Task.Delay(500);
            }
        }

        [Test]
        public async Task ClosingTheGridOnOneCopyClosesItOnTheOtherWithinFiveSecondsAndResetThroughTheOtherReopensIt()
        {
            var plain = await PlainAccount();
            Assert.That(Restricted(LogIn(m_urlB, plain.First, plain.Last)), Is.False, "open to begin with (B reads and caches level 0)");
            Assert.That(Restricted(LogIn(m_urlA, plain.First, plain.Last)), Is.False);

            // The operator's console on copy A.
            m_grid.UserServer.WriteLine("login level 100");
            await Until(m_urlA, plain.First, plain.Last, restricted: true, TimeSpan.FromSeconds(10), "copy A, which took the command");
            Assert.That(Row("login_level"), Is.EqualTo("100"), "the console wrote the row");

            TimeSpan took = await Until(m_urlB, plain.First, plain.Last, restricted: true, TimeSpan.FromSeconds(9), "copy B");
            Assert.That(took, Is.LessThan(TimeSpan.FromSeconds(7)), "within the 5 second cache life, with the polling's own second");
            Assert.That(Restricted(LogIn(m_urlB, m_gmFirst, m_gmLast)), Is.False, "an account at or above the level still gets in");

            // The XML-RPC method on copy B.
            Hashtable reply = SetLoginParams(m_urlB, 0, null);
            Assert.That(reply, Is.Not.Null.And.Not.ContainKey("error"));
            await Until(m_urlB, plain.First, plain.Last, restricted: false, TimeSpan.FromSeconds(10), "copy B, which took the call");
            await Until(m_urlA, plain.First, plain.Last, restricted: false, TimeSpan.FromSeconds(9), "copy A");
            Assert.That(Row("login_level"), Is.EqualTo("0"));
        }

        [Test]
        public async Task WithNoRowTheConfiguredLevelDecidesAndARowOfZeroOverridesItAndARestartedCopyKeepsTheStoredLevel()
        {
            var plain = await PlainAccount();
            var configured = await m_grid.StartSecondUserServer(defaultLoginLevel: 100);
            string urlC = "http://127.0.0.1:" + configured.Port + "/";

            Assert.That(Restricted(LogIn(urlC, plain.First, plain.Last)), Is.True, "no row: the copy's own default_loginLevel of 100");

            Assert.That(SetLoginParams(urlC, 0, null), Is.Not.Null.And.Not.ContainKey("error"));
            Assert.That(Restricted(LogIn(urlC, plain.First, plain.Last)), Is.False, "a row of 0 is stored and wins over the configured 100");

            Sql("DELETE FROM gridsettings");
            await Until(urlC, plain.First, plain.Last, restricted: true, TimeSpan.FromSeconds(9), "the row was deleted by hand: the configuration again");

            // A level set through one copy survives a restart of any copy, whatever that copy is configured with.
            Assert.That(SetLoginParams(m_urlA, 100, null), Is.Not.Null.And.Not.ContainKey("error"));
            var restarted = await m_grid.StartSecondUserServer(defaultLoginLevel: 0);
            string urlD = "http://127.0.0.1:" + restarted.Port + "/";
            Assert.That(Restricted(LogIn(urlD, plain.First, plain.Last)), Is.True, "a copy started with default_loginLevel 0 takes the level from MySQL on its first login");
        }

        [Test]
        public async Task TheMessageOfTheDayIsWhatALoginThroughEitherCopyShowsWithinTheBound()
        {
            var plain = await PlainAccount();
            UserServerMessageServerRegistryTests.ForgetTheRegionsOfEarlierTests();
            int simulatorPort = ChildProcess.FreeTcpPort();
            ChildProcess simulator = m_grid.StartSimulator(simulatorPort, Guid.NewGuid());
            try
            {
                await simulator.WaitForReady(simulatorPort, TimeSpan.FromSeconds(180));
            }
            catch (Exception e)
            {
                throw new Exception(e.Message + "\n--- the grid server ---\n" + m_grid.GridServer.OutputTail(), e);
            }

            Hashtable first = LogIn(m_urlB, plain.First, plain.Last);
            Assert.That(first["login"].ToString(), Is.EqualTo("true"), "the login through B (the region is on port " + simulatorPort + "): " + first["reason"] + " " + first["message"] + "\n" + simulator.OutputTail() + "\n" + m_grid.GridServer.OutputTail());
            string configured = first["message"].ToString();
            Assert.That(configured, Is.EqualTo("Integration test grid"), "no row: the configured default_startup_message");

            // The console takes the whole text, not the first word.
            m_grid.UserServer.WriteLine("login text Back at six, with cake");
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (Row("login_motd") == null && DateTime.UtcNow < deadline)
                await Task.Delay(250);
            Assert.That(Row("login_motd"), Is.EqualTo("Back at six, with cake"));

            string seen = null;
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                Hashtable reply = LogIn(m_urlB, plain.First, plain.Last);
                seen = reply["message"]?.ToString();
                if (seen == "Back at six, with cake")
                    break;
                await Task.Delay(1000);
            }
            Assert.That(seen, Is.EqualTo("Back at six, with cake"), "copy B shows the text another copy was given, within 5 seconds (plus the polling)");

            Assert.That(SetLoginParams(m_urlB, null, "Second text"), Is.Not.Null.And.Not.ContainKey("error"));
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                seen = LogIn(m_urlA, plain.First, plain.Last)["message"]?.ToString();
                if (seen == "Second text")
                    break;
                await Task.Delay(1000);
            }
            Assert.That(seen, Is.EqualTo("Second text"));
        }

        [Test]
        public async Task SetLoginParamsKeepsItsContractAndRefusesWhatItCannotStore()
        {
            var plain = await PlainAccount();
            Guid nobody = await m_grid.CreateUser("Nogod", "Level" + Guid.NewGuid().ToString("N").Substring(0, 10), Password);

            Assert.That(SetLoginParams(m_urlA, 100, null, password: "wrong password"), Does.ContainKey("error"), "a wrong password");
            Assert.That(SetLoginParams(m_urlA, 100, null, as_: nobody), Does.ContainKey("error"), "an account below god level 200");
            Assert.That(SetLoginParams(m_urlA, 100, null, as_: Guid.NewGuid()), Does.ContainKey("error"), "an unknown account");
            Assert.That(Row("login_level"), Is.Null, "nothing was written");

            Assert.That(SetLoginParams(m_urlA, -5, null), Does.ContainKey("error"), "a negative level");
            Assert.That(SetLoginParams(m_urlA, null, new string('m', 2049)), Does.ContainKey("error"), "a message of more than 2048 characters");
            Hashtable text = new XmlRpcRequest("set_login_params", new ArrayList { new Hashtable { { "avatar_uuid", m_gm.ToString() }, { "password", Md5(Password) }, { "login_level", "not a number" } } }).Send(m_urlA, 30000).Value as Hashtable;
            Assert.That(text, Does.ContainKey("error"), "text where a number belongs");
            Assert.That(Row("login_level"), Is.Null);
            Assert.That(Row("login_motd"), Is.Null);

            // Both at once, and one is enough.
            Assert.That(SetLoginParams(m_urlA, 3, "Hello"), Is.Not.Null.And.Not.ContainKey("error"));
            Assert.That(Row("login_level"), Is.EqualTo("3"));
            Assert.That(Row("login_motd"), Is.EqualTo("Hello"));
            Assert.That(SetLoginParams(m_urlA, null, "Only the text"), Is.Not.Null.And.Not.ContainKey("error"));
            Assert.That(Row("login_level"), Is.EqualTo("3"), "the level that was not given is not touched");
            Assert.That(Restricted(LogIn(m_urlA, plain.First, plain.Last)), Is.True, "a level of 3 refuses an account of god level 0, at once on the copy that took the write");
        }
    }
}

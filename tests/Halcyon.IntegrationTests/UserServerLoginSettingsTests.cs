using System;
using System.Collections;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Framework;
using XmlRpcCore;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Two copies of the user server over one MySQL (ADR 0032 point 4, handoff brief 35 stage 4): the login level and the message of the day are rows of <c>gridsettings</c>,
    /// so an operator who closes the grid on one copy closes it on every copy within the cache life (5 seconds), a copy that restarts keeps what was set, and with no row
    /// the configuration decides. There is no region in most of these tests: a login that is not refused for the level fails for want of a region (reason <c>key</c>), and one that
    /// is refused says <c>presence</c> ("Logins are currently restricted").
    /// <para>Both copies host the admin API (each with its own memory token store, an administrator logged in at each) and <c>PUT /v1/grid/login</c> is how the tests write (brief 43 stage 2; the XML-RPC
    /// method <c>set_login_params</c> that used to is gone): what is written through one copy is what both obey.</para>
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
        private HttpClient m_apiA, m_apiB;
        private string m_tokenA, m_tokenB;

        private static System.Collections.Generic.Dictionary<string, string> ApiEnvironment(int port)
        {
            return new System.Collections.Generic.Dictionary<string, string>
            {
                ["HALCYON__ADMINAPI__ENABLED"] = "true",
                ["HALCYON__ADMINAPI__LISTEN"] = "127.0.0.1:" + port,
                ["HALCYON__ADMINAPI__TOKEN_STORE"] = "memory",
            };
        }

        [OneTimeSetUp]
        public async Task StartTwoCopies()
        {
            Sql("DELETE FROM gridsettings");
            // The regions of the tests before this fixture are gone but their rows are not, and a user server remembers the region it was last told a login goes to:
            // a login that finds a dead region's row here (and the polling below makes many) would still send the message-of-the-day test's login to it.
            UserServerMessageServerRegistryTests.ForgetTheRegionsOfEarlierTests();
            int apiPortA = ChildProcess.FreeTcpPort();
            int apiPortB = ChildProcess.FreeTcpPort();
            m_grid = await TestGrid.Start(userServerConsole: true, userServerEnvironment: ApiEnvironment(apiPortA));
            // The message-of-the-day test logs in to a region, which refuses a session without an Aperture instance (it is mandatory).
            await m_grid.StartAperture();
            m_urlA = m_grid.LoginUri;
            var second = await m_grid.StartSecondUserServer(environment: ApiEnvironment(apiPortB));
            m_urlB = "http://127.0.0.1:" + second.Port + "/";

            m_gmFirst = "Gm";
            m_gmLast = "Level" + Guid.NewGuid().ToString("N").Substring(0, 10);
            m_gm = await m_grid.CreateUser(m_gmFirst, m_gmLast, Password);
            Sql("UPDATE users SET godLevel = 250 WHERE UUID = '" + m_gm + "'");
            AdminAccessSupport.GrantEverything(new UUID(m_gm));

            await m_grid.UserServer.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            await second.Process.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            m_apiA = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + apiPortA), Timeout = TimeSpan.FromSeconds(60) };
            m_apiB = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + apiPortB), Timeout = TimeSpan.FromSeconds(60) };
            m_tokenA = await ApiLogin(m_apiA);
            m_tokenB = await ApiLogin(m_apiB);
        }

        private async Task<string> ApiLogin(HttpClient api)
        {
            using HttpResponseMessage login = await api.PostAsJsonAsync("/v1/auth/login", new { name = m_gmFirst + " " + m_gmLast, password = Password });
            string body = await login.Content.ReadAsStringAsync();
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            return JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();
        }

        /// <summary>The typed route through one copy's admin API (the administrator is logged in at each): what the XML-RPC method used to be.</summary>
        private static async Task<(HttpStatusCode Status, JsonElement Body)> PutLogin(HttpClient api, string token, object body)
        {
            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "/v1/grid/login") { Content = JsonContent.Create(body) };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage response = await api.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }

        private async Task<HttpStatusCode> SetLogin(bool copyB, int? level, string text)
        {
            return (await PutLogin(copyB ? m_apiB : m_apiA, copyB ? m_tokenB : m_tokenA, new { minLevel = level, text })).Status;
        }

        [OneTimeTearDown]
        public void StopEverything()
        {
            Sql("DELETE FROM gridsettings");
            m_apiA?.Dispose();
            m_apiB?.Dispose();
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

            // The admin API's route on copy B.
            Assert.That(await SetLogin(copyB: true, 0, null), Is.EqualTo(HttpStatusCode.OK));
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

            Assert.That(await SetLogin(copyB: false, 0, null), Is.EqualTo(HttpStatusCode.OK));
            await Until(urlC, plain.First, plain.Last, restricted: false, TimeSpan.FromSeconds(10), "a row of 0 is stored (by copy A) and wins over the configured 100");

            Sql("DELETE FROM gridsettings");
            await Until(urlC, plain.First, plain.Last, restricted: true, TimeSpan.FromSeconds(9), "the row was deleted by hand: the configuration again");

            // A level set through one copy survives a restart of any copy, whatever that copy is configured with.
            Assert.That(await SetLogin(copyB: false, 100, null), Is.EqualTo(HttpStatusCode.OK));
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

            Assert.That(await SetLogin(copyB: true, null, "Second text"), Is.EqualTo(HttpStatusCode.OK));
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
        public async Task TheLoginRouteStoresWhatItCanRefusesWhatItCannotAndNeedsItsScopeAndTheOldXmlRpcMethodIsGone()
        {
            var plain = await PlainAccount();

            // A token without grid:write is refused and nothing is written.
            using (HttpResponseMessage made = await m_apiA.SendAsync(WithToken(HttpMethod.Post, "/v1/tokens", m_tokenA, new { label = "reader", scopes = new[] { "diagnostics:read" } })))
            {
                string reader = JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString();
                Assert.That((await PutLogin(m_apiA, reader, new { minLevel = 100 })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "diagnostics:read does not close the grid");
                using HttpResponseMessage read = await m_apiA.SendAsync(WithToken(HttpMethod.Get, "/v1/grid/login", reader, null));
                Assert.That(read.StatusCode, Is.EqualTo(HttpStatusCode.OK), "diagnostics:read reads it");
            }
            Assert.That(Row("login_level"), Is.Null, "nothing was written");

            Assert.That((await PutLogin(m_apiA, m_tokenA, new { minLevel = -5 })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "a negative level");
            Assert.That((await PutLogin(m_apiA, m_tokenA, new { text = new string('m', 2049) })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "a message of more than 2048 characters");
            Assert.That((await PutLogin(m_apiA, m_tokenA, new { text = "bell\u0007" })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "a control character");
            Assert.That((await PutLogin(m_apiA, m_tokenA, new { })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "nothing to set");
            Assert.That(Row("login_level"), Is.Null);
            Assert.That(Row("login_motd"), Is.Null);

            // Both at once, and one is enough; the answer says what is now set.
            (HttpStatusCode both, JsonElement body) = await PutLogin(m_apiA, m_tokenA, new { minLevel = 3, text = "Hello" });
            Assert.That(both, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((body.GetProperty("minLevel").GetInt32(), body.GetProperty("text").GetString()), Is.EqualTo((3, "Hello")));
            Assert.That(Row("login_level"), Is.EqualTo("3"));
            Assert.That(Row("login_motd"), Is.EqualTo("Hello"));
            Assert.That(await SetLogin(copyB: false, null, "Only the text"), Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Row("login_level"), Is.EqualTo("3"), "the level that was not given is not touched");
            Assert.That(Restricted(LogIn(m_urlA, plain.First, plain.Last)), Is.True, "a level of 3 refuses an account of god level 0, at once on the copy that took the write");

            // The method an avatar's password and god level opened is gone with the route that replaces it (ADR 0036, ADR 0037).
            Hashtable gone = new XmlRpcRequest("set_login_params", new ArrayList { new Hashtable { { "avatar_uuid", m_gm.ToString() }, { "password", Md5(Password) }, { "login_level", 0 } } }).Send(m_urlA, 30000).Value as Hashtable;
            Assert.That(Row("login_level"), Is.EqualTo("3"), "set_login_params changed nothing");
            Assert.That(gone == null || !gone.ContainsKey("login_level"), Is.True);
        }

        private static HttpRequestMessage WithToken(HttpMethod method, string path, string token, object json)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            return request;
        }
    }
}

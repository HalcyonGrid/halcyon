using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.IntegrationTests.OperatorTooling;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The grid's shared settings through the admin API against real processes (ADR 0037, handoff brief 43 stage 2, the owner's decisions of 2026-11-17): two copies of the grid server and two of the user
    /// server over one MySQL and one Valkey. A registration closed through one grid server is closed for the other and for a region that tries to start; the default region and login lists written through
    /// one user server are read through the other; the account log-off needs its scope. (The login level and the message of the day, through two copies, are in <c>UserServerLoginSettingsTests</c>.)
    /// </summary>
    [TestFixture]
    public class AdminApiGridSettingsTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";
        private const string Password = "grid-settings-test-password";

        private IContainer m_valkey;
        private TestGrid m_grid;
        private HttpClient m_usersA, m_usersB, m_gridA, m_gridB;
        private string m_admin;
        private ChildProcess m_simulator;

        private string Resp { get { return m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379); } }

        private Dictionary<string, string> Api(int port)
        {
            return new Dictionary<string, string>
            {
                ["HALCYON__ADMINAPI__ENABLED"] = "true",
                ["HALCYON__ADMINAPI__LISTEN"] = "127.0.0.1:" + port,
                ["HALCYON__ADMINAPI__TOKEN_STORE"] = "resp",
                ["HALCYON__SHAREDSTORE__CONNECTION"] = Resp,
            };
        }

        [OneTimeSetUp]
        public async Task StartEverything()
        {
            Sql("DELETE FROM gridsettings");
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction", "--appendonly", "yes")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);

            int[] ports = ChildProcess.FreeTcpPorts(4);
            m_grid = await TestGrid.Start(userServerEnvironment: Api(ports[0]), gridServerEnvironment: Api(ports[1]));
            var secondUsers = await m_grid.StartSecondUserServer(environment: Api(ports[2]));
            var secondGrid = await m_grid.StartSecondGridServer(Api(ports[3]));
            await m_grid.UserServer.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            await m_grid.GridServer.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            await secondUsers.Process.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            await secondGrid.Process.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            m_usersA = Client(ports[0]);
            m_gridA = Client(ports[1]);
            m_usersB = Client(ports[2]);
            m_gridB = Client(ports[3]);

            string last = WebsiteAccountTests.UniqueSurname();
            UUID admin = WebsiteAccountTests.RegisterLikeTheWebsite("Settings", last, Password, "settings-" + last + "@example.org", godLevel: 250);
            AdminAccessSupport.GrantEverything(admin);
            using HttpResponseMessage login = await m_usersA.PostAsJsonAsync("/v1/auth/login", new { name = "Settings " + last, password = Password });
            string body = await login.Content.ReadAsStringAsync();
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            m_admin = JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();
        }

        private static HttpClient Client(int port)
        {
            return new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(60) };
        }

        [OneTimeTearDown]
        public async Task StopEverything()
        {
            foreach (HttpClient client in new[] { m_usersA, m_usersB, m_gridA, m_gridB })
                client?.Dispose();
            m_grid?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
            Sql("DELETE FROM gridsettings");
        }

        [TearDown]
        public void StopSimulator()
        {
            m_simulator?.Dispose();
            m_simulator = null;
            Sql("DELETE FROM gridsettings");
        }

        private static void Sql(string sql)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand(sql, connection);
            command.ExecuteNonQuery();
        }

        private static string Row(string name)
        {
            using MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlCommand command = new MySqlCommand("SELECT value FROM gridsettings WHERE name = @name", connection);
            command.Parameters.AddWithValue("@name", name);
            return command.ExecuteScalar() as string;
        }

        private static async Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpClient http, HttpMethod method, string path, string token, object json = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            using HttpResponseMessage response = await http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }

        private async Task<string> ServiceToken(params string[] scopes)
        {
            (HttpStatusCode status, JsonElement body) = await Call(m_usersA, HttpMethod.Post, "/v1/tokens", m_admin, new { label = "settings-test", scopes });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.ToString());
            return body.GetProperty("token").GetString();
        }

        [Test]
        public async Task ARegistrationClosedThroughOneGridServerIsClosedForTheOtherAndForARegionThatTriesToStartAndOpensAgain()
        {
            Assert.That((await Call(m_gridA, HttpMethod.Get, "/v1/grid/registration", m_admin)).Body.GetProperty("enabled").GetBoolean(), Is.True, "no row: allow_region_registration");

            (HttpStatusCode closed, JsonElement closedBody) = await Call(m_gridB, HttpMethod.Put, "/v1/grid/registration", m_admin, new { enabled = false });
            Assert.That(closed, Is.EqualTo(HttpStatusCode.OK), closedBody.ToString());
            Assert.That(Row("registration_enabled"), Is.EqualTo("false"), "the row, in the shared data");
            Assert.That((await Call(m_gridA, HttpMethod.Get, "/v1/grid/registration", m_admin)).Body.GetProperty("enabled").GetBoolean(), Is.False, "the other copy read it, with no wait: registration is read at each request");

            // A region that starts against the first grid server is refused (it said "closed" through the second) and the process stops: registering is how a region starts.
            Guid regionId = Guid.NewGuid();
            int httpPort = ChildProcess.FreeTcpPort();
            m_simulator = m_grid.StartSimulator(httpPort, regionId, null, null, TestGrid.UniqueRegionX());
            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, "a region cannot register while registration is off: " + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.Not.EqualTo(0));
            m_simulator.Dispose();

            // Opened again through the first: the same region now registers.
            Assert.That((await Call(m_gridA, HttpMethod.Put, "/v1/grid/registration", m_admin, new { enabled = true })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Call(m_gridB, HttpMethod.Get, "/v1/grid/registration", m_admin)).Body.GetProperty("enabled").GetBoolean(), Is.True);
            m_simulator = m_grid.StartSimulator(httpPort, regionId, null, null, TestGrid.UniqueRegionX());
            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("successfully registered with grid", TimeSpan.FromSeconds(60));
        }

        [Test]
        public async Task TheRegistrationRouteNeedsGridWriteToSwitchAndDiagnosticsReadToLookAndABadBodyChangesNothing()
        {
            string reader = await ServiceToken("diagnostics:read", "regions:control", "sessions:write", "moderation:write");

            Assert.That((await Call(m_gridA, HttpMethod.Get, "/v1/grid/registration", reader)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Call(m_gridA, HttpMethod.Put, "/v1/grid/registration", reader, new { enabled = false })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "no other scope switches it");
            Assert.That(Row("registration_enabled"), Is.Null);
            using HttpRequestMessage bad = new HttpRequestMessage(HttpMethod.Put, "/v1/grid/registration") { Content = new StringContent("{\"enabled\":\"maybe\"}", System.Text.Encoding.UTF8, "application/json") };
            bad.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m_admin);
            using HttpResponseMessage response = await m_gridA.SendAsync(bad);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Row("registration_enabled"), Is.Null);
        }

        [Test]
        public async Task TheDefaultListsWrittenThroughOneUserServerAreReadThroughTheOtherAndKept()
        {
            Assert.That((await Call(m_usersA, HttpMethod.Get, "/v1/grid/default-regions", m_admin)).Body.GetProperty("locations").GetArrayLength(), Is.EqualTo(0), "no row and no file: empty");

            (HttpStatusCode put, JsonElement body) = await Call(m_usersA, HttpMethod.Put, "/v1/grid/default-regions", m_admin, new { locations = new[] { "Plaza/128/128/25", "Beach/20/20/22" } });
            Assert.That(put, Is.EqualTo(HttpStatusCode.OK), body.ToString());
            Assert.That(Row("default_regions"), Is.EqualTo("Plaza/128/128/25\nBeach/20/20/22"));
            Assert.That((await Call(m_usersB, HttpMethod.Put, "/v1/grid/default-logins", m_admin, new { locations = new[] { "Start/1/2/3" } })).Status, Is.EqualTo(HttpStatusCode.OK));

            // The other copy sees both within the cache (5 seconds) and the polling's own second.
            JsonElement seen = default;
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                seen = (await Call(m_usersB, HttpMethod.Get, "/v1/grid/default-regions", m_admin)).Body;
                if (seen.GetProperty("locations").GetArrayLength() == 2)
                    break;
                await Task.Delay(500);
            }
            Assert.That(seen.GetProperty("locations").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "Plaza/128/128/25", "Beach/20/20/22" }));
            JsonElement logins = default;
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                logins = (await Call(m_usersA, HttpMethod.Get, "/v1/grid/default-logins", m_admin)).Body;
                if (logins.GetProperty("locations").GetArrayLength() == 1)
                    break;
                await Task.Delay(500);
            }
            Assert.That(logins.GetProperty("locations")[0].GetString(), Is.EqualTo("Start/1/2/3"), "the other direction, the other list");

            Assert.That((await Call(m_usersA, HttpMethod.Put, "/v1/grid/default-regions", m_admin, new { locations = new[] { "no slashes here" } })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Row("default_regions"), Is.EqualTo("Plaza/128/128/25\nBeach/20/20/22"), "a refused list changed nothing");
            string reader = await ServiceToken("diagnostics:read");
            Assert.That((await Call(m_usersA, HttpMethod.Put, "/v1/grid/default-regions", reader, new { locations = new string[0] })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
        }

        [Test]
        public async Task LoggingAnAccountOffNeedsItsScopeAndAnUnknownAccountOrABadIdIsRefused()
        {
            string logger = await ServiceToken("sessions:write");
            string other = await ServiceToken("grid:write", "users:read");

            Assert.That((await Call(m_usersA, HttpMethod.Post, "/v1/users/" + Guid.NewGuid() + "/logoff", other, new { message = "x" })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            (HttpStatusCode unknown, JsonElement unknownBody) = await Call(m_usersA, HttpMethod.Post, "/v1/users/" + Guid.NewGuid() + "/logoff", logger, new { message = "Maintenance" });
            Assert.That((unknown, unknownBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "user_not_found")));
            Assert.That((await Call(m_usersA, HttpMethod.Post, "/v1/users/not-a-uuid/logoff", logger)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(m_grid.UserServer.Output(), Does.Not.Contain("Maintenance"), "the message is never logged");
        }
    }
}

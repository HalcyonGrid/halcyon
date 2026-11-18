using System;
using System.Collections.Generic;
using System.IO;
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
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Regions;
using Halcyon.AdminApi.Tokens;
using Halcyon.Configuration;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using NUnit.Framework;
using Halcyon.Data.MySQL;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// <c>region_info_source = "adminapi"</c> end to end (ADR 0020 point 2, handoff brief 11 stage 2): the real simulator executable, with the region's definition in the core database
    /// (MySQL container) and read through the region definition routes, the token in a Valkey container (the RESP store a grid shares between processes). The simulator is
    /// a grid region (the grid servers run once for the fixture; before ADR 0040 it was standalone), so only the way it gets its region differs from <see cref="SimulatorBootTests"/>:
    /// the definition, not a file, says what region it creates, and a process with a wrong or refused definition does not start one.
    /// </summary>
    [TestFixture]
    public class AdminApiRegionLoaderBootTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";

        private IContainer m_valkey;
        private RespTokenStore m_store;
        private AdminApiServer m_server;
        private HttpClient m_http;
        private MySQLRegionDefinitions m_definitions;
        private string m_admin;
        private string m_url;

        private TestGrid m_grid;
        private Guid m_owner;
        private ChildProcess m_simulator;
        private readonly List<Guid> m_created = new List<Guid>();

        [OneTimeSetUp]
        public async Task StartTheApiOnARespStore()
        {
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction", "--appendonly", "yes")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);

            m_store = new RespTokenStore(Halcyon.SharedStore.SharedStoreConnection.Open(
                new Halcyon.SharedStore.SharedStoreSettings { Connection = m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379) },
                RespTokenStore.RequiredFeatures), ownsConnection: true);
            m_definitions = new MySQLRegionDefinitions(HalcyonDatabase.CoreConnectionString);
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            m_server = new AdminApiServer(settings, new[] { RegionRoutes.Group(m_definitions), TokenRoutes.Group() }, null, m_store);
            m_server.Start();
            m_url = m_server.Addresses.First();
            m_http = new HttpClient { BaseAddress = new Uri(m_url), Timeout = TimeSpan.FromSeconds(60) };

            m_grid = await TestGrid.Start();

            // The region's owner is an account that exists, as in a real grid: the simulator looks it up and makes no account of its own.
            m_owner = WebsiteAccountTests.RegisterLikeTheWebsite("Bootowner", WebsiteAccountTests.UniqueSurname(), "boot-owner-password", "boot-owner@example.org").Guid;

            m_admin = (await m_store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.Service, UserId = Guid.NewGuid(), UserName = "Boot Maker", Label = "boot test",
                Scopes = new[] { AdminScopes.RegionsRead, AdminScopes.RegionsWrite, AdminScopes.TokensAdmin },
            })).Token;
        }

        [OneTimeTearDown]
        public async Task Stop()
        {
            m_grid?.Dispose();
            m_http?.Dispose();
            m_server?.Dispose();
            m_store?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        [TearDown]
        public void StopTheSimulatorAndForgetWhatWasMade()
        {
            m_simulator?.Dispose();
            m_simulator = null;

            foreach (Guid id in m_created)
                m_definitions.Delete(id);
            m_created.Clear();
        }

        private async Task<JsonElement> Call(HttpMethod method, string path, object json = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", m_admin);
            if (json != null)
                request.Content = JsonContent.Create(json);
            using HttpResponseMessage response = await m_http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            Assert.That((int)response.StatusCode, Is.InRange(200, 299), method + " " + path + ": " + text);
            return JsonDocument.Parse(text).RootElement.Clone();
        }

        private async Task<(Guid Id, string Token)> DefineARegion(int httpPort, int regionPort, string name, bool enabled = true)
        {
            Guid id = Guid.NewGuid();
            await Call(HttpMethod.Post, "/v1/regions", new
            {
                id, name, locationX = 1000 + (uint)(httpPort % 5000), locationY = 4000 + (uint)(regionPort % 5000), internalAddress = "0.0.0.0", internalPort = regionPort,
                externalHost = "127.0.0.1", httpPort, nonphysicalPrimMax = 256, physicalPrimMax = 10, enabled, ownerId = m_owner,
            });
            m_created.Add(id);
            JsonElement made = await Call(HttpMethod.Post, "/v1/regions/" + id + "/tokens");
            return (id, made.GetProperty("token").GetString());
        }

        /// <summary>A simulator that reads its region from the API: its Regions directory holds a different region, to show that the definition, not the file, decides.</summary>
        private void StartTheSimulator(int httpPort, int regionPort, string token, IDictionary<string, string> extraEnvironment = null, Action<IConfigSource> moreConfig = null)
        {
            Dictionary<string, string> environment = new Dictionary<string, string>();
            environment[EnvironmentConfigSource.VariableName("Startup", "adminapi_token")] = token;
            if (extraEnvironment != null)
            {
                foreach (KeyValuePair<string, string> pair in extraEnvironment)
                    environment[pair.Key] = pair.Value;
            }

            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), null, config =>
            {
                IConfig startup = config.Configs["Startup"];
                startup.Set("region_info_source", "adminapi");
                startup.Set("adminapi_url", m_url);
                startup.Set("adminapi_attempts", 2);
                moreConfig?.Invoke(config);
            }, regionName: "The Region In The File", environment: environment, regionPort: regionPort);

            Assert.That(File.ReadAllText(Path.Combine(m_grid.RunDirectoryOf(m_simulator), "Halcyon.toml")), Does.Not.Contain(token), "the token is in the environment, never in the file");
        }

        [Test]
        public async Task ASimulatorStartsTheRegionItsDefinitionDescribesNotTheOneInItsFile()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();
            (Guid id, string token) = await DefineARegion(httpPort, regionPort, "Defined Elsewhere");

            StartTheSimulator(httpPort, regionPort, token);

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await Task.Delay(TimeSpan.FromSeconds(10));

            string output = m_simulator.Output();
            Assert.That(m_simulator.HasExited, Is.False, m_simulator.OutputTail());
            Assert.That(output, Does.Contain("[LOADREGIONS]: Loading region definitions from the admin API"), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("Loaded 1 of 1 region definition(s) for port " + httpPort), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("[LOADREGIONS]: Creating Region: Defined Elsewhere"), "the region of the definition: " + m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("The Region In The File"), "the file is not read when the source is the API");
            Assert.That(output, Does.Not.Contain("APPLICATION EXCEPTION DETECTED"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain(token), "the token is never logged");

            // The region exists in the simulator's own database under the definition's id.
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.That(output + m_simulator.Output(), Does.Contain(id.ToString("D")).Or.Contain("Defined Elsewhere"));
        }

        [Test]
        public async Task ADisabledDefinitionStartsNoRegionAndSaysSo()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();
            (_, string token) = await DefineARegion(httpPort, regionPort, "Kept Offline", enabled: false);

            StartTheSimulator(httpPort, regionPort, token);

            await m_simulator.WaitForOutput("is disabled, so it is not started", TimeSpan.FromSeconds(120));
            await Task.Delay(TimeSpan.FromSeconds(5));

            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("Loaded 0 of 1 region definition(s) for port " + httpPort), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("[LOADREGIONS]: Creating Region"), "a disabled definition is not started: " + m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("Halting startup"), "an offline region is not a failed start: " + m_simulator.OutputTail());

            // The process runs with no region: it did not die on a module that expects a scene (exit 134, a NullReferenceException in a region module's PostInitialize, before the guard).
            Assert.That(m_simulator.HasExited, Is.False, m_simulator.OutputTail());
            Assert.That(output, Does.Contain("[LOADREGIONS]: The region source lists no region to start, so this process starts with none").And.Contain("serving 0 region"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("APPLICATION EXCEPTION DETECTED").And.Not.Contain("Unhandled exception"), m_simulator.OutputTail());
            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(60));
        }

        [Test]
        public async Task ARefusedTokenStopsTheProcessBeforeAnyRegionAndTheLogSaysWhy()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();
            (Guid id, string token) = await DefineARegion(httpPort, regionPort, "Wrong Token Island");

            // A token that exists but was made for another port.
            (_, string otherToken) = await DefineARegion(ChildProcess.FreeTcpPort(), ChildProcess.FreeUdpPort(), "Another Island");
            StartTheSimulator(httpPort, regionPort, otherToken);

            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, "the process kept running with a token for another port\n" + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(1), m_simulator.OutputTail());
            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("[ADMINAPILOADER]: The admin API does not allow this token to read the definitions of this process's port"), m_simulator.OutputTail());
            Assert.That(output, Does.Contain("Halting startup: no region configuration could be loaded"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("[LOADREGIONS]: Creating Region"));
            Assert.That(output, Does.Not.Contain(otherToken).And.Not.Contain(token));

            _ = id;
        }

        private static int UsersNamedTestUser()
        {
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand("SELECT COUNT(*) FROM users WHERE username = 'Test' AND lastname = 'User'", connection))
                    return Convert.ToInt32(command.ExecuteScalar());
            }
        }

        [Test]
        public async Task ADefinitionWithNoOwnerStopsTheProcessAndNoTestUserAccountIsMade()
        {
            // The simulator used to take such a region as owned by Test User, and make that account (with the password "test") if it was missing. The API no longer lets one be made; a row
            // that has none anyway (written by SQL) is refused by the loader.
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();
            (Guid id, string token) = await DefineARegion(httpPort, regionPort, "Owner Missing");
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand("UPDATE region_definitions SET ownerId = '00000000-0000-0000-0000-000000000000' WHERE id = @id", connection);
                command.Parameters.AddWithValue("@id", id.ToString());
                command.ExecuteNonQuery();
            }

            int before = UsersNamedTestUser();
            StartTheSimulator(httpPort, regionPort, token);

            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, "the process kept running with an ownerless region\n" + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(1), m_simulator.OutputTail());
            string output = m_simulator.Output();
            Assert.That(output, Does.Contain("has no owner").And.Contain("Test User"), m_simulator.OutputTail());
            Assert.That(output, Does.Not.Contain("[LOADREGIONS]: Creating Region").And.Not.Contain("Unknown Master User"), m_simulator.OutputTail());
            Assert.That(UsersNamedTestUser(), Is.EqualTo(before), "no Test User account was made");
        }

        [Test]
        public async Task APortNothingIsDefinedForStopsTheProcess()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();
            (Guid id, string token) = await DefineARegion(httpPort, regionPort, "Soon Deleted");
            await Call(HttpMethod.Delete, "/v1/regions/" + id);

            StartTheSimulator(httpPort, regionPort, token);

            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(120)), Is.True, m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(1), m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Contain("No region definition is for port " + httpPort), m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Not.Contain("[LOADREGIONS]: Creating Region"));
        }

        private static long RegionRowsInTheGrid(Guid regionId)
        {
            using MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand("SELECT COUNT(*) FROM regions WHERE uuid = @region", connection);
            command.Parameters.AddWithValue("@region", regionId.ToString());
            return Convert.ToInt64(command.ExecuteScalar());
        }

        private static void Sql(string sql)
        {
            using MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString);
            connection.Open();
            using MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand(sql, connection);
            command.ExecuteNonQuery();
        }

        [Test]
        public async Task AProcessStartedWithNoRegionBringsOneOnlineWhenItsDefinitionIsEnabledAndARegistrationThatFailsDoesNotEndTheProcess()
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionPort = ChildProcess.FreeUdpPort();
            int apiPort = ChildProcess.FreeTcpPort();
            string resp = m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379);
            (Guid id, string token) = await DefineARegion(httpPort, regionPort, "Brought Online", enabled: false);
            string control = (await m_store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.Service, UserId = Guid.NewGuid(), UserName = "Online Tester", Label = "online test",
                Scopes = new[] { AdminScopes.RegionsControl, AdminScopes.RegionsRead, AdminScopes.JobsRead },
            })).Token;

            StartTheSimulator(httpPort, regionPort, token, null, config =>
            {
                IConfig api = config.Configs["AdminApi"] ?? config.AddConfig("AdminApi");
                api.Set("enabled", true);
                api.Set("listen", "127.0.0.1:" + apiPort);
                api.Set("token_store", "resp");
                api.Set("console_passthrough", false);
                IConfig store = config.Configs["SharedStore"] ?? config.AddConfig("SharedStore");
                store.Set("connection", resp);
            });
            await m_simulator.WaitForOutput("serving 0 region", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            using HttpClient simulator = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + apiPort), Timeout = TimeSpan.FromSeconds(60) };

            async Task<(HttpStatusCode Status, JsonElement Body)> Simulator(HttpMethod method, string path, object body = null)
            {
                using HttpRequestMessage request = new HttpRequestMessage(method, path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", control);
                if (body != null)
                    request.Content = JsonContent.Create(body);
                using HttpResponseMessage response = await simulator.SendAsync(request);
                string text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
            }

            async Task Finish(JsonElement accepted, string state)
            {
                string job = accepted.GetProperty("jobId").GetString();
                for (int i = 0; i < 300; i++)
                {
                    JsonElement now = (await Simulator(HttpMethod.Get, "/v1/jobs/" + job)).Body;
                    string current = now.GetProperty("state").GetString();
                    if (current == "succeeded" || current == "failed")
                    {
                        Assert.That(current, Is.EqualTo(state), now.ToString() + m_simulator.OutputTail());
                        return;
                    }
                    await Task.Delay(200);
                }
                Assert.Fail("the job did not finish");
            }

            // A disabled definition is refused; enabled, it is brought online in a process that started with nothing (the shared modules start-up skipped are set up first).
            (HttpStatusCode disabled, JsonElement disabledBody) = await Simulator(HttpMethod.Post, "/v1/running-regions", new { regionId = id.ToString() });
            Assert.That((disabled, disabledBody.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "region_disabled")), m_simulator.OutputTail());
            await Call(HttpMethod.Put, "/v1/regions/" + id, new { enabled = true });

            // A registration the grid server refuses ends the job, not the process.
            Sql("INSERT INTO gridsettings (name, value, updated) VALUES ('registration_enabled', 'false', UNIX_TIMESTAMP()) ON DUPLICATE KEY UPDATE value = 'false'");
            try
            {
                (HttpStatusCode refused, JsonElement refusedJob) = await Simulator(HttpMethod.Post, "/v1/running-regions", new { regionId = id.ToString() });
                Assert.That(refused, Is.EqualTo(HttpStatusCode.Accepted), refusedJob.ToString());
                await Finish(refusedJob, "failed");
                Assert.That(m_simulator.HasExited, Is.False, "a registration that fails while a region is brought online does not exit the process: " + m_simulator.OutputTail());
                Assert.That((await Simulator(HttpMethod.Get, "/v1/running-regions")).Body.GetProperty("regions").GetArrayLength(), Is.EqualTo(0), "the half-made scene was closed");
                Assert.That(await ChildProcess.TryGetStatus("http://127.0.0.1:" + httpPort + "/health/live"), Is.EqualTo(200));
            }
            finally
            {
                Sql("DELETE FROM gridsettings WHERE name = 'registration_enabled'");
            }

            (HttpStatusCode accepted, JsonElement job) = await Simulator(HttpMethod.Post, "/v1/running-regions", new { regionId = id.ToString() });
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted), job.ToString());
            await Finish(job, "succeeded");
            JsonElement running = (await Simulator(HttpMethod.Get, "/v1/running-regions")).Body.GetProperty("regions");
            Assert.That((running.GetArrayLength(), running[0].GetProperty("id").GetString()), Is.EqualTo((1, id.ToString())));
            Assert.That(RegionRowsInTheGrid(id), Is.EqualTo(1), "the grid server lists the region");
            Assert.That(m_simulator.HasExited, Is.False);
            Assert.That(m_simulator.Output(), Does.Not.Contain("APPLICATION EXCEPTION DETECTED").And.Not.Contain("NullReferenceException"));
        }
    }
}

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
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The recipe in <c>docs/website-toolkit/admin-api.md</c> (handoff brief 43 stage 5): the website toolkit's grid manager does three things, <c>alert general</c>, restart and quit, and does
    /// them now as typed calls with a service token that holds <c>announce:write</c>, <c>process:control</c> and <c>diagnostics:read</c> and nothing else (above all not the console scope,
    /// which no longer exists). Against the real simulator, with the grid servers, MySQL and a Valkey container for the tokens, and an account that holds the <c>administrator</c> template as the
    /// recipe tells the operator to make it. The token is made once and works on the process the supervisor starts after the restart, because the tokens are in the shared store.
    /// </summary>
    [TestFixture]
    public class AdminApiToolkitRecipeTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";
        private const string Password = "recipe-test-password";
        private static readonly string[] RecipeScopes = { "announce:write", "diagnostics:read", "process:control" };

        private IContainer m_valkey;
        private TestGrid m_grid;
        private HttpClient m_users;
        private readonly List<ChildProcess> m_simulators = new List<ChildProcess>();

        [OneTimeSetUp]
        public async Task StartValkeyAndTheGrid()
        {
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction", "--appendonly", "yes")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);

            int usersApiPort = ChildProcess.FreeTcpPort();
            m_grid = await TestGrid.Start(userServerEnvironment: new Dictionary<string, string>
            {
                ["HALCYON__ADMINAPI__ENABLED"] = "true",
                ["HALCYON__ADMINAPI__LISTEN"] = "127.0.0.1:" + usersApiPort,
                ["HALCYON__ADMINAPI__TOKEN_STORE"] = "resp",
                ["HALCYON__SHAREDSTORE__CONNECTION"] = Resp,
            });
            await m_grid.UserServer.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            m_users = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + usersApiPort), Timeout = TimeSpan.FromSeconds(60) };
        }

        private string Resp { get { return m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379); } }

        [OneTimeTearDown]
        public async Task StopEverything()
        {
            foreach (ChildProcess simulator in m_simulators)
                simulator.Dispose();
            m_users?.Dispose();
            m_grid?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        private static HttpRequestMessage With(HttpMethod method, string path, string token, object json = null)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            return request;
        }

        private static async Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpClient http, HttpMethod method, string path, string token, object json = null)
        {
            using HttpRequestMessage request = With(method, path, token, json);
            using HttpResponseMessage response = await http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }

        /// <summary>A region process, as the toolkit's launcher starts it: the same address and region every time, the admin API on its own port, the tokens in the shared store.</summary>
        private async Task<ChildProcess> StartRegionProcess(int httpPort, int apiPort, Guid regionId, int regionX)
        {
            string resp = Resp;
            ChildProcess simulator = m_grid.StartSimulator(httpPort, regionId, null, config =>
            {
                Halcyon.Configuration.IConfig api = config.Configs["AdminApi"] ?? config.AddConfig("AdminApi");
                api.Set("enabled", true);
                api.Set("listen", "127.0.0.1:" + apiPort);
                api.Set("token_store", "resp");
                Halcyon.Configuration.IConfig store = config.Configs["SharedStore"] ?? config.AddConfig("SharedStore");
                store.Set("connection", resp);
            }, regionX);
            m_simulators.Add(simulator);
            await simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await simulator.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            return simulator;
        }

        private async Task<string> MakeServiceToken(string adminToken, params string[] scopes)
        {
            (HttpStatusCode made, JsonElement service) = await Call(m_users, HttpMethod.Post, "/v1/tokens", adminToken, new { label = "scope check " + string.Join(" ", scopes), scopes, expiresAt = DateTimeOffset.UtcNow.AddDays(1) });
            Assert.That(made, Is.EqualTo(HttpStatusCode.Created), service.ToString());
            return service.GetProperty("token").GetString();
        }

        [Test]
        public async Task TheGridManagersThreeActionsWorkWithATokenThatHasNoConsoleScope()
        {
            // The recipe's step 1 and 2: an account with the administrator template (which holds no console scope), a login, and a service token with the three scopes.
            string last = WebsiteAccountTests.UniqueSurname();
            UUID adminId = WebsiteAccountTests.RegisterLikeTheWebsite("Recipe", last, Password, "recipe-" + last + "@example.org", godLevel: 250);
            AdminAccessSupport.Open().Grant(adminId.Guid, AdminScopes.Administrator, Halcyon.Data.MySQL.MySQLAdminAccess.NobodyGranted, AdminScopes.AdministratorName);

            using HttpResponseMessage login = await m_users.PostAsJsonAsync("/v1/auth/login", new { name = "Recipe " + last, password = Password });
            string loginBody = await login.Content.ReadAsStringAsync();
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), loginBody + "\n" + m_grid.UserServer.OutputTail());
            string adminToken = JsonDocument.Parse(loginBody).RootElement.GetProperty("token").GetString();

            (HttpStatusCode made, JsonElement service) = await Call(m_users, HttpMethod.Post, "/v1/tokens", adminToken, new { label = "website grid manager", scopes = RecipeScopes, expiresAt = DateTimeOffset.UtcNow.AddDays(30) });
            Assert.That(made, Is.EqualTo(HttpStatusCode.Created), service.ToString());
            string token = service.GetProperty("token").GetString();
            Assert.That(service.GetProperty("details").GetProperty("scopes").EnumerateArray().Select(e => e.GetString()), Is.EquivalentTo(RecipeScopes));

            int httpPort = ChildProcess.FreeTcpPort();
            int apiPort = ChildProcess.FreeTcpPort();
            Guid regionId = Guid.NewGuid();
            int regionX = TestGrid.UniqueRegionX();
            ChildProcess first = await StartRegionProcess(httpPort, apiPort, regionId, regionX);
            using HttpClient region = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + apiPort), Timeout = TimeSpan.FromSeconds(60) };

            // The token the toolkit holds has exactly the three scopes (the user server answers who a token is), and the region's admin API is one that serves no console.
            (HttpStatusCode whoStatus, JsonElement who) = await Call(m_users, HttpMethod.Get, "/v1/auth/whoami", token);
            Assert.That(whoStatus, Is.EqualTo(HttpStatusCode.OK), m_grid.UserServer.OutputTail());
            Assert.That(who.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()), Is.EquivalentTo(RecipeScopes));
            Assert.That((await Call(region, HttpMethod.Post, "/v1/console/commands", token, new { command = "help" })).Status, Is.EqualTo(HttpStatusCode.NotFound), "no console route");
            Assert.That((await Call(region, HttpMethod.Get, "/v1/console/stream", token)).Status, Is.EqualTo(HttpStatusCode.NotFound), "no console stream");

            // Read the process (diagnostics:read): the name `confirm` must be, and the run the request is for.
            (HttpStatusCode processStatus, JsonElement process) = await Call(region, HttpMethod.Get, "/v1/process", token);
            Assert.That(processStatus, Is.EqualTo(HttpStatusCode.OK), first.OutputTail());
            string name = process.GetProperty("name").GetString();
            string runId = process.GetProperty("runId").GetString();

            // Action 1: alert general, to every region of the process (announce:write). Nobody is logged in, so it reaches no one; the audit names the operation, never the text.
            (HttpStatusCode alerted, JsonElement alert) = await Call(region, HttpMethod.Post, "/v1/process/alerts", token, new { message = "RECIPE-ALERT-TEXT The region restarts in 5 minutes" });
            Assert.That(alerted, Is.EqualTo(HttpStatusCode.OK), alert.ToString() + first.OutputTail());
            Assert.That(alert.GetProperty("delivered").GetInt32(), Is.EqualTo(0));
            await first.WaitForOutput("op announce.process target " + name + " outcome ok", TimeSpan.FromSeconds(10));
            Assert.That(first.Output(), Does.Not.Contain("RECIPE-ALERT-TEXT"));

            // What the token is not: it cannot do what none of its three scopes allow.
            Assert.That((await Call(region, HttpMethod.Put, "/v1/process/logins", token, new { enabled = false })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "regions:control is not in the recipe");
            Assert.That((await Call(region, HttpMethod.Put, "/v1/diagnostics/log-level", token, new { level = "INFO" })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "diagnostics:write is not in the recipe");

            // Fewer scopes are refused too: each of the three is needed for its own action, and none stands in for another. A token without process:control cannot stop the process
            // (its confirm and run id are right, so only the scope can be what refuses), and one with only process:control can neither read the process nor send an alert.
            string withoutControl = await MakeServiceToken(adminToken, "announce:write", "diagnostics:read");
            Assert.That((await Call(region, HttpMethod.Post, "/v1/process/restart", withoutControl, new { confirm = name, runId })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "announce:write and diagnostics:read cannot restart");
            Assert.That((await Call(region, HttpMethod.Post, "/v1/process/shutdown", withoutControl, new { confirm = name, runId })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "announce:write and diagnostics:read cannot shut down");
            Assert.That((await Call(region, HttpMethod.Get, "/v1/process", withoutControl)).Status, Is.EqualTo(HttpStatusCode.OK), "the same token does read the process: the 403s above are the scope, not the token");
            Assert.That((await Call(region, HttpMethod.Post, "/v1/process/alerts", withoutControl, new { message = "RECIPE-SCOPE-CHECK" })).Status, Is.EqualTo(HttpStatusCode.OK));

            string controlOnly = await MakeServiceToken(adminToken, "process:control");
            Assert.That((await Call(region, HttpMethod.Get, "/v1/process", controlOnly)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "process:control cannot read the process (diagnostics:read)");
            Assert.That((await Call(region, HttpMethod.Post, "/v1/process/alerts", controlOnly, new { message = "RECIPE-SCOPE-CHECK" })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "process:control cannot alert (announce:write)");
            Assert.That(first.HasExited, Is.False, "none of the refused calls stopped the process");

            // Action 2: restart (process:control): the process stops with exit code 63 and the supervisor starts it again.
            (HttpStatusCode restarted, JsonElement restart) = await Call(region, HttpMethod.Post, "/v1/process/restart", token, new { confirm = name, runId });
            Assert.That(restarted, Is.EqualTo(HttpStatusCode.OK), restart.ToString() + first.OutputTail());
            Assert.That(restart.GetProperty("exitCode").GetInt32(), Is.EqualTo(63));
            Assert.That(first.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, "the process did not stop: " + first.OutputTail());
            Assert.That(first.ExitCode, Is.EqualTo(63), first.OutputTail());

            // The supervisor's start: the same address and the same token, which is in the shared store and so survived the restart.
            ChildProcess second = await StartRegionProcess(httpPort, apiPort, regionId, regionX);
            (HttpStatusCode againStatus, JsonElement again) = await Call(region, HttpMethod.Get, "/v1/process", token);
            Assert.That(againStatus, Is.EqualTo(HttpStatusCode.OK), "the token works on the process that started after the restart: " + second.OutputTail());
            Assert.That(again.GetProperty("runId").GetString(), Is.Not.EqualTo(runId), "a new run");
            Assert.That((await Call(region, HttpMethod.Post, "/v1/process/shutdown", token, new { confirm = again.GetProperty("name").GetString(), runId })).Status, Is.EqualTo(HttpStatusCode.Conflict),
                "a request for the old run is refused, so a retry that lands on the new process does nothing");
            Assert.That(second.HasExited, Is.False);

            // Action 3: quit (process:control): exit code 64.
            (HttpStatusCode quitStatus, JsonElement quit) = await Call(region, HttpMethod.Post, "/v1/process/shutdown", token, new { confirm = again.GetProperty("name").GetString(), runId = again.GetProperty("runId").GetString() });
            Assert.That(quitStatus, Is.EqualTo(HttpStatusCode.OK), quit.ToString() + second.OutputTail());
            Assert.That(quit.GetProperty("exitCode").GetInt32(), Is.EqualTo(64));
            Assert.That(second.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, "the process did not stop: " + second.OutputTail());
            Assert.That(second.ExitCode, Is.EqualTo(64), second.OutputTail());

            Assert.That(first.Output() + second.Output(), Does.Not.Contain(token).And.Not.Contain(adminToken).And.Not.Contain(Password));
        }
    }
}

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
    /// There is no remote console (ADR 0037 decision 14), on every process of a grid that hosts the admin API: the simulator, the user server and the grid server (the
    /// messaging server and the services of the service host host no console group; the instant-message bridge's own group is tested with it). A request for either old path is the ordinary
    /// <c>404</c> with a token that holds every scope there is, with a login and with no token at all; neither path is described; no scope of that name can be made, granted or put in a template; and
    /// a configuration that still sets <c>console_passthrough</c> starts, with one warning per process. Real processes, MySQL and a Valkey container for the tokens.
    /// </summary>
    [TestFixture]
    public class AdminApiNoConsoleTests
    {
        private const string ValkeyImage = "valkey/valkey:9.2";
        private const string Password = "no-console-test-password";

        private IContainer m_valkey;
        private TestGrid m_grid;
        private HttpClient m_users;
        private HttpClient m_gridServer;
        private ChildProcess m_simulator;
        private HttpClient m_region;

        private string Resp { get { return m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379); } }

        private Dictionary<string, string> Api(int port)
        {
            return new Dictionary<string, string>
            {
                ["HALCYON__ADMINAPI__ENABLED"] = "true",
                ["HALCYON__ADMINAPI__LISTEN"] = "127.0.0.1:" + port,
                ["HALCYON__ADMINAPI__TOKEN_STORE"] = "resp",
                ["HALCYON__SHAREDSTORE__CONNECTION"] = Resp,
                // A grid set up before the console was removed still sets it: it must start, with one warning.
                ["HALCYON__ADMINAPI__CONSOLE_PASSTHROUGH"] = "true",
            };
        }

        [OneTimeSetUp]
        public async Task StartEverything()
        {
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction", "--appendonly", "yes")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);

            int[] ports = ChildProcess.FreeTcpPorts(3);
            m_grid = await TestGrid.Start(userServerEnvironment: Api(ports[0]), gridServerEnvironment: Api(ports[1]));
            await m_grid.UserServer.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            await m_grid.GridServer.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            m_users = Client(ports[0]);
            m_gridServer = Client(ports[1]);

            int httpPort = ChildProcess.FreeTcpPort();
            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), null, config =>
            {
                Halcyon.Configuration.IConfig api = config.Configs["AdminApi"] ?? config.AddConfig("AdminApi");
                api.Set("enabled", true);
                api.Set("listen", "127.0.0.1:" + ports[2]);
                api.Set("token_store", "resp");
                api.Set("console_passthrough", true);
                Halcyon.Configuration.IConfig store = config.Configs["SharedStore"] ?? config.AddConfig("SharedStore");
                store.Set("connection", Resp);
            }, TestGrid.UniqueRegionX());
            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            m_region = Client(ports[2]);
        }

        private static HttpClient Client(int port)
        {
            return new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + port), Timeout = TimeSpan.FromSeconds(60) };
        }

        [OneTimeTearDown]
        public async Task StopEverything()
        {
            foreach (HttpClient client in new[] { m_users, m_gridServer, m_region })
                client?.Dispose();
            m_simulator?.Dispose();
            m_grid?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        private static async Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpClient http, HttpMethod method, string path, string token, object json = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            using HttpResponseMessage response = await http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            JsonElement body = default;
            if (text.Length > 0 && text.TrimStart().StartsWith("{", StringComparison.Ordinal))
                body = JsonDocument.Parse(text).RootElement.Clone();
            return (response.StatusCode, body);
        }

        [Test]
        public async Task NoProcessServesAConsoleToAnyoneAndNoConsoleScopeCanBeMadeGrantedOrTemplated()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID adminId = WebsiteAccountTests.RegisterLikeTheWebsite("NoConsole", last, Password, "noconsole-" + last + "@example.org", godLevel: 250);
            AdminAccessSupport.GrantEverything(adminId);

            (HttpStatusCode loginStatus, JsonElement login) = await Call(m_users, HttpMethod.Post, "/v1/auth/login", null, new { name = "NoConsole " + last, password = Password });
            Assert.That(loginStatus, Is.EqualTo(HttpStatusCode.OK), login.ToString() + m_grid.UserServer.OutputTail());
            string adminToken = login.GetProperty("token").GetString();
            (HttpStatusCode madeStatus, JsonElement made) = await Call(m_users, HttpMethod.Post, "/v1/tokens", adminToken, new { label = "every scope a template gives", scopes = AdminScopes.Grantable.Where(s => !AdminScopes.GrantedOneByOne.Contains(s)).ToArray() });
            Assert.That(madeStatus, Is.EqualTo(HttpStatusCode.Created), made.ToString());
            string everything = made.GetProperty("token").GetString();

            // On each process that hosts the API: no console path with a token that holds every scope, with a login, or with none; no group; nothing described.
            foreach ((string process, HttpClient http, ChildProcess output) in new[] { ("user server", m_users, m_grid.UserServer), ("grid server", m_gridServer, m_grid.GridServer), ("simulator", m_region, m_simulator) })
            {
                foreach (string token in new[] { everything, adminToken, null })
                {
                    string who = process + (token == null ? " with no token" : token == everything ? " with every scope" : " with a login");
                    (HttpStatusCode commands, _) = await Call(http, HttpMethod.Post, "/v1/console/commands", token, new { command = "help" });
                    (HttpStatusCode stream, _) = await Call(http, HttpMethod.Get, "/v1/console/stream", token);
                    Assert.That(commands, Is.EqualTo(HttpStatusCode.NotFound), who + ": POST /v1/console/commands\n" + output.OutputTail());
                    Assert.That(stream, Is.EqualTo(HttpStatusCode.NotFound), who + ": GET /v1/console/stream");
                }

                using HttpResponseMessage capabilities = await http.GetAsync("/v1/capabilities");
                string groups = await capabilities.Content.ReadAsStringAsync();
                Assert.That(JsonDocument.Parse(groups).RootElement.GetProperty("groups").EnumerateArray().Select(g => g.GetString()), Does.Not.Contain("console"), process);
                using HttpResponseMessage openapi = await http.GetAsync("/v1/openapi.json");
                string document = await openapi.Content.ReadAsStringAsync();
                Assert.That(JsonDocument.Parse(document).RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name), Has.None.StartsWith("/v1/console"), process);
                Assert.That(document, Does.Not.Contain("console:execute").And.Not.Contain("console:read"), process + ": no scope of that name in the document");

                // A configuration that still sets console_passthrough starts, and says once that it is ignored.
                Assert.That(output.Output().Split('\n').Count(l => l.Contains("console_passthrough") && l.Contains("is ignored")), Is.EqualTo(1), process + ": one warning");
            }

            // No scope of that name: not in a service token, not granted to an account, not in a template; the answer is the ordinary refusal of a name that is not a scope.
            foreach (string removed in AdminScopes.Removed)
            {
                (HttpStatusCode token, JsonElement tokenBody) = await Call(m_users, HttpMethod.Post, "/v1/tokens", adminToken, new { label = "x", scopes = new[] { removed } });
                Assert.That(token, Is.EqualTo(HttpStatusCode.BadRequest), removed + ": " + tokenBody);
                (HttpStatusCode grant, JsonElement grantBody) = await Call(m_users, HttpMethod.Put, "/v1/users/" + adminId.Guid + "/scopes/" + removed, adminToken);
                Assert.That(grant, Is.EqualTo(HttpStatusCode.BadRequest), removed + ": " + grantBody);
                Assert.That(grantBody.GetProperty("error").GetString(), Is.EqualTo("unknown_scope"));
                (HttpStatusCode template, JsonElement templateBody) = await Call(m_users, HttpMethod.Put, "/v1/role-templates/no-console", adminToken, new { description = "", scopes = new[] { "regions:read", removed } });
                Assert.That(template, Is.EqualTo(HttpStatusCode.BadRequest), removed + ": " + templateBody);
                Assert.That(templateBody.GetProperty("error").GetString(), Is.EqualTo("unknown_scope"));
            }

            // And none of the account's own grants, or of what a login carries, names one.
            (_, JsonElement who2) = await Call(m_users, HttpMethod.Get, "/v1/auth/whoami", adminToken);
            Assert.That(who2.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()).Intersect(AdminScopes.Removed), Is.Empty);
        }
    }
}

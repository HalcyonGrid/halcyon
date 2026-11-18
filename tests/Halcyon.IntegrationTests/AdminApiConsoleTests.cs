using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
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
    /// The admin API's console routes end to end (handoff brief 10 stage 4 item 3): a grid region (the user, grid and messaging servers beside it,
    /// one set for the fixture) with the API on, and the user server's API on too, both with their tokens in one Valkey container, as in a grid.
    /// A god-level account logs in at the user server (a region serves no <c>auth</c>), takes its token to the region, runs a console command and gets
    /// its output, streams the console, revokes its tokens, and the next call is refused at once and the stream ends. (Until handoff brief 47 the simulator
    /// here was standalone and served the login itself; ADR 0040 removes that mode.)
    /// </summary>
    [TestFixture]
    public class AdminApiConsoleTests
    {
        /// <summary>The Valkey the Compose grid runs (deploy/compose/compose.yaml) and the admin API's own tests use.</summary>
        private const string ValkeyImage = "valkey/valkey:9.1";

        private const string Password = "console-test-password";

        private IContainer m_valkey;
        private TestGrid m_grid;
        private HttpClient m_users;
        private ChildProcess m_simulator;

        [OneTimeSetUp]
        public async Task StartValkey()
        {
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction", "--appendonly", "yes")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);

            // The user server serves auth, the access routes and the regions group; its token store is the Valkey every region shares.
            int usersApiPort = ChildProcess.FreeTcpPort();
            m_grid = await TestGrid.Start(userServerEnvironment: new Dictionary<string, string>
            {
                ["HALCYON__ADMINAPI__ENABLED"] = "true",
                ["HALCYON__ADMINAPI__LISTEN"] = "127.0.0.1:" + usersApiPort,
                ["HALCYON__ADMINAPI__TOKEN_STORE"] = "resp",
                // A login idles out after a minute (the least the setting takes), which the stream test below needs; the login is the user server's, so the setting is too.
                ["HALCYON__ADMINAPI__SESSION_IDLE_MINUTES"] = "1",
                ["HALCYON__SHAREDSTORE__CONNECTION"] = Resp,
            });
            await m_grid.UserServer.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));
            m_users = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + usersApiPort), Timeout = TimeSpan.FromSeconds(60) };
        }

        private string Resp { get { return m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379); } }

        [OneTimeTearDown]
        public async Task StopValkey()
        {
            m_users?.Dispose();
            m_grid?.Dispose();
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        [TearDown]
        public void StopSimulator()
        {
            m_simulator?.Dispose();
            m_simulator = null;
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

        /// <summary>
        /// Starts a grid region with the API on (tokens in the Valkey container the user server shares), a god-level account registered, and
        /// waits for its listener. The client returned is the region's; the user server's is <c>m_users</c>.
        /// </summary>
        private async Task<(HttpClient Http, UUID Admin, string Last, string Resp, int ApiPort)> StartSimulator()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            // The website's owner: god level 250 by a direct write to users, as the toolkit does. God level gives nothing in the API (ADR 0036), so the
            // account is then given what a grid's administrator holds with hc-database's data layer: the administrator template, and the two console scopes.
            UUID admin = WebsiteAccountTests.RegisterLikeTheWebsite("Console", last, Password, "console-" + last + "@example.org", godLevel: 250);
            AdminAccessSupport.GrantEverything(admin);

            int httpPort = ChildProcess.FreeTcpPort();
            int apiPort = ChildProcess.FreeTcpPort();
            string resp = Resp;
            m_simulator = m_grid.StartSimulator(httpPort, Guid.NewGuid(), null, config =>
            {
                Halcyon.Configuration.IConfig api = config.Configs["AdminApi"] ?? config.AddConfig("AdminApi");
                api.Set("enabled", true);
                api.Set("listen", "127.0.0.1:" + apiPort);
                api.Set("token_store", "resp");
                Halcyon.Configuration.IConfig store = config.Configs["SharedStore"] ?? config.AddConfig("SharedStore");
                store.Set("connection", resp);
            }, TestGrid.UniqueRegionX());

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await m_simulator.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));

            HttpClient http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + apiPort), Timeout = TimeSpan.FromSeconds(60) };
            return (http, admin, last, resp, apiPort);
        }

        /// <summary>Logs in at the user server (the region serves no <c>auth</c>); the token works at the region through the shared store.</summary>
        private async Task<string> Login(string last)
        {
            using HttpResponseMessage login = await m_users.PostAsJsonAsync("/v1/auth/login", new { name = "Console " + last, password = Password });
            string body = await login.Content.ReadAsStringAsync();
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), body + "\n" + m_grid.UserServer.OutputTail() + "\n" + m_simulator.OutputTail());
            return JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();
        }

        /// <summary>Reads the stream to its end; true if it ended within the time (the server closed it, or the connection went).</summary>
        private static async Task<bool> EndsWithin(StreamReader events, TimeSpan timeout)
        {
            using CancellationTokenSource ends = new CancellationTokenSource(timeout);
            try
            {
                while (await events.ReadLineAsync(ends.Token) != null)
                {
                }
                return true;
            }
            catch (IOException)
            {
                return true;
            }
            catch (HttpRequestException)
            {
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        [Test]
        public async Task AnAdministratorRunsACommandStreamsTheConsoleAndARevokeEndsBoth()
        {
            (HttpClient httpClient, UUID admin, string last, string resp, _) = await StartSimulator();
            using HttpClient http = httpClient;

            // A grid region serves tokens, the console and the typed operations of a region process, and no accounts: those are the user server's, which serves auth, the access routes and the regions.
            using (HttpResponseMessage capabilities = await http.GetAsync("/v1/capabilities"))
            {
                JsonElement groups = JsonDocument.Parse(await capabilities.Content.ReadAsStringAsync()).RootElement.GetProperty("groups");
                Assert.That(groups.EnumerateArray().Select(e => e.GetString()), Is.EquivalentTo(new[] { "tokens", "console", "process", "running-regions", "jobs", "events", "diagnostics" }), m_simulator.OutputTail());
            }
            using (HttpResponseMessage login = await http.PostAsJsonAsync("/v1/auth/login", new { name = "Console " + last, password = Password }))
                Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.NotFound), "a region serves no auth");
            using (HttpResponseMessage usersCapabilities = await m_users.GetAsync("/v1/capabilities"))
                Assert.That(await usersCapabilities.Content.ReadAsStringAsync(), Does.Contain("\"auth\""), "the user server serves it");

            string token = await Login(last);

            // The stream, opened before the command so it sees the command's lines as they are written.
            using HttpRequestMessage streamRequest = With(HttpMethod.Get, "/v1/console/stream", token);
            using HttpResponseMessage stream = await http.SendAsync(streamRequest, HttpCompletionOption.ResponseHeadersRead);
            Assert.That(stream.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using StreamReader events = new StreamReader(await stream.Content.ReadAsStreamAsync(), Encoding.UTF8);
            StringBuilder streamed = new StringBuilder();

            using (HttpRequestMessage run = With(HttpMethod.Post, "/v1/console/commands", token, new { command = "show regions" }))
            using (HttpResponseMessage ran = await http.SendAsync(run))
            {
                string body = await ran.Content.ReadAsStringAsync();
                Assert.That(ran.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
                JsonElement result = JsonDocument.Parse(body).RootElement;
                Assert.That(result.GetProperty("status").GetString(), Is.EqualTo("completed"), body);
                Assert.That(result.GetProperty("output").GetRawText(), Does.Contain("Integration Test Region"), body);
            }

            // A setting that holds a secret (its name says so) is redacted in the API's output, and what only the terminal may run is refused.
            using (HttpRequestMessage config = With(HttpMethod.Post, "/v1/console/commands", token, new { command = "config get SharedStore connection" }))
            using (HttpResponseMessage got = await http.SendAsync(config))
            {
                string body = await got.Content.ReadAsStringAsync();
                Assert.That(got.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
                Assert.That(body, Does.Contain("connection: [redacted]"), body);
                Assert.That(body, Does.Not.Contain(resp), "the value of a connection setting is in the answer");
            }
            foreach (string refused in new[] { "config set Startup something else", "config save", "command-script /nonexistent", "conf se Startup something else" })
            {
                using HttpRequestMessage forbidden = With(HttpMethod.Post, "/v1/console/commands", token, new { command = refused });
                using HttpResponseMessage answer = await http.SendAsync(forbidden);
                string body = await answer.Content.ReadAsStringAsync();
                Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), refused + ": " + body);
                Assert.That(body, Does.Contain("forbidden_command"), refused + ": " + body);
            }

            // A command line that holds a secret leaves it nowhere: not in the answer, not in the console stream, not in the process's log (the
            // line itself is never logged; the audit line names the command only). A region has no "create user" (accounts are made on the user server), so
            // the line the old test sent is now one the region does not know, and a known command carries the secret as an argument too: both paths are the route's.
            string secretLast = WebsiteAccountTests.UniqueSurname();
            const string NewPassword = "n3w-account-s3cret-pw";
            foreach (string line in new[] { "show regions " + NewPassword, "create user Secret " + secretLast + " " + NewPassword + " 1000 1000 secret-" + secretLast + "@example.org" })
            {
                using (HttpRequestMessage create = With(HttpMethod.Post, "/v1/console/commands", token, new { command = line }))
                using (HttpResponseMessage created = await http.SendAsync(create))
                {
                    string body = await created.Content.ReadAsStringAsync();
                    Assert.That(created.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
                    Assert.That(body, Does.Not.Contain(NewPassword), "the password is in the command's answer: " + line);
                }
            }

            // The same line arrives on the stream (after the scrollback of start-up's lines).
            using (CancellationTokenSource seen = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            {
                string line;
                do
                {
                    line = await events.ReadLineAsync(seen.Token);
                    streamed.AppendLine(line);
                }
                while (line != null && !(line.StartsWith("data: ", StringComparison.Ordinal) && line.Contains("Region Name: Integration Test Region")));
                Assert.That(line, Is.Not.Null, "the stream ended before the command's line");
            }

            using (HttpRequestMessage revoke = With(HttpMethod.Post, "/v1/tokens/revoke-all?user=" + admin, token))
            using (HttpResponseMessage revoked = await http.SendAsync(revoke))
                Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.OK), await revoked.Content.ReadAsStringAsync());

            // The very next call is refused: the marker is in the shared store, read on every request.
            using (HttpRequestMessage again = With(HttpMethod.Post, "/v1/console/commands", token, new { command = "show regions" }))
            using (HttpResponseMessage refused = await http.SendAsync(again))
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

            // The stream ends at its next heartbeat (15 seconds), when it checks its token again.
            using (CancellationTokenSource ends = new CancellationTokenSource(TimeSpan.FromSeconds(40)))
            {
                bool ended = false;
                try
                {
                    string rest;
                    while ((rest = await events.ReadLineAsync(ends.Token)) != null)
                        streamed.AppendLine(rest);
                    ended = true;
                }
                catch (IOException)
                {
                    ended = true;
                }
                catch (HttpRequestException)
                {
                    ended = true;
                }
                Assert.That(ended, Is.True, "the stream kept going with a revoked token");
            }

            // What the stream carried (the scrollback and the live lines) never held the value of the secret setting.
            Assert.That(streamed.ToString(), Does.Contain("connection: [redacted]"), "the stream carried the command's line");
            Assert.That(streamed.ToString().Split('\n').Where(l => l.Contains("connection:")), Has.All.Not.Contain(resp), "the stream carried a connection setting's value");

            Assert.That(streamed.ToString(), Does.Not.Contain(NewPassword), "the password reached the console stream");

            string output = m_simulator.Output();
            Assert.That(output, Does.Not.Contain(NewPassword), "the command line's password was logged");
            Assert.That(output, Does.Contain("Refused 403 on POST /v1/console/commands: user " + admin.Guid), "a command only the terminal may run is audited as a refusal");
            Assert.That(output, Does.Contain("Refused 401 on POST /v1/console/commands: from "), "the attempt with the revoked token is audited");
            Assert.That(output, Does.Contain("runs the console command \"create\""), "the audit line names the command's first word only");
            Assert.That(output, Does.Not.Contain(token), "the token was logged");
            Assert.That(output, Does.Not.Contain(Password), "the password was logged");
            Assert.That(output, Does.Contain("runs the console command \"show\""), "the audit line");
        }

        [Test]
        public async Task AStreamEndsWhenItsTokenIsRevokedOneByOneAndWhenItsLoginLapses()
        {
            // A login idles out after a minute (the user server's setting for this fixture): an open stream at the region must not keep it alive.
            (HttpClient httpClient, _, string last, _, _) = await StartSimulator();
            using HttpClient http = httpClient;
            string login = await Login(last);

            // A service token with console:read, revoked by its identifier (not the user's marker).
            string service;
            using (HttpRequestMessage make = With(HttpMethod.Post, "/v1/tokens", login, new { label = "reader", scopes = new[] { "console:read" } }))
            using (HttpResponseMessage made = await http.SendAsync(make))
            {
                string body = await made.Content.ReadAsStringAsync();
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), body);
                service = JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();
            }
            string serviceId;
            using (HttpRequestMessage list = With(HttpMethod.Get, "/v1/tokens", login))
            using (HttpResponseMessage listed = await http.SendAsync(list))
            {
                string body = await listed.Content.ReadAsStringAsync();
                Assert.That(listed.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
                serviceId = JsonDocument.Parse(body).RootElement.GetProperty("tokens").EnumerateArray()
                    .First(t => t.GetProperty("label").GetString() == "reader").GetProperty("tokenId").GetString();
            }

            using HttpRequestMessage serviceStreamRequest = With(HttpMethod.Get, "/v1/console/stream", service);
            using HttpResponseMessage serviceStream = await http.SendAsync(serviceStreamRequest, HttpCompletionOption.ResponseHeadersRead);
            Assert.That(serviceStream.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using StreamReader serviceEvents = new StreamReader(await serviceStream.Content.ReadAsStreamAsync(), Encoding.UTF8);

            using HttpRequestMessage loginStreamRequest = With(HttpMethod.Get, "/v1/console/stream", login);
            using HttpResponseMessage loginStream = await http.SendAsync(loginStreamRequest, HttpCompletionOption.ResponseHeadersRead);
            Assert.That(loginStream.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using StreamReader loginEvents = new StreamReader(await loginStream.Content.ReadAsStreamAsync(), Encoding.UTF8);

            // Revoked by its identifier: that stream ends at its next heartbeat; the login's stream, and the login, carry on.
            using (HttpRequestMessage revoke = With(HttpMethod.Delete, "/v1/tokens/" + serviceId, login))
            using (HttpResponseMessage revoked = await http.SendAsync(revoke))
                Assert.That(revoked.StatusCode, Is.AnyOf(HttpStatusCode.NoContent, HttpStatusCode.OK), await revoked.Content.ReadAsStringAsync());
            Assert.That(await EndsWithin(serviceEvents, TimeSpan.FromSeconds(40)), Is.True, "the stream of a revoked token kept going");
            using (HttpRequestMessage again = With(HttpMethod.Get, "/v1/console/stream", service))
            using (HttpResponseMessage refused = await http.SendAsync(again))
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

            // Nobody uses the login again: its stream's heartbeats look at the token without using it, so after the idle minute it
            // is gone and the stream ends (within a heartbeat of that).
            Assert.That(await EndsWithin(loginEvents, TimeSpan.FromSeconds(120)), Is.True, "an open stream kept an idle login alive");
            using (HttpRequestMessage lapsed = With(HttpMethod.Post, "/v1/console/commands", login, new { command = "show regions" }))
            using (HttpResponseMessage answer = await http.SendAsync(lapsed))
                Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "the login lapsed");
        }

        // ---- access by granted scopes (handoff brief 44, ADR 0036): the real simulator, MySQL, Valkey and hc-database ----

        /// <summary>Runs the real hc-database against the shared core database, as the operator on the server does.</summary>
        private (int ExitCode, string Output) HcDatabase(params string[] command)
        {
            MySqlConnector.MySqlConnectionStringBuilder server = new MySqlConnector.MySqlConnectionStringBuilder(HalcyonDatabase.ServerConnectionString);
            string[] connection = { "--host", server.Server, "--port", server.Port.ToString(), "--user", server.UserID, "--password", server.Password, "--schema", HalcyonDatabase.CoreDatabase };
            using (ChildProcess tool = new ChildProcess("Halcyon.Database", "hc-database", Path.GetTempPath(), command.Concat(connection).ToArray()))
            {
                Assert.That(tool.WaitForExit(TimeSpan.FromMinutes(2)), Is.True, tool.OutputTail());
                Thread.Sleep(200);
                string output = tool.Output();
                Assert.That(output, Does.Not.Contain(server.Password), "the tool never prints the database password");
                return (tool.ExitCode, output);
            }
        }

        private static async Task<HttpResponseMessage> WhoAmI(HttpClient http, string token)
        {
            return await http.SendAsync(With(HttpMethod.Get, "/v1/auth/whoami", token));
        }

        private static async Task<string[]> ScopesOf(HttpResponseMessage whoami)
        {
            using (whoami)
            {
                string body = await whoami.Content.ReadAsStringAsync();
                Assert.That(whoami.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
                JsonElement root = JsonDocument.Parse(body).RootElement;
                Assert.That(root.TryGetProperty("godLevel", out _), Is.False, "whoami carries no god level");
                return root.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray();
            }
        }

        [Test]
        public async Task GodLevelGivesNothingAndARemovalByHcDatabaseRevokesTheRunningProcessWhileAGrantRevokesNothing()
        {
            (HttpClient httpClient, UUID admin, string last, _, _) = await StartSimulator();
            using HttpClient http = httpClient;

            // God level 255 and no grant: not in.
            string godLast = WebsiteAccountTests.UniqueSurname();
            WebsiteAccountTests.RegisterLikeTheWebsite("Plain", godLast, Password, "plain-" + godLast + "@example.org", godLevel: 255);
            using (HttpResponseMessage refused = await m_users.PostAsJsonAsync("/v1/auth/login", new { name = "Plain " + godLast, password = Password }))
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "god level alone gives nothing");

            string token = await Login(last);
            Assert.That(await ScopesOf(await WhoAmI(m_users, token)), Is.EquivalentTo(AdminScopes.AccountGrantable.Where(sc => sc != AdminScopes.AuthLogin)));

            // hc-database removes a scope; the running simulator, which the tool cannot reach, collects the recorded revocation within seconds.
            string account = "Console " + last;
            (int exit, string output) = HcDatabase("--access-remove", AdminScopes.ConsoleRead, "--account", account);
            Assert.That(exit, Is.EqualTo(0), output);
            Assert.That(output, Does.Contain("Recorded the revocation").And.Not.Contain(last), "the account's name is not echoed");

            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            HttpStatusCode status;
            do
            {
                using HttpResponseMessage poll = await WhoAmI(m_users, token);
                status = poll.StatusCode;
                if (status != HttpStatusCode.Unauthorized)
                    await Task.Delay(1000);
            }
            while (status != HttpStatusCode.Unauthorized && DateTime.UtcNow < until);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized), "the old token is refused once the user server has collected the revocation\n" + m_grid.UserServer.OutputTail());

            // The region is another process of the grid: it collects the recorded revocation too, so the token stops working there.
            until = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            do
            {
                using HttpResponseMessage poll = await http.SendAsync(With(HttpMethod.Get, "/v1/tokens", token));
                status = poll.StatusCode;
                if (status != HttpStatusCode.Unauthorized)
                    await Task.Delay(1000);
            }
            while (status != HttpStatusCode.Unauthorized && DateTime.UtcNow < until);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized), "the old token is refused at the region once it has collected the revocation\n" + m_simulator.OutputTail());

            string second = await Login(last);
            string[] without = await ScopesOf(await WhoAmI(m_users, second));
            Assert.That(without, Does.Not.Contain(AdminScopes.ConsoleRead));
            Assert.That(without, Does.Contain(AdminScopes.ConsoleExecute));

            // A grant revokes nothing: the second token keeps working (through a whole collection cycle) and keeps what it was issued with.
            (exit, output) = HcDatabase("--access-grant", AdminScopes.ConsoleRead, "--account", account);
            Assert.That(exit, Is.EqualTo(0), output);
            await Task.Delay(TimeSpan.FromSeconds(14));
            Assert.That(await ScopesOf(await WhoAmI(m_users, second)), Is.EquivalentTo(without), "still valid, and without the new scope");
            Assert.That(await ScopesOf(await WhoAmI(m_users, await Login(last))), Does.Contain(AdminScopes.ConsoleRead), "a new login has it");

            // Removing auth:login ends access and keeps the prepared set: granting it back restores exactly what the account had.
            (exit, output) = HcDatabase("--access-remove", AdminScopes.AuthLogin, "--account", account);
            Assert.That(exit, Is.EqualTo(0), output);
            using (HttpResponseMessage closed = await m_users.PostAsJsonAsync("/v1/auth/login", new { name = account, password = Password }))
                Assert.That(closed.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "no auth:login, whatever else it holds");
            (exit, output) = HcDatabase("--access-grant", AdminScopes.AuthLogin, "--account", account);
            Assert.That(exit, Is.EqualTo(0), output);
            Assert.That(await ScopesOf(await WhoAmI(m_users, await Login(last))), Is.EquivalentTo(AdminScopes.AccountGrantable.Where(sc => sc != AdminScopes.AuthLogin)));
        }

        [Test]
        public async Task QuitThroughTheApiAnswersAndStopsTheProcess()
        {
            (HttpClient httpClient, _, string last, _, _) = await StartSimulator();
            using HttpClient http = httpClient;
            string token = await Login(last);

            using (HttpRequestMessage run = With(HttpMethod.Post, "/v1/console/commands", token, new { command = "quit" }))
            using (HttpResponseMessage answer = await http.SendAsync(run))
            {
                string body = await answer.Content.ReadAsStringAsync();
                Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the answer arrives although the process is stopping: " + body);
                Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("status").GetString(), Is.AnyOf("running", "completed"), body);
            }

            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, "the process did not stop: " + m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Contain("runs the console command \"quit\""), "audited");
            Assert.That(m_simulator.Output(), Does.Not.Contain(token));
        }
    }
}

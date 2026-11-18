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
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The typed operations of handoff brief 43 stage 1, end to end and modelled on <see cref="AdminApiConsoleTests"/>: the real grid region (the user, grid and messaging servers beside it), the
    /// admin API on in the user server and in the region with their tokens in one Valkey container, and an account made as the website toolkit makes one with the <c>administrator</c> template
    /// applied (it gets the new scopes by being applied again, as an upgraded grid's operator would; nothing relies on an upgrade). <c>process/restart</c> ends the process with exit code 63,
    /// <c>process/shutdown</c> with 64, a countdown is a job that can be cancelled, a repeated key does not run twice, a token without the scope gets the same 403 and a revoked token the same 401.
    /// </summary>
    [TestFixture]
    public class AdminApiOperationsTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";
        private const string Password = "operations-test-password";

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

        private static HttpRequestMessage With(HttpMethod method, string path, string token, object json = null, string key = null)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            if (key != null)
                request.Headers.Add("Idempotency-Key", key);
            return request;
        }

        private sealed record Region(HttpClient Http, int HttpPort, string Last, string UserName);

        /// <summary>A grid region with the API on and an account with the administrator template applied (the new scopes included, applied again after the upgrade).</summary>
        private async Task<Region> StartSimulator()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID admin = WebsiteAccountTests.RegisterLikeTheWebsite("Operations", last, Password, "operations-" + last + "@example.org", godLevel: 250);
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
                // Switched off so that the restart this test sends is the only thing that ends the process, and the audit shows the operation by name.
                api.Set("console_passthrough", false);
                Halcyon.Configuration.IConfig store = config.Configs["SharedStore"] ?? config.AddConfig("SharedStore");
                store.Set("connection", resp);
            }, TestGrid.UniqueRegionX());

            await m_simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await m_simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            await m_simulator.WaitForOutput("[ADMIN API]: Listening on", TimeSpan.FromSeconds(60));

            return new Region(new HttpClient { BaseAddress = new Uri("http://127.0.0.1:" + apiPort), Timeout = TimeSpan.FromSeconds(60) }, httpPort, last, "Operations " + last);
        }

        private async Task<string> Login(Region region)
        {
            using HttpResponseMessage login = await m_users.PostAsJsonAsync("/v1/auth/login", new { name = region.UserName, password = Password });
            string body = await login.Content.ReadAsStringAsync();
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK), body + "\n" + m_grid.UserServer.OutputTail() + "\n" + m_simulator.OutputTail());
            return JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();
        }

        /// <summary>A service token holding exactly these scopes, made by the administrator at the user server (it works at the region through the shared store).</summary>
        private async Task<string> ServiceToken(string adminToken, params string[] scopes)
        {
            using HttpRequestMessage request = With(HttpMethod.Post, "/v1/tokens", adminToken, new { label = "operations-test", scopes });
            using HttpResponseMessage made = await m_users.SendAsync(request);
            string body = await made.Content.ReadAsStringAsync();
            Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), body);
            return JsonDocument.Parse(body).RootElement.GetProperty("token").GetString();
        }

        private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> Call(HttpClient http, HttpMethod method, string path, string token, object json = null, string key = null)
        {
            using HttpRequestMessage request = With(method, path, token, json, key);
            HttpResponseMessage response = await http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), response);
        }

        [Test]
        public async Task AnAdministratorReadsTheProcessAlertsAndCountsDownARestartThatCanBeCancelled()
        {
            Region region = await StartSimulator();
            using HttpClient http = region.Http;

            // A grid region serves tokens, the console's group (off here: console_passthrough = false), and the typed operations of a region process.
            using (HttpResponseMessage capabilities = await http.GetAsync("/v1/capabilities"))
            {
                JsonElement groups = JsonDocument.Parse(await capabilities.Content.ReadAsStringAsync()).RootElement.GetProperty("groups");
                Assert.That(groups.EnumerateArray().Select(e => e.GetString()), Is.EquivalentTo(new[] { "tokens", "process", "running-regions", "jobs", "events", "diagnostics" }), m_simulator.OutputTail());
            }

            string admin = await Login(region);
            (HttpStatusCode consoleStatus, _, _) = await Call(http, HttpMethod.Post, "/v1/console/commands", admin, new { command = "help" });
            Assert.That(consoleStatus, Is.EqualTo(HttpStatusCode.NotFound), "the passthrough is off");

            // The process: its name, the one region it hosts, and what its exit codes mean.
            (HttpStatusCode processStatus, JsonElement process, _) = await Call(http, HttpMethod.Get, "/v1/process", admin);
            Assert.That(processStatus, Is.EqualTo(HttpStatusCode.OK), m_simulator.OutputTail());
            string name = process.GetProperty("name").GetString();
            Assert.That(name, Does.Match("^simulator-[A-Za-z0-9.-]+-" + region.HttpPort + "\\z"), "simulator, this host, its port: unique where two pods share a port");
            Assert.That(process.GetProperty("regions").GetArrayLength(), Is.EqualTo(1));
            Assert.That(process.GetProperty("exitCodes").GetProperty("restart").GetInt32(), Is.EqualTo(63));
            string runId = process.GetProperty("runId").GetString();

            // The running region, by id; an alert to it and to the process reaches no agent (none is logged in) and is audited without its text.
            string regionId = process.GetProperty("regions")[0].GetProperty("id").GetString();
            (_, JsonElement list, _) = await Call(http, HttpMethod.Get, "/v1/running-regions", admin);
            Assert.That(list.GetProperty("regions")[0].GetProperty("id").GetString(), Is.EqualTo(regionId));
            (HttpStatusCode agentsStatus, JsonElement agents, _) = await Call(http, HttpMethod.Get, "/v1/running-regions/" + regionId + "/agents", admin);
            Assert.That(agentsStatus, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(agents.GetProperty("agents").GetArrayLength(), Is.EqualTo(0));
            (HttpStatusCode alerted, JsonElement alert, _) = await Call(http, HttpMethod.Post, "/v1/process/alerts", admin, new { message = "OPERATIONS-ALERT-TEXT" });
            Assert.That(alerted, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(alert.GetProperty("delivered").GetInt32(), Is.EqualTo(0));
            await m_simulator.WaitForOutput("op announce.process target " + name + " outcome ok", TimeSpan.FromSeconds(10));
            Assert.That(m_simulator.Output(), Does.Not.Contain("OPERATIONS-ALERT-TEXT"), "the audit never carries the message");

            // A token without the scope gets the same 403, and what it asked for did not happen; a revoked token the same 401 as every route.
            string reader = await ServiceToken(admin, "diagnostics:read", "jobs:read");
            (HttpStatusCode denied, JsonElement deniedBody, _) = await Call(http, HttpMethod.Post, "/v1/process/restart", reader, new { confirm = name });
            Assert.That(denied, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(deniedBody.GetProperty("error").GetString(), Is.EqualTo("forbidden"));
            Assert.That(m_simulator.HasExited, Is.False, "a refused restart did not restart");

            // A wrong confirmation is refused and does nothing.
            string controller = await ServiceToken(admin, "process:control", "jobs:read");
            (HttpStatusCode missing, JsonElement missingBody, _) = await Call(http, HttpMethod.Post, "/v1/process/restart", controller, new { });
            Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(missingBody.GetProperty("expected").GetString(), Is.EqualTo(name));
            Assert.That((await Call(http, HttpMethod.Post, "/v1/process/restart", controller, new { confirm = "simulator-1" })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That((await Call(http, HttpMethod.Post, "/v1/process/restart", controller, new { confirm = name, runId = "deadbeef" })).Status, Is.EqualTo(HttpStatusCode.Conflict), "a stale run");

            // A countdown is a job; the same key gives the same job and runs nothing twice; the countdown can be cancelled and the process stays up.
            (HttpStatusCode accepted, JsonElement job, HttpResponseMessage first) = await Call(http, HttpMethod.Post, "/v1/process/restart", controller, new { confirm = name, runId, delaySeconds = 600 }, "operations-key-1");
            Assert.That(accepted, Is.EqualTo(HttpStatusCode.Accepted), m_simulator.OutputTail());
            string jobId = job.GetProperty("jobId").GetString();
            Assert.That(first.Headers.Location.ToString(), Is.EqualTo("/v1/jobs/" + jobId));
            (HttpStatusCode again, JsonElement againJob, HttpResponseMessage second) = await Call(http, HttpMethod.Post, "/v1/process/restart", controller, new { confirm = name, runId, delaySeconds = 600 }, "operations-key-1");
            Assert.That(again, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(againJob.GetProperty("jobId").GetString(), Is.EqualTo(jobId), "the same job: the retry ran nothing");
            Assert.That(second.Headers.GetValues("Idempotent-Replay"), Is.EqualTo(new[] { "true" }));
            (HttpStatusCode reused, JsonElement reusedBody, _) = await Call(http, HttpMethod.Post, "/v1/process/restart", controller, new { confirm = name, runId, delaySeconds = 300 }, "operations-key-1");
            Assert.That(reused, Is.EqualTo((HttpStatusCode)422));
            Assert.That(reusedBody.GetProperty("error").GetString(), Is.EqualTo("idempotency_key_reused"));

            (HttpStatusCode running, JsonElement state, _) = await Call(http, HttpMethod.Get, "/v1/jobs/" + jobId, controller);
            Assert.That(running, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(state.GetProperty("state").GetString(), Is.AnyOf("queued", "running"));
            Assert.That((await Call(http, HttpMethod.Delete, "/v1/jobs/" + jobId, reader)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "jobs:read alone cannot cancel a restart");
            Assert.That((await Call(http, HttpMethod.Delete, "/v1/process/restart", controller)).Status, Is.EqualTo(HttpStatusCode.OK));
            for (int i = 0; i < 50 && (await Call(http, HttpMethod.Get, "/v1/jobs/" + jobId, controller)).Body.GetProperty("state").GetString() != "cancelled"; i++)
                await Task.Delay(100);
            Assert.That((await Call(http, HttpMethod.Get, "/v1/jobs/" + jobId, controller)).Body.GetProperty("state").GetString(), Is.EqualTo("cancelled"));
            Assert.That(m_simulator.HasExited, Is.False, "a cancelled countdown did not restart");

            // Revoked: the next call is refused at once.
            (HttpStatusCode revoked, _, _) = await Call(m_users, HttpMethod.Post, "/v1/tokens/revoke-all?user=" + (await WhoAmI(admin)), admin);
            Assert.That(revoked, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Call(http, HttpMethod.Get, "/v1/process", admin)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await Call(http, HttpMethod.Get, "/v1/process", controller)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), "the service tokens it made end with it");

            Assert.That(m_simulator.Output(), Does.Not.Contain(admin).And.Not.Contain(Password));
        }

        private async Task<string> WhoAmI(string token)
        {
            (_, JsonElement body, _) = await Call(m_users, HttpMethod.Get, "/v1/auth/whoami", token);
            return body.GetProperty("userId").GetString();
        }

        [Test]
        public async Task ARestartEndsTheProcessWithExitCode63AndTheAnswerIsRecordedForARetry()
        {
            Region region = await StartSimulator();
            using HttpClient http = region.Http;
            string admin = await Login(region);
            string controller = await ServiceToken(admin, "process:control", "diagnostics:read");
            (_, JsonElement process, _) = await Call(http, HttpMethod.Get, "/v1/process", controller);
            string name = process.GetProperty("name").GetString();

            int recordedBefore = await IdempotencyRecords();

            (HttpStatusCode status, JsonElement body, _) = await Call(http, HttpMethod.Post, "/v1/process/restart", controller, new { confirm = name, runId = process.GetProperty("runId").GetString() }, "restart-now-key-1");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), m_simulator.OutputTail());
            Assert.That(body.GetProperty("exitCode").GetInt32(), Is.EqualTo(63));
            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, "the process did not stop: " + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(63), "an explicit restart request, not a crash: " + m_simulator.OutputTail());
            Assert.That(m_simulator.Output(), Does.Contain("op process.restart target " + name + " outcome ok"));

            // The answer is in the shared store: the same key on the process the supervisor starts would be answered with it, not run again.
            Assert.That(await IdempotencyRecords(), Is.EqualTo(recordedBefore + 1));
        }

        private async Task<int> IdempotencyRecords()
        {
            ExecResult keys = await m_valkey.ExecAsync(new[] { "valkey-cli", "--scan", "--pattern", "halcyon:adminidem:*" });
            return keys.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
        }

        /// <summary>Reads the data lines of a server-sent event stream until a line satisfies <paramref name="until"/> (or the time is up); everything read is kept.</summary>
        private static async Task<List<JsonElement>> ReadLog(HttpClient http, string path, string token, Func<JsonElement, bool> until, TimeSpan timeout, Func<Task> whileOpen = null)
        {
            using HttpRequestMessage request = With(HttpMethod.Get, path, token);
            using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using StreamReader reader = new StreamReader(await response.Content.ReadAsStreamAsync(), Encoding.UTF8);
            List<JsonElement> seen = new List<JsonElement>();
            using CancellationTokenSource limit = new CancellationTokenSource(timeout);
            bool acted = false;
            while (true)
            {
                string line = await reader.ReadLineAsync(limit.Token);
                Assert.That(line, Is.Not.Null, "the stream ended");
                if (!acted && whileOpen != null)
                {
                    acted = true;
                    await whileOpen();
                }
                if (!line.StartsWith("data: ", StringComparison.Ordinal))
                    continue;
                JsonElement entry = JsonDocument.Parse(line.Substring(6)).RootElement.Clone();
                if (!entry.TryGetProperty("text", out _))
                    continue;
                seen.Add(entry);
                if (until(entry))
                    return seen;
            }
        }

        [Test]
        public async Task TheRealProcessesStreamTheirLogCleanAndTheLevelIsSetThroughTheApi()
        {
            Region region = await StartSimulator();
            using HttpClient http = region.Http;
            string admin = await Login(region);
            string reader = await ServiceToken(admin, "diagnostics:read");
            string writer = await ServiceToken(admin, "diagnostics:write");
            string everything = await ServiceToken(admin, "diagnostics:read", "diagnostics:write", "announce:write", "jobs:read");

            // The scrollback is the process's real log, since it started: the region's creation is in it, as a log line and not as anything a command printed.
            List<JsonElement> scrollback = await ReadLog(http, "/v1/diagnostics/log", reader, e => e.GetProperty("text").GetString().Contains("[LOADREGIONS]: Creating Region"), TimeSpan.FromSeconds(30));
            Assert.That(scrollback.Select(e => e.GetProperty("level").GetString()), Has.All.Matches<string>(l => l == "DEBUG" || l == "INFO" || l == "WARN" || l == "ERROR" || l == "FATAL"));
            Assert.That(scrollback.Select(e => e.GetProperty("line").GetInt64()), Is.Ordered.Ascending);

            // The level: the writer sets it and the reader cannot; the next thing the process logs follows it.
            Assert.That((await Call(http, HttpMethod.Put, "/v1/diagnostics/log-level", reader, new { level = "DEBUG" })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            (HttpStatusCode refusedStatus, _, _) = await Call(http, HttpMethod.Put, "/v1/diagnostics/log-level", writer, new { level = "OFF" });
            Assert.That(refusedStatus, Is.EqualTo(HttpStatusCode.BadRequest), "the route does not silence the console");
            (HttpStatusCode setStatus, JsonElement set, _) = await Call(http, HttpMethod.Put, "/v1/diagnostics/log-level", writer, new { level = "INFO" });
            Assert.That(setStatus, Is.EqualTo(HttpStatusCode.OK), m_simulator.OutputTail());
            Assert.That(set.GetProperty("level").GetString(), Is.EqualTo("INFO"));
            await m_simulator.WaitForOutput("op diagnostics.log-level.info target log outcome ok", TimeSpan.FromSeconds(10));

            // A live line: an alert is audited at INFO, and the line reaches the stream while it is open, without the alert's text (and nothing is a command's output).
            List<JsonElement> live = await ReadLog(http, "/v1/diagnostics/log", reader, e => e.GetProperty("text").GetString().Contains("op announce.process"), TimeSpan.FromSeconds(30),
                async () => Assert.That((await Call(http, HttpMethod.Post, "/v1/process/alerts", everything, new { message = "DIAGNOSTICS-ALERT-TEXT" })).Status, Is.EqualTo(HttpStatusCode.OK)));

            // What it all carried, and what the answers carried: no token, no password, no alert text, and no capability path (the real process's startup logs the ones it registers: they must be cleaned).
            string seen = string.Join("\n", scrollback.Concat(live).Select(e => e.GetProperty("text").GetString()));
            Assert.That(seen, Does.Not.Contain(admin).And.Not.Contain(reader).And.Not.Contain(writer).And.Not.Contain(everything).And.Not.Contain(Password).And.Not.Contain("DIAGNOSTICS-ALERT-TEXT"));
            Assert.That(System.Text.RegularExpressions.Regex.Matches(seen, "/CAPS/(?!\\[redacted)\\S").Count, Is.EqualTo(0), "no capability path survives in the real log");

            // The user server, a process of its own, has the group and its own log (its own run, its own numbers).
            string usersReader = await ServiceToken(admin, "diagnostics:read");
            List<JsonElement> userLog = await ReadLog(m_users, "/v1/diagnostics/log", usersReader, e => e.GetProperty("line").GetInt64() >= 1, TimeSpan.FromSeconds(30));
            Assert.That(userLog, Is.Not.Empty);

            // A revoked token ends an open stream at its next heartbeat.
            using HttpRequestMessage open = With(HttpMethod.Get, "/v1/diagnostics/log", reader);
            using HttpResponseMessage stream = await http.SendAsync(open, HttpCompletionOption.ResponseHeadersRead);
            using StreamReader lines = new StreamReader(await stream.Content.ReadAsStreamAsync(), Encoding.UTF8);
            (HttpStatusCode revoked, _, _) = await Call(m_users, HttpMethod.Post, "/v1/tokens/revoke-all?user=" + (await WhoAmI(admin)), admin);
            Assert.That(revoked, Is.EqualTo(HttpStatusCode.OK));
            using CancellationTokenSource limit = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (await lines.ReadLineAsync(limit.Token) != null)
            {
            }
            Assert.That((await Call(http, HttpMethod.Get, "/v1/diagnostics/log", reader)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task AShutdownEndsTheProcessWithExitCode64()
        {
            Region region = await StartSimulator();
            using HttpClient http = region.Http;
            string admin = await Login(region);
            string controller = await ServiceToken(admin, "process:control", "diagnostics:read");
            (_, JsonElement process, _) = await Call(http, HttpMethod.Get, "/v1/process", controller);

            (HttpStatusCode status, JsonElement body, _) = await Call(http, HttpMethod.Post, "/v1/process/shutdown", controller, new { confirm = process.GetProperty("name").GetString() });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), m_simulator.OutputTail());
            Assert.That(body.GetProperty("exitCode").GetInt32(), Is.EqualTo(64));
            Assert.That(m_simulator.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, "the process did not stop: " + m_simulator.OutputTail());
            Assert.That(m_simulator.ExitCode, Is.EqualTo(64), m_simulator.OutputTail());
        }
    }
}

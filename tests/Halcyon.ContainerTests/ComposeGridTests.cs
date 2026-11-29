using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

[assembly: Category("Containers")]

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The Compose test grid (deploy/compose, ADR 0028): `docker compose up --wait` returns only when the whole grid
    /// is ready, both regions are in the grid database and answer their health endpoints, an account can be made on
    /// the user server's console and logs in, and a region stops in an orderly way on `docker compose stop`.
    /// One grid for the fixture; it is always taken down, with its volumes, and its logs go into the failure message.
    /// The grid is brought up with the `metrics` profile (Prometheus and Grafana, ADR 0038), and one test reads what the
    /// processes pushed to it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ComposeGridTests
    {
        // The most `up --wait` may take from a clean volume (it stores the default assets on the first start).
        private static readonly TimeSpan UpTimeLimit = TimeSpan.FromMinutes(15);

        // The grace period of the regions in compose.yaml; a region must be stopped well inside it.
        private static readonly TimeSpan StopTimeLimit = TimeSpan.FromSeconds(60);

        private string m_composeFile;
        private string m_project;

        [OneTimeSetUp]
        public void BringUpTheGrid()
        {
            m_composeFile = Path.Combine(RepositoryRoot(), "deploy", "compose", "compose.yaml");
            Assert.That(File.Exists(m_composeFile), Is.True, "Not found: " + m_composeFile);

            // A name that cannot collide with a developer's grid; the ports it publishes can, which the message says.
            m_project = "halcyon-ct-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            // This is the grid as `docker compose up` starts it: no seed world (HALCYON_SEED is what `mise run grid:up` sets).
            Environment.SetEnvironmentVariable("HALCYON_SEED", null);
            Environment.SetEnvironmentVariable("HALCYON_SEED_DIR", null);

            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull");
            Assert.That(up.ExitCode, Is.EqualTo(0),
                "docker compose up --wait failed (are ports 8000, 8002, 8004, 9000 and 9001 free on 127.0.0.1, and are the images built with `mise run images:build`?)\n"
                + up.Output + "\n" + Logs());
        }

        [OneTimeTearDown]
        public void TakeDownTheGrid()
        {
            if (m_project == null)
                return;

            // Whatever happened, and with the volumes: a test grid leaves nothing behind.
            Compose(TimeSpan.FromMinutes(3), "down", "--volumes", "--remove-orphans");
        }

        [Test, Order(1)]
        public void EveryServiceIsHealthy()
        {
            Dictionary<string, JsonElement> services = Services();

            foreach (string name in new[] { "mysql", "whip", "valkey", "userserver", "gridserver", "messagingserver", "aperture", "inventoryserver", "offlinemessages", "gridpages", "region-a", "region-b", "prometheus", "grafana" }.Concat(MapLab.Services))
            {
                Assert.That(services.ContainsKey(name), Is.True, name + " is not running.\n" + Logs());
                Assert.That(services[name].GetProperty("Health").GetString(), Is.EqualTo("healthy"), name + "\n" + Logs(name));
            }

            // The one-shot steps ran to the end.
            foreach (string name in new[] { "db-init-core", "db-init-rdb" })
            {
                Assert.That(services[name].GetProperty("State").GetString(), Is.EqualTo("exited"), name);
                Assert.That(services[name].GetProperty("ExitCode").GetInt32(), Is.EqualTo(0), name + "\n" + Logs(name));
            }
        }

        [Test, Order(2)]
        public void BothRegionsAreInTheGridDatabase()
        {
            string rows = Mysql("halcyon", "SELECT regionName, locX, locY, serverPort FROM regions ORDER BY locX");

            Assert.That(rows, Does.Contain("Test Region A").And.Contain("Test Region B"), rows + "\n" + Logs());

            // The map lab's regions (handoff brief 107) are regions of the grid like the two test regions: each is registered, at the cell of its row in deploy/compose/maplab/README.md.
            Assert.That(int.Parse(Mysql("halcyon", "SELECT COUNT(*) FROM regions WHERE regionName LIKE 'Map Lab %'").Trim()), Is.EqualTo(MapLab.Numbers.Length), rows + "\n" + Logs());
        }

        [Test, Order(2)]
        public void AGridStartedWithoutTheSeedHasNoObjectsAndNoSeedWasTried()
        {
            Assert.That(Mysql("halcyon_rdb", "SELECT COUNT(*) FROM prims").Trim(), Is.EqualTo("0"), "a grid started without HALCYON_SEED has a seeded world");
            Assert.That(Logs("region-a") + Logs("region-b") + string.Concat(MapLab.Services.Select(s => Logs(s))), Does.Not.Contain("[SEED]"), "a region tried to seed with no seed_oar set");
        }

        [Test, Order(3)]
        public async Task EachRegionAnswersItsThreeHealthEndpointsHealthy()
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                foreach (int port in new[] { 9000, 9001 })
                {
                    foreach (string probe in new[] { "live", "startup", "ready" })
                    {
                        using (HttpResponseMessage response = await client.GetAsync("http://127.0.0.1:" + port + "/health/" + probe))
                        {
                            Assert.That((int)response.StatusCode, Is.EqualTo(200), port + " " + probe);
                            Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("{\"status\":\"Healthy\"}"), port + " " + probe);
                        }
                    }
                }

                // The grid servers and Aperture answer on the ports the compose file publishes.
                foreach (int port in new[] { 8002, 8000 })
                {
                    string body = await client.GetStringAsync("http://127.0.0.1:" + port + "/health/ready");
                    Assert.That(body, Is.EqualTo("{\"status\":\"Healthy\"}"), port.ToString());
                }

                // The inventory service's health endpoints are on its internal port, which is not published (the
                // control routes carry the token); the viewer port is, and answers a capability nobody holds with 404.
                using (HttpResponseMessage unknown = await client.PostAsync(
                    "http://127.0.0.1:8004/CAPS/INV/" + Guid.NewGuid() + "/FetchInventory2",
                    new StringContent("<llsd><map/></llsd>", Encoding.UTF8, "application/llsd+xml")))
                    Assert.That((int)unknown.StatusCode, Is.EqualTo(404), "The inventory service's viewer port 8004 is not published.");

                ProcessResult internalHealth = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("inventoryserver"),
                    "dotnet", "/app/Halcyon.InventoryServer.dll", "--health-check");
                Assert.That(internalHealth.ExitCode, Is.EqualTo(0), "The inventory service's own probe failed.\n" + Logs("inventoryserver"));

                // The offline message service is internal: its one port (8008) is not published, so its own probe is the way in.
                ProcessResult offlineHealth = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("offlinemessages"),
                    "dotnet", "/app/Halcyon.OfflineMessages.dll", "--health-check");
                Assert.That(offlineHealth.ExitCode, Is.EqualTo(0), "The offline message service's own probe failed.\n" + Logs("offlinemessages"));
            }
        }

        [Test, Order(6)]
        public void TheOfflineMessageServiceIsNotPublishedAndAnswersItsStatusToTheGridsTokenAndToNoOneElse()
        {
            string ports = Run(TimeSpan.FromSeconds(30), "docker", "port", ContainerOf("net")).Output;
            Assert.That(ports, Does.Not.Contain("8008"), "The offline message service's port is internal and must not be published.\n" + ports);

            // From inside the grid's network namespace, as a region reaches it: curl, pinned by digest (curl 8.23.0, 2026-10-28).
            string[] curl =
            {
                "run", "--rm", "--network", "container:" + ContainerOf("net"),
                "curlimages/curl@sha256:3fb7e13e5d179a845c97d78204f3f1064d1907037f26a3ebf91710571151fd93", "-s", "-m", "20", "-w", "\n%{http_code}",
            };
            string url = "http://127.0.0.1:8008/offline/v1/status";

            ProcessResult good = Run(TimeSpan.FromMinutes(3), "docker", curl.Concat(new[] { "-H", "Authorization: Bearer halcyon-test-offline-token", url }).ToArray());
            Assert.That(good.Output.Trim(), Does.EndWith("200"), good.Output + "\n" + Logs("offlinemessages"));
            Assert.That(good.Output, Does.Contain("\"service\":\"offline-messages\""));

            ProcessResult none = Run(TimeSpan.FromMinutes(1), "docker", curl.Concat(new[] { url }).ToArray());
            Assert.That(none.Output.Trim(), Does.EndWith("401"), none.Output);

            ProcessResult wrong = Run(TimeSpan.FromMinutes(1), "docker", curl.Concat(new[] { "-H", "Authorization: Bearer not-the-grids-token-at-all", url }).ToArray());
            Assert.That(wrong.Output.Trim(), Does.EndWith("401"), wrong.Output);
        }

        [Test, Order(7)]
        public async Task TheGridPagesArePublishedGetGridInfoPointsAtThemAndTheStatusSeesAServiceStop()
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
            {
                // get_grid_info, as a viewer asks the login URL for it: the five page addresses are there, from [GridPages] public_url.
                string gridInfo = await client.GetStringAsync("http://127.0.0.1:8002/get_grid_info");
                System.Xml.Linq.XDocument document = System.Xml.Linq.XDocument.Parse(gridInfo);
                Dictionary<string, string> keys = document.Root.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value);
                TestContext.Out.WriteLine("get_grid_info: " + gridInfo);

                foreach ((string key, string path) in new[] { ("welcome", "splash"), ("about", "about"), ("help", "help"), ("tos", "terms"), ("gridstatus", "status") })
                {
                    Assert.That(keys.ContainsKey(key), Is.True, key + " is not in get_grid_info\n" + gridInfo);
                    Assert.That(keys[key], Is.EqualTo("http://127.0.0.1:8009/" + path), key);

                    using (HttpResponseMessage page = await client.GetAsync(keys[key]))
                    {
                        Assert.That((int)page.StatusCode, Is.EqualTo(200), key + " " + keys[key] + "\n" + Logs("gridpages"));
                        Assert.That(page.Content.Headers.ContentType.MediaType, Is.EqualTo("text/html"), key);
                        Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain("<h1>").Or.Contain("<html"), key);
                    }
                }

                // The test grid's about page is the file in the mounted content folder; the others are the built-in pages.
                Assert.That(await client.GetStringAsync("http://127.0.0.1:8009/about"), Does.Contain("deploy/compose/config/gridpages/pages/about.html"));
                Assert.That(await client.GetStringAsync("http://127.0.0.1:8009/splash"), Does.Contain("Halcyon Test Grid"));
                Assert.That(keys.GetValueOrDefault("gridname"), Is.EqualTo("Halcyon Test Grid"), gridInfo);
                Assert.That(keys.GetValueOrDefault("gridnick"), Is.EqualTo("halcyon-test"), gridInfo);
                Assert.That(await client.GetStringAsync("http://127.0.0.1:8009/destinations"), Does.Contain("Test Region A").And.Contain("secondlife://Test%20Region%20A/128/128/25"));

                // The status sees every service of the grid up ...
                string up = await client.GetStringAsync("http://127.0.0.1:8009/status");
                Assert.That(up, Does.Contain("<strong class=\"up\">up</strong>"), up + "\n" + Logs("gridpages"));
                // The number of services the status lists is the number gridpages.toml names (the core services, the two test regions and the map lab's regions): read from the file, never a literal that goes stale.
                string statusFile = File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "compose", "config", "gridpages", "gridpages.toml"));
                int listed = System.Text.RegularExpressions.Regex.Matches(statusFile, "(?m)^\\s*\"[A-Za-z0-9-]+=http://[^\"]+/health/ready\",?\\s*$").Count;
                Assert.That(listed, Is.GreaterThanOrEqualTo(6 + 2 + MapLab.Numbers.Length), "gridpages.toml lists the six core services, the two test regions and every lab region");
                Assert.That(System.Text.RegularExpressions.Regex.Matches(up, "<tr><td>[^<]+</td><td class=\"up\">up</td></tr>").Count, Is.EqualTo(listed), "every service gridpages.toml lists is listed, up");
                Assert.That(up, Does.Match("Registered regions: ([2-9]|\\d\\d+) "), "at least the two test regions are registered");

                // ... and, with one stopped, "degraded" within the status cache (10 s) and a margin.
                Assert.That(Compose(TimeSpan.FromMinutes(2), "stop", "--timeout", "30", "offlinemessages").ExitCode, Is.EqualTo(0));
                string seen = null;
                DateTime deadline = DateTime.UtcNow.AddSeconds(30);
                while (DateTime.UtcNow < deadline)
                {
                    seen = await client.GetStringAsync("http://127.0.0.1:8009/status");
                    if (seen.Contains("<strong class=\"degraded\">degraded</strong>"))
                        break;
                    await Task.Delay(1000);
                }

                TestContext.Out.WriteLine("status with the offline message service stopped: " + seen);
                Assert.That(seen, Does.Contain("<strong class=\"degraded\">degraded</strong>").And.Contain("<tr><td>offline-messages</td><td class=\"down\">down</td></tr>"), Logs("gridpages"));

                // The pages' own health does not care: they are ready while a service they poll is down (AGENTS.md rule 10).
                Assert.That(await client.GetStringAsync("http://127.0.0.1:8009/health/ready"), Is.EqualTo("{\"status\":\"Healthy\"}"));

                // Back up again, and the status follows.
                Assert.That(Compose(TimeSpan.FromMinutes(2), "up", "-d", "--wait", "offlinemessages").ExitCode, Is.EqualTo(0), Logs("offlinemessages"));
                deadline = DateTime.UtcNow.AddSeconds(40);
                while (DateTime.UtcNow < deadline)
                {
                    seen = await client.GetStringAsync("http://127.0.0.1:8009/status");
                    if (seen.Contains("<strong class=\"up\">up</strong>"))
                        break;
                    await Task.Delay(1000);
                }

                Assert.That(seen, Does.Contain("<strong class=\"up\">up</strong>"), Logs("gridpages"));
            }
        }

        [Test, Order(4)]
        public async Task AnAccountMadeOnTheUserServerConsoleIsFoundAndCanLogIn()
        {
            if (OperatingSystem.IsWindows())
                Assert.Ignore("Attaching to the console needs a pseudo-terminal (script(1)).");

            // `docker attach` needs a terminal on its side; script gives it one. Ctrl-P Ctrl-Q would detach; the
            // command is given and the attach is ended by the time limit.
            string container = ContainerOf("userserver");
            ProcessResult attach = Run(TimeSpan.FromSeconds(12), "script",
                new[] { "-qefc", "docker attach --sig-proxy=false " + container, "/dev/null" },
                "create user Container Tester testpassword 1000 1000 tester@example.com\n", TimeSpan.FromSeconds(8));

            string found = Mysql("halcyon", "SELECT username, lastname FROM users WHERE username = 'Container' AND lastname = 'Tester'");
            Assert.That(found, Does.Contain("Container").And.Contain("Tester"), "The user was not created.\n" + attach.Output + "\n" + Logs("userserver"));

            // The login a viewer makes: XML-RPC to the user server, the password as $1$ and its MD5.
            string hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("testpassword"))).ToLowerInvariant();
            string request = "<?xml version=\"1.0\"?><methodCall><methodName>login_to_simulator</methodName><params><param><value><struct>"
                + Member("first", "Container") + Member("last", "Tester") + Member("passwd", "$1$" + hash) + Member("start", "last")
                + Member("channel", "containertest") + Member("version", "1") + Member("platform", "Lin") + Member("mac", "00:00:00:00:00:00")
                + Member("id0", "0") + Member("agree_to_tos", "true") + Member("read_critical", "true")
                + "</struct></value></param></params></methodCall>";

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) })
            using (HttpResponseMessage response = await client.PostAsync("http://127.0.0.1:8002/", new StringContent(request, Encoding.UTF8, "text/xml")))
            {
                string body = await response.Content.ReadAsStringAsync();
                Assert.That(Regex.IsMatch(body, @"<name>login</name>\s*<value>\s*<string>true</string>"), Is.True, "The login was refused.\n" + body + "\n" + Logs());
                Assert.That(Regex.IsMatch(body, @"<name>sim_port</name>\s*<value>\s*<i4>900[01]</i4>"), Is.True, "Not sent to one of the regions.\n" + body);

                // The region's seed capability offers the inventory capabilities on the service, at the address a viewer on
                // this host reaches (the published viewer port), and AISv3 answers there with the account's inventory.
                Match seed = Regex.Match(body, @"<name>seed_capability</name>\s*<value>\s*<string>([^<]+)</string>");
                Assert.That(seed.Success, Is.True, "No seed capability in the login answer.\n" + body);
                using (HttpResponseMessage caps = await client.PostAsync(seed.Groups[1].Value, new StringContent(
                    "<llsd><array><string>InventoryAPIv3</string><string>FetchInventoryDescendents2</string></array></llsd>", Encoding.UTF8, "application/llsd+xml")))
                {
                    string capsBody = await caps.Content.ReadAsStringAsync();
                    Match ais = Regex.Match(capsBody, @"<key>InventoryAPIv3</key>\s*<string>(http://127\.0\.0\.1:8004/CAPS/INV/[0-9a-f-]+/InventoryAPIv3)</string>");
                    Assert.That(ais.Success, Is.True, "The seed does not offer InventoryAPIv3 on the inventory service.\n" + capsBody + "\n" + Logs());

                    using (HttpResponseMessage root = await client.GetAsync(ais.Groups[1].Value + "/category/root"))
                    {
                        string rootBody = await root.Content.ReadAsStringAsync();
                        Assert.That((int)root.StatusCode, Is.EqualTo(200), "AISv3 did not answer from the host.\n" + rootBody + "\n" + Logs("inventoryserver"));
                        Assert.That(rootBody, Does.Contain("category_id"), rootBody);
                    }
                }
            }
        }

        [Test, Order(5)]
        public async Task TheGridComesWithTheTestAccountAtItsFixedUuid()
        {
            // Made by the user server's start-up command file (`ensure user`), with no console and no `create user`.
            string id = Mysql("halcyon", "SELECT UUID FROM users WHERE username = 'Test' AND lastname = 'User'").Trim();
            Assert.That(id, Is.EqualTo("5d8a2c10-0000-4000-8000-000000ac0001"), Logs("userserver"));

            // Brief 59: Test Friend beside it, the two are friends and in one group, and each has a Test Kit.
            string friendId = Mysql("halcyon", "SELECT UUID FROM users WHERE username = 'Test' AND lastname = 'Friend'").Trim();
            Assert.That(friendId, Is.EqualTo("5d8a2c10-0000-4000-8000-000000ac0002"), Logs("userserver"));
            Assert.That(Mysql("halcyon", "SELECT COUNT(*) FROM userfriends WHERE ownerID IN ('" + id + "', '" + friendId + "') AND friendID IN ('" + id + "', '" + friendId + "')").Trim(), Is.EqualTo("2"), Logs("userserver"));
            Assert.That(Mysql("halcyon", "SELECT COUNT(*) FROM osgroupmembership m JOIN osgroup g ON g.GroupID = m.GroupID WHERE g.Name = 'Halcyon Testers' AND m.AgentID IN ('" + id + "', '" + friendId + "')").Trim(), Is.EqualTo("2"), Logs("userserver"));
            foreach (string account in new[] { id, friendId })
                Assert.That(Mysql("halcyon", "SELECT COUNT(*) FROM inventoryitems WHERE avatarID = '" + account + "' AND inventoryName LIKE 'Small item%'").Trim(), Is.EqualTo("200"), Logs("userserver"));

            string hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("password"))).ToLowerInvariant();
            string request = "<?xml version=\"1.0\"?><methodCall><methodName>login_to_simulator</methodName><params><param><value><struct>"
                + Member("first", "Test") + Member("last", "User") + Member("passwd", "$1$" + hash) + Member("start", "last")
                + Member("channel", "containertest") + Member("version", "1") + Member("platform", "Lin") + Member("mac", "00:00:00:00:00:00")
                + Member("id0", "0") + Member("agree_to_tos", "true") + Member("read_critical", "true")
                + "</struct></value></param></params></methodCall>";

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) })
            using (HttpResponseMessage response = await client.PostAsync("http://127.0.0.1:8002/", new StringContent(request, Encoding.UTF8, "text/xml")))
            {
                string body = await response.Content.ReadAsStringAsync();
                Assert.That(Regex.IsMatch(body, @"<name>login</name>\s*<value>\s*<string>true</string>"), Is.True, "The test account's login was refused.\n" + body + "\n" + Logs("userserver"));
            }
        }

        /// <summary>
        /// Brief 45 stage C: what the processes push over OTLP reaches Prometheus, which holds it by service and region.
        /// Runs after the logins above and before a region is stopped. The wait is the export interval (15 s) and a margin.
        /// </summary>
        [Test, Order(8)]
        public async Task TheMetricsOfTheRegionsTheLoginsAndTheHttpServersReachPrometheus()
        {
            string prometheus = "http://127.0.0.1:" + (Environment.GetEnvironmentVariable("HALCYON_PROMETHEUS_PORT") ?? "9090");
            TimeSpan wait = TimeSpan.FromSeconds(15 + 60);

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
            {
                // Both regions have frame-duration series, one per region (halcyon.region.name is an attribute of the data point).
                string[] regionsWanted = { "Test Region A", "Test Region B" };
                // A successful login counted by the user server (the logins of the tests above).
                const string loginQuery = "halcyon_login_attempts_total{job=\"halcyon-userserver\",halcyon_outcome=\"success\"}";
                // Request durations from the simulator (the older HTTP server), Aperture and the inventory service (ASP.NET Core).
                string[] servicesWanted = { "halcyon-region", "halcyon-aperture", "halcyon-inventory" };

                List<string> missing = new List<string>();
                string seen = string.Empty;
                DateTime deadline = DateTime.UtcNow + wait;
                do
                {
                    missing.Clear();

                    IReadOnlyList<JsonElement> frames = await Query(client, prometheus, "halcyon_region_frame_duration_seconds_count");
                    HashSet<string> regions = new HashSet<string>(frames
                        .Where(r => r.GetProperty("metric").TryGetProperty("halcyon_region_name", out _))
                        .Select(r => r.GetProperty("metric").GetProperty("halcyon_region_name").GetString()));
                    foreach (string region in regionsWanted.Where(w => !regions.Contains(w)))
                        missing.Add("halcyon_region_frame_duration_seconds_count for \"" + region + "\"");

                    IReadOnlyList<JsonElement> logins = await Query(client, prometheus, loginQuery);
                    if (!logins.Any(r => double.Parse(r.GetProperty("value")[1].GetString(), System.Globalization.CultureInfo.InvariantCulture) >= 1))
                        missing.Add(loginQuery + " >= 1");

                    IReadOnlyList<JsonElement> requests = await Query(client, prometheus, "http_server_request_duration_seconds_count");
                    HashSet<string> jobs = new HashSet<string>(requests
                        .Where(r => r.GetProperty("metric").TryGetProperty("job", out _))
                        .Select(r => r.GetProperty("metric").GetProperty("job").GetString()));
                    foreach (string service in servicesWanted.Where(w => !jobs.Contains(w)))
                        missing.Add("http_server_request_duration_seconds_count for job \"" + service + "\"");

                    seen = "regions: " + string.Join(", ", regions) + "; http jobs: " + string.Join(", ", jobs) + "; successful login series: " + logins.Count;
                    if (missing.Count == 0)
                        break;

                    await Task.Delay(3000);
                }
                while (DateTime.UtcNow < deadline);

                TestContext.Out.WriteLine("Prometheus had: " + seen);
                Assert.That(missing, Is.Empty,
                    "Not in Prometheus within " + wait.TotalSeconds + " s: " + string.Join("; ", missing) + "\nPrometheus had: " + seen
                    + "\n" + Logs("prometheus") + "\n" + Logs("userserver"));
            }
        }

        /// <summary>The result vector of an instant query against Prometheus's HTTP API.</summary>
        private static async Task<IReadOnlyList<JsonElement>> Query(HttpClient client, string prometheus, string expression)
        {
            string body = await client.GetStringAsync(prometheus + "/api/v1/query?query=" + Uri.EscapeDataString(expression));
            JsonElement root = JsonDocument.Parse(body).RootElement;
            Assert.That(root.GetProperty("status").GetString(), Is.EqualTo("success"), body);
            return root.GetProperty("data").GetProperty("result").EnumerateArray().Select(e => e.Clone()).ToList();
        }

        [Test, Order(9)]
        public void ARegionStopsInAnOrderlyWayWithinItsGracePeriod()
        {
            string container = ContainerOf("region-a");

            Stopwatch stopwatch = Stopwatch.StartNew();
            ProcessResult stop = Compose(TimeSpan.FromMinutes(2), "stop", "--timeout", ((int)StopTimeLimit.TotalSeconds).ToString(), "region-a");
            stopwatch.Stop();

            Assert.That(stop.ExitCode, Is.EqualTo(0), stop.Output);
            ProcessResult inspect = Run(TimeSpan.FromSeconds(30), "docker", "inspect", "--format", "{{.State.ExitCode}} {{.State.Status}}", container);
            Assert.That(inspect.Output.Trim(), Is.EqualTo("0 exited"), "region-a did not exit 0 on SIGTERM.\n" + Logs("region-a"));
            Assert.That(stopwatch.Elapsed, Is.LessThan(StopTimeLimit), "region-a took as long as its grace period to stop.");
            TestContext.Out.WriteLine("region-a stopped in {0:0.0} s", stopwatch.Elapsed.TotalSeconds);

            Assert.That(Logs("region-a"), Does.Contain("SIGTERM received").And.Contain("Shutdown processing on main thread complete"));
        }

        #region Docker

        private static string Member(string name, string value)
        {
            return "<member><name>" + name + "</name><value><string>" + System.Security.SecurityElement.Escape(value) + "</string></value></member>";
        }

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            // The metrics profile is on for every command, so that `ps`, `logs` and `down` see Prometheus and Grafana too.
            List<string> all = new List<string> { "compose", "-p", m_project, "-f", m_composeFile, "--profile", "metrics" };
            all.AddRange(arguments);
            return Run(limit, "docker", all.ToArray());
        }

        private string Logs(string service = null)
        {
            ProcessResult logs = service == null
                ? Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "200")
                : Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "400", service);
            // The user server's console writes cursor control; keep the message readable.
            return Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        private string ContainerOf(string service)
        {
            return Compose(TimeSpan.FromSeconds(30), "ps", "-q", service).Output.Trim();
        }

        private Dictionary<string, JsonElement> Services()
        {
            ProcessResult ps = Compose(TimeSpan.FromSeconds(30), "ps", "-a", "--format", "json");
            Dictionary<string, JsonElement> services = new Dictionary<string, JsonElement>();

            // One JSON array, or one object per line, depending on the Compose version.
            foreach (string line in ps.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                JsonElement element = JsonDocument.Parse(line).RootElement.Clone();
                IEnumerable<JsonElement> items = element.ValueKind == JsonValueKind.Array ? element.EnumerateArray() : new[] { element };
                foreach (JsonElement item in items)
                    services[item.GetProperty("Service").GetString()] = item;
            }

            return services;
        }

        /// <summary>Runs a statement as root in the grid's MySQL and returns its rows, tab separated.</summary>
        private string Mysql(string database, string sql)
        {
            ProcessResult result = Compose(TimeSpan.FromSeconds(60), "exec", "-T", "-e", "MYSQL_PWD=halcyon-test-root", "mysql",
                "mysql", "-uroot", "-N", database, "-e", sql);
            Assert.That(result.ExitCode, Is.EqualTo(0), "mysql: " + result.Output);
            return result.Output;
        }

        #endregion
    }
}

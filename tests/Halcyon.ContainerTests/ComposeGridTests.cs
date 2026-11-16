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

[assembly: Category("Containers")]

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The Compose test grid (deploy/compose, ADR 0028): `docker compose up --wait` returns only when the whole grid
    /// is ready, both regions are in the grid database and answer their health endpoints, an account can be made on
    /// the user server's console and logs in, and a region stops in an orderly way on `docker compose stop`.
    /// One grid for the fixture; it is always taken down, with its volumes, and its logs go into the failure message.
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
        private bool m_up;

        [OneTimeSetUp]
        public void BringUpTheGrid()
        {
            m_composeFile = Path.Combine(RepositoryRoot(), "deploy", "compose", "compose.yaml");
            Assert.That(File.Exists(m_composeFile), Is.True, "Not found: " + m_composeFile);

            // A name that cannot collide with a developer's grid; the ports it publishes can, which the message says.
            m_project = "halcyon-ct-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull");
            m_up = true; // so that TearDown takes down whatever did start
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

            foreach (string name in new[] { "mysql", "whip", "userserver", "gridserver", "messagingserver", "aperture", "inventoryserver", "region-a", "region-b" })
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

        private sealed class ProcessResult
        {
            public int ExitCode;
            public string Output;
        }

        private static string Member(string name, string value)
        {
            return "<member><name>" + name + "</name><value><string>" + System.Security.SecurityElement.Escape(value) + "</string></value></member>";
        }

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            List<string> all = new List<string> { "compose", "-p", m_project, "-f", m_composeFile };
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

        private static ProcessResult Run(TimeSpan limit, string file, params string[] arguments)
        {
            return Run(limit, file, arguments, null, TimeSpan.Zero);
        }

        private static ProcessResult Run(TimeSpan limit, string file, string[] arguments, string stdin, TimeSpan keepStdinOpenFor)
        {
            ProcessStartInfo start = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdin != null,
                UseShellExecute = false,
            };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);

            StringBuilder output = new StringBuilder();
            using (Process process = new Process { StartInfo = start })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                if (stdin != null)
                {
                    process.StandardInput.Write(stdin);
                    process.StandardInput.Flush();
                    // Kept open for a while: closing it at once would end the attach before the console answers.
                    System.Threading.Thread.Sleep(keepStdinOpenFor);
                    try { process.StandardInput.Close(); } catch (IOException) { }
                }

                if (!process.WaitForExit((int)limit.TotalMilliseconds))
                {
                    try { process.Kill(true); } catch (InvalidOperationException) { }
                    process.WaitForExit(5000);
                    lock (output) output.AppendLine("[stopped after " + limit + "]");
                    return new ProcessResult { ExitCode = -1, Output = output.ToString() };
                }

                process.WaitForExit();
                return new ProcessResult { ExitCode = process.ExitCode, Output = output.ToString() };
            }
        }

        private static string RepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Halcyon.slnx not found above " + AppContext.BaseDirectory);
            return directory.FullName;
        }

        #endregion
    }
}

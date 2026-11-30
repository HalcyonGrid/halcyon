using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The developer grid (deploy/compose/compose.dev.yaml, ADR 0028, docs/developing.md): the Compose grid run from the build
    /// output in artifacts/bin. `up --wait` returns when every service is healthy, the test account can log in, and a changed
    /// build output restarts exactly the services built from it: one grid server's output restarts that service only, the
    /// simulator's output restarts the watched regions (all but the map lab's two that are taken down).
    ///
    /// It needs `mise run build` first (the build output is what runs; no image is built), the host ports of the grid free,
    /// and no developer grid running. Its run directory is a temporary one, run/halcyon-dt-<id> (HALCYON_DEV_RUN), so a developer's run/<service> is untouched.
    /// "Touching" an output file, as a build does, restarts the grid of anyone else watching that output.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class DeveloperGridTests
    {
        private static readonly TimeSpan UpTimeLimit = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan RestartTimeLimit = TimeSpan.FromMinutes(3);

        // curl, for the login when the host cannot reach the containers' network (Docker Desktop without host networking).
        // Pinned by digest; curl 8.23.0, 2026-10-28.
        private const string CurlImage = "curlimages/curl@sha256:3fb7e13e5d179a845c97d78204f3f1064d1907037f26a3ebf91710571151fd93";

        // Every Halcyon service: the grid's own, the two test regions and the map lab's regions (handoff brief 107).
        private static readonly string[] HalcyonServices =
            new[] { "userserver", "gridserver", "messagingserver", "aperture", "inventoryserver", "offlinemessages", "gridpages" }.Concat(MapLab.AllRegionServices).ToArray();

        private string m_project;
        private int m_portShift;
        private string m_composeDirectory;
        private string m_runDirectory;
        private bool m_up;
        private Process m_watch;
        private readonly StringBuilder m_watchOutput = new StringBuilder();
        private readonly Dictionary<string, string> m_savedEnvironment = new Dictionary<string, string>();

        [OneTimeSetUp]
        public void BringUpTheGrid()
        {
            string root = RepositoryRoot();
            // To run beside another grid that holds the default ports, point HALCYON_DEV_TEST_COMPOSE_DIR at a copy of deploy/compose
            // whose ports are moved, and say by how much in HALCYON_DEV_TEST_PORT_SHIFT. Not needed otherwise.
            m_composeDirectory = Environment.GetEnvironmentVariable("HALCYON_DEV_TEST_COMPOSE_DIR") ?? Path.Combine(root, "deploy", "compose");
            m_portShift = int.Parse(Environment.GetEnvironmentVariable("HALCYON_DEV_TEST_PORT_SHIFT") ?? "0");
            m_project = "halcyon-dt-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            // Under the repository (run/ is ignored by git): Docker Desktop shares the home directory with its VM, not /tmp.
            m_runDirectory = Path.Combine(root, "run", m_project);

            foreach (string output in new[]
            {
                "Halcyon/debug/Halcyon.dll", "Halcyon.UserServer/debug/Halcyon.UserServer.dll", "Halcyon.GridServer/debug/Halcyon.GridServer.dll",
                "Halcyon.MessagingServer/debug/Halcyon.MessagingServer.dll", "Halcyon.InventoryServer/debug/Halcyon.InventoryServer.dll", "Halcyon.OfflineMessages/debug/Halcyon.OfflineMessages.dll", "Halcyon.GridPages/debug/Halcyon.GridPages.dll",
                "Halcyon.Aperture/debug/aperture.dll", "Halcyon.Database/debug/hc-database.dll",
            })
            {
                Assert.That(File.Exists(Path.Combine(root, "artifacts", "bin", output.Replace('/', Path.DirectorySeparatorChar))), Is.True,
                    "The developer grid runs the build output: run `mise run build` first (missing artifacts/bin/" + output + ").");
            }

            // The containers write to <run directory>/<service>/var as the developer; made here, as `mise run grid:dev` does.
            foreach (string service in HalcyonServices)
                Directory.CreateDirectory(Path.Combine(m_runDirectory, service, "var"));
            SetEnvironment("HALCYON_DEV_RUN", m_runDirectory);
            if (!OperatingSystem.IsWindows())
            {
                SetEnvironment("HALCYON_DEV_UID", Run(TimeSpan.FromSeconds(10), "id", "-u").Output.Trim());
                SetEnvironment("HALCYON_DEV_GID", Run(TimeSpan.FromSeconds(10), "id", "-g").Output.Trim());
            }

            Stopwatch stopwatch = Stopwatch.StartNew();
            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull");
            m_up = true; // so that TearDown takes down whatever did start
            TestContext.Progress.WriteLine("developer grid: up --wait took {0:0.0} s from empty volumes", stopwatch.Elapsed.TotalSeconds);
            Assert.That(up.ExitCode, Is.EqualTo(0),
                "docker compose up --wait failed (is another grid or developer grid using the ports, and is Docker's host networking available?)\n"
                + up.Output + "\n" + Logs());
        }

        [OneTimeTearDown]
        public void TakeDownTheGrid()
        {
            if (m_watch != null && !m_watch.HasExited)
            {
                try { m_watch.Kill(true); } catch (InvalidOperationException) { }
            }

            if (m_up)
                Compose(TimeSpan.FromMinutes(3), "down", "--volumes", "--remove-orphans");

            foreach (KeyValuePair<string, string> saved in m_savedEnvironment)
                Environment.SetEnvironmentVariable(saved.Key, saved.Value);

            if (m_runDirectory != null && Directory.Exists(m_runDirectory))
            {
                try { Directory.Delete(m_runDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        [Test, Order(1)]
        public void EveryServiceIsHealthyFromTheBuildOutput()
        {
            foreach (string name in new[] { "mysql", "whip" }.Concat(HalcyonServices))
                Assert.That(Health(name), Is.EqualTo("healthy"), name + "\n" + Logs(name));

            string rows = Mysql("SELECT regionName, locX, locY FROM regions ORDER BY locX");
            Assert.That(rows, Does.Contain("Test Region A").And.Contain("Test Region B"), rows + "\n" + Logs());
        }

        [Test, Order(2)]
        public async Task TheTestAccountLogsInAndIsSentToARegion()
        {
            // The grid was brought up with no console and no `create user`: the account is the start-up command file's.
            string body = await Login(8002 + m_portShift, "Test", "User", "password");

            Assert.That(Regex.IsMatch(body, @"<name>login</name>\s*<value>\s*<string>true</string>"), Is.True, "The login was refused.\n" + body + "\n" + Logs("userserver"));
            Assert.That(Regex.IsMatch(body, @"<name>sim_port</name>\s*<value>\s*<i4>(" + (9000 + m_portShift) + "|" + (9001 + m_portShift) + ")</i4>"), Is.True, "Not sent to one of the regions.\n" + body);

            // The account has the fixed UUID brief 32's seeded world is owned by.
            string id = Mysql("SELECT UUID FROM users WHERE username = 'Test' AND lastname = 'User'").Trim();
            Assert.That(id, Is.EqualTo("5d8a2c10-0000-4000-8000-000000ac0001"));
        }

        [Test, Order(3)]
        public void AChangedBuildOutputRestartsOnlyTheServicesBuiltFromIt()
        {
            string bin = Path.Combine(RepositoryRoot(), "artifacts", "bin");
            StartWatching();

            // One grid server's output.
            Dictionary<string, string> before = StartTimes();
            Stopwatch stopwatch = Stopwatch.StartNew();
            Touch(Path.Combine(bin, "Halcyon.GridServer", "debug", "Halcyon.GridServer.dll"));
            WaitUntilRestarted(before, "gridserver");
            TestContext.Out.WriteLine("gridserver: changed build output to healthy again in {0:0.0} s", stopwatch.Elapsed.TotalSeconds);
            Dictionary<string, string> after = StartTimes();
            foreach (string untouched in HalcyonServices.Where(s => s != "gridserver"))
                Assert.That(after[untouched], Is.EqualTo(before[untouched]), untouched + " restarted for a change to the grid server's output.\n" + m_watchOutput);

            // The simulator's output: every region the developer overlay watches (the two test regions and the map lab's), nothing else. region-lab-09 and region-lab-0a are not
            // watched (brief 107 stage 3: restart "no" and no develop.watch, so a build cannot start the regions the grid tasks take down on purpose), so they stay as they are.
            before = StartTimes();
            stopwatch.Restart();
            Touch(Path.Combine(bin, "Halcyon", "debug", "Halcyon.dll"));
            WaitUntilRestarted(before, MapLab.Watched);
            TestContext.Out.WriteLine("every region: changed build output to healthy again in {0:0.0} s", stopwatch.Elapsed.TotalSeconds);
            after = StartTimes();
            foreach (string untouched in HalcyonServices.Except(MapLab.Watched))
                Assert.That(after[untouched], Is.EqualTo(before[untouched]), untouched + " restarted for a change to the simulator's output.\n" + m_watchOutput);
        }

        #region Docker

        private void SetEnvironment(string name, string value)
        {
            if (!m_savedEnvironment.ContainsKey(name))
                m_savedEnvironment[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        private string[] ComposeArguments(params string[] arguments)
        {
            List<string> all = new List<string>
            {
                "compose", "-p", m_project,
                "-f", Path.Combine(m_composeDirectory, "compose.yaml"),
                "-f", Path.Combine(m_composeDirectory, "compose.dev.yaml"),
            };
            all.AddRange(arguments);
            return all.ToArray();
        }

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            return Run(limit, "docker", ComposeArguments(arguments));
        }

        private string Logs(string service = null)
        {
            ProcessResult logs = service == null
                ? Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "100")
                : Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "300", service);
            return Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        private string Container(string service)
        {
            return Compose(TimeSpan.FromSeconds(30), "ps", "-a", "-q", service).Output.Trim();
        }

        private string Health(string service)
        {
            return Run(TimeSpan.FromSeconds(30), "docker", "inspect", "--format", "{{if .State.Health}}{{.State.Health.Status}}{{end}}", Container(service)).Output.Trim();
        }

        private Dictionary<string, string> StartTimes()
        {
            Dictionary<string, string> times = new Dictionary<string, string>();
            foreach (string service in HalcyonServices)
                times[service] = Run(TimeSpan.FromSeconds(30), "docker", "inspect", "--format", "{{.State.StartedAt}}", Container(service)).Output.Trim();
            return times;
        }

        private string Mysql(string sql)
        {
            ProcessResult result = Compose(TimeSpan.FromSeconds(60), "exec", "-T", "-e", "MYSQL_PWD=halcyon-test-root", "mysql", "mysql", "-uroot", "-N", "halcyon", "-e", sql);
            Assert.That(result.ExitCode, Is.EqualTo(0), "mysql: " + result.Output);
            return result.Output;
        }

        /// <summary>`docker compose watch`, as `mise run grid:dev` runs it; ready when it says it is watching.</summary>
        private void StartWatching()
        {
            ProcessStartInfo start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string argument in ComposeArguments("watch", "--no-up"))
                start.ArgumentList.Add(argument);

            m_watch = new Process { StartInfo = start };
            m_watch.OutputDataReceived += (s, e) => { if (e.Data != null) lock (m_watchOutput) m_watchOutput.AppendLine(e.Data); };
            m_watch.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (m_watchOutput) m_watchOutput.AppendLine(e.Data); };
            m_watch.Start();
            m_watch.BeginOutputReadLine();
            m_watch.BeginErrorReadLine();

            Assert.That(WaitFor(TimeSpan.FromSeconds(60), () => { lock (m_watchOutput) return m_watchOutput.ToString().Contains("Watch enabled"); }),
                Is.True, "`docker compose watch` did not start.\n" + m_watchOutput);
        }

        /// <summary>A build's effect on a file: its modification time changes (and, with fsnotify, so does the watch).</summary>
        private static void Touch(string path)
        {
            Assert.That(File.Exists(path), Is.True, path);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
        }

        private void WaitUntilRestarted(Dictionary<string, string> before, params string[] services)
        {
            bool done = WaitFor(RestartTimeLimit, () =>
            {
                Dictionary<string, string> now = StartTimes();
                return services.All(s => now[s] != before[s] && Health(s) == "healthy");
            });

            Assert.That(done, Is.True, string.Join(", ", services) + " did not restart and come back healthy within " + RestartTimeLimit + ".\n" + m_watchOutput + "\n" + Logs());
        }

        private static bool WaitFor(TimeSpan limit, Func<bool> condition)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed < limit)
            {
                if (condition())
                    return true;
                Thread.Sleep(1000);
            }

            return false;
        }

        /// <summary>
        /// The login a viewer makes (XML-RPC to the user server, the password as $1$ and its MD5). From the host where the
        /// host can reach the grid's ports; otherwise from a container on the host network (Docker Desktop's host network is
        /// the VM's, unless its host-networking setting is on).
        /// </summary>
        private static async Task<string> Login(int port, string first, string last, string password)
        {
            string hash = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(password))).ToLowerInvariant();
            string request = "<?xml version=\"1.0\"?><methodCall><methodName>login_to_simulator</methodName><params><param><value><struct>"
                + Member("first", first) + Member("last", last) + Member("passwd", "$1$" + hash) + Member("start", "last")
                + Member("channel", "devgridtest") + Member("version", "1") + Member("platform", "Lin") + Member("mac", "00:00:00:00:00:00")
                + Member("id0", "0") + Member("agree_to_tos", "true") + Member("read_critical", "true")
                + "</struct></value></param></params></methodCall>";

            try
            {
                using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) })
                using (HttpResponseMessage response = await client.PostAsync("http://127.0.0.1:" + port + "/", new StringContent(request, Encoding.UTF8, "text/xml")))
                    return await response.Content.ReadAsStringAsync();
            }
            catch (HttpRequestException)
            {
                ProcessResult viaContainer = Run(TimeSpan.FromMinutes(3), "docker",
                    new[] { "run", "-i", "--rm", "--network", "host", CurlImage, "-s", "-m", "60", "-H", "Content-Type: text/xml", "--data-binary", "@-", "http://127.0.0.1:" + port + "/" },
                    request, TimeSpan.Zero);
                Assert.That(viaContainer.ExitCode, Is.EqualTo(0), "The login could not be made from the host or from a container on the host network.\n" + viaContainer.Output);
                return viaContainer.Output;
            }
        }

        private static string Member(string name, string value)
        {
            return "<member><name>" + name + "</name><value><string>" + System.Security.SecurityElement.Escape(value) + "</string></value></member>";
        }

        #endregion
    }
}

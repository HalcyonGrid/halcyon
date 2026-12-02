using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// <c>halcyon-admin grid init</c> (handoff brief 12 stage 2) proved end to end: the built executable runs against a real MySQL 8.4 server (default <c>sql_mode</c>) and a WHIP server, writes a Compose project
    /// with a shared store, two regions and the metrics profile off, and <c>docker compose up --wait</c> brings that project up as a working grid from the images <c>docker buildx bake</c> made
    /// (<c>HALCYON_REGISTRY</c> and <c>HALCYON_TAG</c> name them). Then the first administrator logs in with <c>halcyon-admin login</c>, a viewer's XML-RPC login reaches a region, the regions are in the database, the
    /// processes connect as the limited account and nobody else, and a second <c>grid init</c> changes nothing. The MySQL and WHIP containers are the test's own, on a network of their own that the project's <c>net</c> container joins; the
    /// published ports are random. Everything it starts is removed.
    /// </summary>
    [TestFixture("compose")]
    [TestFixture("none")]
    [NonParallelizable]
    public class GridInitComposeTests
    {
        // The two grids: with the shared store a Valkey service of the project (the admin API's tokens are in it), and with none (one copy of everything: the tokens are in the user server's memory).
        private readonly string m_store;

        public GridInitComposeTests(string sharedStore)
        {
            m_store = sharedStore;
        }

        private const string AdminPassword = "a grid owner's pass 1";
        private const string RootPassword = "grid-init-container-root";
        private static readonly TimeSpan UpTimeLimit = TimeSpan.FromMinutes(15);

        private string m_id;
        private string m_directory;
        private string m_output;
        private string m_network;
        private string m_mysql;
        private string m_whip;
        private string m_project;
        private int m_mysqlPort;
        private int m_loginPort, m_apiPort, m_aperturePort, m_inventoryPort, m_pagesPort, m_regionPort;
        private Dictionary<string, string> m_composeEnvironment;
        private string m_registry, m_tag;
        private ProcessResult m_gridInit;

        private static int FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
            finally { listener.Stop(); }
        }

        private static bool Free(int port)
        {
            try
            {
                TcpListener listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        private static string AdminDll()
        {
            string configuration = new DirectoryInfo(AppContext.BaseDirectory).Name;
            string dll = Path.Combine(RepositoryRoot(), "artifacts", "bin", "Halcyon.Admin", configuration, "halcyon-admin.dll");
            Assert.That(File.Exists(dll), Is.True, "halcyon-admin is not built at " + dll);
            return dll;
        }

        private static ProcessResult RunWith(TimeSpan limit, Dictionary<string, string> environment, string file, params string[] arguments)
        {
            ProcessStartInfo start = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            foreach (KeyValuePair<string, string> pair in environment)
                start.Environment[pair.Key] = pair.Value;
            StringBuilder output = new StringBuilder();
            using Process process = new Process { StartInfo = start };
            process.OutputDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            process.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!process.WaitForExit((int)limit.TotalMilliseconds))
            {
                try { process.Kill(true); } catch (InvalidOperationException) { }
                return new ProcessResult { ExitCode = -1, Output = output + "[stopped after " + limit + "]" };
            }
            process.WaitForExit();
            return new ProcessResult { ExitCode = process.ExitCode, Output = output.ToString() };
        }

        private ProcessResult Admin(TimeSpan limit, Dictionary<string, string> environment, params string[] arguments) =>
            RunWith(limit, environment, "dotnet", new[] { AdminDll() }.Concat(arguments).ToArray());

        private string InitOutput => m_gridInit?.Output ?? string.Empty;

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            List<string> all = new List<string> { "compose", "-p", m_project, "-f", Path.Combine(m_output, "compose.yaml"), "-f", Path.Combine(m_directory, "compose.test.yaml") };
            all.AddRange(arguments);
            return RunWith(limit, m_composeEnvironment, "docker", all.ToArray());
        }

        private string Logs(string service = null)
        {
            if (m_project == null)
                return string.Empty;
            return "---- logs ----\n" + Compose(TimeSpan.FromMinutes(2), service == null ? new[] { "logs", "--no-color", "--tail", "60" } : new[] { "logs", "--no-color", "--tail", "120", service }).Output;
        }

        private string Mysql(string database, string sql)
        {
            ProcessResult result = Run(TimeSpan.FromSeconds(60), "docker", "exec", "-e", "MYSQL_PWD=" + RootPassword, m_mysql, "mysql", "-uroot", "-N", "-B", database, "-e", sql);
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            return result.Output;
        }

        [OneTimeSetUp]
        public void BringUpTheGrid()
        {
            m_registry = Environment.GetEnvironmentVariable("HALCYON_REGISTRY") ?? "ghcr.io/halcyongrid";
            m_tag = Environment.GetEnvironmentVariable("HALCYON_TAG") ?? "dev";
            m_id = Guid.NewGuid().ToString("N").Substring(0, 8);
            Assert.That(m_store, Is.AnyOf("compose", "none"));
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-gi-" + m_id);
            m_output = Path.Combine(m_directory, "grid");
            Directory.CreateDirectory(m_directory);
            m_network = "halcyon-gi-net-" + m_id;
            m_mysql = "halcyon-gi-mysql-" + m_id;
            m_whip = "halcyon-gi-whip-" + m_id;
            m_project = "halcyon-gi-" + m_id;

            // Random ports: the published side of every port the project publishes, and a pair for the two regions (the region advertises its own port, so host and container sides are equal).
            m_loginPort = FreePort(); m_apiPort = FreePort(); m_aperturePort = FreePort(); m_inventoryPort = FreePort(); m_pagesPort = FreePort();
            Random random = new Random();
            do { m_regionPort = random.Next(30000, 40000); } while (!Free(m_regionPort) || !Free(m_regionPort + 1));

            Assert.That(Run(TimeSpan.FromMinutes(1), "docker", "network", "create", m_network).ExitCode, Is.EqualTo(0));

            // MySQL 8.4 with its default sql_mode, on the test's network (alias mysql) and published on a random loopback port for grid init.
            ProcessResult mysql = Run(TimeSpan.FromMinutes(5), "docker", "run", "-d", "--name", m_mysql, "--network", m_network, "--network-alias", "mysql", "-p", "127.0.0.1::3306",
                "-e", "MYSQL_ROOT_PASSWORD=" + RootPassword, "--label", "halcyon.container-tests=grid-init", "mysql:8.4");
            Assert.That(mysql.ExitCode, Is.EqualTo(0), mysql.Output);
            string port = Run(TimeSpan.FromSeconds(30), "docker", "port", m_mysql, "3306/tcp").Output;
            m_mysqlPort = int.Parse(Regex.Match(port, "127\\.0\\.0\\.1:(\\d+)").Groups[1].Value);
            WaitFor(() => Run(TimeSpan.FromSeconds(20), "docker", "exec", "-e", "MYSQL_PWD=" + RootPassword, m_mysql, "mysqladmin", "ping", "-h", "127.0.0.1", "-uroot", "--silent").ExitCode == 0, TimeSpan.FromMinutes(3), "MySQL did not start");
            // The server restarts once while its image initializes: ask again until a query is answered from the final one.
            WaitFor(() => Run(TimeSpan.FromSeconds(20), "docker", "exec", "-e", "MYSQL_PWD=" + RootPassword, m_mysql, "mysql", "-uroot", "-h", "127.0.0.1", "-e", "SELECT 1").ExitCode == 0, TimeSpan.FromMinutes(3), "MySQL did not answer");

            // The asset server the test grid builds (the images are not rebuilt here: `docker compose build whip` makes halcyon-test-whip:dev).
            string root = RepositoryRoot();
            ProcessResult image = Run(TimeSpan.FromSeconds(30), "docker", "image", "inspect", "halcyon-test-whip:dev");
            if (image.ExitCode != 0)
                Assert.That(Run(TimeSpan.FromMinutes(30), "docker", "build", "-t", "halcyon-test-whip:dev", Path.Combine(root, "tests", "Chattel.IntegrationTests", "Whip")).ExitCode, Is.EqualTo(0), "the WHIP test image did not build");
            ProcessResult whip = Run(TimeSpan.FromMinutes(2), "docker", "run", "-d", "--name", m_whip, "--network", m_network, "--network-alias", "whip",
                "-v", Path.Combine(root, "deploy", "compose", "config", "whip", "whip.cfg") + ":/server/whip.cfg:ro", "--label", "halcyon.container-tests=grid-init", "halcyon-test-whip:dev");
            Assert.That(whip.ExitCode, Is.EqualTo(0), whip.Output);
            WaitFor(() => Run(TimeSpan.FromSeconds(20), "docker", "exec", m_whip, "bash", "-c", "</dev/tcp/127.0.0.1/32700").ExitCode == 0, TimeSpan.FromMinutes(2), "WHIP did not start");

            // grid init, as an operator runs it: the administrator's credential and the passwords in the environment, nothing secret on the command line.
            Dictionary<string, string> shell = new Dictionary<string, string>
            {
                ["HALCYON_INIT_DATABASE_ADMIN_PASSWORD"] = RootPassword,
                ["HALCYON_INIT_ADMIN_PASSWORD"] = AdminPassword,
                ["HALCYON_INIT_WHIP_PASSWORD"] = "halcyon-test-whip",
            };
            m_gridInit = Admin(TimeSpan.FromMinutes(5), shell, GridInitArguments());
            Assert.That(m_gridInit.ExitCode, Is.EqualTo(0), "grid init failed:\n" + m_gridInit.Output);

            // The test's own piece of the project: the net container also joins the network MySQL and WHIP are on.
            File.WriteAllText(Path.Combine(m_directory, "compose.test.yaml"),
                "services:\n  net:\n    networks:\n      - default\n      - testnet\nnetworks:\n  testnet:\n    name: " + m_network + "\n    external: true\n");
            m_composeEnvironment = new Dictionary<string, string>
            {
                ["HALCYON_LOGIN_PORT"] = m_loginPort.ToString(), ["HALCYON_ADMIN_API_PORT"] = m_apiPort.ToString(), ["HALCYON_APERTURE_PORT"] = m_aperturePort.ToString(),
                ["HALCYON_INVENTORY_PORT"] = m_inventoryPort.ToString(), ["HALCYON_PAGES_PORT"] = m_pagesPort.ToString(),
            };

            ProcessResult up = Compose(UpTimeLimit, "up", "--detach", "--wait", "--quiet-pull");
            Assert.That(up.ExitCode, Is.EqualTo(0), "docker compose up --wait failed for the project grid init wrote.\n" + up.Output + "\n" + Logs());
        }

        private string[] GridInitArguments() => new[]
        {
            "grid", "init", "--non-interactive", "--output", m_output, "--emit", "compose", "--shared-store", m_store,
            "--database-host", "127.0.0.1", "--database-port", m_mysqlPort.ToString(), "--services-database-host", "mysql", "--services-database-port", "3306",
            "--whip-host", "whip", "--whip-port", "32700", "--admin-name", "Grid Owner", "--grid-name", "Grid Init Test", "--grid-nick", "gitest",
            "--regions", "2", "--region-base-port", m_regionPort.ToString(), "--image-registry", m_registry, "--image-tag", m_tag,
        };

        private static void WaitFor(Func<bool> condition, TimeSpan limit, string failure)
        {
            DateTime deadline = DateTime.UtcNow + limit;
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return;
                System.Threading.Thread.Sleep(2000);
            }
            Assert.Fail(failure);
        }

        [OneTimeTearDown]
        public void TakeDownTheGrid()
        {
            if (m_project != null && m_output != null && Directory.Exists(m_output) && File.Exists(Path.Combine(m_directory, "compose.test.yaml")))
                Compose(TimeSpan.FromMinutes(3), "down", "--volumes", "--remove-orphans");
            if (m_whip != null)
                Run(TimeSpan.FromMinutes(1), "docker", "rm", "-f", "-v", m_whip);
            if (m_mysql != null)
                Run(TimeSpan.FromMinutes(1), "docker", "rm", "-f", "-v", m_mysql);
            if (m_network != null)
                Run(TimeSpan.FromMinutes(1), "docker", "network", "rm", m_network);
            if (m_directory != null && Directory.Exists(m_directory))
            {
                foreach (string file in Directory.EnumerateFiles(m_directory, "*", SearchOption.AllDirectories))
                {
                    try { File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch (Exception) { }
                }
                Directory.Delete(m_directory, true);
            }
        }

        [Test, Order(1)]
        public void EveryProcessOfTheGeneratedProjectIsHealthy()
        {
            ProcessResult ps = Compose(TimeSpan.FromMinutes(2), "ps", "--all", "--format", "json");
            Dictionary<string, JsonElement> services = ps.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.TrimStart().StartsWith("{", StringComparison.Ordinal))
                .Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToDictionary(e => e.GetProperty("Service").GetString());

            foreach (string name in (m_store == "compose" ? new[] { "valkey" } : new string[0]).Concat(new[] { "userserver", "gridserver", "messagingserver", "aperture", "inventoryserver", "offlinemessages", "gridpages", "region-" + m_regionPort, "region-" + (m_regionPort + 1) }))
            {
                Assert.That(services.ContainsKey(name), Is.True, name + " is not running.\n" + ps.Output + Logs());
                Assert.That(services[name].GetProperty("Health").GetString(), Is.EqualTo("healthy"), name + "\n" + Logs(name));
            }
        }

        [Test, Order(2)]
        public void TheFirstAdministratorLogsInThroughHalcyonAdminAndTheTokenWorksOnTheApi()
        {
            string token = Path.Combine(m_directory, "admin.token");
            string url = "http://127.0.0.1:" + m_apiPort;
            Dictionary<string, string> shell = new Dictionary<string, string> { ["ADMIN_PW"] = AdminPassword };

            ProcessResult login = Admin(TimeSpan.FromMinutes(2), shell, "--url", url, "login", "--name", "Grid Owner", "--password-env", "ADMIN_PW", "--token-out", token);
            Assert.That(login.ExitCode, Is.EqualTo(0), login.Output + Logs("userserver"));

            ProcessResult whoami = Admin(TimeSpan.FromMinutes(1), new Dictionary<string, string>(), "--url", url, "--token-file", token, "token", "whoami", "--output", "json");
            Assert.That(whoami.ExitCode, Is.EqualTo(0), whoami.Output);
            Assert.That(whoami.Output, Does.Contain("users:write").And.Contain("access:write").And.Contain("regions:write"), "the administrator template's scopes");

            ProcessResult users = Admin(TimeSpan.FromMinutes(1), new Dictionary<string, string>(), "--url", url, "--token-file", token, "user", "list", "--output", "json");
            Assert.That(users.ExitCode, Is.EqualTo(0), users.Output);
            Assert.That(users.Output, Does.Contain("Grid Owner"));

            // A wrong password is refused, and nothing says which half was wrong.
            ProcessResult wrong = Admin(TimeSpan.FromMinutes(1), new Dictionary<string, string> { ["ADMIN_PW"] = "not the password" }, "--url", url, "login", "--name", "Grid Owner", "--password-env", "ADMIN_PW");
            Assert.That(wrong.ExitCode, Is.EqualTo(3), wrong.Output);
        }

        [Test, Order(3)]
        public async Task BothRegionsAreInTheDatabaseAndAnswerTheirHealthEndpoints()
        {
            string rows = Mysql("halcyon", "SELECT regionName, locX, locY, serverPort FROM regions ORDER BY locX");
            Assert.That(rows, Does.Contain("gitest Region 1").And.Contain("gitest Region 2"), rows + Logs());

            using HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            foreach (int port in new[] { m_regionPort, m_regionPort + 1 })
                foreach (string probe in new[] { "live", "startup", "ready" })
                    Assert.That(await client.GetStringAsync("http://127.0.0.1:" + port + "/health/" + probe), Is.EqualTo("{\"status\":\"Healthy\"}"), port + " " + probe);

            string gridInfo = await client.GetStringAsync("http://127.0.0.1:" + m_loginPort + "/get_grid_info");
            Assert.That(gridInfo, Does.Contain("Grid Init Test").And.Contain("gitest"));
        }

        [Test, Order(4)]
        public async Task AViewersLoginReachesARegionAndTheRegionIsOwnedByTheAdministrator()
        {
            string hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(AdminPassword))).ToLowerInvariant();
            string request = "<?xml version=\"1.0\"?><methodCall><methodName>login_to_simulator</methodName><params><param><value><struct>"
                + Member("first", "Grid") + Member("last", "Owner") + Member("passwd", "$1$" + hash) + Member("start", "last")
                + Member("channel", "gridinit") + Member("version", "1") + Member("platform", "Lin") + Member("mac", "00:00:00:00:00:00")
                + Member("id0", "0") + Member("agree_to_tos", "true") + Member("read_critical", "true")
                + "</struct></value></param></params></methodCall>";

            using HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
            using HttpResponseMessage response = await client.PostAsync("http://127.0.0.1:" + m_loginPort + "/", new StringContent(request, Encoding.UTF8, "text/xml"));
            string body = await response.Content.ReadAsStringAsync();

            Assert.That(Regex.IsMatch(body, @"<name>login</name>\s*<value>\s*<string>true</string>"), Is.True, "The login was refused.\n" + body + "\n" + Logs());
            Assert.That(Regex.IsMatch(body, @"<name>sim_port</name>\s*<value>\s*<i4>(" + m_regionPort + "|" + (m_regionPort + 1) + @")</i4>"), Is.True, "Not sent to one of the regions.\n" + body);

            string owner = Mysql("halcyon", "SELECT owner_uuid FROM regions WHERE regionName = 'gitest Region 1'");
            string admin = Mysql("halcyon", "SELECT UUID FROM users WHERE username = 'Grid' AND lastname = 'Owner'");
            Assert.That(owner.Trim(), Is.EqualTo(admin.Trim()).Or.Contain(admin.Trim()), "the regions are owned by the first administrator");
        }

        private static string Member(string name, string value) => "<member><name>" + name + "</name><value><string>" + value + "</string></value></member>";

        [Test, Order(5)]
        public void TheProcessesConnectAsTheLimitedAccountAndNoOtherAndItHoldsOnlyTheFourPrivileges()
        {
            string users = Mysql("information_schema", "SELECT DISTINCT user FROM processlist WHERE user NOT IN ('root', 'event_scheduler', 'system user')");
            Assert.That(users.Trim().Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0), Is.EqualTo(new[] { "halcyon" }), users);

            string grants = Mysql("mysql", "SHOW GRANTS FOR 'halcyon'@'%'");
            Assert.That(grants, Does.Contain("GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon`.*").And.Contain("GRANT SELECT, INSERT, UPDATE, DELETE ON `halcyon\\\\_rdb`.*")); // mysql -B writes the backslash doubled
            Assert.That(grants, Does.Not.Contain("ALL PRIVILEGES").And.Not.Contain("GRANT OPTION"));
        }

        [Test, Order(6)]
        public void NoSecretIsInTheProjectsFilesOrTheCommandLineOrTheOutputAndTheSecretFilesAreMode0600()
        {
            Assume.That(!OperatingSystem.IsWindows());
            Dictionary<string, string> secrets = File.ReadAllLines(Path.Combine(m_output, "secrets", "secrets.env")).Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
            Assert.That(secrets.Keys, Does.Contain("GRID_KEY").And.Contain("DATABASE_PASSWORD"));
            Assert.That(secrets.ContainsKey("SHARED_STORE_PASSWORD"), Is.EqualTo(m_store == "compose"));

            foreach (string file in Directory.EnumerateFiles(m_output, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(m_output, file);
                UnixFileMode mode = File.GetUnixFileMode(file);
                if (relative.StartsWith("secrets", StringComparison.Ordinal))
                {
                    Assert.That(mode, Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite), relative);
                    continue;
                }
                string text = File.ReadAllText(file);
                foreach (KeyValuePair<string, string> secret in secrets)
                    Assert.That(text, Does.Not.Contain(secret.Value), relative + " holds " + secret.Key);
                Assert.That(text, Does.Not.Contain(AdminPassword).And.Not.Contain(RootPassword));
            }
            Assert.That(File.GetUnixFileMode(Path.Combine(m_output, "secrets")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));

            foreach (string secret in secrets.Values.Concat(new[] { AdminPassword, RootPassword }))
                Assert.That(InitOutput, Does.Not.Contain(secret), "grid init printed a secret");
        }

        [Test, Order(7)]
        public void ASecondRunOfGridInitChangesNothingAndTheProjectStillMatches()
        {
            Dictionary<string, string> before = Directory.EnumerateFiles(m_output, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(m_output, f), f => File.ReadAllText(f));

            // Without the administrator's password: the account exists, so it is not needed.
            ProcessResult second = Admin(TimeSpan.FromMinutes(5), new Dictionary<string, string> { ["HALCYON_INIT_DATABASE_ADMIN_PASSWORD"] = RootPassword }, GridInitArguments());

            Assert.That(second.ExitCode, Is.EqualTo(0), second.Output);
            Dictionary<string, string> after = Directory.EnumerateFiles(m_output, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(m_output, f), f => File.ReadAllText(f));
            Assert.That(after, Is.EqualTo(before), "no file changed, none was added (no .bak)");
            Assert.That(second.Output, Does.Contain("unchanged").And.Contain("kept"));

            // docker compose has nothing to recreate.
            ProcessResult config = Compose(TimeSpan.FromMinutes(2), "up", "--detach", "--wait", "--no-recreate");
            Assert.That(config.ExitCode, Is.EqualTo(0), config.Output);
        }
    }
}

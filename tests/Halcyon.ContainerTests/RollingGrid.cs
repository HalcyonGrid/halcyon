using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The Compose grid of <see cref="RollingUpgradeComposeTests"/>: the Compose test grid with the inventory scale overlay (two copies behind the balancer), every grid service and both regions on the
    /// previous release's images (<c>compose.previous.yaml</c>), and one overlay of the test's own, written to a folder under <c>artifacts/rolling</c>, that holds what must not be a checked-in file:
    /// <list type="bullet">
    /// <item>The network. The default Compose grid publishes its ports on the host (8002, 9000 and the rest), which a developer's own grid may hold. This one publishes nothing: the project's network has a subnet of its
    /// own, the <c>net</c> container (the namespace every Halcyon process shares) has a fixed address in it, and the inventory balancer another, and a viewer on the host reaches the processes at those addresses,
    /// which are the grid's <c>HALCYON_PUBLIC_HOST</c> and the inventory service's public URL. Nothing listens on the host and no host port is needed, so the grid runs beside the developer grid (project
    /// <c>halcyon-devgrid</c>, host networking, the default ports) and beside the other container tests; the project name is <c>halcyon-rolling-</c> and eight random digits.</item>
    /// <item>The services that are already on the build: each is listed with the image of the build (<see cref="BuildRegistry"/>, tag <c>dev</c>, what <c>mise run images:build:rolling</c> makes, under a registry name of its own so that it
    /// cannot replace the <c>:dev</c> images other tests use), and a step of the upgrade is one more service in that list and a recreate of it.</item>
    /// <item>The spare simulator process (<c>region-spare</c>, on the build), which a region is moved into.</item>
    /// </list>
    /// </summary>
    internal sealed class RollingGrid : IDisposable
    {
        /// <summary>The registry name the build's images are tagged under for this test (<c>mise run images:build:rolling</c>): <c>halcyon-rolling/halcyon-simulator:dev</c> and so on.</summary>
        public const string BuildRegistry = "halcyon-rolling";
        public const string BuildTag = "dev";

        public const string TestAccount = "5d8a2c10-0000-4000-8000-000000ac0001";
        public const string FriendAccount = "5d8a2c10-0000-4000-8000-000000ac0002";
        public const string RegionAId = "5d8a2c10-0000-4000-8000-0000000a0001";
        public const string RegionBId = "5d8a2c10-0000-4000-8000-0000000b0001";

        /// <summary>The port the spare process serves HTTP on (regions A and B use 9000 and 9001, the map lab 9002 on, which this grid does not start).</summary>
        public const int SparePort = 9013;

        /// <summary>Compose service to the image (the part after the registry and before the tag).</summary>
        private static readonly Dictionary<string, string> s_images = new Dictionary<string, string>
        {
            ["db-init-core"] = "halcyon-tools", ["db-init-rdb"] = "halcyon-tools",
            ["userserver"] = "halcyon-userserver", ["gridserver"] = "halcyon-gridserver", ["messagingserver"] = "halcyon-messagingserver", ["aperture"] = "halcyon-aperture",
            ["inventoryserver-1"] = "halcyon-inventoryserver", ["inventoryserver-2"] = "halcyon-inventoryserver", ["offlinemessages"] = "halcyon-offlinemessages", ["gridpages"] = "halcyon-gridpages",
            ["region-a"] = "halcyon-simulator", ["region-b"] = "halcyon-simulator",
        };

        /// <summary>The services of the grid, in the order the promise rolls them (ADR 0047 point 1, step 2).</summary>
        public static readonly string[] ServiceOrder = { "userserver", "gridserver", "messagingserver", "inventoryserver-1", "inventoryserver-2", "aperture", "offlinemessages", "gridpages" };

        private readonly HashSet<string> m_onBuild = new HashSet<string>();
        private readonly Dictionary<string, string> m_savedEnvironment = new Dictionary<string, string>();
        private readonly string m_directory;
        private readonly string m_overlay;
        private readonly string[] m_baseFiles;
        private bool m_up;

        public RollingGrid(string previousTag, string previousRegistry, string seedDirectory)
        {
            PreviousTag = previousTag;
            PreviousRegistry = previousRegistry;
            Project = "halcyon-rolling-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Prefix = FreeSubnetPrefix();
            PublicHost = Prefix + ".250";
            BalancerHost = Prefix + ".251";

            string compose = Path.Combine(RepositoryRoot(), "deploy", "compose");
            m_directory = Path.Combine(RepositoryRoot(), "artifacts", "rolling", "run-" + Project.Substring("halcyon-rolling-".Length));
            Directory.CreateDirectory(Path.Combine(m_directory, "spare-regions"));
            m_overlay = Path.Combine(m_directory, "compose.rolling.yaml");
            m_baseFiles = new[]
            {
                Path.Combine(compose, "compose.yaml"), Path.Combine(compose, "compose.inventory-scale.yaml"), Path.Combine(compose, "compose.previous.yaml"),
            };
            foreach (string file in m_baseFiles)
                Assert.That(File.Exists(file), Is.True, "Not found: " + file);

            // What the Compose files read. Set for this process and its children, and put back by Dispose (the other container tests do the same).
            foreach ((string name, string value) in new[]
            {
                ("HALCYON_PUBLIC_HOST", PublicHost), ("HALCYON_SEED", "1"), ("HALCYON_SEED_DIR", seedDirectory), ("HALCYON_PREVIOUS_TAG", previousTag), ("HALCYON_PREVIOUS_REGISTRY", previousRegistry),
                ("HALCYON_REGISTRY", BuildRegistry), ("HALCYON_TAG", BuildTag),
            })
            {
                m_savedEnvironment[name] = Environment.GetEnvironmentVariable(name);
                Environment.SetEnvironmentVariable(name, value);
            }
            WriteOverlay();
        }

        public string PreviousTag { get; }
        public string PreviousRegistry { get; }
        public string Project { get; }

        /// <summary>The first three bytes of the project's subnet (<c>10.77.N</c>).</summary>
        public string Prefix { get; }

        /// <summary>The address of the <c>net</c> container: the login, Aperture, the grid pages, the regions' ports and the admin APIs are all here.</summary>
        public string PublicHost { get; }

        /// <summary>The address of the inventory balancer (its viewer front is port 8004).</summary>
        public string BalancerHost { get; }

        public string LoginUri { get { return "http://" + PublicHost + ":8002/"; } }

        /// <summary>The directory the spare process reads its region definitions from (<c>/config/Regions</c> there).</summary>
        public string SpareRegionsDirectory { get { return Path.Combine(m_directory, "spare-regions"); } }

        public IReadOnlyCollection<string> OnBuild { get { return m_onBuild; } }

        public bool IsOnBuild(string service)
        {
            return m_onBuild.Contains(service);
        }

        /// <summary>A /24 in 10.77.0.0/16 that no Docker network uses, picked at random so that two runs started together would not choose one.</summary>
        private static string FreeSubnetPrefix()
        {
            ProcessResult networks = Run(TimeSpan.FromSeconds(60), "docker", "network", "ls", "-q");
            Assert.That(networks.ExitCode, Is.EqualTo(0), networks.Output);
            string[] ids = networks.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            string used = ids.Length == 0 ? string.Empty : Run(TimeSpan.FromSeconds(60), "docker", new[] { "network", "inspect", "--format", "{{range .IPAM.Config}}{{.Subnet}} {{end}}" }.Concat(ids).ToArray(), null, TimeSpan.Zero).Output;
            Random random = new Random();
            for (int attempt = 0; attempt < 100; attempt++)
            {
                string prefix = "10.77." + random.Next(100, 250);
                if (!used.Contains(prefix + "."))
                    return prefix;
            }
            Assert.Fail("no free subnet in 10.77.0.0/16");
            return null;
        }

        private static string Image(string registry, string name, string tag)
        {
            return registry + "/" + name + ":" + tag;
        }

        /// <summary>Writes the overlay again, with the services that are on the build now.</summary>
        private void WriteOverlay()
        {
            StringBuilder yaml = new StringBuilder();
            yaml.AppendLine("# Written by tests/Halcyon.ContainerTests/RollingGrid.cs for the rolling-upgrade test: the project's own network, the services that are on the build, and the spare process.");
            yaml.AppendLine("networks:");
            yaml.AppendLine("  default:");
            yaml.AppendLine("    ipam:");
            yaml.AppendLine("      config:");
            yaml.AppendLine("        - subnet: " + Prefix + ".0/24");
            yaml.AppendLine("services:");
            yaml.AppendLine("  net:");
            yaml.AppendLine("    ports: !override []");
            yaml.AppendLine("    networks:");
            yaml.AppendLine("      default:");
            yaml.AppendLine("        ipv4_address: " + PublicHost);
            yaml.AppendLine("  inventory-lb:");
            yaml.AppendLine("    ports: !override []");
            yaml.AppendLine("    networks:");
            yaml.AppendLine("      default:");
            yaml.AppendLine("        ipv4_address: " + BalancerHost);
            foreach (string region in new[] { "region-a", "region-b" })
            {
                yaml.AppendLine("  " + region + ":");
                if (m_onBuild.Contains(region))
                    yaml.AppendLine("    image: " + Image(BuildRegistry, s_images[region], BuildTag));
                yaml.AppendLine("    environment:");
                yaml.AppendLine("      HALCYON__INVENTORYSERVICE__PUBLIC_URL: http://" + BalancerHost + ":8004");            }
            foreach (string service in s_images.Keys.Where(k => m_onBuild.Contains(k) && !k.StartsWith("region-")))
            {
                yaml.AppendLine("  " + service + ":");
                yaml.AppendLine("    image: " + Image(BuildRegistry, s_images[service], BuildTag));
            }

            // The spare process: a simulator of the build with no region, beside the two, in the same namespace on ports of its own. Its region definitions are a folder of the test's, which the
            // test fills when a region moves in. It has no seed, and keeps its data in region B's volume (the objects are in the database; the volume holds the seed's marker and nothing else).
            yaml.AppendLine("  region-spare:");
            yaml.AppendLine("    extends:");
            yaml.AppendLine("      file: " + m_baseFiles[0]);
            yaml.AppendLine("      service: region-b");
            yaml.AppendLine("    depends_on: !override");
            yaml.AppendLine("      aperture:");
            yaml.AppendLine("        condition: service_healthy");
            yaml.AppendLine("      inventory-lb:");
            yaml.AppendLine("        condition: service_healthy");
            yaml.AppendLine("      valkey:");
            yaml.AppendLine("        condition: service_healthy");
            yaml.AppendLine("    image: " + Image(BuildRegistry, "halcyon-simulator", BuildTag));
            yaml.AppendLine("    environment:");
            yaml.AppendLine("      HALCYON__INVENTORYSERVICE__PUBLIC_URL: http://" + BalancerHost + ":8004");
            yaml.AppendLine("      HALCYON__INVENTORYSERVICE__CONTROL_URL: http://inventory-lb:8005");
            yaml.AppendLine("      HALCYON__ADMINAPI__LISTEN: \"*:9708\"");
            yaml.AppendLine("      HALCYON__NETWORK__HTTP_LISTENER_PORT: \"" + SparePort + "\"");
            yaml.AppendLine("      HALCYON_HEALTHCHECK_URL: http://127.0.0.1:" + SparePort + "/health/ready");
            yaml.AppendLine("      HALCYON__STARTUP__SEED_OAR: \"\"");
            yaml.AppendLine("    volumes: !override");
            yaml.AppendLine("      - " + Path.Combine(RepositoryRoot(), "deploy", "compose", "config", "simulator", "Halcyon.toml") + ":/config/Halcyon.toml:ro");
            yaml.AppendLine("      - " + SpareRegionsDirectory + ":/config/Regions:ro");
            yaml.AppendLine("      - region-spare-data:/data");
            yaml.AppendLine("volumes:");
            yaml.AppendLine("  region-spare-data: {}");
            File.WriteAllText(m_overlay, yaml.ToString());
        }

        private string[] Files { get { return m_baseFiles.Concat(new[] { m_overlay }).ToArray(); } }

        public ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            List<string> all = new List<string> { "compose", "-p", Project };
            foreach (string file in Files)
            {
                all.Add("-f");
                all.Add(file);
            }
            all.AddRange(arguments);
            return Run(limit, "docker", all.ToArray());
        }

        /// <summary>Starts the grid on the previous release: every service the test needs and what they wait for (MySQL, the schema steps, the store, the asset server).</summary>
        public void UpOnThePreviousRelease()
        {
            m_up = true;
            ProcessResult up = Compose(TimeSpan.FromMinutes(15), "up", "-d", "--wait", "--quiet-pull", "userserver", "gridserver", "messagingserver", "aperture", "inventoryserver-1", "inventoryserver-2", "inventory-lb",
                "offlinemessages", "gridpages", "region-a", "region-b");
            Assert.That(up.ExitCode, Is.EqualTo(0), "docker compose up --wait failed (are the previous release's images public and pullable, and the build's images made with `mise run images:build:rolling`?)\n" + up.Output + "\n" + Logs());
        }

        /// <summary>
        /// Puts one service on the build's image and starts it in place of the old one: the old container is stopped by SIGTERM (readiness first, the drain: Compose waits as long as its
        /// <c>stop_grace_period</c>), the new one created and started, and Compose waits for it to be healthy (<c>/health/ready</c>). Nothing else is touched (<c>--no-deps</c>). Returns how long it took.
        /// </summary>
        public TimeSpan Roll(string service)
        {
            m_onBuild.Add(service);
            WriteOverlay();
            Stopwatch stopwatch = Stopwatch.StartNew();
            ProcessResult up = Compose(TimeSpan.FromMinutes(10), "up", "-d", "--no-deps", "--wait", "--quiet-pull", service);
            stopwatch.Stop();
            Assert.That(up.ExitCode, Is.EqualTo(0), "the build's " + service + " did not become healthy\n" + up.Output + "\n" + Logs(service));
            return stopwatch.Elapsed;
        }

        /// <summary>The reverse: the service goes back to the previous release's image, started the same way.</summary>
        public TimeSpan RollBack(string service)
        {
            m_onBuild.Remove(service);
            WriteOverlay();
            Stopwatch stopwatch = Stopwatch.StartNew();
            ProcessResult up = Compose(TimeSpan.FromMinutes(10), "up", "-d", "--no-deps", "--wait", "--quiet-pull", service);
            stopwatch.Stop();
            Assert.That(up.ExitCode, Is.EqualTo(0), "the previous release's " + service + " did not become healthy on the newer schema\n" + up.Output + "\n" + Logs(service));
            return stopwatch.Elapsed;
        }

        /// <summary>Runs one of the schema tool's steps (<c>db-init-core</c> or <c>db-init-rdb</c> with its command replaced) on the build's image, as the operator runs it (ADR 0047 point 1, step 1).</summary>
        public ProcessResult UpgradeSchema(string type)
        {
            m_onBuild.Add("db-init-" + type);
            WriteOverlay();
            return Compose(TimeSpan.FromMinutes(10), "run", "--rm", "--no-deps", "db-init-" + type, "--upgrade", "--type", type, "--host", "mysql", "--user", "root", "--password", "halcyon-test-root");
        }

        /// <summary>The image a service's container was made from (the tag it runs).</summary>
        public string ImageOf(string service)
        {
            ProcessResult inspect = Run(TimeSpan.FromSeconds(30), "docker", "inspect", "--format", "{{.Config.Image}}", ContainerOf(service));
            return inspect.Output.Trim();
        }

        public string ContainerOf(string service)
        {
            return Compose(TimeSpan.FromSeconds(30), "ps", "-a", "-q", service).Output.Trim();
        }

        /// <summary>A line per container of the project, "service state health", for the failure messages and the checks.</summary>
        public string[] States()
        {
            ProcessResult ps = Compose(TimeSpan.FromSeconds(60), "ps", "-a", "--format", "{{.Service}} {{.State}} {{.Health}} {{.ExitCode}}");
            return ps.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => Regex.Replace(l, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty).Trim()).Where(l => l.Split(' ').Length >= 3).ToArray();
        }

        public string Logs(string service = null)
        {
            ProcessResult logs = service == null
                ? Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "120")
                : Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "400", service);
            return Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        /// <summary>What a service logged in the last <paramref name="seconds"/> seconds.</summary>
        public string RecentLogs(string service, int seconds)
        {
            ProcessResult logs = Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--since", seconds + "s", service);
            return Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        /// <summary>The whole log of a service since it was created.</summary>
        public string FullLogs(string service)
        {
            ProcessResult logs = Compose(TimeSpan.FromMinutes(2), "logs", "--no-color", service);
            return Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        /// <summary>Runs a statement as root in the grid's MySQL and returns its rows, tab separated.</summary>
        public string Mysql(string database, string sql)
        {
            ProcessResult result = Compose(TimeSpan.FromSeconds(60), "exec", "-T", "-e", "MYSQL_PWD=halcyon-test-root", "mysql", "mysql", "-uroot", "-N", database, "-e", sql);
            Assert.That(result.ExitCode, Is.EqualTo(0), "mysql: " + result.Output);
            return result.Output;
        }

        public long Count(string database, string sql)
        {
            return long.Parse(Mysql(database, sql).Trim());
        }

        /// <summary>HAProxy's own count of the requests each inventory copy answered (its stats page, inside its container).</summary>
        public Dictionary<string, int> InventoryServedByCopy()
        {
            ProcessResult stats = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("inventory-lb"), "wget", "-q", "-O", "-", "http://127.0.0.1:8404/stats;csv");
            Assert.That(stats.ExitCode, Is.EqualTo(0), stats.Output);
            Dictionary<string, int> served = new Dictionary<string, int>();
            string[] header = null;
            foreach (string line in stats.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] columns = line.TrimEnd('\r').Split(',');
                if (line.StartsWith("#"))
                {
                    header = columns;
                    continue;
                }
                if (header == null || columns.Length < header.Length - 1 || columns[0] != "inventory" || !columns[1].StartsWith("inventoryserver-"))
                    continue;
                served[columns[1]] = int.Parse(columns[Array.IndexOf(header, "stot")]);
            }
            return served;
        }

        public void Dispose()
        {
            // By the project's name alone: the files are not needed to take a project down, and a broken overlay must not leave the grid running.
            if (m_up)
                Run(TimeSpan.FromMinutes(5), "docker", "compose", "-p", Project, "down", "--volumes", "--remove-orphans");
            foreach (KeyValuePair<string, string> pair in m_savedEnvironment)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            try
            {
                if (System.IO.Directory.Exists(m_directory))
                    System.IO.Directory.Delete(m_directory, true);
            }
            catch (IOException)
            {
                // A file Docker made as root in a mounted folder: left for the next `mise run clean` of artifacts.
            }
        }
    }
}

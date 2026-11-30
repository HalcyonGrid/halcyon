using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The numbers the map lab's README asks for (handoff brief 107, decision 2 and stage 3): how long the whole seeded grid takes to be ready (<c>up --wait</c> from nothing, images already built),
    /// how much memory each region container holds when the grid has been idle for two minutes, and what the two taken-down regions free. It brings up its own grid (project <c>halcyon-maplab-measure-ID</c>, the
    /// ports of the Compose test grid, so no grid of yours may be up), writes a table to the test output and to <c>artifacts/maplab-measurements.txt</c>, and always takes the grid down with its volumes.
    ///
    /// <c>[Explicit]</c>: it is a measurement, not a check, it takes about ten minutes, and it wants a quiet machine. Run it by hand, after <c>mise run seed:build</c> and <c>mise run images:build:all</c>:
    /// <c>dotnet test tests/Halcyon.ContainerTests --filter "FullyQualifiedName~MapLabMeasurementTests"</c> (an explicit test runs when it is selected by name). <c>HALCYON_MEASURE_IDLE_SECONDS</c> changes the idle
    /// time (default 120). The comparison with the grid before the lab is the same <c>time docker compose up --wait</c> and <c>docker stats</c> on a checkout of <c>b581566d</c>: the commands are in the README.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Explicit("A measurement for deploy/compose/maplab/README.md: brings up the whole seeded grid, waits two minutes and reads docker stats; run it by hand on a quiet machine")]
    public class MapLabMeasurementTests
    {
        private static readonly TimeSpan UpTimeLimit = TimeSpan.FromMinutes(20);

        private string m_composeFile;
        private string m_project;
        private TimeSpan m_upTime;
        private readonly Dictionary<string, string> m_environment = new Dictionary<string, string>();

        [OneTimeSetUp]
        public void BringUpTheGridWithTheSeedAndTimeIt()
        {
            string seed = Path.Combine(RepositoryRoot(), "artifacts", "seed");
            Assert.That(File.Exists(Path.Combine(seed, "maplab-manifest.json")), Is.True, "Run `mise run seed:build` first.");
            m_composeFile = Path.Combine(RepositoryRoot(), "deploy", "compose", "compose.yaml");
            m_project = "halcyon-maplab-measure-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            m_environment["HALCYON_SEED"] = "1";
            m_environment["HALCYON_SEED_DIR"] = seed;
            foreach (KeyValuePair<string, string> pair in m_environment)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);

            // The images are built and the third-party ones pulled before this runs (a gate run just before it does that): what is timed is the grid starting, not Docker fetching.
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull");
            m_upTime = clock.Elapsed;
            Assert.That(up.ExitCode, Is.EqualTo(0), "docker compose up --wait failed (is another grid using ports 8000, 8002, 8004, 9000 and 9001, and are the images built with `mise run images:build:all`?)\n" + up.Output);
        }

        [OneTimeTearDown]
        public void TakeDownTheGrid()
        {
            if (m_project != null)
                Compose(TimeSpan.FromMinutes(5), "down", "--volumes", "--remove-orphans");

            foreach (string name in m_environment.Keys)
                Environment.SetEnvironmentVariable(name, null);
        }

        [Test]
        public void StartUpTimeAndIdleMemoryPerRegionBeforeAndAfterTheTakeDownStep()
        {
            int idleSeconds = int.TryParse(Environment.GetEnvironmentVariable("HALCYON_MEASURE_IDLE_SECONDS"), out int configured) ? configured : 120;
            System.Threading.Thread.Sleep(TimeSpan.FromSeconds(idleSeconds));

            Dictionary<string, double> allUp = MemoryMiB();

            // The step as the grid tasks run it, timed.
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            ProcessResult step = Run(TimeSpan.FromMinutes(5), "sh", Path.Combine(RepositoryRoot(), "deploy", "compose", "maplab", "take-down.sh"), "docker", "compose", "-p", m_project, "-f", m_composeFile);
            TimeSpan stepTime = clock.Elapsed;
            Assert.That(step.ExitCode, Is.EqualTo(0), step.Output);

            Dictionary<string, double> afterStep = MemoryMiB();

            StringBuilder report = new StringBuilder();
            report.AppendLine("Map lab measurements, " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) + ", project " + m_project);
            report.AppendLine(MachineMemory());
            report.AppendLine();
            report.AppendLine("Start-up: `docker compose up --wait` from nothing, images present: " + m_upTime.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s ("
                + MapLab.AllRegionServices.Length + " region containers, " + allUp.Count + " containers in all)");
            report.AppendLine("The take-down step (stop 09, kill 0a, three database reads): " + stepTime.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s");
            report.AppendLine();
            report.AppendLine("Memory in MiB (docker stats --no-stream) after " + idleSeconds + " s idle with every service up, and after the step (a stopped container holds none):");
            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,-42} {1,10} {2,12}", "container", "all up", "after step"));
            foreach (string name in allUp.Keys.OrderBy(n => n, StringComparer.Ordinal))
                report.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0,-42} {1,10:F1} {2,12}", name, allUp[name], afterStep.TryGetValue(name, out double after) ? after.ToString("F1", CultureInfo.InvariantCulture) : "(down)"));

            double regionsUp = Sum(allUp, "-region-");
            double lab = Sum(allUp, "-region-lab-");
            report.AppendLine();
            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "Regions: {0:F1} MiB in {1} containers (the two test regions {2:F1}, the eleven lab regions {3:F1}, {4:F1} each on average)",
                regionsUp, allUp.Keys.Count(k => k.Contains("-region-")), regionsUp - lab, lab, lab / Math.Max(1, allUp.Keys.Count(k => k.Contains("-region-lab-")))));
            report.AppendLine(string.Format(CultureInfo.InvariantCulture, "Whole grid: {0:F1} MiB with everything up, {1:F1} MiB after the step", allUp.Values.Sum(), afterStep.Values.Sum()));

            TestContext.Out.WriteLine(report.ToString());
            string file = Path.Combine(RepositoryRoot(), "artifacts", "maplab-measurements.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, report.ToString());
            TestContext.Progress.WriteLine("Wrote " + file);
        }

        private static double Sum(Dictionary<string, double> memory, string part)
        {
            return memory.Where(p => p.Key.Contains(part)).Sum(p => p.Value);
        }

        /// <summary>Memory use of every running container of the project, by container name, in MiB.</summary>
        private Dictionary<string, double> MemoryMiB()
        {
            ProcessResult ids = Compose(TimeSpan.FromSeconds(60), "ps", "-q");
            string[] containers = ids.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).Where(l => Regex.IsMatch(l, "^[0-9a-f]{12,64}$")).ToArray();
            Assert.That(containers, Is.Not.Empty, "docker compose ps -q listed no running container\n" + ids.Output);

            List<string> arguments = new List<string> { "stats", "--no-stream", "--format", "{{.Name}}|{{.MemUsage}}" };
            arguments.AddRange(containers);
            ProcessResult stats = Run(TimeSpan.FromMinutes(2), "docker", arguments.ToArray());
            Assert.That(stats.ExitCode, Is.EqualTo(0), stats.Output);

            Dictionary<string, double> result = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (string line in stats.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = line.Trim().Split('|');
                if (parts.Length == 2)
                    result[parts[0]] = ParseMiB(parts[1].Split('/')[0].Trim());
            }

            return result;
        }

        /// <summary>"123.4MiB", "1.2GiB", "800KiB" or "12MB" (docker's own units) as mebibytes.</summary>
        internal static double ParseMiB(string text)
        {
            Match m = Regex.Match(text, @"^([0-9]+(?:\.[0-9]+)?)\s*([A-Za-z]+)$");
            Assert.That(m.Success, Is.True, "cannot read the memory figure '" + text + "'");
            double value = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            switch (m.Groups[2].Value)
            {
                case "B": return value / (1024 * 1024);
                case "KiB": return value / 1024;
                case "MiB": return value;
                case "GiB": return value * 1024;
                case "kB": return value * 1000 / (1024 * 1024);
                case "MB": return value * 1000 * 1000 / (1024 * 1024);
                case "GB": return value * 1000 * 1000 * 1000 / (1024 * 1024);
                default:
                    Assert.Fail("unknown memory unit in '" + text + "'");
                    return 0;
            }
        }

        private static string MachineMemory()
        {
            try
            {
                string line = File.ReadAllLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemTotal:", StringComparison.Ordinal));
                if (line != null)
                {
                    double kib = double.Parse(Regex.Match(line, "[0-9]+").Value, CultureInfo.InvariantCulture);
                    return "Machine memory: " + (kib / 1024 / 1024).ToString("F1", CultureInfo.InvariantCulture) + " GiB (MemTotal); the brief's limit is a grid that does not fit a 16 GiB machine with a viewer running";
                }
            }
            catch (IOException)
            {
            }

            return "Machine memory: not read (no /proc/meminfo)";
        }

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            List<string> all = new List<string> { "compose", "-p", m_project, "-f", m_composeFile };
            all.AddRange(arguments);
            return Run(limit, "docker", all.ToArray());
        }
    }
}

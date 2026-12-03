using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    [TestFixture]
    public class SystemdTests
    {
        private string m_dir;

        [SetUp]
        public void MakeDirectory()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-systemd-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void RemoveDirectory()
        {
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        private GridPlan Plan(params (string, string)[] changes)
        {
            List<(string, string)> all = new List<(string, string)> { ("emit", "systemd"), ("output", m_dir + "/grid"), ("regions", "2"), ("service-user", Environment.UserName.Replace('.', '_').Replace('-', '_')), ("install-dir", m_dir + "/opt") };
            all.AddRange(changes);
            GridAnswers a = GridAnswers.From(Answers.Good(all.ToArray()), Answers.GoodSecrets());
            Assert.That(a.Problems, Is.Empty, string.Join("\n", a.Problems));
            return GridPlanTests.PlanOf(a);
        }

        /// <summary>A unit file as sections of key and value lines (a key may repeat).</summary>
        private static Dictionary<string, List<KeyValuePair<string, string>>> Parse(string text)
        {
            Dictionary<string, List<KeyValuePair<string, string>>> sections = new Dictionary<string, List<KeyValuePair<string, string>>>();
            List<KeyValuePair<string, string>> current = null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;
                if (line[0] == '[')
                {
                    current = new List<KeyValuePair<string, string>>();
                    sections[line] = current;
                    continue;
                }
                int equals = line.IndexOf('=');
                Assert.That(equals, Is.GreaterThan(0), "not a key=value line: " + line);
                current.Add(new KeyValuePair<string, string>(line.Substring(0, equals), line.Substring(equals + 1)));
            }
            return sections;
        }

        private static string Key(Dictionary<string, List<KeyValuePair<string, string>>> unit, string section, string key) =>
            unit[section].Where(p => p.Key == key).Select(p => p.Value).SingleOrDefault();

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void ThereIsOneUnitForEveryProcessAndATargetThatWantsThemAll()
        {
            GridPlan plan = Plan();

            string[] units = plan.Files.Where(f => f.Path.StartsWith("systemd/", StringComparison.Ordinal)).Select(f => f.Path).ToArray();

            Assert.That(units, Is.EquivalentTo(plan.Services.Select(s => "systemd/halcyon-" + s.Name + ".service").Concat(new[] { "systemd/halcyon.target" })));
            string target = plan.Files.Single(f => f.Path == "systemd/halcyon.target").Content;
            foreach (ServiceSpec service in plan.Services)
                Assert.That(target, Does.Contain("halcyon-" + service.Name + ".service"));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void EveryUnitRestartsOnTheRestartCodeAndStaysStoppedOnTheShutdownCodeWithTheGracePeriodOfItsKind()
        {
            GridPlan plan = Plan();

            foreach (ServiceSpec service in plan.Services)
            {
                var unit = Parse(plan.Files.Single(f => f.Path == "systemd/halcyon-" + service.Name + ".service").Content);
                Assert.That(Key(unit, "[Service]", "Restart"), Is.EqualTo("on-failure"), service.Name);
                Assert.That(Key(unit, "[Service]", "SuccessExitStatus"), Is.EqualTo("64"), service.Name);
                Assert.That(Key(unit, "[Service]", "RestartSec"), Is.EqualTo("10"), service.Name);
                Assert.That(Key(unit, "[Service]", "RestartSteps"), Is.EqualTo("5"));
                Assert.That(Key(unit, "[Service]", "RestartMaxDelaySec"), Is.EqualTo("300"));
                Assert.That(Key(unit, "[Service]", "TimeoutStopSec"), Is.EqualTo(service.IsRegion ? "60" : "30"), service.Name);
                Assert.That(unit["[Service]"].Select(p => p.Key), Does.Not.Contain("RestartPreventExitStatus"), service.Name + ": exit 1 is not only a start-up problem (the unit's comment and docs say why)");
                Assert.That(Key(unit, "[Unit]", "StartLimitBurst"), Is.EqualTo("20"), "a start-up problem that repeats ends in failed");
                Assert.That(Key(unit, "[Unit]", "StartLimitIntervalSec"), Is.EqualTo("600"));
                Assert.That(Key(unit, "[Service]", "Type"), Is.EqualTo("simple"));
                Assert.That(Key(unit, "[Install]", "WantedBy"), Is.EqualTo("halcyon.target"));
            }
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void EveryUnitIsSandboxedToItsOwnDataDirectory()
        {
            GridPlan plan = Plan();
            string output = Path.GetFullPath(m_dir + "/grid");

            foreach (ServiceSpec service in plan.Services)
            {
                var unit = Parse(plan.Files.Single(f => f.Path == "systemd/halcyon-" + service.Name + ".service").Content);
                foreach ((string key, string value) in new[]
                {
                    ("ProtectSystem", "strict"), ("ReadWritePaths", output + "/data/" + service.Name), ("ProtectHome", "true"), ("PrivateDevices", "true"), ("ProtectKernelTunables", "true"),
                    ("ProtectKernelModules", "true"), ("ProtectControlGroups", "true"), ("RestrictSUIDSGID", "true"), ("RestrictNamespaces", "true"), ("LockPersonality", "true"),
                    ("CapabilityBoundingSet", ""), ("AmbientCapabilities", ""), ("RestrictAddressFamilies", "AF_INET AF_INET6 AF_UNIX"), ("UMask", "0077"), ("NoNewPrivileges", "true"), ("PrivateTmp", "true"),
                })
                    Assert.That(Key(unit, "[Service]", key), Is.EqualTo(value), service.Name + " " + key);
                Assert.That(unit["[Service]"].Select(p => p.Key), Does.Not.Contain("MemoryDenyWriteExecute"), "the JIT");
                Assert.That(Key(unit, "[Service]", "ReadWritePaths"), Does.Not.Contain(" "), "a region may write its own directory and nothing shared");
            }
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void AUnitNamesItsExecutableItsConfigurationAndDataDirectoriesAndItsSecretFileOnly()
        {
            GridPlan plan = Plan();
            string output = Path.GetFullPath(m_dir + "/grid");

            var user = Parse(plan.Files.Single(f => f.Path == "systemd/halcyon-userserver.service").Content);
            Assert.That(Key(user, "[Service]", "ExecStart"), Is.EqualTo(m_dir + "/opt/Halcyon.UserServer -background=true"));
            Assert.That(Key(user, "[Service]", "EnvironmentFile"), Is.EqualTo(output + "/secrets/userserver.env"));
            Assert.That(Key(user, "[Service]", "WorkingDirectory"), Is.EqualTo(m_dir + "/opt"));
            Assert.That(user["[Service]"].Select(p => p.Value), Has.Some.EqualTo("\"HALCYON_CONFIG_DIR=" + output + "/config/userserver\""));
            Assert.That(user["[Service]"].Select(p => p.Value), Has.Some.EqualTo("\"HALCYON_DATA_DIR=" + output + "/data/userserver\""));
            Assert.That(user["[Service]"].Select(p => p.Value), Has.Some.EqualTo("\"HALCYON__ADMINAPI__LISTEN=127.0.0.1:9701\""), "the API is on the loopback address of the machine");

            var region = Parse(plan.Files.Single(f => f.Path == "systemd/halcyon-region-9001.service").Content);
            Assert.That(Key(region, "[Service]", "ExecStart"), Is.EqualTo(m_dir + "/opt/Halcyon -background=true -config_master=" + m_dir + "/opt/Halcyon.sample.toml"));
            Assert.That(Key(region, "[Service]", "EnvironmentFile"), Is.EqualTo(output + "/secrets/regions.env"));
            Assert.That(region["[Service]"].Select(p => p.Value), Has.Some.EqualTo("\"HALCYON__NETWORK__HTTP_LISTENER_PORT=9001\""));
            Assert.That(Key(region, "[Unit]", "After"), Does.Contain("halcyon-aperture.service").And.Contain("halcyon-inventoryserver.service"));

            var aperture = Parse(plan.Files.Single(f => f.Path == "systemd/halcyon-aperture.service").Content);
            Assert.That(Key(aperture, "[Service]", "ExecStart"), Is.EqualTo(m_dir + "/opt/aperture -config=" + output + "/config/aperture/aperture.toml"));
            Assert.That(aperture["[Service]"].Select(p => p.Value), Has.Some.EqualTo("\"HALCYON__ASSETSREAD__CACHEPATH=" + output + "/data/aperture/cache\""));

            var offline = Parse(plan.Files.Single(f => f.Path == "systemd/halcyon-offlinemessages.service").Content);
            Assert.That(offline["[Service]"].Select(p => p.Value), Has.Some.EqualTo("\"HALCYON__OFFLINEMESSAGES__LISTEN_ADDRESS=127.0.0.1\""), "an internal service on the same machine listens on loopback");
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void NoUnitHoldsASecretOrQuotesAnyOfThem()
        {
            GridPlan plan = GridPlanTests.PlanOf(GridPlanTests.WithEverything(("output", m_dir + "/grid")));
            List<string> secrets = plan.Secrets.All.Values.Concat(new[] { "whip-password-1", "xmpp-password-1" }).ToList();

            foreach (PlannedFile unit in plan.Files.Where(f => f.Path.StartsWith("systemd/", StringComparison.Ordinal)))
            {
                Assert.That(unit.Secret, Is.False);
                foreach (string secret in secrets)
                    Assert.That(unit.Content, Does.Not.Contain(secret), unit.Path);
                Assert.That(unit.Content, Does.Not.Contain("CONNECTION"), unit.Path + " must not set a connection string itself");
            }
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void APercentSignInAValueIsDoubledAndTheUnitStillHasOneAssignmentPerLine()
        {
            GridPlan plan = Plan(("metrics", "http://otel.internal:4318/v1?a=b%20c"));

            string unit = plan.Files.Single(f => f.Path == "systemd/halcyon-userserver.service").Content;

            Assert.That(unit, Does.Contain("\"HALCYON__METRICS__OTLP_ENDPOINT=http://otel.internal:4318/v1?a=b%%20c\""));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void AHostilePathCannotReachAUnitBecauseTheAnswerIsRefusedAndTheExecWordIsEscapedAnyway()
        {
            Assert.That(GridAnswers.From(Answers.Good(("emit", "systemd"), ("output", "/srv/a b")), Answers.GoodSecrets()).Problems, Is.Not.Empty);

            // A path with a percent sign cannot be an answer, but a unit that did name one would still read it as one.
            GridPlan plan = Plan(("install-dir", "/opt/ha-lcyon"));
            Assert.That(plan.Files.Single(f => f.Path == "systemd/halcyon-gridserver.service").Content, Does.Not.Contain("$").And.Not.Contain("%%"), "nothing in a plain path needs escaping");
            Assert.That(SystemdRenderer.ExecWord("/opt/a b/c%d$e"), Is.EqualTo("\"/opt/a b/c%%d$$e\""));
            Assert.That(SystemdRenderer.ExecWord("/opt/plain"), Is.EqualTo("/opt/plain"));
            Assert.That(SystemdRenderer.ExecWord("/opt/q\"x"), Is.EqualTo("\"/opt/q\\\"x\""));
        }

        [TestCase("plain/path-1.2_x", "plain/path-1.2_x")]
        [TestCase("a b", "'a b'")]
        [TestCase("a$(id)", "'a$(id)'")]
        [TestCase("a;b", "'a;b'")]
        [TestCase("it's", "'it'\\''s'")]
        [TestCase("", "''")]
        [TestCase("`id`", "'`id`'")]
        public void APrintedWordIsQuotedForAShellUnlessItIsPlain(string word, string expected)
        {
            Assert.That(Summary.ShellQuote(word), Is.EqualTo(expected));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void OnlyAbsolutePathsOfALinuxMachineAreUnitPaths()
        {
            GridAnswers relative = GridAnswers.From(Answers.Good(("emit", "systemd"), ("output", "grid")), Answers.GoodSecrets());

            Assert.That(GridPlanner.Check(relative), Is.Empty, "a relative path is made absolute against the current directory");
        }

        // ---- against systemd itself -------------------------------------------------------------------------------------------------------------------------

        private static bool HasTool(string name)
        {
            try
            {
                using Process p = Process.Start(new ProcessStartInfo(name, "--version") { RedirectStandardOutput = true, RedirectStandardError = true });
                p.WaitForExit(10000);
                return p.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        [Test]
        public void SystemdAnalyzeVerifyAcceptsEveryGeneratedUnitAndTheTarget()
        {
            Assume.That(OperatingSystem.IsLinux() && HasTool("systemd-analyze"), "systemd-analyze is not available here: the syntax tests above are what ran");
            GridPlan plan = Plan();
            new OutputWriter(m_dir + "/grid", false, false).Write(plan.Files);
            Directory.CreateDirectory(m_dir + "/opt");
            foreach (string exe in plan.Services.Select(s => s.Executable).Distinct())
            {
                File.WriteAllText(m_dir + "/opt/" + exe, "#!/bin/sh\nexit 0\n");
                File.SetUnixFileMode(m_dir + "/opt/" + exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            List<string> files = Directory.EnumerateFiles(m_dir + "/grid/systemd").ToList();
            ProcessStartInfo start = new ProcessStartInfo("systemd-analyze") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add("verify");
            foreach (string file in files)
                start.ArgumentList.Add(file);
            using Process verify = Process.Start(start);
            string output = verify.StandardOutput.ReadToEnd() + verify.StandardError.ReadToEnd();
            verify.WaitForExit(60000);

            Assert.That(verify.ExitCode, Is.EqualTo(0), output);
            // systemd-analyze also prints what it finds wrong with the machine's own units (a CI runner's xfs_scrub_all.service warns about a key removed in a newer systemd), which are no concern of ours:
            // only a line that names a generated unit, or the directory they are in, is a warning about what was generated.
            string[] ours = files.Select(Path.GetFileName).Append(m_dir).ToArray();
            string[] aboutOurs = output.Split('\n').Where(line => ours.Any(name => line.Contains(name, StringComparison.Ordinal))).ToArray();
            Assert.That(aboutOurs, Is.Empty, "no warning either: " + output);
        }

        [Test]
        public void UnderTheGeneratedKeys63RestartsAndZeroAnd64StayStopped()
        {
            Assume.That(OperatingSystem.IsLinux() && HasTool("systemd-run"), "systemd-run is not available here");
            GridPlan plan = Plan();
            var unit = Parse(plan.Files.Single(f => f.Path == "systemd/halcyon-gridserver.service").Content);
            string[] keys = { "Restart", "SuccessExitStatus", "RestartSec" };

            // The generated keys, with a shorter RestartSec so that the test does not wait five seconds a time; a stub that exits with the next code of a list.
            (string Codes, int Runs, string Why)[] cases =
            {
                ("63 63 0", 3, "63 is restarted, twice, and 0 ends it"),
                ("64", 1, "64 is a clean stop: not restarted"),
                ("0", 1, "0 (systemctl stop) is not restarted"),
                ("63 64", 2, "63 restarts and then 64 stays stopped"),
                ("1 0", 2, "1 is restarted too (a stop that failed, or a fault: docs/setting-up-a-grid.md)"),
                ("137 0", 2, "a kill is restarted"),
            };

            foreach ((string codes, int runs, string why) in cases)
            {
                string stub = Path.Combine(m_dir, "stub-" + Guid.NewGuid().ToString("N") + ".sh");
                string counter = stub + ".count";
                Directory.CreateDirectory(m_dir);
                File.WriteAllText(stub, "#!/bin/sh\nn=$(cat " + counter + " 2>/dev/null || echo 0)\nn=$((n+1))\necho $n > " + counter + "\nset -- " + codes + "\nshift $((n-1))\nexit ${1:-0}\n");
                File.SetUnixFileMode(stub, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

                ProcessStartInfo start = new ProcessStartInfo("systemd-run") { RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (string a in new[] { "--user", "--wait", "--collect", "--quiet", "-p", "Restart=" + Key(unit, "[Service]", "Restart"), "-p", "SuccessExitStatus=" + Key(unit, "[Service]", "SuccessExitStatus"), "-p", "RestartSec=1", "-p", "StartLimitBurst=20", "-p", "StartLimitIntervalSec=600", stub })
                    start.ArgumentList.Add(a);
                using Process run = Process.Start(start);
                string output = run.StandardOutput.ReadToEnd() + run.StandardError.ReadToEnd();
                Assert.That(run.WaitForExit(120000), Is.True, codes);

                Assert.That(int.Parse(File.ReadAllText(counter).Trim()), Is.EqualTo(runs), codes + ": " + why + "\n" + output);
            }
            Assert.That(keys.Select(k => Key(unit, "[Service]", k)), Has.None.Null);
        }
    }
}

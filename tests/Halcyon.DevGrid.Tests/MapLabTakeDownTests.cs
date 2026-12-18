using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.DevGrid.Tests
{
    /// <summary>
    /// The map lab's last step (handoff brief 107, stage 3; <c>deploy/compose/maplab/take-down.sh</c>) without Docker: <c>region-lab-09</c> is stopped cleanly and <c>region-lab-0a</c> is killed
    /// after the grid is ready, the step runs again to the same result, and the compose files are shaped for it (no restart for the two, no watch in the developer overlay). The script is run with a
    /// stand-in for the <c>docker compose</c> command line that keeps each region's state in a file and logs its calls; what the real Docker does is for the container tests
    /// (<c>MapLabStatesTests</c>).
    /// </summary>
    [TestFixture]
    public class MapLabTakeDownTests
    {
        private const string Offline = "region-lab-09";
        private const string Crashed = "region-lab-0a";

        private static string RepositoryRoot()
        {
            for (DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                    return directory.FullName;
            }

            throw new InvalidOperationException("Halcyon.slnx not found above " + AppContext.BaseDirectory);
        }

        /// <summary>The text of one service's block of a compose file: from its line to the next service (a line with two spaces and a name) or the end of the services.</summary>
        private static string Service(string file, string name)
        {
            string text = File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "compose", file));
            Match start = Regex.Match(text, "^  " + Regex.Escape(name) + ":\\s*$", RegexOptions.Multiline);
            Assert.That(start.Success, Is.True, name + " is not a service of " + file);
            Match next = Regex.Match(text.Substring(start.Index + start.Length), "^(  [A-Za-z0-9#-]|[a-z])", RegexOptions.Multiline);
            return next.Success ? text.Substring(start.Index, start.Length + next.Index) : text.Substring(start.Index);
        }

        private static readonly string[] LabNumbers = { "01", "02", "03", "04", "05", "06", "07", "08", "09", "0a", "0b", "0c", "0d" };

        [Test]
        public void OnlyTheOfflineAndTheCrashedRegionAreNotRestartedAndThatIsWhyAKilledOneStaysDown()
        {
            foreach (string number in LabNumbers)
            {
                string block = Service("compose.yaml", "region-lab-" + number);
                bool down = number == "09" || number == "0a";
                if (down)
                    Assert.That(block, Does.Contain("restart: \"no\""), "region-lab-" + number + " must not be started again by Docker: a killed container under unless-stopped would be");
                else
                    Assert.That(block, Does.Not.Contain("restart:"), "region-lab-" + number + " keeps the grid's restart policy (unless-stopped)");
            }
        }

        [Test]
        public void TheDeveloperOverlayWatchesEveryLabRegionButTheTwoThatAreTakenDownSoABuildDoesNotStartThemAgain()
        {
            foreach (string number in LabNumbers)
            {
                string block = Service("compose.dev.yaml", "region-lab-" + number);
                if (number == "09" || number == "0a")
                    Assert.That(block, Does.Not.Contain("develop:"), "region-lab-" + number);
                else
                    Assert.That(block, Does.Contain("watch:"), "region-lab-" + number);
            }
        }

        [Test]
        public void TheContainerTestsExpectExactlyTheRegionsTheDeveloperOverlayWatchesToRestart()
        {
            // The developer-grid container test waits for MapLab.Watched to restart when the simulator's output changes. That list must be the overlay's regions with a watch entry, no more and no fewer.
            string overlay = File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "compose", "compose.dev.yaml"));
            List<string> watched = new List<string>();
            List<string> unwatched = new List<string>();
            foreach (Match m in Regex.Matches(overlay, "^  (region-[a-z0-9-]+):\\s*$", RegexOptions.Multiline))
                (Regex.IsMatch(Service("compose.dev.yaml", m.Groups[1].Value), "^\\s+watch:\\s*$", RegexOptions.Multiline) ? watched : unwatched).Add(m.Groups[1].Value);

            string labSource = File.ReadAllText(Path.Combine(RepositoryRoot(), "tests", "Halcyon.ContainerTests", "MapLab.cs"));
            Assert.That(labSource, Does.Contain("Watched = AllRegionServices.Except(TakenDown)"), "MapLab.Watched is derived from the services and the taken-down list");
            Match taken = Regex.Match(labSource, "TakenDown = \\{ ([^}]*) \\}");
            Assert.That(taken.Success, Is.True);
            Assert.That(taken.Groups[1].Value, Is.EqualTo("OfflineService, CrashedService"));
            Assert.That(labSource, Does.Contain("OfflineService = \"" + Offline + "\"").And.Contain("CrashedService = \"" + Crashed + "\""));

            Assert.That(unwatched, Is.EquivalentTo(new[] { Offline, Crashed }), "the overlay's regions without a watch are the two taken down");
            string[] expected = new[] { "region-a", "region-b" }.Concat(LabNumbers.Select(n => "region-lab-" + n)).Except(new[] { Offline, Crashed }).ToArray();
            Assert.That(watched, Is.EquivalentTo(expected), "the regions the overlay watches");

            string developerGrid = File.ReadAllText(Path.Combine(RepositoryRoot(), "tests", "Halcyon.ContainerTests", "DeveloperGridTests.cs"));
            Assert.That(developerGrid, Does.Contain("WaitUntilRestarted(before, MapLab.Watched)"), "the test waits for the watched regions, not every region");
            Assert.That(developerGrid, Does.Not.Contain("WaitUntilRestarted(before, MapLab.AllRegionServices)"));
        }

        [Test]
        public void TheGridTasksRunTheStepAfterTheReadinessWaitAndNeverBefore()
        {
            string mise = File.ReadAllText(Path.Combine(RepositoryRoot(), "mise.toml"));
            foreach (string wait in new[] { "docker compose -f deploy/compose/compose.yaml up --wait", "docker compose -f deploy/compose/compose.yaml --profile metrics up --wait", "tools/Halcyon.DevGrid -- compose up --wait" })
            {
                int up = mise.IndexOf(wait, StringComparison.Ordinal);
                Assert.That(up, Is.GreaterThan(0), wait);
                int step = mise.IndexOf("sh deploy/compose/maplab/take-down.sh", up, StringComparison.Ordinal);
                int blank = mise.IndexOf("echo\n", up, StringComparison.Ordinal);
                Assert.That(step, Is.GreaterThan(up).And.LessThan(blank), "the step follows `" + wait + "` directly, before the ready message");
            }
        }

        [Test]
        public void TheStepNamesTheTwoRegionsAndTheLabsUuidsForThem()
        {
            string script = File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "compose", "maplab", "take-down.sh"));
            Assert.That(script, Does.Contain("OFFLINE=region-lab-09").And.Contain("CRASHED=region-lab-0a"));
            Assert.That(script, Does.Contain("OFFLINE_ID=5d8a2c10-0000-4000-8000-0000000c0009").And.Contain("CRASHED_ID=5d8a2c10-0000-4000-8000-0000000c000a"));
            Assert.That(script, Does.Contain("SIGKILL"), "the crashed region is killed, not stopped");
        }

        #region The script against a stand-in for docker compose

        private sealed class Outcome
        {
            public int ExitCode;
            public string Output;
            public string[] Calls;
        }

        private string m_directory;

        [SetUp]
        public void MakeTheStandIn()
        {
            Assume.That(!OperatingSystem.IsWindows(), "the step is a POSIX shell script");
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-takedown-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);

            // `docker compose` as far as the step uses it: ps (-q --status running, and -a --format), stop, kill and exec; each region's state is "running 0" or "exited CODE" in <service>.state.
            File.WriteAllText(Path.Combine(m_directory, "fakecompose"),
                "#!/bin/sh\n" +
                "echo \"$*\" >> \"$STUB_DIR/calls\"\n" +
                "[ \"$1\" = -p ] && shift 2\n" +
                "cmd=$1; shift\n" +
                "for a; do svc=$a; done\n" +
                "st=$(cat \"$STUB_DIR/$svc.state\" 2>/dev/null)\n" +
                "case \"$cmd\" in\n" +
                "  ps) case \" $* \" in\n" +
                "        *\" -q \"*) case \"$st\" in running*) echo abc123;; esac ;;\n" +
                "        *) [ -n \"$st\" ] && echo \"${st%% *}, exit code ${st##* }\" ;;\n" +
                "      esac ;;\n" +
                "  stop) [ \"$STUB_STOP_FAILS\" = 1 ] || echo \"exited 0\" > \"$STUB_DIR/$svc.state\" ;;\n" +
                "  kill) [ \"$STUB_KILL_FAILS\" = 1 ] || echo \"exited 137\" > \"$STUB_DIR/$svc.state\" ;;\n" +
                "  exec) printf 'a\\t0\\t12\\t1\\t1\\t1\\nb\\t1\\t12\\t1\\t1\\t1\\n' ;;\n" +
                "esac\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(Path.Combine(m_directory, "fakecompose"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        [TearDown]
        public void RemoveTheStandIn()
        {
            if (m_directory != null && Directory.Exists(m_directory))
                Directory.Delete(m_directory, true);
        }

        private void SetState(string service, string state)
        {
            File.WriteAllText(Path.Combine(m_directory, service + ".state"), state + "\n");
        }

        private string StateOf(string service)
        {
            return File.ReadAllText(Path.Combine(m_directory, service + ".state")).Trim();
        }

        private Outcome RunTheStep(bool stopFails = false, bool killFails = false)
        {
            string script = Path.Combine(RepositoryRoot(), "deploy", "compose", "maplab", "take-down.sh");
            ProcessStartInfo start = new ProcessStartInfo("sh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(script);
            start.ArgumentList.Add(Path.Combine(m_directory, "fakecompose"));
            start.ArgumentList.Add("-p");
            start.ArgumentList.Add("halcyon-testgrid");
            start.Environment["STUB_DIR"] = m_directory;
            start.Environment["STUB_STOP_FAILS"] = stopFails ? "1" : "0";
            start.Environment["STUB_KILL_FAILS"] = killFails ? "1" : "0";
            start.Environment["HALCYON_LAB_STOP_TIMEOUT"] = "7";

            using (Process process = Process.Start(start))
            {
                string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
                Assert.That(process.WaitForExit(60000), Is.True, "the step did not end\n" + output);
                string calls = Path.Combine(m_directory, "calls");
                string[] log = File.Exists(calls) ? File.ReadAllLines(calls) : Array.Empty<string>();
                File.Delete(calls);
                return new Outcome { ExitCode = process.ExitCode, Output = output, Calls = log };
            }
        }

        [Test]
        public void ARunningPairIsStoppedCleanlyAndKilledInThatOrderWithTheGraceTheStepWasGiven()
        {
            SetState(Offline, "running 0");
            SetState(Crashed, "running 0");

            Outcome outcome = RunTheStep();

            Assert.That(outcome.ExitCode, Is.EqualTo(0), outcome.Output);
            string[] actions = outcome.Calls.Where(c => c.Contains("stop ") || c.Contains("kill ")).ToArray();
            Assert.That(actions, Is.EqualTo(new[] { "-p halcyon-testgrid stop --timeout 7 " + Offline, "-p halcyon-testgrid kill -s SIGKILL " + Crashed }), "a clean stop of 09, then a SIGKILL of 0a, and nothing else is stopped or killed");
            Assert.That(StateOf(Offline), Is.EqualTo("exited 0"));
            Assert.That(StateOf(Crashed), Is.EqualTo("exited 137"));
            Assert.That(outcome.Output, Does.Contain(Offline + ": exited, exit code 0").And.Contain(Crashed + ": exited, exit code 137"));
            Assert.That(outcome.Output, Does.Contain("database rows before").And.Contain("database rows after"), "the rows are printed before and after");
        }

        [Test]
        public void RunningTheStepAgainChangesNothingAndStillSucceeds()
        {
            SetState(Offline, "running 0");
            SetState(Crashed, "running 0");
            RunTheStep();

            Outcome again = RunTheStep();

            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(again.Calls.Where(c => c.Contains("stop ") || c.Contains("kill ")), Is.Empty, "a region that is down is left alone: nothing stopped, nothing killed");
            Assert.That(again.Output, Does.Contain(Offline + " is not running: left as it is.").And.Contain(Crashed + " is not running: left as it is."));
            Assert.That(StateOf(Offline), Is.EqualTo("exited 0"));
            Assert.That(StateOf(Crashed), Is.EqualTo("exited 137"));
        }

        [Test]
        public void AfterUpStartedThemAgainTheStepTakesThemDownAgain()
        {
            SetState(Offline, "running 0");
            SetState(Crashed, "running 0");
            RunTheStep();

            // `docker compose up --wait` starts both again (the seed marker keeps the seed from running twice).
            SetState(Offline, "running 0");
            SetState(Crashed, "running 0");
            Outcome outcome = RunTheStep();

            Assert.That(outcome.ExitCode, Is.EqualTo(0), outcome.Output);
            Assert.That(outcome.Calls.Count(c => c.Contains("stop ") || c.Contains("kill ")), Is.EqualTo(2));
            Assert.That(StateOf(Offline), Is.EqualTo("exited 0"));
            Assert.That(StateOf(Crashed), Is.EqualTo("exited 137"));
        }

        [Test]
        public void OnlyTheRunningOneIsTouchedWhenTheOtherIsAlreadyDown()
        {
            SetState(Offline, "exited 0");
            SetState(Crashed, "running 0");

            Outcome outcome = RunTheStep();

            Assert.That(outcome.ExitCode, Is.EqualTo(0), outcome.Output);
            Assert.That(outcome.Calls.Where(c => c.Contains("stop ") || c.Contains("kill ")), Is.EqualTo(new[] { "-p halcyon-testgrid kill -s SIGKILL " + Crashed }));
        }

        [Test]
        public void ARegionThatIsStillRunningAfterItsStopFailsTheStepAndSaysWhich()
        {
            SetState(Offline, "running 0");
            SetState(Crashed, "running 0");

            Outcome outcome = RunTheStep(stopFails: true);

            Assert.That(outcome.ExitCode, Is.EqualTo(1), outcome.Output);
            Assert.That(outcome.Output, Does.Contain(Offline + " is still running."));
            Assert.That(StateOf(Crashed), Is.EqualTo("exited 137"), "the other region is still taken down");
        }

        [Test]
        public void NoComposeCommandIsAUsageError()
        {
            string script = Path.Combine(RepositoryRoot(), "deploy", "compose", "maplab", "take-down.sh");
            ProcessStartInfo start = new ProcessStartInfo("sh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(script);
            using (Process process = Process.Start(start))
            {
                process.StandardError.ReadToEnd();
                process.StandardOutput.ReadToEnd();
                Assert.That(process.WaitForExit(30000), Is.True);
                Assert.That(process.ExitCode, Is.EqualTo(2));
            }
        }

        #endregion
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Leap;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The verbs of stage C at the command line (brief 51): <c>viewer</c> prints the exact command and does not run it, runs it only when told, and has no unattended mode; <c>trigger</c> writes one line to the private pipe;
    /// <c>drive</c> refuses an unattended run for Second Life before it reads a byte; and <c>reduce --driver-log</c> merges the driver's log. The viewer is a script that writes its arguments to a file.
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class LeapVerbsTests
    {
        private const long Base = 1_700_000_000_000_000L;
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        private static string NewDirectory(string prefix)
        {
            string d = Path.Combine(Path.GetTempPath(), prefix + Path.GetRandomFileName());
            Directory.CreateDirectory(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return d;
        }

        private static (int code, string output, string error) Run(params string[] args)
        {
            StringWriter o = new StringWriter(CultureInfo.InvariantCulture);
            StringWriter e = new StringWriter(CultureInfo.InvariantCulture);
            int code = Program.Run(args, o, e);
            return (code, o.ToString(), e.ToString());
        }

        private static string Script(string directory, string record)
        {
            string path = Path.Combine(directory, "viewer-stand-in");
            File.WriteAllText(path, "#!/bin/sh\nfor a in \"$@\"; do printf '%s\\n' \"$a\"; done > '" + record + "'\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }

        // ---- viewer ----

        [Test]
        public void The_viewer_verb_prints_the_exact_command_and_does_not_run_it()
        {
            string d = NewDirectory("wire-verb-");
            try
            {
                string record = Path.Combine(d, "args.txt");
                string viewer = Script(d, record);
                var (code, o, e) = Run("viewer", "--viewer", viewer, "--dir", Path.Combine(d, "captures"));
                Assert.That(code, Is.Zero, e);
                Assert.That(File.Exists(record), Is.False, "the viewer was not run");
                string first = o.Split('\n')[0];
                Assert.That(first, Does.StartWith(viewer + " --set ConnectionPortEnabled 1 --set ConnectionPort 13000 --leap "));
                Assert.That(first, Does.Contain(" drive --attended --dir "));
                Assert.That(o, Does.Contain("(not run)").And.Contain("Log in by hand"));
                Assert.That(Directory.Exists(Path.Combine(d, "captures")), Is.True, "the results directory the driver needs is made, private");
                Assert.That(File.GetUnixFileMode(Path.Combine(d, "captures")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
                string lowered = o.ToLowerInvariant();
                Assert.That(lowered, Does.Not.Contain("password").And.Not.Contain("--login"));
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        [Test]
        public void With_run_the_viewer_is_started_with_those_arguments_as_separate_arguments()
        {
            string d = NewDirectory("wire-verb-");
            try
            {
                string record = Path.Combine(d, "args.txt");
                string viewer = Script(d, record);
                var (code, o, e) = Run("viewer", "--viewer", viewer, "--dir", Path.Combine(d, "my captures"), "--port", "13100", "--scenario", "walk-wall", "--run");
                Assert.That(code, Is.Zero, e);
                string[] args = File.ReadAllLines(record);
                Assert.That(args.Take(6), Is.EqualTo(new[] { "--set", "ConnectionPortEnabled", "1", "--set", "ConnectionPort", "13100" }));
                Assert.That(args, Does.Contain("AlwaysRun"), "the scenario's settings");
                Assert.That(args[^2], Is.EqualTo("--leap"));
                Assert.That(ViewerLaunchTests.ViewerTokens(args[^1]), Does.Contain("--scenario").And.Contain("walk-wall"));
                Assert.That(ViewerLaunchTests.ViewerTokens(args[^1]), Does.Contain(Path.Combine(d, "my captures")), "a path with a space survives the viewer's own tokeniser");
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        [Test]
        public void The_viewer_the_verb_runs_is_never_given_a_login_for_any_scenario_only_the_closed_set_of_arguments()
        {
            // The owner's hard rule: the tool never starts a login. The stand-in records what the verb really starts the viewer with, for every shipped scenario, and every argument is held to the closed set.
            string d = NewDirectory("wire-verb-");
            try
            {
                string record = Path.Combine(d, "args.txt");
                string viewer = Script(d, record);
                foreach (string scenario in Halcyon.WireCompare.Kit.ScenarioKit.All.Select(s => s.Name).Prepend(null))
                {
                    List<string> args = new List<string> { "viewer", "--viewer", viewer, "--dir", Path.Combine(d, "captures"), "--run" };
                    if (scenario != null)
                        args.AddRange(new[] { "--scenario", scenario });
                    Assert.That(Run(args.ToArray()).code, Is.Zero);
                    string[] started = File.ReadAllLines(record);
                    for (int i = 0; i < started.Length - 2; i++)
                    {
                        string word = started[i];
                        if (word.StartsWith("--", StringComparison.Ordinal))
                            Assert.That(new[] { "--set", "--purge", "--leap" }, Does.Contain(word), scenario + ": a viewer option outside the closed set");
                        if (word == "--set")
                            Assert.That(new[] { "ConnectionPortEnabled", "ConnectionPort", "AlwaysRun" }, Does.Contain(started[i + 1]), scenario + ": a setting outside the closed set");
                    }

                    string joined = string.Join(" ", started.Take(started.Length - 1)).ToLowerInvariant();
                    foreach (string forbidden in new[] { "autologin", "login", "password", "--grid", "--url", "userlogininfo" })
                        Assert.That(joined, Does.Not.Contain(forbidden), scenario + ": " + forbidden);
                    File.Delete(record);
                }
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        [Test]
        public void The_viewer_verb_has_no_unattended_mode_and_refuses_what_is_wrong_before_it_prints()
        {
            string d = NewDirectory("wire-verb-");
            try
            {
                string viewer = Script(d, Path.Combine(d, "args.txt"));
                var (code, _, e) = Run("viewer", "--viewer", viewer, "--dir", d, "--unattended");
                Assert.That(code, Is.EqualTo(3));
                Assert.That(e, Does.Contain("never logs in to Second Life"));
                Assert.That(Run("viewer", "--viewer", viewer, "--dir", d, "--scenario", "no-such").code, Is.EqualTo(2));
                Assert.That(Run("viewer", "--viewer", viewer, "--dir", d, "--port", "0").code, Is.EqualTo(2));
                Assert.That(Run("viewer", "--viewer", Path.Combine(d, "missing"), "--dir", d).code, Is.EqualTo(2));
                Assert.That(Run("viewer", "--viewer", Path.Combine(d, "args.txt"), "--dir", d).code, Is.EqualTo(2), "a file that is not executable");
                Assert.That(Run("viewer", "--dir", d).code, Is.EqualTo(2), "no viewer named");
                Assert.That(Run("viewer", "extra", "--viewer", viewer).code, Is.EqualTo(2));
                var inside = Run("viewer", "--viewer", viewer, "--dir", Path.Combine(RepositoryRoot(), "artifacts", "wire-verb-test"));
                Assert.That(inside.code, Is.EqualTo(1));
                Assert.That(inside.error, Does.Contain("inside a git work tree"));
                Assert.That(Directory.Exists(Path.Combine(RepositoryRoot(), "artifacts", "wire-verb-test")), Is.False);
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        private static string RepositoryRoot([CallerFilePath] string thisFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", ".."));
        }

        // ---- trigger ----

        [Test]
        public async Task The_trigger_verb_writes_one_line_to_the_pipe_the_driver_made()
        {
            string d = NewDirectory("wire-verb-");
            try
            {
                string pipePath = Path.Combine(d, "halcyon-wire", "control");
                using TriggerPipe pipe = TriggerPipe.Open(pipePath);
                var (code, o, e) = Run("trigger", "--pipe", pipePath, "walk-wall", "3");
                Assert.That(code, Is.Zero, e);
                Assert.That(o, Does.Contain("Sent to the driver"));
                WireCommand command = await pipe.Commands.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.That(command.Command, Is.EqualTo("walk-wall"));
                Assert.That(command.Args, Is.EqualTo(new[] { "3" }));
                Assert.That(Run("trigger", "--pipe", pipePath, "stop").code, Is.Zero);
                Assert.That((await pipe.Commands.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5))).Command, Is.EqualTo("stop"));
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        [Test]
        public void The_trigger_verb_says_so_when_there_is_no_driver_and_refuses_what_is_not_a_command()
        {
            string d = NewDirectory("wire-verb-");
            try
            {
                var gone = Run("trigger", "--pipe", Path.Combine(d, "halcyon-wire", "control"), "walk-wall");
                Assert.That(gone.code, Is.EqualTo(1));
                Assert.That(gone.error, Does.Contain("No driver is attached"));
                Assert.That(Run("trigger").code, Is.EqualTo(2));
                Assert.That(Run("trigger", "--pipe", Path.Combine(d, "x"), new string('a', 40)).code, Is.EqualTo(1), "a word of 40 characters is no command");
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        // ---- drive ----

        private static int Drive(StringWriter log, params string[] args)
        {
            MemoryPipe silence = new MemoryPipe();
            silence.Writer.Dispose();
            return LeapCommands.Drive(args, silence.Reader, new MemoryStream(), log);
        }

        [TestCase("sl")]
        [TestCase("agni")]
        [TestCase("secondlife")]
        public void An_unattended_drive_for_second_life_is_refused_before_it_reads_a_byte(string label)
        {
            StringWriter log = new StringWriter();
            Assert.That(Drive(log, "--unattended", "--grid", label, "--scenario", "idle-60"), Is.EqualTo(Driver.Refused));
            Assert.That(log.ToString(), Does.Contain("refused").And.Contain("never log in to Second Life"));
        }

        [Test]
        public void An_unattended_drive_needs_a_grid_label_and_its_scenario_on_the_command_line()
        {
            StringWriter log = new StringWriter();
            Assert.That(Drive(log, "--unattended", "--scenario", "idle-60"), Is.EqualTo(Driver.Refused));
            Assert.That(Drive(log, "--unattended", "--grid", "halcyon"), Is.EqualTo(Driver.Refused));
            Assert.That(Drive(log, "--attended", "--unattended"), Is.EqualTo(2));
            Assert.That(Drive(log, "--bogus"), Is.EqualTo(2));
            Assert.That(Drive(log, "stray"), Is.EqualTo(2));
        }

        [Test]
        public void A_drive_with_a_directory_inside_a_work_tree_is_refused()
        {
            StringWriter log = new StringWriter();
            Assert.That(Drive(log, "--dir", Path.Combine(RepositoryRoot(), "artifacts", "wire-drive-test")), Is.EqualTo(1));
            Assert.That(log.ToString(), Does.Contain("inside a git work tree"));
        }

        [Test]
        public async Task A_drive_attached_to_a_viewer_that_closes_the_pipe_ends_with_zero_and_writes_only_leap_frames_to_standard_output()
        {
            string d = NewDirectory("wire-verb-");
            try
            {
                await using FakeViewer viewer = new FakeViewer();
                viewer.Start();
                viewer.Exit();
                StringWriter log = new StringWriter();
                int code = await Task.Run(() => LeapCommands.Drive(new[] { "--dir", d, "--grid-labels", Path.Combine(d, "grids") }, viewer.DriverInput, viewer.DriverOutput, log)).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.That(code, Is.Zero, log.ToString());
                Assert.That(log.ToString().Contains("{") || log.ToString().Contains("pump"), Is.False, "nothing but LEAP frames goes to standard output; the driver's own words go to the log");
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        // ---- reduce --driver-log ----

        private static string WriteCapture(string directory, long micros = 0)
        {
            string path = Path.Combine(directory, "walk-wall-halcyon-1.pcapng");
            File.WriteAllBytes(path, new SessionBuilder()
                .At(micros).Out(Msg.UseCircuitCode(0xC0DE1234, Session, Agent), reliable: true)
                .At(micros + 1000).Out(Msg.Chat(Agent, Session, "mark wall-approach", 7041))
                .At(micros + 60_000).Out(Msg.AgentUpdate(Agent, Session))
                .ToPcapng());
            return path;
        }

        private static string WriteLog(string directory, string scenario = "walk-wall", string outcome = "complete", long markAt = 500, long recordAt = 20_000, string extra = null)
        {
            string path = Path.Combine(directory, "driver.jsonl");
            long clock = Base + markAt;
            using (StreamWriter w = new StreamWriter(DriverLogWriter.CreatePrivate(path), new UTF8Encoding(false)))
            using (DriverLogWriter log = new DriverLogWriter(w, scenario, "halcyon", "Firestorm-private 7.3.0.263231956", true, () => clock))
            {
                log.Mark("wall-approach");
                ViewerUpdateTracker t = new ViewerUpdateTracker();
                log.Viewer(Base + recordAt, t.Next(ViewerUpdateTests.Event(ViewerUpdateTests.At(0), ViewerUpdateTests.At(0))));
                log.Viewer(Base + recordAt + 20_000, t.Next(ViewerUpdateTests.Event(ViewerUpdateTests.At(0.3), ViewerUpdateTests.At(0.28), packet: 5001)));
                if (outcome != null)
                    log.Outcome(outcome, 2, 2, 0, 0);
            }

            if (extra != null)
                File.AppendAllText(path, extra);
            return path;
        }

        private static (int code, string output, string error, string signature) Reduce(string directory, string capture, string log, params string[] more)
        {
            string output = Path.Combine(directory, "sig", "walk-wall-halcyon-1.jsonl");
            string[] args = new[] { "reduce", capture, "--scenario", "walk-wall", "--grid", "halcyon", "--run", "1", "--halcyon-commit", "abc1234", "--driver-log", log, "-o", output }.Concat(more).ToArray();
            var (code, o, e) = Run(args);
            return (code, o, e, File.Exists(output) ? File.ReadAllText(output) : null);
        }

        [Test]
        public void Reduce_merges_the_drivers_records_places_them_by_the_captures_clock_and_reports_what_it_did()
        {
            string d = NewDirectory("wire-reduce-");
            try
            {
                var r = Reduce(d, WriteCapture(d), WriteLog(d));
                Assert.That(r.code, Is.Zero, r.error);
                Assert.That(r.output, Does.Contain("Viewer records: 2 merged, 0 outside the capture and dropped; 1 of 1 driver markers matched in the capture (the capture saw each 0.5 to 0.5 ms after the driver sent it)"));
                Assert.That(r.signature, Does.Contain("\"k\":\"vrec\",\"t\":20000,").And.Contain("\"k\":\"vrec\",\"t\":40000,"));
                Assert.That(r.signature, Does.Not.Contain("17000"), "no wall clock");
                Assert.That(r.signature, Does.Not.Contain("incomplete"));
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        [Test]
        public void A_log_whose_outcome_is_not_complete_or_that_has_none_marks_the_signature_incomplete()
        {
            string d = NewDirectory("wire-reduce-");
            try
            {
                Assert.That(Reduce(d, WriteCapture(d), WriteLog(d, outcome: "timeout")).signature, Does.Contain("\"incomplete\":\"timeout\""));
                File.Delete(Path.Combine(d, "sig", "walk-wall-halcyon-1.jsonl"));
                File.Delete(Path.Combine(d, "driver.jsonl"));
                var none = Reduce(d, WriteCapture(d), WriteLog(d, outcome: null));
                Assert.That(none.signature, Does.Contain("\"incomplete\":\"interrupted\""));
                Assert.That(none.output, Does.Contain("no outcome line"));
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        [Test]
        public void A_damaged_log_a_log_of_another_scenario_and_a_missing_log_are_refused_and_no_signature_is_written()
        {
            string d = NewDirectory("wire-reduce-");
            try
            {
                string capture = WriteCapture(d);
                var damaged = Reduce(d, capture, WriteLog(d, extra: "{\"k\":\"mark\",\"tus\":1,\"name\":\"Canary Resident\"}\n"));
                Assert.That(damaged.code, Is.EqualTo(1));
                Assert.That(damaged.error, Does.Contain("outside its closed schema").And.Not.Contain("Canary"));
                Assert.That(damaged.signature, Is.Null);
                File.Delete(Path.Combine(d, "driver.jsonl"));
                var other = Reduce(d, capture, WriteLog(d, scenario: "idle-60"));
                Assert.That(other.code, Is.EqualTo(2));
                Assert.That(other.error, Does.Contain("another scenario"));
                Assert.That(other.signature, Is.Null);
                var missing = Reduce(d, capture, Path.Combine(d, "no-such.jsonl"));
                Assert.That(missing.code, Is.EqualTo(1));
                Assert.That(missing.signature, Is.Null);
                File.WriteAllText(Path.Combine(d, "empty.jsonl"), string.Empty);
                Assert.That(Reduce(d, capture, Path.Combine(d, "empty.jsonl")).code, Is.EqualTo(1));
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        [Test]
        public void Records_far_outside_the_capture_and_clocks_that_are_apart_are_warned_about()
        {
            string d = NewDirectory("wire-reduce-");
            try
            {
                var r = Reduce(d, WriteCapture(d), WriteLog(d, markAt: -30_000_000, recordAt: 90_000_000));
                Assert.That(r.code, Is.Zero, r.error);
                Assert.That(r.output, Does.Contain("2 outside the capture and dropped"));
                Assert.That(r.output, Does.Contain("Warning: records outside the capture's span"));
                Assert.That(r.output, Does.Contain("Warning: the driver's clock and the capture's are not close"));
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }

        [Test]
        public void A_marker_the_driver_sent_that_the_capture_does_not_hold_is_warned_about()
        {
            string d = NewDirectory("wire-reduce-");
            try
            {
                string capture = Path.Combine(d, "walk-wall-halcyon-1.pcapng");
                File.WriteAllBytes(capture, new SessionBuilder().At(0).Out(Msg.AgentUpdate(Agent, Session)).At(1000).Out(Msg.AgentUpdate(Agent, Session)).ToPcapng());
                var r = Reduce(d, capture, WriteLog(d));
                Assert.That(r.code, Is.Zero, r.error);
                Assert.That(r.output, Does.Contain("0 of 1 driver markers matched").And.Contain("Warning: some markers the driver sent are not in the capture"));
            }
            finally
            {
                Directory.Delete(d, true);
            }
        }
    }
}

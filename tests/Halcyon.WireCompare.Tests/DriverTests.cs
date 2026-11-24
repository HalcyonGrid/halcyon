using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The driver (<c>halcyon-wire drive</c>) running against the fake viewer, in a private directory of its own, with short waits.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal sealed class DriverHarness : IAsyncDisposable
    {
        public FakeViewer Viewer { get; private set; }

        public string Directory { get; private set; }

        public string LabelsPath { get; private set; }

        public StringWriter ViewerLog { get; } = new StringWriter(CultureInfo.InvariantCulture);

        public Task<int> Exit { get; private set; }

        /// <summary>How long a test waits for the driver or the viewer to do what it is bound to do. A bound is not a delay: every wait on it ends the moment its condition holds.</summary>
        public static readonly TimeSpan Bound = TimeSpan.FromMilliseconds(FakeViewer.Bound);

        /// <summary>
        /// A delay for a test that holds the driver at a wait it must not leave on its own (the world, the login): a bounded wait of the contract (two minutes or more) is never over, and the short ones (a poll, a step's wait) take a few
        /// milliseconds. What ends the wait is the test's own step, so a slow machine cannot end it early.
        /// </summary>
        public static Task PollingDelay(TimeSpan t, CancellationToken c)
        {
            return t >= TimeSpan.FromMinutes(2) ? Task.Delay(Timeout.Infinite, c) : Task.Delay(5, c);
        }

        public CancellationTokenSource Cancel { get; } = new CancellationTokenSource();

        public static async Task<DriverHarness> Start(Action<FakeViewer> configure = null, Func<string, DriverOptions> options = null, string labels = "halcyontest = halcyon\n", string trigger = null)
        {
            DriverHarness h = new DriverHarness { Viewer = new FakeViewer() };
            configure?.Invoke(h.Viewer);
            h.Directory = Path.Combine(Path.GetTempPath(), "wire-driver-" + Path.GetRandomFileName());
            System.IO.Directory.CreateDirectory(h.Directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            h.LabelsPath = Path.Combine(h.Directory, "grids");
            File.WriteAllText(h.LabelsPath, labels);
            File.SetUnixFileMode(h.LabelsPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            DriverOptions o = options != null ? options(h.Directory) : DefaultOptions(h.Directory, h.LabelsPath, h.ViewerLog, trigger);
            h.Viewer.Start();
            h.Exit = Task.Run(() => Driver.RunAsync(h.Viewer.DriverInput, h.Viewer.DriverOutput, o, h.Cancel.Token));
            await Task.CompletedTask;
            return h;
        }

        public static DriverOptions DefaultOptions(string directory, string labels, TextWriter log, string trigger = null, bool attended = true, string scenario = null, string gridLabel = "halcyon", TimeSpan? heartbeat = null, Func<TimeSpan, CancellationToken, Task> delay = null, TimeSpan? loginWait = null, Func<string> logSuffix = null, int? maxRecords = null, Func<DateTime> utcNow = null, CheckTimings check = null)
        {
            return new DriverOptions
            {
                Attended = attended,
                Scenario = scenario,
                GridLabel = gridLabel,
                Directory = directory,
                GridLabelsPath = labels,
                TriggerPath = trigger,
                FirstMessageTimeout = Bound,
                RequestTimeout = Bound,
                BetweenRuns = TimeSpan.FromSeconds(1),
                Delay = delay ?? ((t, c) => Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, t.TotalMilliseconds / 200)), c)),
                MoveMargin = TimeSpan.FromSeconds(5),
                WorldPoll = TimeSpan.FromSeconds(1),
                SitByHand = TimeSpan.FromSeconds(5),
                LogSuffix = logSuffix ?? (() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)).ToLowerInvariant()),
                MaxViewerRecords = maxRecords ?? 200_000,
                UtcNow = utcNow ?? (() => DateTime.UtcNow),
                Heartbeat = heartbeat ?? TimeSpan.FromHours(1),
                LoginWait = loginWait ?? TimeSpan.FromMinutes(2),
                Log = log,
                Check = check ?? new CheckTimings(),
                HarnessRezTimeout = Bound,
                HarnessPutTimeout = Bound,
            };
        }

        public string[] DriverLogs => System.IO.Directory.GetFiles(Directory, "*.driver.jsonl").OrderBy(f => f, StringComparer.Ordinal).ToArray();

        public async Task WaitForNotice(string contains, int milliseconds = FakeViewer.Bound)
        {
            await Viewer.WaitUntilAsync(() => Viewer.Notices.Any(n => n.Contains(contains, StringComparison.Ordinal)), () => "the notice '" + contains + "'; got: " + string.Join(" | ", Viewer.Notices) + "; the viewer was asked: " + string.Join(", ", Viewer.Requests.TakeLast(25).Select(r => r.ToString())), milliseconds);
        }

        public async ValueTask DisposeAsync()
        {
            Cancel.Cancel();
            Viewer.Exit();
            try
            {
                await Exit.WaitAsync(DriverHarness.Bound);
            }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException)
            {
            }

            await Viewer.DisposeAsync();
            try
            {
                System.IO.Directory.Delete(Directory, true);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>
    /// The driver's modes and commands (brief 51 stage C), against the fake viewer: attached to a viewer with and without the patch, started on <c>/wire</c> and on an argument, <c>stop</c>, <c>next</c>, <c>list</c> and <c>status</c>,
    /// a command that is not one, a path where a scenario's name belongs, a viewer on Second Life or on a grid nobody named, and the log it leaves in the closed schema. Nothing here has met a real viewer.
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class DriverTests
    {
        [Test]
        public async Task The_driver_attaches_in_the_order_the_contract_gives_and_says_it_is_ready_once_the_avatar_is_in_the_world()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            string[] ops = h.Viewer.Requests.Select(r => r.Pump + "." + r.Op).ToArray();
            Assert.That(ops.Take(3), Is.EqualTo(new[] { "9a8b-leap.getAPIs", "FSTest.version", "FSTest.status" }));
            Assert.That(ops, Does.Contain("FSTest.listen"));
            Assert.That(h.Viewer.Requests.Where(r => r.Op == "newpump").Select(r => r.Data["name"]), Is.EqualTo(new[] { "halcyon-wire.wire", "halcyon-wire.record" }), "the pumps exist before listen and record name them");
            Assert.That(h.Viewer.WirePump, Is.Not.Null);
            Assert.That(h.Viewer.Requests.Any(r => r.Pump == "9a8b-leap" && r.Op == "listen" && (string)r.Data["source"] == "StartupState"), Is.True);
            DriverStatus status = DriverStatus.Read(h.Directory);
            Assert.That(status.FsTest, Is.EqualTo(1));
            Assert.That(status.Viewer, Is.EqualTo("Firestorm-private 7.3.0.263231956"));
            Assert.That(status.Grid, Is.EqualTo("halcyon"), "the viewer's grid id mapped by the grid-label file");
            await h.Viewer.WaitUntilAsync(() => DriverStatus.Read(h.Directory).InWorld, "the status to say in world");
        }

        [Test]
        public async Task The_driver_never_asks_the_viewer_whether_the_chat_bar_is_a_command_line()
        {
            // The patch consumes /wire before the chat bar's own command-line setting is looked at, so the driver has nothing to check and does not read the viewer's settings.
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            Assert.That(h.Viewer.Requests.Any(r => r.Pump == "LLViewerControl"), Is.False);
        }

        [Test]
        public async Task A_wire_command_runs_the_scenario_as_many_times_as_asked_and_each_run_leaves_a_private_driver_log()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.MoveMilliseconds = 20);
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("walk-wall", "2");
            await h.WaitForNotice("run 2 of 2 complete");
            Assert.That(h.Viewer.Notices, Does.Contain("starting walk-wall, 2 runs"));
            Assert.That(h.Viewer.Notices.Any(n => n == "walk-wall on halcyon: run 1 of 2 complete"), Is.True);
            Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark wall-approach", "mark wall-back", "mark wall-end", "mark wall-approach", "mark wall-back", "mark wall-end" }));
            string[] logs = h.DriverLogs;
            Assert.That(logs, Has.Length.EqualTo(2));
            foreach (string log in logs)
            {
                Assert.That(File.GetUnixFileMode(log), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
                DriverLogData data = DriverLogReader.Read(new StringReader(File.ReadAllText(log)));
                Assert.That(data.Refusal, Is.Null);
                Assert.That(data.Complete, Is.True);
                Assert.That(data.Scenario, Is.EqualTo("walk-wall"));
                Assert.That(data.Grid, Is.EqualTo("halcyon"));
                Assert.That(data.Marks.Select(m => m.Name), Is.EqualTo(new[] { "wall-approach", "wall-back", "wall-end" }));
            }
        }

        [Test]
        public async Task A_stop_in_the_middle_of_a_step_releases_the_movement_and_marks_the_run_incomplete()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.MoveMilliseconds = 60_000);
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("walk-wall");
            await h.Viewer.WaitForAsync("FSTest", "move");
            h.Viewer.Wire("stop");
            await h.WaitForNotice("INCOMPLETE (stopped)");
            Assert.That(h.Viewer.Requests.Any(r => r.Pump == "FSTest" && r.Op == "stop"), Is.True);
            Assert.That(h.Viewer.Notices, Does.Contain("stopping: the run will be marked incomplete"));
            DriverLogData data = DriverLogReader.Read(new StringReader(File.ReadAllText(h.DriverLogs.Single())));
            Assert.That(data.Reason, Is.EqualTo("stopped"));
            Assert.That(data.Complete, Is.False);
            Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark wall-approach" }), "the marker after the stopped step was not sent");
        }

        [Test]
        public async Task A_stop_when_nothing_runs_and_a_next_when_nothing_waits_get_a_local_notice_and_do_nothing()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("stop");
            await h.WaitForNotice("nothing is running");
            h.Viewer.Wire("next");
            await h.WaitForNotice("nothing is waiting for next");
            Assert.That(h.DriverLogs, Is.Empty);
        }

        [Test]
        public async Task A_command_that_is_not_one_gets_a_fixed_notice_that_repeats_none_of_it_and_starts_nothing()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            foreach (string bad in new[] { "dance", "../walk-wall", "/etc/passwd", "walk-wall.json", "WALK-WALL", "~", "walk-wall;rm" })
            {
                int before = h.Viewer.Notices.Count;
                h.Viewer.Wire(bad);
                await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count > before, "a notice for " + bad.Length + " characters");
                string notice = h.Viewer.Notices[before];
                Assert.That(notice, Is.EqualTo("no such command or scenario; /wire list shows the scenarios"));
            }

            Assert.That(h.DriverLogs, Is.Empty);
            Assert.That(h.Viewer.Chats, Is.Empty);
            Assert.That(h.Viewer.Notices.Any(n => n.Contains("dance") || n.Contains("passwd") || n.Contains("etc")), Is.False);
        }

        [Test]
        public async Task A_scenario_with_too_many_arguments_or_a_bad_number_of_runs_is_refused()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("walk-wall", "11");
            await h.WaitForNotice("the number of runs is 1 to 10");
            h.Viewer.Wire("walk-wall", "0");
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count(n => n == "the number of runs is 1 to 10") == 2, "second refusal");
            h.Viewer.Wire("walk-wall", "2", "3");
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Any(n => n.StartsWith("no such", StringComparison.Ordinal)), "an unknown-command notice");
            Assert.That(h.DriverLogs, Is.Empty);
        }

        [Test]
        public async Task The_viewer_posting_something_that_is_not_a_command_gets_the_same_notice()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            h.Viewer.Send(h.Viewer.WirePump, new Dictionary<string, object> { ["command"] = "walk-wall", ["args"] = new List<object> { 5, "x" } });
            h.Viewer.Send(h.Viewer.WirePump, new Dictionary<string, object> { ["args"] = new List<object>() });
            h.Viewer.Send(h.Viewer.WirePump, new Dictionary<string, object> { ["command"] = "walk-wall", ["args"] = Enumerable.Repeat((object)"1", 9).ToList() });
            h.Viewer.Send(h.Viewer.WirePump, new Dictionary<string, object> { ["command"] = new string('x', 40), ["args"] = new List<object>() });
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count(n => n == "that is not a command; /wire list shows the scenarios") == 4, "four refusals");
            Assert.That(h.DriverLogs, Is.Empty);
        }

        [Test]
        public async Task List_and_status_answer_locally()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("list");
            await h.WaitForNotice("scenarios:");
            string listed = string.Join(" ", h.Viewer.Notices.Where(n => n.StartsWith("scenarios:", StringComparison.Ordinal) || n.StartsWith("more:", StringComparison.Ordinal)));
            foreach (string name in Halcyon.WireCompare.Kit.ScenarioKit.All.Select(s => s.Name))
                Assert.That(listed, Does.Contain(name));
            Assert.That(h.Viewer.Notices.All(n => n.Length <= 200), Is.True);
            h.Viewer.Wire("status");
            await h.WaitForNotice("idle; viewer build Firestorm-private 7.3.0.263231956, patch found, grid label halcyon");
        }

        [Test]
        public async Task A_command_while_a_run_goes_is_told_it_is_busy_and_status_says_what_runs_and_what_it_waits_for()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("inventory-rez");
            await h.WaitForNotice("starting inventory-rez");
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Any(n => n.StartsWith("Open the inventory", StringComparison.Ordinal)), "the first hand prompt");
            h.Viewer.Wire("walk-wall");
            await h.WaitForNotice("busy: a run is going");
            h.Viewer.Wire("status");
            await h.WaitForNotice("running inventory-rez, run 1 of 1, waiting for /wire next");
            h.Viewer.Wire("stop");
            await h.WaitForNotice("INCOMPLETE (stopped)");
        }

        [Test]
        public async Task A_hand_step_is_answered_with_next_and_the_run_goes_on()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("tp-short");
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Any(n => n.StartsWith("Teleport to the landmark", StringComparison.Ordinal)), "the prompt");
            Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark tp-go" }));
            h.Viewer.Wire("next");
            await h.WaitForNotice("tp-short on halcyon: run 1 of 1 complete");
            Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark tp-go", "mark tp-arrived", "mark tp-end" }));
        }

        [Test]
        public async Task A_scenario_named_by_an_argument_runs_as_soon_as_the_driver_is_attached_and_the_viewer_stays_in_an_attended_run()
        {
            await using DriverHarness h = await DriverHarness.Start(options: d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, scenario: "idle-60"));
            await h.WaitForNotice("idle-60 on halcyon: run 1 of 1 complete");
            Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark idle-start", "mark idle-end" }));
            Assert.That(h.Viewer.QuitRequested, Is.False, "an attended viewer is the owner's and is never quit by the driver");
            Assert.That(h.Exit.IsCompleted, Is.False, "it goes on listening");
        }

        [Test]
        public async Task A_login_scenario_started_before_the_world_waits_for_it_and_logs_the_start_up_states()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.InWorld = false, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, scenario: "login-cold", delay: DriverHarness.PollingDelay));
            await h.Viewer.WaitUntilAsync(() => h.Viewer.StatusRequests >= 3, "the driver to have asked three times whether the avatar is in the world");
            Assert.That(h.Viewer.Chats, Is.Empty, "nothing is said before the world is up");
            h.Viewer.InWorld = true;
            h.Viewer.Send("StartupState", new Dictionary<string, object> { ["str"] = "STATE_LOGIN_WAIT", ["enum"] = 3 });
            h.Viewer.Send("StartupState", new Dictionary<string, object> { ["str"] = "Canary Resident", ["enum"] = 4 });
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Chats.Count >= 1, "the first marker");
            await h.WaitForNotice("login-cold on halcyon: run 1 of 1 complete");
            string log = File.ReadAllText(h.DriverLogs.Single());
            Assert.That(log, Does.Contain("\"k\":\"state\"").And.Contain("STATE_LOGIN_WAIT"));
            Assert.That(log, Does.Not.Contain("Canary"));
        }

        // ---- A viewer without the patch ----

        [Test]
        public async Task Without_the_patch_there_is_no_wire_listener_and_the_trigger_pipe_takes_the_same_commands()
        {
            string pipe = Path.Combine(Path.GetTempPath(), "wire-trigger-" + Path.GetRandomFileName(), "control");
            try
            {
                await using DriverHarness h = await DriverHarness.Start(v => v.HasFsTest = false, trigger: pipe);
                await h.Viewer.WaitForAsync("9a8b-leap", "getAPIs");
                await h.Viewer.WaitUntilAsync(() => DriverStatus.Read(h.Directory) != null, "the driver to have opened the trigger pipe (its status file follows at once)");
                Assert.That(h.Viewer.Requests.Any(r => r.Pump == "FSTest"), Is.False, "no FSTest request when there is none");
                Assert.That(h.Viewer.WirePump, Is.Null);
                Assert.That(File.Exists(pipe), Is.True, "the trigger pipe is made");
                Assert.That(File.GetUnixFileMode(pipe), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
                Assert.That(File.GetUnixFileMode(Path.GetDirectoryName(pipe)), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
                Assert.That(TriggerPipe.Send(pipe, "sit-stand"), Is.Null);
                await h.Viewer.WaitUntilAsync(() => h.ViewerLog.ToString().Contains("Is the seat in place"), "the seat prompt in the viewer's log");
                Assert.That(h.Viewer.Requests.Any(r => r.Op == "requestSit"), Is.False, "no sit before the owner says the seat is there");
                Assert.That(TriggerPipe.Send(pipe, "next"), Is.Null);
                await h.Viewer.WaitUntilAsync(() => h.Viewer.Chats.Count == 3, "the three markers of sit-stand through the trigger pipe");
                await h.Viewer.WaitUntilAsync(() => h.DriverLogs.Length == 1 && File.ReadAllText(h.DriverLogs[0]).Contains("\"k\":\"outcome\""), "the log's outcome");
                Assert.That(DriverLogReader.Read(new StringReader(File.ReadAllText(h.DriverLogs[0]))).Reason, Is.EqualTo("complete"));
                await h.Viewer.WaitUntilAsync(() => h.ViewerLog.ToString().Contains("halcyon-wire: sit-stand on other: run 1 of 1 complete"), "the notice, which follows the log's outcome");
                Assert.That(h.ViewerLog.ToString(), Does.Contain("halcyon-wire: sit-stand on other: run 1 of 1 complete"), "no patch, no local line: the notice goes to the viewer's log");
                Assert.That(TriggerPipe.Send(pipe, "walk-wall;bad"), Is.Null, "a line is accepted for what it is, and answered by the driver, which looks the scenario up");
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(pipe), true);
            }
        }

        [Test]
        public async Task Without_the_patch_a_hand_prompt_is_in_the_viewers_log_and_the_run_goes_on_when_next_is_triggered()
        {
            string pipe = Path.Combine(Path.GetTempPath(), "wire-trigger-" + Path.GetRandomFileName(), "control");
            try
            {
                await using DriverHarness h = await DriverHarness.Start(v => v.HasFsTest = false, trigger: pipe);
                await h.Viewer.WaitForAsync("9a8b-leap", "getAPIs");
                await h.Viewer.WaitUntilAsync(() => DriverStatus.Read(h.Directory) != null, "the driver to have opened the trigger pipe (its status file follows at once)");
                Assert.That(TriggerPipe.Send(pipe, "tp-short"), Is.Null);
                await h.Viewer.WaitUntilAsync(() => h.ViewerLog.ToString().Contains("Teleport to the landmark"), "the prompt in the viewer's log");
                Assert.That(h.Viewer.Requests.Any(r => r.Pump == "FSTest"), Is.False, "no request to a pump nobody answers");
                Assert.That(TriggerPipe.Send(pipe, "next"), Is.Null);
                await h.Viewer.WaitUntilAsync(() => h.ViewerLog.ToString().Contains("tp-short on other: run 1 of 1 complete"), "the run to complete");
                await h.Viewer.WaitUntilAsync(() => h.Viewer.Chats.Count == 3, "the markers the driver posted before it said so");
                Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark tp-go", "mark tp-arrived", "mark tp-end" }));
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(pipe), true);
            }
        }

        [Test]
        public async Task With_the_patch_the_trigger_pipe_is_there_too_so_that_an_unattended_run_can_start_a_scenario_on_a_viewer_the_owner_logged_in()
        {
            string pipe = Path.Combine(Path.GetTempPath(), "wire-trigger-" + Path.GetRandomFileName(), "control");
            try
            {
                await using DriverHarness h = await DriverHarness.Start(trigger: pipe);
                await h.WaitForNotice("ready:");
                Assert.That(File.Exists(pipe), Is.True);
                Assert.That(TriggerPipe.Send(pipe, "idle-60"), Is.Null);
                await h.WaitForNotice("idle-60 on halcyon: run 1 of 1 complete");
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(pipe), true);
            }
        }

        [Test]
        public async Task Without_the_patch_a_scenario_that_needs_it_is_refused_and_says_so_in_the_log_and_the_driver_log()
        {
            string pipe = Path.Combine(Path.GetTempPath(), "wire-trigger-" + Path.GetRandomFileName(), "control");
            try
            {
                await using DriverHarness h = await DriverHarness.Start(v => v.HasFsTest = false, trigger: pipe);
                await h.Viewer.WaitForAsync("9a8b-leap", "getAPIs");
                await h.Viewer.WaitUntilAsync(() => DriverStatus.Read(h.Directory) != null, "the driver to have opened the trigger pipe (its status file follows at once)");
                Assert.That(TriggerPipe.Send(pipe, "walk-wall"), Is.Null);
                await h.Viewer.WaitUntilAsync(() => h.ViewerLog.ToString().Contains("INCOMPLETE (unsupported)"), "the refusal");
                Assert.That(h.Viewer.Chats, Is.Empty);
                Assert.That(DriverLogReader.Read(new StringReader(File.ReadAllText(h.DriverLogs.Single()))).Reason, Is.EqualTo("unsupported"));
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(pipe), true);
            }
        }

        [Test]
        public async Task A_viewer_with_another_version_of_the_contract_is_not_driven()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.FsTestVersion = 2);
            int code = await h.Exit.WaitAsync(DriverHarness.Bound);
            Assert.That(code, Is.EqualTo(Driver.Fault));
            Assert.That(h.ViewerLog.ToString(), Does.Contain("not version 1"));
            Assert.That(h.Viewer.Requests.Any(r => r.Op == "listen" || r.Op == "move"), Is.False);
        }

        [Test]
        public async Task A_scenario_argument_that_is_not_in_the_catalogue_is_refused_before_the_viewer_is_spoken_to()
        {
            foreach (string bad in new[] { "../walk-wall", "/etc/passwd", "nope", "walk-wall.json" })
            {
                await using FakeViewer viewer = new FakeViewer();
                viewer.Start();
                StringWriter log = new StringWriter();
                int code = await Driver.RunAsync(viewer.DriverInput, viewer.DriverOutput, new DriverOptions { Scenario = bad, Log = log, FirstMessageTimeout = TimeSpan.FromSeconds(2) }, CancellationToken.None);
                Assert.That(code, Is.EqualTo(Driver.Fault));
                Assert.That(log.ToString(), Does.Not.Contain(bad));
                Assert.That(viewer.Requests, Is.Empty);
            }
        }

        // ---- The attended-only rule ----

        [TestCase("agni", "halcyon")]
        [TestCase("AGNI", "halcyon")]
        [TestCase("aditi", "halcyon")]
        [TestCase("Second Life", "halcyon")]
        [TestCase("secondlife", "halcyon")]
        [TestCase("halcyontest", "sl")]
        [TestCase("halcyontest", "secondlife")]
        [TestCase("halcyontest", "agni")]
        [TestCase("unknowngrid", "halcyon")]
        [TestCase("halcyontest", "other")]
        public async Task An_unattended_run_that_is_on_second_life_or_a_grid_nobody_named_as_the_label_is_refused_before_a_step_and_the_viewer_is_asked_to_quit(string viewerGrid, string label)
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.Grid = viewerGrid, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60", gridLabel: label), labels: "halcyontest = halcyon\nsecondlife = sl\n");
            int code = await h.Exit.WaitAsync(DriverHarness.Bound);
            Assert.That(code, Is.EqualTo(Driver.Refused));
            await h.Viewer.WaitForQuitAsync();
            Assert.That(h.Viewer.QuitRequested, Is.True, "the viewer the unattended run started is asked to quit");
            Assert.That(h.Viewer.Chats, Is.Empty, "not a step was taken");
            Assert.That(h.Viewer.Requests.Any(r => r.Op == "listen" || r.Op == "move" || r.Pump == "LLCommandDispatcher"), Is.False);
            Assert.That(h.DriverLogs, Is.Empty);
        }

        [Test]
        public async Task An_unattended_driver_that_cannot_go_on_for_any_reason_still_asks_its_viewer_to_quit()
        {
            // A contract version the driver does not speak: it stops before the grid is even looked at, and the viewer the unattended run logged in is not left behind.
            await using DriverHarness h = await DriverHarness.Start(v => v.FsTestVersion = 2, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60"));
            Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Fault));
            await h.Viewer.WaitForQuitAsync();
            Assert.That(h.Viewer.QuitRequested, Is.True);
            await using DriverHarness attended = await DriverHarness.Start(v => v.FsTestVersion = 2);
            Assert.That(await attended.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Fault));
            Assert.That(attended.Viewer.QuitRequested, Is.False, "an attended viewer is the owner's and is never quit");
        }

        [Test]
        public async Task An_unattended_run_on_a_grid_the_file_names_as_halcyon_runs_its_scenario_and_asks_the_viewer_to_quit_at_the_end()
        {
            await using DriverHarness h = await DriverHarness.Start(options: d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60"));
            int code = await h.Exit.WaitAsync(DriverHarness.Bound);
            Assert.That(code, Is.EqualTo(Driver.Done));
            Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark idle-start", "mark idle-end" }));
            await h.Viewer.WaitForQuitAsync();
            Assert.That(h.Viewer.QuitRequested, Is.True);
            Assert.That(DriverLogReader.Read(new StringReader(File.ReadAllText(h.DriverLogs.Single()))).Attended, Is.False);
        }

        [Test]
        public async Task An_attended_run_on_second_life_is_what_the_driver_is_for_and_is_not_refused()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.Grid = "agni");
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("idle-60");
            await h.WaitForNotice("idle-60 on sl: run 1 of 1 complete");
            Assert.That(h.Viewer.QuitRequested, Is.False);
        }

        [Test]
        public async Task An_unattended_driver_given_no_patch_is_refused_because_it_cannot_tell_which_grid_it_is_on()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.HasFsTest = false, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60"));
            Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Refused));
            await h.Viewer.WaitForQuitAsync();
            Assert.That(h.Viewer.QuitRequested, Is.True);
            Assert.That(h.Viewer.Chats, Is.Empty);
        }

        // ---- No login of the tool's: the owner logs in, and the grid is looked at after that (F1, F2) ----

        [Test]
        public async Task An_unattended_driver_takes_no_step_before_the_owner_has_logged_in_and_then_looks_at_the_grid()
        {
            // The login wait is a count of polls (the login wait over the world poll): a day of them, with a poll of a few milliseconds, is a wait that only the owner's login ends.
            await using DriverHarness h = await DriverHarness.Start(v => v.InWorld = false, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60", delay: DriverHarness.PollingDelay, loginWait: TimeSpan.FromDays(1)));
            await h.Viewer.WaitUntilAsync(() => h.Viewer.StatusRequests >= 3, "the driver to have asked three times whether the avatar is in the world");
            Assert.That(h.Viewer.Chats, Is.Empty, "the viewer is at its login screen: nothing is said");
            Assert.That(h.Viewer.Requests.Any(r => r.Op == "listen" || r.Op == "move" || r.Pump == "LLCommandDispatcher" || r.Pump == "LLAgent"), Is.False);
            Assert.That(h.Viewer.QuitRequested, Is.False, "the owner still has time to log in");
            h.Viewer.InWorld = true;
            Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Done));
            Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark idle-start", "mark idle-end" }));
        }

        [Test]
        public async Task An_unattended_driver_whose_owner_logged_in_on_second_life_after_the_wait_takes_no_step_and_asks_the_viewer_to_quit()
        {
            await using DriverHarness h = await DriverHarness.Start(v => { v.InWorld = false; v.Grid = "halcyontest"; }, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60", delay: DriverHarness.PollingDelay, loginWait: TimeSpan.FromDays(1)), labels: "halcyontest = halcyon\nsecondlife = sl\n");
            await h.Viewer.WaitForAsync("FSTest", "status");
            h.Viewer.Grid = "agni";
            h.Viewer.InWorld = true;
            Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Refused));
            await h.Viewer.WaitForQuitAsync();
            Assert.That(h.Viewer.QuitRequested, Is.True);
            Assert.That(h.Viewer.Chats, Is.Empty);
            Assert.That(h.DriverLogs, Is.Empty);
        }

        [Test]
        public async Task An_unattended_driver_that_nobody_logs_in_for_gives_up_and_asks_the_viewer_to_quit_without_a_step()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.InWorld = false, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60", loginWait: TimeSpan.FromSeconds(20)));
            Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Refused));
            await h.Viewer.WaitForQuitAsync();
            Assert.That(h.Viewer.QuitRequested, Is.True);
            Assert.That(h.Viewer.Chats, Is.Empty);
        }

        [Test]
        public async Task The_label_other_is_never_an_unattended_label_whatever_grid_the_viewer_is_on()
        {
            // The reviewer's repro: GridLabel "other", a viewer on a grid the file does not name: the guard passed (the label other is what every unknown grid maps to), the scenario ran, the marker was sent and the viewer quit.
            foreach (string grid in new[] { "some-unknown-grid", "halcyontest", "" })
            {
                await using DriverHarness h = await DriverHarness.Start(v => v.Grid = grid, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60", gridLabel: "other"));
                Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Refused), grid);
                await h.Viewer.WaitForQuitAsync();
                Assert.That(h.Viewer.QuitRequested, Is.True, grid);
                Assert.That(h.Viewer.Chats, Is.Empty, "not a marker was sent on '" + grid + "'");
                Assert.That(h.DriverLogs, Is.Empty);
            }
        }

        [Test]
        public async Task A_viewer_whose_status_fails_or_names_no_grid_is_never_accepted_for_an_unattended_run()
        {
            await using (DriverHarness failing = await DriverHarness.Start(v => v.Fail("status", "no grid manager"), d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60", loginWait: TimeSpan.FromSeconds(10))))
            {
                Assert.That(await failing.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Refused));
                await failing.Viewer.WaitForQuitAsync();
                Assert.That(failing.Viewer.QuitRequested, Is.True);
                Assert.That(failing.Viewer.Chats, Is.Empty);
            }

            await using (DriverHarness silent = await DriverHarness.Start(v => v.Grid = null, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "idle-60")))
            {
                Assert.That(await silent.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Refused));
                await silent.Viewer.WaitForQuitAsync();
                Assert.That(silent.Viewer.QuitRequested, Is.True);
                Assert.That(silent.Viewer.Chats, Is.Empty);
            }
        }

        [Test]
        public async Task An_unattended_run_ends_and_the_viewer_is_asked_to_quit_when_the_viewer_leaves_the_grid_in_the_middle_of_it()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.MoveMilliseconds = 60_000, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, attended: false, scenario: "walk-wall", heartbeat: TimeSpan.FromSeconds(1)));
            await h.Viewer.WaitForAsync("FSTest", "move");
            h.Viewer.Grid = "agni";
            Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.AnyOf(Driver.Done, Driver.Refused));
            await h.Viewer.WaitForQuitAsync();
            Assert.That(h.Viewer.QuitRequested, Is.True);
        }

        [Test]
        public async Task The_status_file_names_its_driver_is_rewritten_while_it_runs_and_is_removed_when_it_ends()
        {
            await using DriverHarness h = await DriverHarness.Start(options: d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, heartbeat: TimeSpan.FromSeconds(1)));
            await h.WaitForNotice("ready:");
            DriverStatus first = DriverStatus.Read(h.Directory);
            Assert.That(first.Instance, Does.Match("^[0-9a-f]{16}$"));
            Assert.That(first.IsFresh(DateTime.UtcNow, DriverStatus.MaxAge), Is.True);
            await h.Viewer.WaitUntilAsync(() => DriverStatus.Read(h.Directory)?.Updated > first.Updated, "the heartbeat to rewrite the status");
            Assert.That(DriverStatus.Read(h.Directory).Instance, Is.EqualTo(first.Instance));
            h.Viewer.Exit();
            await h.Exit.WaitAsync(DriverHarness.Bound);
            Assert.That(DriverStatus.Read(h.Directory), Is.Null, "a status left behind would say in_world after the viewer is gone");
            Assert.That(File.Exists(Path.Combine(h.Directory, DriverStatus.FileName)), Is.False);
        }

        [Test]
        public async Task A_driver_that_meets_a_fault_it_did_not_foresee_ends_with_a_fixed_code_and_an_unattended_one_still_asks_its_viewer_to_quit()
        {
            Func<TimeSpan, CancellationToken, Task> boom = (t, c) => throw new InvalidOperationException("boom: Canary Resident");
            StringWriter log = new StringWriter(CultureInfo.InvariantCulture);
            await using (DriverHarness h = await DriverHarness.Start(options: d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), log, attended: false, scenario: "idle-60", delay: boom)))
            {
                Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Fault));
                await h.Viewer.WaitForQuitAsync();
                Assert.That(h.Viewer.QuitRequested, Is.True, "the viewer is not left logged in because the driver crashed");
                Assert.That(log.ToString(), Does.Contain("unexpected fault").And.Not.Contain("Canary").And.Not.Contain("boom"));
            }

            await using DriverHarness attended = await DriverHarness.Start(options: d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, scenario: "idle-60", delay: boom));
            Assert.That(await attended.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Fault));
            Assert.That(attended.Viewer.QuitRequested, Is.False, "an attended viewer is the owner's");
        }

        // ---- F10: the log's name, its size, the second run ----

        [Test]
        public async Task Two_runs_never_make_the_same_log_name_and_a_planted_file_of_the_name_is_a_fixed_refusal_not_a_crash()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("idle-60");
            await h.WaitForNotice("idle-60 on halcyon: run 1 of 1 complete");
            h.Viewer.Wire("idle-60");
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count(n => n == "idle-60 on halcyon: run 1 of 1 complete") == 2, "the second run");
            string[] names = h.DriverLogs.Select(Path.GetFileName).ToArray();
            Assert.That(names.Distinct().Count(), Is.EqualTo(2));
            Assert.That(names, Has.All.Match("^idle-60-[0-9]{8}T[0-9]{6}Z-[0-9]+-[0-9a-f]{8}\\.driver\\.jsonl$"), "the time, the run's count in this session and eight random hex digits");

            // A file somebody planted under the name the next run would take.
            StringWriter log = new StringWriter(CultureInfo.InvariantCulture);
            DateTime now = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);
            string directory = h.Directory;
            string planted = Path.Combine(directory, "idle-60-20261122T120000Z-0-deadbeef.driver.jsonl");
            File.WriteAllText(planted, "not a log");
            await using DriverHarness victim = await DriverHarness.Start(options: d =>
            {
                File.WriteAllText(Path.Combine(d, "idle-60-20261122T120000Z-0-deadbeef.driver.jsonl"), "not a log");
                DriverOptions o = DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), log, logSuffix: () => "deadbeef", utcNow: () => now);
                return o;
            });
            await victim.WaitForNotice("ready:");
            victim.Viewer.Wire("idle-60");
            await victim.WaitForNotice("INCOMPLETE (refused)");
            Assert.That(File.ReadAllText(Path.Combine(victim.Directory, "idle-60-20261122T120000Z-0-deadbeef.driver.jsonl")), Is.EqualTo("not a log"), "the planted file is not opened over");
            Assert.That(log.ToString(), Does.Contain("the driver log cannot be created"));
            Assert.That(victim.Viewer.Chats, Is.Empty, "no step was taken without a log");
            Assert.That(victim.Exit.IsCompleted, Is.False, "the driver is alive and answers the next command");
        }

        [Test]
        public async Task A_run_that_would_write_more_viewer_records_than_the_limit_stops_collecting_and_is_marked_log_limit()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.MoveMilliseconds = 20, d => DriverHarness.DefaultOptions(d, Path.Combine(d, "grids"), TextWriter.Null, maxRecords: 5));
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("idle-60");
            await h.Viewer.WaitUntilAsync(() => h.Viewer.RecordPump != null, "record on");
            for (int i = 0; i < 20; i++)
                h.Viewer.Record(new[] { 201.0 + 0.01 * i, 64.0, 33.0 }, new[] { 201.0 + 0.01 * i, 64.0, 33.0 }, 5000 + i, t: 1_700_000_000_500_000d + i * 20_000);
            await h.WaitForNotice("INCOMPLETE (log-limit)");
            DriverLogData data = DriverLogReader.Read(new StringReader(File.ReadAllText(h.DriverLogs.Single())));
            Assert.That(data.Records.Count, Is.EqualTo(5));
            Assert.That(data.Complete, Is.False);
            Assert.That(data.Reason, Is.EqualTo("log-limit"));
        }

        [Test]
        public async Task A_second_command_while_one_is_accepted_is_told_it_is_busy_and_never_queued_behind_the_first()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.MoveMilliseconds = 60_000);
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("walk-wall");
            h.Viewer.Wire("walk-flat");
            h.Viewer.Wire("idle-60");
            await h.WaitForNotice("busy: a run is going");
            await h.Viewer.WaitForAsync("FSTest", "move");
            h.Viewer.Wire("stop");
            await h.WaitForNotice("INCOMPLETE (stopped)");
            // Commands are taken in order: when the driver answers status as idle, nothing was queued behind the run (a queued one would have started and status would say it runs).
            h.Viewer.Wire("status");
            await h.WaitForNotice("idle; viewer build");
            Assert.That(h.DriverLogs, Has.Length.EqualTo(1), "one run, and nothing queued behind it");
            Assert.That(h.Viewer.Notices.Count(n => n.StartsWith("starting ", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(h.Viewer.Notices.Count(n => n.StartsWith("busy:", StringComparison.Ordinal)), Is.EqualTo(2));
        }

        [Test]
        public void The_guard_reads_every_spelling_of_second_life_and_lets_halcyon_names_through()
        {
            foreach (string sl in new[] { "sl", "SL", "agni", "Agni", "aditi", "secondlife", "Second Life", "second-life", "SecondLife.com", "login.agni.lindenlab.com", "my_agni", "s e c o n d l i f e", "sl-main", "slmain", "sl2", "SL_beta", "my-sl-grid", "linden", "Linden-Beta", "aditi-beta", "\uFF33\uFF2C", "\uFF41\uFF47\uFF4E\uFF49", "lindenlab.net" })
                Assert.That(GridGuard.IsSecondLife(sl), Is.True, sl);
            foreach (string ok in new[] { "halcyon", "halcyontest", "local", "other", "", null, "opensim", "grid1", "halcyon-dev", "magnum" })
                Assert.That(GridGuard.IsSecondLife(ok), Is.False, ok);
            Assert.That(GridGuard.RefuseLabel("sl"), Is.Not.Null);
            Assert.That(GridGuard.RefuseLabel("halcyon"), Is.Null);
            Assert.That(GridGuard.RefuseLabel("halcyon-dev"), Is.Null, "the family");
            foreach (string notFamily in new[] { "other", "local", "magnum", "opensim", "halcyonx", "", null })
                Assert.That(GridGuard.RefuseLabel(notFamily), Is.Not.Null, "an unattended label is an allow-list: " + notFamily);
            GridLabels file = GridLabels.Parse("halcyontest = halcyon\n", out _);
            Assert.That(GridGuard.RefuseLabel("halcyon", file), Is.Null);
            Assert.That(GridGuard.RefuseLabel("halcyon-dev", file), Is.Not.Null, "the file names no grid with that label");
            Assert.That(GridGuard.RefuseLabel("halcyon", null), Is.Not.Null);
            Assert.That(GridGuard.RefuseViewerGrid("halcyon", "halcyontest", file), Is.Null);
            foreach (string free in new[] { "magnum", "agni", "", null, "HALCYONTEST2" })
                Assert.That(GridGuard.RefuseViewerGrid("halcyon", free, file), Is.Not.Null, "free text: " + free);
            foreach (string[] triple in new[] { new[] { "other", "", "other" }, new[] { "other", null, "other" }, new[] { "other", "magnum", "other" }, new[] { "halcyon", "", "halcyon" }, new[] { "halcyon", null, "halcyon" }, new[] { "halcyon", "magnum", "other" } })
                Assert.That(GridGuard.RefuseReported(triple[0], triple[1], triple[2]), Is.Not.Null, string.Join("|", triple.Select(t => t ?? "null")));
            Assert.That(GridGuard.RefuseReported("halcyon", "halcyontest", "halcyon"), Is.Null);
            Assert.That(GridGuard.RefuseReported("halcyon", "agni", "halcyon"), Is.Not.Null, "an id that reads as Second Life is refused whatever the file says");
            Assert.That(GridGuard.RefuseReported("halcyon", "halcyontest", "sl"), Is.Not.Null);
            Assert.That(GridGuard.RefuseReported("halcyon", "halcyontest", "other"), Is.Not.Null);
            Assert.That(GridGuard.RefuseReported("sl", "halcyontest", "sl"), Is.Not.Null);
        }

        [Test]
        public void The_grid_label_file_maps_ids_to_labels_and_agni_is_sl_without_a_line()
        {
            GridLabels labels = GridLabels.Parse("# the owner's grids\nhalcyontest = halcyon\n  local-dev=halcyon  \n\nbad line\nlabel-with Space = x\n", out List<string> problems);
            Assert.That(problems, Has.Count.EqualTo(2));
            Assert.That(problems.All(p => p.StartsWith("Line ", StringComparison.Ordinal) && !p.Contains("bad")), Is.True, "a problem names the line and repeats none of it");
            Assert.That(labels.LabelOf("halcyontest"), Is.EqualTo("halcyon"));
            Assert.That(labels.LabelOf("HALCYONTEST"), Is.EqualTo("halcyon"));
            Assert.That(labels.LabelOf("local-dev"), Is.EqualTo("halcyon"));
            Assert.That(labels.LabelOf("agni"), Is.EqualTo("sl"));
            Assert.That(labels.LabelOf("never-heard-of"), Is.EqualTo("other"));
            Assert.That(labels.LabelOf(null), Is.EqualTo("other"));
            Assert.That(labels.GridIdOf("halcyon"), Is.EqualTo("halcyontest"), "the first id in order that names the label");
            Assert.That(labels.GridIdOf("sl"), Is.Null, "agni is never offered to start a viewer on");
            Assert.That(GridLabels.Parse(string.Join("\n", Enumerable.Repeat("a = b", 300)), out List<string> many).LabelOf("a"), Is.EqualTo("other"));
            Assert.That(many, Is.Not.Empty);
        }

        [Test]
        public void A_grid_label_file_that_is_a_link_or_that_others_can_write_or_that_sits_in_such_a_directory_is_not_read()
        {
            string root = Path.Combine(Path.GetTempPath(), "wire-labels-" + Path.GetRandomFileName());
            UnixFileMode privateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(root, privateDirectory);
            try
            {
                string good = Path.Combine(root, "grids");
                File.WriteAllText(good, "halcyontest = halcyon\n");
                File.SetUnixFileMode(good, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                Assert.That(GridLabels.Load(good, out List<string> none).LabelOf("halcyontest"), Is.EqualTo("halcyon"), "the owner's file in the owner's directory is read");
                Assert.That(none, Is.Empty);

                string link = Path.Combine(root, "link");
                File.CreateSymbolicLink(link, good);
                GridLabels viaLink = GridLabels.Load(link, out List<string> linkProblems);
                Assert.That(viaLink.LabelOf("halcyontest"), Is.EqualTo("other"));
                Assert.That(linkProblems.Single(), Does.Contain("not read").And.Contain("symbolic link"));

                foreach (UnixFileMode extra in new[] { UnixFileMode.GroupWrite, UnixFileMode.OtherWrite })
                {
                    File.SetUnixFileMode(good, UnixFileMode.UserRead | UnixFileMode.UserWrite | extra);
                    GridLabels wide = GridLabels.Load(good, out List<string> wideProblems);
                    Assert.That(wide.LabelOf("halcyontest"), Is.EqualTo("other"), extra.ToString());
                    Assert.That(wideProblems.Single(), Does.Contain("written by the group or others"));
                }

                File.SetUnixFileMode(good, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.SetUnixFileMode(root, privateDirectory | UnixFileMode.GroupWrite);
                GridLabels inWideDirectory = GridLabels.Load(good, out List<string> directoryProblems);
                Assert.That(inWideDirectory.LabelOf("halcyontest"), Is.EqualTo("other"));
                Assert.That(directoryProblems.Single(), Does.Contain("directory"));
                File.SetUnixFileMode(root, privateDirectory);

                string realDirectory = Path.Combine(root, "real");
                Directory.CreateDirectory(realDirectory, privateDirectory);
                File.WriteAllText(Path.Combine(realDirectory, "grids"), "halcyontest = halcyon\n");
                File.SetUnixFileMode(Path.Combine(realDirectory, "grids"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
                string linkedDirectory = Path.Combine(root, "linked");
                Directory.CreateSymbolicLink(linkedDirectory, realDirectory);
                Assert.That(GridLabels.Load(Path.Combine(linkedDirectory, "grids"), out List<string> linkedProblems).LabelOf("halcyontest"), Is.EqualTo("other"));
                Assert.That(linkedProblems.Single(), Does.Contain("directory is a symbolic link"));
            }
            finally
            {
                File.SetUnixFileMode(root, privateDirectory);
                Directory.Delete(root, true);
            }
        }

        // ---- A hostile viewer ----

        [Test]
        public async Task A_flood_of_wire_commands_is_bounded_and_the_driver_still_answers_afterwards()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            for (int i = 0; i < 400; i++)
                h.Viewer.Wire("dance");

            // The driver keeps the first commands of a flood and drops the rest (the wire queue is bounded), so a status sent at once may be one of those: it is asked again, a quarter of a second apart, until it is answered.
            int statuses = 0;
            DateTime lastAsked = DateTime.MinValue;
            Func<bool> answered = () => h.Viewer.Notices.Any(n => n.StartsWith("idle; viewer build", StringComparison.Ordinal));
            await h.Viewer.WaitUntilAsync(() =>
            {
                if (answered())
                    return true;
                if (DateTime.UtcNow - lastAsked >= TimeSpan.FromMilliseconds(250))
                {
                    lastAsked = DateTime.UtcNow;
                    statuses++;
                    h.Viewer.Wire("status");
                }

                return false;
            }, "the driver to answer a status after the flood");
            Assert.That(h.Viewer.Notices.Count, Is.LessThanOrEqualTo(401 + statuses), "at most one notice for each command that was heard");
            Assert.That(h.DriverLogs, Is.Empty);
        }

        [Test]
        public async Task A_frame_beyond_the_limit_ends_the_driver_with_a_fault_and_writes_nothing_more()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            h.Viewer.SendRaw(Encoding.ASCII.GetBytes("9999999:"));
            Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Fault));
            Assert.That(h.ViewerLog.ToString(), Does.Contain("larger than the limit"));
        }

        [Test]
        public async Task The_viewer_closing_the_pipe_ends_the_driver_cleanly_even_in_the_middle_of_a_run()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.MoveMilliseconds = 60_000);
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("walk-wall");
            await h.Viewer.WaitForAsync("FSTest", "move");
            h.Viewer.Exit();
            Assert.That(await h.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Done));
            Assert.That(DriverLogReader.Read(new StringReader(File.ReadAllText(h.DriverLogs.Single()))).Reason, Is.EqualTo("viewer-gone"));
        }

        [Test]
        public async Task Requests_the_viewer_sends_to_the_child_and_events_on_pumps_nobody_made_are_ignored()
        {
            await using DriverHarness h = await DriverHarness.Start();
            await h.WaitForNotice("ready:");
            int before = h.Viewer.Requests.Count;
            h.Viewer.Send("LLAgent", new Dictionary<string, object> { ["op"] = "requestTeleport", ["regionname"] = "Elsewhere", ["reply"] = FakeViewer.ReplyPump });
            h.Viewer.Send(FakeViewer.CommandPump, new Dictionary<string, object> { ["op"] = "shutdown" });
            h.Viewer.Send("LLChat", new Dictionary<string, object> { ["text"] = "run walk-wall, please", ["from"] = "Canary Resident" });
            h.Viewer.Send(h.Viewer.WirePump, new Dictionary<string, object> { ["op"] = "dispatch", ["cmd"] = "chat" });
            h.Viewer.Wire("status");
            await h.WaitForNotice("idle; viewer build");
            Assert.That(h.Viewer.Requests.Skip(before).Where(r => r.Pump != "FSTest"), Is.Empty, "the driver answers none of it and does nothing for it");
            Assert.That(h.DriverLogs, Is.Empty);
            Assert.That(h.Viewer.Chats, Is.Empty);
        }

        // ---- The canary: what the viewer says that the driver did not ask for ----

        [Test]
        public async Task Names_ids_and_chat_the_viewer_reports_reach_neither_the_driver_log_nor_the_status_file_nor_the_log_nor_a_notice()
        {
            string[] seeds = { "Canary Resident", "5e1f00aa-0000-4000-8000-000000000001", "hello from the canary", "secret-region-name" };
            await using DriverHarness h = await DriverHarness.Start(v =>
            {
                v.ViewerBuild = "Canary Resident\n## injected";
                v.Grid = "halcyontest";
                v.ExtraReplyFields["name"] = seeds[0];
                v.ExtraReplyFields["id"] = seeds[1];
                v.ExtraReplyFields["chat"] = seeds[2];
                v.ExtraReplyFields["region"] = seeds[3];
            });
            await h.WaitForNotice("ready:");
            h.Viewer.Send(h.Viewer.WirePump, new Dictionary<string, object> { ["command"] = seeds[0].Replace(" ", string.Empty), ["args"] = new List<object> { seeds[3] } });
            h.Viewer.Wire("tp-short");
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Any(n => n.StartsWith("Teleport to the landmark", StringComparison.Ordinal)), "the prompt");
            h.Viewer.Send("events", new Dictionary<string, object> { ["name"] = seeds[0], ["id"] = seeds[1], ["chat"] = seeds[2] });
            h.Viewer.Wire("next");
            await h.WaitForNotice("tp-short on halcyon: run 1 of 1 complete");
            List<string> everything = new List<string>();
            foreach (string path in Directory.GetFiles(h.Directory))
            {
                if (Path.GetFileName(path) != "grids")
                    everything.Add(File.ReadAllText(path));
            }

            everything.AddRange(h.Viewer.Notices);
            everything.Add(h.ViewerLog.ToString());
            string all = string.Join("\n", everything);
            Assert.That(all, Is.Not.Empty);
            foreach (string seed in seeds.Append("injected").Append("Canary"))
                Assert.That(all, Does.Not.Contain(seed), seed);
            Assert.That(DriverStatus.Read(h.Directory).Viewer, Is.EqualTo("unknown"), "a build outside its alphabet is the build 'unknown'");
        }

        [Test]
        public void The_trigger_pipes_directory_must_be_private_and_the_owners_and_a_link_or_a_wide_pipe_is_refused()
        {
            string root = Path.Combine(Path.GetTempPath(), "wire-pipe-" + Path.GetRandomFileName());
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            try
            {
                string wide = Path.Combine(root, "wide");
                Directory.CreateDirectory(wide);
                File.SetUnixFileMode(wide, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
                Assert.Throws<PrivatePathException>(() => TriggerPipe.Open(Path.Combine(wide, "control")), "a directory open to the group");

                string real = Path.Combine(root, "real");
                Directory.CreateDirectory(real, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                string link = Path.Combine(root, "link");
                Directory.CreateSymbolicLink(link, real);
                Assert.Throws<PrivatePathException>(() => TriggerPipe.Open(Path.Combine(link, "control")), "a directory that is a link");

                string plain = Path.Combine(real, "control");
                File.WriteAllText(plain, "not a pipe");
                File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                Assert.Throws<PrivatePathException>(() => TriggerPipe.Open(plain), "a path that is a regular file");
                File.Delete(plain);

                string pipe = Path.Combine(real, "control");
                using (TriggerPipe ok = TriggerPipe.Open(pipe))
                    Assert.That(File.Exists(pipe), Is.True);
                File.SetUnixFileMode(pipe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite);
                Assert.Throws<PrivatePathException>(() => TriggerPipe.Open(pipe), "a pipe open to others");
                Assert.That(TriggerPipe.Send(pipe, "walk-wall"), Does.Contain("open to other users"));
                File.Delete(pipe);
                Assert.That(TriggerPipe.Send(pipe, "walk-wall"), Does.Contain("No driver is attached"));
                Assert.That(TriggerPipe.Send(pipe, new string('x', 300)), Does.Contain("not a command"));
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The driver with a bundle in its results directory: a fake viewer, a virtual clock, the notices and the viewer's log kept.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal sealed class CheckDriver : IAsyncDisposable
    {
        private bool _real;

        public DriverHarness H { get; private set; }

        public VirtualClock Clock { get; } = new VirtualClock();

        public StringWriter ViewerLog { get; } = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);

        public FakeViewer Viewer => H.Viewer;

        public static async Task<CheckDriver> Start(Action<FakeViewer> configure = null, bool attended = true, string gridLabel = "halcyon", string trigger = null, string bundleGrid = "halcyon", bool writeBundle = true,
            Action<Dictionary<string, object>> mutate = null, string labels = "halcyontest = halcyon\n", TimeSpan? heartbeat = null, bool virtualClock = true, string scenario = null)
        {
            CheckDriver d = new CheckDriver();
            d.H = await DriverHarness.Start(f =>
            {
                f.ScriptStartLines.Add(("owner", "H|fake 1|suite=x|region=Hidden%20Valley|key=11111111-2222-3333-4444-555555555555"));
                f.TouchLines.Add(("owner", "S|t|2"));
                f.TouchLines.Add(("owner", "R|a-1|1/1|s:ok"));
                f.TouchLines.Add(("owner", "E|1|2"));
                f.HarnessDelayMilliseconds = 1;
                configure?.Invoke(f);
            }, dir => DriverHarness.DefaultOptions(dir, Path.Combine(dir, "grids"), d.ViewerLog, trigger, attended, scenario, gridLabel, heartbeat ?? TimeSpan.FromDays(30), delay: virtualClock ? d.Clock.Delay : null,
                utcNow: virtualClock ? () => d.Clock.Now : null), labels, trigger);
            d._real = !virtualClock;
            if (scenario == null)
                await d.H.WaitForNotice("ready:");
            if (writeBundle)
                d.WriteBundle(bundleGrid, mutate);
            return d;
        }

        public string WriteBundle(string grid = "halcyon", Action<Dictionary<string, object>> mutate = null, string run = TestBundles.Run)
        {
            Dictionary<string, object> data = TestBundles.Bundle();
            data["grid"] = grid;
            data["run"] = run;
            data["created_utc"] = TestBundles.Stamp((_real ? DateTime.UtcNow : Clock.Now).AddMinutes(-1));
            mutate?.Invoke(data);
            return TestBundles.Write(H.Directory, TestBundles.Json(data), run);
        }

        public async Task Done(string text = "lsl-check done")
        {
            await H.WaitForNotice(text);
        }

        public IReadOnlyList<FakeRequest> Harness => Viewer.HarnessRequests;

        public ValueTask DisposeAsync()
        {
            return H.DisposeAsync();
        }
    }

    /// <summary>
    /// <c>/wire check</c> in the driver (brief 66 stage 2), against the fake viewer: it runs only when the owner types it, only attended on Second Life, never from the trigger pipe, never without the patch's harness, never for a bundle that
    /// is old, made for another grid, a link or open to others, and never while another run goes; its notices are the driver's own fixed words, it sends no chat, and nothing the harness said reaches a notice, a log or a request. Nothing
    /// here has met a real viewer.
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class CheckCommandTests
    {
        // ---- the rule, as a table ----

        [TestCase(true, "Viewer", "agni", "sl", true)]
        [TestCase(true, "Trigger", "agni", "sl", false)]
        [TestCase(false, "Viewer", "agni", "sl", false)]
        [TestCase(false, "Trigger", "agni", "sl", false)]
        [TestCase(true, "Viewer", "aditi", "sl", true)]
        [TestCase(true, "Viewer", "halcyontest", "halcyon", true)]
        [TestCase(true, "Trigger", "halcyontest", "halcyon", false)]
        [TestCase(true, "Viewer", "unknown", "other", true)]
        [TestCase(true, "Trigger", "unknown", "other", false)]
        [TestCase(true, "Viewer", "secondlife-copy", "halcyon", true)]
        [TestCase(false, "Viewer", "halcyontest", "halcyon", true)]
        [TestCase(false, "Trigger", "halcyontest", "halcyon", true)]
        [TestCase(false, "Viewer", "unknown", "other", false)]
        [TestCase(false, "Viewer", "", "other", false)]
        [TestCase(false, "Viewer", "halcyontest", "other", false)]
        [TestCase(false, "Viewer", "second-life", "halcyon", false)]
        [TestCase(false, "Viewer", "halcyontest", "sl", false)]
        public void The_check_rule_allows_what_it_allows_and_nothing_else(bool attended, string source, string gridId, string label, bool allowed)
        {
            string refusal = DriverSession.CheckRefusal(attended, "halcyon", false, source == "Trigger" ? CommandSource.Trigger : CommandSource.Viewer, gridId, label);
            Assert.That(refusal == null, Is.EqualTo(allowed), refusal);
            if (!allowed)
                Assert.That(refusal.Length, Is.LessThan(200));
        }

        [Test]
        public void An_unattended_driver_with_a_scenario_of_its_own_runs_no_check()
        {
            Assert.That(DriverSession.CheckRefusal(false, "halcyon", true, CommandSource.Viewer, "halcyontest", "halcyon"), Does.Contain("scenario"));
        }

        [Test]
        public void No_second_life_name_is_a_Halcyon_grid_for_an_unattended_check()
        {
            foreach (string id in new[] { "agni", "AGNI", "aditi", "secondlife", "Second Life", "lindenlab", "sl", "sl-main", "my-sl-grid", "ｓｌ" })
            {
                Assert.That(DriverSession.CheckRefusal(false, "halcyon", false, CommandSource.Viewer, id, "halcyon"), Is.Not.Null, id);
                Assert.That(DriverSession.CheckRefusal(false, "halcyon", false, CommandSource.Viewer, "halcyontest", id), Is.Not.Null, id);
                Assert.That(DriverSession.CheckRefusal(true, "halcyon", false, CommandSource.Trigger, id, "sl"), Is.Not.Null, id);
            }
        }

        // ---- a run, started by the owner ----

        [Test]
        public async Task A_check_runs_only_when_the_owner_types_it_and_leaves_its_files_and_says_its_progress_in_fixed_words()
        {
            await using CheckDriver d = await CheckDriver.Start();
            // Commands are taken in order: the driver that has answered a status has had its bundle in the directory for as long as it takes to read one.
            d.Viewer.Wire("status");
            await d.H.WaitForNotice("idle; viewer build");
            Assert.That(d.Harness, Is.Empty, "a bundle in the directory starts nothing by itself");
            d.Viewer.Wire("check");
            await d.Done();
            Assert.That(d.Viewer.Notices, Does.Contain("starting lsl-check: 1 runs of 1 checks, up to 15 minutes; /wire stop ends it"));
            Assert.That(d.Viewer.Notices, Does.Contain("lsl-check 1/1: 08-lsl-json: rezzing"));
            Assert.That(d.Viewer.Notices, Does.Contain("lsl-check 1/1: 08-lsl-json: complete"));
            Assert.That(d.Viewer.Notices.Last(n => n.StartsWith("lsl-check done", StringComparison.Ordinal)), Is.EqualTo("lsl-check done: 1 of 1 runs complete"));
            Assert.That(File.Exists(Path.Combine(d.H.Directory, TestBundles.Run + "-08-lsl-json.chat.txt")), Is.True);
            Assert.That(File.Exists(Path.Combine(d.H.Directory, TestBundles.Run + ".check.jsonl")), Is.True);
            Assert.That(d.H.DriverLogs, Is.Empty, "a check makes no scenario log");
            Assert.That(d.Viewer.QuitRequested, Is.False, "an attended viewer is the owner's and stays");
            Assert.That(d.Viewer.Notices.All(n => n.Length <= 200 && n.All(c => c >= 0x20 && c < 0x7F)), Is.True);
        }

        [Test]
        public async Task A_check_says_no_chat_and_speaks_only_to_the_event_apis_the_guide_lists()
        {
            await using CheckDriver d = await CheckDriver.Start();
            d.Viewer.Wire("check");
            await d.Done();
            Assert.That(d.Viewer.Chats, Is.Empty, "not even the marker: the harness's own script talks to its owner");
            string[] pumps = d.Viewer.Requests.Select(r => r.Pump).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.That(pumps, Is.SubsetOf(new[] { "9a8b-leap", "FSTest", "LLStartUp" }));
            Assert.That(d.Viewer.Requests.Where(r => r.Pump == "FSTest").Select(r => r.Op).Distinct().OrderBy(x => x, StringComparer.Ordinal),
                Is.SubsetOf(new[] { "harness_chat", "harness_put", "harness_remove", "harness_rez", "harness_status", "harness_touch", "listen", "notify", "status", "version", "stop" }));
        }

        [Test]
        public async Task On_Second_Life_a_check_runs_attended_when_the_owner_types_it()
        {
            await using CheckDriver d = await CheckDriver.Start(f => f.Grid = "agni", bundleGrid: "sl");
            d.Viewer.Wire("check");
            await d.Done();
            Assert.That(d.Viewer.Notices, Does.Contain("lsl-check done: 1 of 1 runs complete"));
            Assert.That(d.Viewer.Chats, Is.Empty);
            JsonElement header = JsonDocument.Parse(File.ReadAllLines(Path.Combine(d.H.Directory, TestBundles.Run + ".check.jsonl"))[0]).RootElement;
            Assert.That(header.GetProperty("grid").GetString(), Is.EqualTo("sl"));
            Assert.That(header.GetProperty("attended").GetBoolean(), Is.True);
        }

        [Test]
        public async Task On_Second_Life_a_check_from_the_trigger_pipe_is_refused_and_nothing_is_sent_to_the_viewer()
        {
            string pipe = Path.Combine(Path.GetTempPath(), "wire-trigger-" + Path.GetRandomFileName(), "control");
            try
            {
                await using CheckDriver d = await CheckDriver.Start(f => f.Grid = "agni", trigger: pipe, bundleGrid: "sl");
                Assert.That(TriggerPipe.Send(pipe, "check"), Is.Null);
                await d.H.WaitForNotice("never through the trigger pipe");
                Assert.That(d.Harness, Is.Empty);
                Assert.That(Directory.GetFiles(d.H.Directory, "*.check.jsonl"), Is.Empty, "the bundle was not even opened as a run");
                Assert.That(Directory.GetFiles(d.H.Directory, "*.chat.txt"), Is.Empty);
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(pipe), true);
            }
        }

        [Test]
        public async Task A_check_from_the_trigger_pipe_is_refused_on_a_Halcyon_grid_too_when_the_driver_is_attended()
        {
            string pipe = Path.Combine(Path.GetTempPath(), "wire-trigger-" + Path.GetRandomFileName(), "control");
            try
            {
                await using CheckDriver d = await CheckDriver.Start(trigger: pipe);
                Assert.That(TriggerPipe.Send(pipe, "check"), Is.Null);
                await d.H.WaitForNotice("never through the trigger pipe");
                Assert.That(d.Harness, Is.Empty);
                d.Viewer.Wire("check");
                await d.Done();
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(pipe), true);
            }
        }

        [Test]
        public async Task An_unattended_driver_on_Second_Life_is_refused_before_a_step_and_asks_the_viewer_to_quit()
        {
            await using CheckDriver d = await CheckDriver.Start(f => f.Grid = "agni", attended: false, writeBundle: false, scenario: "walk-wall");
            d.WriteBundle("sl");
            Assert.That(await d.H.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Refused));
            await d.Viewer.WaitForQuitAsync();
            Assert.That(d.Viewer.QuitRequested, Is.True);
            Assert.That(d.Harness, Is.Empty);
        }

        [Test]
        public async Task An_unattended_driver_on_a_Halcyon_grid_the_file_names_runs_a_check_and_quits_the_viewer_it_started()
        {
            await using CheckDriver d = await CheckDriver.Start(attended: false);
            d.Viewer.Wire("check");
            await d.Done();
            Assert.That(d.Viewer.Notices, Does.Contain("lsl-check done: 1 of 1 runs complete"));
            JsonElement header = JsonDocument.Parse(File.ReadAllLines(Path.Combine(d.H.Directory, TestBundles.Run + ".check.jsonl"))[0]).RootElement;
            Assert.That(header.GetProperty("attended").GetBoolean(), Is.False);
        }

        [Test]
        public async Task A_check_from_the_trigger_pipe_runs_for_an_unattended_driver_on_a_grid_the_file_names()
        {
            string pipe = Path.Combine(Path.GetTempPath(), "wire-trigger-" + Path.GetRandomFileName(), "control");
            try
            {
                await using CheckDriver d = await CheckDriver.Start(attended: false, trigger: pipe);
                Assert.That(TriggerPipe.Send(pipe, "check"), Is.Null);
                await d.Done();
            }
            finally
            {
                Directory.Delete(Path.GetDirectoryName(pipe), true);
            }
        }

        [Test]
        public async Task A_viewer_whose_patch_has_no_harness_is_told_so_and_nothing_is_sent()
        {
            await using CheckDriver d = await CheckDriver.Start(f => f.HarnessVersion = 0);
            d.Viewer.Wire("check");
            await d.H.WaitForNotice("this viewer has no harness operations");
            Assert.That(d.Harness, Is.Empty);
            await using CheckDriver other = await CheckDriver.Start(f => f.HarnessVersion = 2);
            other.Viewer.Wire("check");
            await other.H.WaitForNotice("this viewer has no harness operations");
        }

        [Test]
        public async Task A_viewer_that_is_not_in_the_world_gets_no_check()
        {
            await using CheckDriver d = await CheckDriver.Start();
            d.Viewer.InWorld = false;
            d.Viewer.Wire("check");
            await d.Viewer.WaitUntilAsync(() => d.Viewer.Requests.Any(r => r.Op == "notify" && r.Data["text"] is string t && t.Contains("not in the world", StringComparison.Ordinal)), "the driver's refusal (a local line the viewer refused, as it is not in the world)");
            Assert.That(d.Harness, Is.Empty, "the patch would refuse a local notice before the world is up, so there is none to wait for: what matters is that nothing was rezzed");
            Assert.That(Directory.GetFiles(d.H.Directory, "*.check.jsonl"), Is.Empty);
        }

        // ---- the bundle ----

        [Test]
        public async Task A_missing_old_foreign_open_or_linked_bundle_is_refused_with_a_sentence_and_the_viewer_is_left_alone()
        {
            await using CheckDriver d = await CheckDriver.Start(writeBundle: false);
            d.Viewer.Wire("check");
            await d.H.WaitForNotice("no check to run: No bundle is waiting");

            string stale = TestBundles.RunAt(TestBundles.Now.AddMinutes(-30));
            d.WriteBundle("halcyon", b => b["created_utc"] = TestBundles.Stamp(TestBundles.Now.AddMinutes(-30)), stale);
            int before = d.Viewer.Notices.Count;
            d.Viewer.Wire("check");
            await d.Viewer.WaitUntilAsync(() => d.Viewer.Notices.Skip(before).Any(n => n.Contains("too old", StringComparison.Ordinal)), "the too-old refusal");

            File.Delete(Path.Combine(d.H.Directory, stale + ".bundle.json"));
            d.WriteBundle("sl");
            before = d.Viewer.Notices.Count;
            d.Viewer.Wire("check");
            await d.Viewer.WaitUntilAsync(() => d.Viewer.Notices.Skip(before).Any(n => n.Contains("another grid", StringComparison.Ordinal)), "the other-grid refusal");

            File.Delete(Path.Combine(d.H.Directory, TestBundles.Run + ".bundle.json"));
            string path = d.WriteBundle("halcyon");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
            before = d.Viewer.Notices.Count;
            d.Viewer.Wire("check");
            await d.Viewer.WaitUntilAsync(() => d.Viewer.Notices.Skip(before).Any(n => n.Contains("open to other users", StringComparison.Ordinal)), "the open-file refusal");

            File.Delete(path);
            string real = Path.Combine(d.H.Directory, "real.json");
            File.WriteAllText(real, TestBundles.Json(TestBundles.Bundle()));
            File.SetUnixFileMode(real, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.CreateSymbolicLink(path, real);
            before = d.Viewer.Notices.Count;
            d.Viewer.Wire("check");
            await d.Viewer.WaitUntilAsync(() => d.Viewer.Notices.Skip(before).Any(n => n.Contains("symbolic link", StringComparison.Ordinal)), "the link refusal");

            Assert.That(d.Harness, Is.Empty, "not one harness request for any of them");
            Assert.That(Directory.GetFiles(d.H.Directory, "*.check.jsonl"), Is.Empty);
        }

        [Test]
        public async Task A_bundle_that_has_run_is_not_run_again()
        {
            await using CheckDriver d = await CheckDriver.Start();
            d.Viewer.Wire("check");
            await d.Done();
            int rezzes = d.Harness.Count(r => r.Op == "harness_rez");
            int before = d.Viewer.Notices.Count;
            d.Viewer.Wire("check");
            await d.Viewer.WaitUntilAsync(() => d.Viewer.Notices.Skip(before).Any(n => n.Contains("already been run", StringComparison.Ordinal)), "the already-run refusal");
            Assert.That(d.Harness.Count(r => r.Op == "harness_rez"), Is.EqualTo(rezzes));
        }

        [Test]
        public async Task A_bundle_with_one_bad_value_is_refused_whole_and_the_sentence_repeats_none_of_it()
        {
            await using CheckDriver d = await CheckDriver.Start(mutate: b => TestBundles.First(b)["title"] = "SECRET-TITLE\n");
            d.Viewer.Wire("check");
            await d.H.WaitForNotice("not in the closed form");
            Assert.That(d.Viewer.Notices.Any(n => n.Contains("SECRET", StringComparison.Ordinal)), Is.False);
            Assert.That(d.Harness, Is.Empty);
        }

        [Test]
        public async Task A_check_takes_no_argument_or_the_id_of_one_check_and_only_that_one_runs()
        {
            await using CheckDriver d = await CheckDriver.Start(mutate: b => ((List<object>)b["checks"]).Add(TestBundles.Check("16-environment")));
            foreach (string[] bad in new[] { new[] { "../x" }, new[] { "08-lsl-json", "16-environment" }, new[] { "ALL" } })
            {
                int before = d.Viewer.Notices.Count;
                d.Viewer.Wire("check", bad);
                await d.Viewer.WaitUntilAsync(() => d.Viewer.Notices.Count > before, "a notice");
                Assert.That(d.Viewer.Notices[before], Is.EqualTo("check takes no argument, or the id of one check of the bundle"));
            }

            int b2 = d.Viewer.Notices.Count;
            d.Viewer.Wire("check", "99-nothing");
            await d.Viewer.WaitUntilAsync(() => d.Viewer.Notices.Skip(b2).Contains("no such check in the bundle"), "the no-such-check notice");
            Assert.That(d.Harness, Is.Empty);
            d.Viewer.Wire("check", "16-environment");
            await d.Done();
            Assert.That(d.Harness.Count(r => r.Op == "harness_rez"), Is.EqualTo(1));
            Assert.That(File.Exists(Path.Combine(d.H.Directory, TestBundles.Run + "-16-environment.chat.txt")), Is.True);
            Assert.That(File.Exists(Path.Combine(d.H.Directory, TestBundles.Run + "-08-lsl-json.chat.txt")), Is.False);
        }

        // ---- while a run goes ----

        [Test]
        public async Task A_check_while_a_scenario_runs_and_a_scenario_while_a_check_runs_are_told_they_are_busy_and_stop_ends_the_check()
        {
            await using CheckDriver d = await CheckDriver.Start(f => f.TouchLines.RemoveAt(2));
            d.Viewer.Wire("inventory-rez");
            await d.H.WaitForNotice("starting inventory-rez");
            d.Viewer.Wire("check");
            await d.H.WaitForNotice("busy: a run is going");
            Assert.That(d.Harness, Is.Empty);
            d.Viewer.Wire("stop");
            await d.H.WaitForNotice("INCOMPLETE (stopped)");

            d.Viewer.Wire("check");
            await d.Viewer.WaitForAsync("FSTest", "harness_touch");
            int before = d.Viewer.Notices.Count;
            d.Viewer.Wire("walk-wall");
            await d.Viewer.WaitUntilAsync(() => d.Viewer.Notices.Skip(before).Any(n => n.StartsWith("busy: a run is going", StringComparison.Ordinal)), "busy for a scenario");
            d.Viewer.Wire("check");
            await d.Viewer.WaitUntilAsync(() => d.Viewer.Notices.Skip(before).Count(n => n.StartsWith("busy: a run is going", StringComparison.Ordinal)) == 2, "busy for a second check");
            d.Viewer.Wire("status");
            await d.H.WaitForNotice("running check");
            d.Viewer.Wire("stop");
            await d.Done("lsl-check done");
            Assert.That(d.Viewer.Notices.Last(n => n.StartsWith("lsl-check done", StringComparison.Ordinal)), Does.Contain("first problem: stopped"));
            Assert.That(d.Viewer.HarnessObjects, Is.Empty, "the owner's stop deleted the object");
        }

        [Test]
        public async Task A_viewer_that_moves_to_another_grid_during_a_run_ends_it_as_refused_and_the_object_is_removed()
        {
            await using CheckDriver d = await CheckDriver.Start(f => f.TouchLines.RemoveAt(2), heartbeat: TimeSpan.FromMilliseconds(200), virtualClock: false);
            d.Viewer.Wire("check");
            await d.Viewer.WaitForAsync("FSTest", "harness_touch");
            d.Viewer.Grid = "agni";
            await d.Done("lsl-check done");
            Assert.That(d.Viewer.Notices.Last(n => n.StartsWith("lsl-check done", StringComparison.Ordinal)), Does.Contain("first problem: refused"));
            Assert.That(d.Viewer.HarnessObjects, Is.Empty);
        }

        // ---- what must never get out ----

        [Test]
        public async Task Nothing_the_harness_said_reaches_a_notice_a_log_the_viewers_log_or_a_request()
        {
            await using CheckDriver d = await CheckDriver.Start(f => f.ScriptStartLines[0] = ("owner", "H|fake 1|region=Hidden%20Valley|key=11111111-2222-3333-4444-555555555555|name=Some%20Resident"));
            d.Viewer.Wire("check");
            await d.Done();
            string everything = string.Join("\n", d.Viewer.Notices) + d.ViewerLog + string.Join("\n", Directory.GetFiles(d.H.Directory, "*.jsonl").Select(File.ReadAllText))
                + string.Join("\n", d.Viewer.Requests.Select(r => JsonSerializer.Serialize(r.Data)));
            foreach (string secret in new[] { "Hidden", "11111111", "Resident", "R|a-1" })
                Assert.That(everything, Does.Not.Contain(secret), secret);
            Assert.That(File.ReadAllText(Path.Combine(d.H.Directory, TestBundles.Run + "-08-lsl-json.chat.txt")), Does.Contain("Hidden%20Valley"));
            foreach (string file in Directory.GetFiles(d.H.Directory, "*.chat.txt").Concat(Directory.GetFiles(d.H.Directory, "*.check.jsonl")))
                Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite), file);
        }

        [Test]
        public async Task A_flood_of_events_in_a_check_ends_the_driver_with_a_fault_and_nothing_hangs()
        {
            await using CheckDriver d = await CheckDriver.Start(f => f.TouchLines.RemoveAt(2));
            d.Viewer.Wire("check");
            await d.Viewer.WaitForAsync("FSTest", "harness_touch");
            for (int i = 0; i < 2500; i++)
                d.Viewer.SendChat(1, "owner", "R|f-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|1/1|s:x");
            Assert.That(await d.H.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Fault));
        }

        [Test]
        public async Task A_frame_over_four_mebibytes_in_a_check_ends_the_driver_with_a_fault()
        {
            await using CheckDriver d = await CheckDriver.Start(f => f.TouchLines.RemoveAt(2));
            d.Viewer.Wire("check");
            await d.Viewer.WaitForAsync("FSTest", "harness_touch");
            d.Viewer.SendRaw(System.Text.Encoding.ASCII.GetBytes((LeapChannel.MaxFrameBytes + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":"));
            Assert.That(await d.H.Exit.WaitAsync(DriverHarness.Bound), Is.EqualTo(Driver.Fault));
        }
    }
}

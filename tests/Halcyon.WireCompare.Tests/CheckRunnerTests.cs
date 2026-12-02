using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>A clock the waits move: a delay of the runner adds to it at once and really waits only a few milliseconds, so that a 20 second wait of the contract takes a moment (a wait of a day or more never ends, and moves nothing).</summary>
    internal sealed class VirtualClock
    {
        private long _ticks = TestBundles.Now.Ticks;

        public DateTime Now => new DateTime(Interlocked.Read(ref _ticks), DateTimeKind.Utc);

        public Task Delay(TimeSpan t, CancellationToken c)
        {
            // A wait of a day or more is one that is never meant to end in a test (the driver's heartbeat, a month): it does not move the clock. When it did, the time at which a task of the driver first asked for it was the time
            // that every bundle written before it was a month old at, and a bundle was "too old" on a busy machine.
            if (t >= TimeSpan.FromDays(1))
                return Task.Delay(Timeout.Infinite, c);
            Interlocked.Add(ref _ticks, t.Ticks);
            return Task.Delay(Math.Max(2, (int)(t.TotalMilliseconds / 25)), c);
        }
    }

    /// <summary>A fake viewer, the API on it, a private directory, a virtual clock and a runner whose notices are kept.</summary>
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    internal sealed class RunnerHarness : IAsyncDisposable
    {
        public ApiHarness Api { get; private init; }

        public VirtualClock Clock { get; } = new VirtualClock();

        public string Directory { get; private init; }

        public List<string> Notices { get; } = new List<string>();

        public bool GridRight { get; set; } = true;

        public FakeViewer Viewer => Api.Viewer;

        public static async Task<RunnerHarness> Create(Action<FakeViewer> configure = null)
        {
            ApiHarness api = await ApiHarness.Create(f =>
            {
                f.HarnessDelayMilliseconds = 1;
                f.ScriptStartLines.Add(("owner", "H|fake 1|suite=x|region=Hidden%20Valley|key=11111111-2222-3333-4444-555555555555"));
                f.TouchLines.Add(("owner", "S|t|2"));
                f.TouchLines.Add(("owner", "R|a-1|1/1|s:ok"));
                f.TouchLines.Add(("owner", "E|1|2"));
                configure?.Invoke(f);
            });
            return new RunnerHarness { Api = api, Directory = TestBundles.NewDirectory() };
        }

        public CheckRunnerOptions Options(Func<CheckRunnerOptions, CheckRunnerOptions> unused = null, string only = null, CheckTimings timings = null, string grid = "halcyon", Func<string, string, TextWriter> createChat = null)
        {
            return new CheckRunnerOptions
            {
                CreateChatWriter = createChat ?? ResultFiles.CreateWriter,
                Directory = Directory,
                Grid = grid,
                Viewer = "Firestorm-private 7.3.0.263231956",
                Attended = true,
                Delay = Clock.Delay,
                UtcNow = () => Clock.Now,
                Notice = (t, c) =>
                {
                    lock (Notices)
                        Notices.Add(t);
                    return Task.CompletedTask;
                },
                GridIsRight = () => GridRight,
                Timings = timings ?? new CheckTimings(),
                OnlyId = only,
            };
        }

        public Task<CheckRunResult> Run(CheckBundle bundle, CancellationToken stop = default, CheckRunnerOptions options = null)
        {
            return new CheckRunner(Api.Api, options ?? Options()).RunAsync(bundle, stop);
        }

        public List<JsonElement> Log()
        {
            string path = Path.Combine(Directory, TestBundles.Run + ".check.jsonl");
            if (!File.Exists(path))
                return new List<JsonElement>();
            return File.ReadAllLines(path).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
        }

        public string Chat(string id, string suffix = "")
        {
            return File.ReadAllText(Path.Combine(Directory, TestBundles.Run + "-" + id + suffix + ".chat.txt"));
        }

        public string[] Files => System.IO.Directory.GetFiles(Directory).Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal).ToArray();

        public async ValueTask DisposeAsync()
        {
            await Api.DisposeAsync();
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
    /// The runner of one bundle (brief 66 stage 2) against the fake viewer and a virtual clock: a complete run in the order the contract gives, with its chat file byte for byte and its check log in the closed schema, and each way
    /// a run ends (a script that does not compile, one that never starts, a timeout, a stall, the owner's stop, a missing capability, a refused put, dropped lines), the retries and the bounds of every wait, Plan B, and what must
    /// never reach a file (a foreign object's line, a control character, text in the check log). **Nothing here has met a real viewer.**
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class CheckRunnerTests
    {
        private static CheckBundle Bundle(Action<Dictionary<string, object>> mutate = null, params Dictionary<string, object>[] checks)
        {
            Dictionary<string, object> data = TestBundles.Bundle(checks);
            mutate?.Invoke(data);
            return CheckBundle.Parse(System.Text.Encoding.UTF8.GetBytes(TestBundles.Json(data)), TestBundles.Run);
        }

        private static Dictionary<string, object> KitCheck(string id, string item, Action<Dictionary<string, object>> mutate = null)
        {
            Dictionary<string, object> c = TestBundles.Check(id);
            c["object"] = new Dictionary<string, object> { ["kind"] = "kit", ["item"] = item, ["label"] = "kit" };
            mutate?.Invoke(c);
            return c;
        }

        private static string[] Ops(RunnerHarness h)
        {
            return h.Viewer.HarnessRequests.Select(r => r.Op.Substring("harness_".Length)).ToArray();
        }

        private static CheckTimings Quick(Func<CheckTimings, CheckTimings> unused = null)
        {
            return new CheckTimings();
        }

        // ---- a complete run ----

        [Test]
        public async Task A_complete_run_goes_in_the_contracts_order_and_leaves_its_chat_file_and_its_log()
        {
            await using RunnerHarness h = await RunnerHarness.Create();
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("complete"));
            Assert.That(Ops(h), Is.EqualTo(new[] { "status", "rez", "chat", "put", "put", "put", "touch", "status", "chat", "remove" }));
            FakeRequest rez = h.Viewer.HarnessRequests[1];
            Assert.That(rez.Data["label"], Is.EqualTo("json"));
            Assert.That(rez.Data["kind"], Is.EqualTo("box"));
            Assert.That(rez.Data["forward"], Is.EqualTo(2.0));
            Assert.That(rez.Data["up"], Is.EqualTo(0.0));
            Assert.That(h.Viewer.HarnessRequests[2].Data["on"], Is.EqualTo(true));
            Assert.That(h.Viewer.HarnessRequests[2].Data["debug"], Is.EqualTo(true));
            string[] puts = h.Viewer.HarnessRequests.Where(r => r.Op == "harness_put").Select(r => (string)r.Data["type"] + ":" + (string)r.Data["name"]).ToArray();
            Assert.That(puts, Is.EqualTo(new[] { "notecard:cases-00", "notecard:cases-01", "script:harness" }), "the notecards in the bundle's order, then the script");
            Assert.That(h.Viewer.HarnessRequests.Last(r => r.Op == "harness_put").Data["running"], Is.EqualTo(true));
            Assert.That(h.Viewer.HarnessRequests.Last().Op, Is.EqualTo("harness_remove"));
            Assert.That(h.Viewer.ChatOn, Is.False);
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);
            Assert.That(h.Viewer.RemovedObjects, Has.Count.EqualTo(1));
            Assert.That(h.Notices, Does.Contain("lsl-check 1/1: 08-lsl-json: rezzing"));

            Assert.That(h.Chat("08-lsl-json"), Is.EqualTo("H|fake 1|suite=x|region=Hidden%20Valley|key=11111111-2222-3333-4444-555555555555\nS|t|2\nR|a-1|1/1|s:ok\nE|1|2\n"));
            string path = Path.Combine(h.Directory, TestBundles.Run + "-08-lsl-json.chat.txt");
            Assert.That(File.GetUnixFileMode(path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
            Assert.That(File.GetUnixFileMode(Path.Combine(h.Directory, TestBundles.Run + ".check.jsonl")), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));

            List<JsonElement> log = h.Log();
            Assert.That(log, Has.Count.EqualTo(3));
            Assert.That(log[0].GetProperty("type").GetString(), Is.EqualTo("header"));
            Assert.That(log[0].GetProperty("run").GetString(), Is.EqualTo(TestBundles.Run));
            Assert.That(log[0].GetProperty("grid").GetString(), Is.EqualTo("halcyon"));
            Assert.That(log[0].GetProperty("viewer").GetString(), Is.EqualTo("Firestorm-private 7.3.0.263231956"));
            Assert.That(log[0].GetProperty("attended").GetBoolean(), Is.True);
            JsonElement check = log[1];
            Assert.That(check.GetProperty("type").GetString(), Is.EqualTo("check"));
            Assert.That(check.GetProperty("id").GetString(), Is.EqualTo("08-lsl-json"));
            Assert.That(check.GetProperty("suffix").GetString(), Is.Empty);
            Assert.That(check.GetProperty("outcome").GetString(), Is.EqualTo("complete"));
            Assert.That(check.GetProperty("lines").GetInt32(), Is.EqualTo(4));
            Assert.That(check.GetProperty("debug").GetInt32(), Is.Zero);
            Assert.That(check.GetProperty("dropped").GetInt32(), Is.Zero);
            Assert.That(check.GetProperty("puts").GetInt32(), Is.EqualTo(3));
            Assert.That(check.GetProperty("created").GetInt32(), Is.EqualTo(3));
            Assert.That(check.GetProperty("compiled").GetBoolean(), Is.True);
            Assert.That(check.GetProperty("deleted").GetBoolean(), Is.True);
            Assert.That(log[2].GetProperty("type").GetString(), Is.EqualTo("outcome"));
            Assert.That(log[2].GetProperty("outcome").GetString(), Is.EqualTo("complete"));
        }

        [Test]
        public async Task The_check_log_is_in_the_closed_schema_and_holds_none_of_what_the_harness_said()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.ScriptStartLines[0] = ("owner", "H|fake 1|region=Hidden%20Valley|key=11111111-2222-3333-4444-555555555555|name=Some%20Resident"));
            await h.Run(Bundle());
            string text = File.ReadAllText(Path.Combine(h.Directory, TestBundles.Run + ".check.jsonl"));
            foreach (string secret in new[] { "Hidden", "11111111", "Resident", "fake", "R|a-1" })
                Assert.That(text, Does.Not.Contain(secret), secret);
            foreach (string notice in h.Notices)
            {
                foreach (string secret in new[] { "Hidden", "11111111", "Resident", "R|a-1" })
                    Assert.That(notice, Does.Not.Contain(secret), notice);
            }

            Assert.That(h.Chat("08-lsl-json"), Does.Contain("Hidden%20Valley"), "the owner's own results file holds what the harness said");
            string[] keys = { "type", "schema", "run", "grid", "viewer", "attended", "id", "suffix", "outcome", "lines", "debug", "dropped", "puts", "created", "compiled", "compile_errors", "seconds", "deleted", "reason" };
            foreach (JsonElement line in h.Log())
            {
                foreach (JsonProperty p in line.EnumerateObject())
                    Assert.That(keys, Does.Contain(p.Name), p.Name);
            }
        }

        [Test]
        public async Task A_debug_line_is_written_as_D_and_its_text_percent_encoded_and_is_counted()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.TouchLines.Insert(1, ("debug", "Script run-time error: x|y éè")));
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("complete"));
            string chat = h.Chat("08-lsl-json");
            Assert.That(chat, Does.Contain("\nD|Script%20run-time%20error%3A%20x%7Cy%20%C3%A9%C3%A8\n"));
            Assert.That(chat.Split('\n').Where(l => l.Length > 0).All(l => l.Length > 1 && l[1] == '|'), Is.True, "every line of the file starts with a capital and a bar");
            Assert.That(h.Log()[1].GetProperty("debug").GetInt32(), Is.EqualTo(1));
            Assert.That(h.Log()[1].GetProperty("lines").GetInt32(), Is.EqualTo(4));
        }

        [Test]
        public async Task The_chat_file_only_ever_holds_lines_of_a_capital_and_a_bar_and_debug_lines()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f =>
            {
                f.TouchLines.Insert(0, ("owner", "just some chat of an avatar"));
                f.TouchLines.Insert(0, ("owner", "h|lowercase"));
                f.TouchLines.Insert(0, ("owner", "R|with a\u0007bell|1/1|x"));
                f.TouchLines.Insert(0, ("owner", "R|with\ta tab|1/1|x"));
                f.TouchLines.Insert(0, ("owner", "R\u0085|c1 control"));
            });
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(h.Chat("08-lsl-json"), Is.EqualTo("H|fake 1|suite=x|region=Hidden%20Valley|key=11111111-2222-3333-4444-555555555555\nS|t|2\nR|a-1|1/1|s:ok\nE|1|2\n"));
            Assert.That(result.Runs.Single().Dropped, Is.EqualTo(5));
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("incomplete"), "a line the driver dropped makes the run incomplete, as one the patch dropped does");
        }

        [Test]
        public async Task A_line_of_an_object_nobody_rezzed_and_an_event_that_is_not_that_shape_are_never_written_or_obeyed()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f =>
            {
                f.ScriptStartLines.Add(("owner", "X|after the ready line"));
            });
            Task<CheckRunResult> run = h.Run(Bundle());
            await h.Viewer.WaitForAsync("FSTest", "harness_chat");
            h.Viewer.SendChat(99, "owner", "E|this ends nothing");
            h.Viewer.SendChat(2, "owner", "E|another foreign handle");
            h.Viewer.SendRawChatEvent(new Dictionary<string, object> { ["object"] = "1", ["kind"] = "owner", ["text"] = "E|a handle that is text" });
            h.Viewer.SendRawChatEvent(new Dictionary<string, object> { ["kind"] = "owner", ["text"] = "E|no handle" });
            CheckRunResult result = await run;
            string chat = h.Chat("08-lsl-json");
            Assert.That(chat, Does.Not.Contain("this ends nothing").And.Not.Contain("foreign").And.Not.Contain("a handle that is text").And.Not.Contain("no handle"));
            Assert.That(result.Runs.Single().Outcome, Is.AnyOf("complete", "incomplete"));
            Assert.That(h.Log()[1].GetProperty("dropped").GetInt32(), Is.GreaterThanOrEqualTo(0));
        }

        // ---- how a run ends ----

        [Test]
        public async Task A_script_that_does_not_compile_ends_the_run_as_uncompiled_with_its_error_count_and_is_not_touched()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.CompileOk = false);
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("uncompiled"));
            Assert.That(result.Outcome, Is.EqualTo("uncompiled"));
            Assert.That(Ops(h), Does.Not.Contain("touch"));
            Assert.That(h.Log()[1].GetProperty("compiled").GetBoolean(), Is.False);
            Assert.That(h.Log()[1].GetProperty("compile_errors").GetInt32(), Is.EqualTo(1));
            Assert.That(h.Viewer.HarnessObjects, Is.Empty, "the object is removed");
        }

        [Test]
        public async Task A_script_that_never_says_its_ready_line_is_no_start_after_twenty_seconds_and_is_not_touched()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.ScriptStartLines.Clear());
            DateTime before = h.Clock.Now;
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("no-start"));
            Assert.That(h.Clock.Now - before, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(20)).And.LessThan(TimeSpan.FromSeconds(25)));
            Assert.That(Ops(h), Does.Not.Contain("touch"));
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);
        }

        [Test]
        public async Task A_run_that_never_says_its_end_line_times_out_after_its_seconds()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.TouchLines.RemoveAt(2));
            CheckRunResult result = await h.Run(Bundle(b =>
            {
                TestBundles.First(b)["seconds"] = 30;
                TestBundles.First(b)["stall_seconds"] = 600;
            }));
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("timeout"));
            Assert.That(h.Chat("08-lsl-json"), Does.Contain("R|a-1|1/1|s:ok"), "what came before the timeout is kept");
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);
        }

        [Test]
        public async Task A_run_that_says_nothing_for_the_stall_time_after_the_touch_is_stalled()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.TouchLines.RemoveAt(2));
            CheckRunResult result = await h.Run(Bundle(b =>
            {
                TestBundles.First(b)["seconds"] = 3600;
                TestBundles.First(b)["stall_seconds"] = 10;
            }));
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("stalled"));
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);
        }

        [Test]
        public async Task The_owners_stop_ends_the_run_as_stopped_cleans_up_and_leaves_the_rest_of_the_bundle_unrun()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.TouchLines.RemoveAt(2));
            using CancellationTokenSource stop = new CancellationTokenSource();
            Task<CheckRunResult> run = h.Run(Bundle(b => ((List<object>)b["checks"]).Add(TestBundles.Check("16-environment"))), stop.Token);
            await h.Viewer.WaitForAsync("FSTest", "harness_touch");
            stop.Cancel();
            CheckRunResult result = await run;
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("stopped"));
            Assert.That(result.Outcome, Is.EqualTo("stopped"));
            Assert.That(result.NotRun, Is.EqualTo(1));
            Assert.That(h.Viewer.HarnessObjects, Is.Empty, "the object was removed with a token the stop did not cancel");
            Assert.That(h.Viewer.ChatOn, Is.False);
            Assert.That(h.Log().Count(l => l.GetProperty("type").GetString() == "check"), Is.EqualTo(1));
            Assert.That(h.Log().Last().GetProperty("outcome").GetString(), Is.EqualTo("stopped"));
        }

        [Test]
        public async Task A_stop_before_the_first_step_runs_nothing()
        {
            await using RunnerHarness h = await RunnerHarness.Create();
            using CancellationTokenSource stop = new CancellationTokenSource();
            stop.Cancel();
            CheckRunResult result = await h.Run(Bundle(), stop.Token);
            Assert.That(result.Outcome, Is.EqualTo("stopped"));
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);
            Assert.That(Ops(h), Does.Not.Contain("rez"));
        }

        [Test]
        public async Task A_grid_that_is_no_longer_the_one_the_run_is_for_ends_the_run_as_refused_and_cleans_up()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.TouchLines.RemoveAt(2));
            Task<CheckRunResult> run = h.Run(Bundle(b =>
            {
                TestBundles.First(b)["seconds"] = 3600;
                TestBundles.First(b)["stall_seconds"] = 600;
            }));
            await h.Viewer.WaitForAsync("FSTest", "harness_touch");
            h.GridRight = false;
            CheckRunResult result = await run;
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("refused"));
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);
            Assert.That(result.NotRun, Is.Zero);
        }

        [Test]
        public async Task A_viewer_that_is_not_in_the_world_refuses_the_whole_bundle_before_a_rez()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.InWorld = false);
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("refused"));
            Assert.That(Ops(h), Is.EqualTo(new[] { "status" }));
        }

        // ---- capabilities ----

        [Test]
        public async Task A_region_without_the_notecard_or_script_capability_stops_the_run_as_no_capability_before_any_rez()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.NotecardTaskCapability = false);
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("no-capability"));
            Assert.That(Ops(h), Is.EqualTo(new[] { "status" }));
            await using RunnerHarness g = await RunnerHarness.Create(f => f.ScriptTaskCapability = false);
            Assert.That((await g.Run(Bundle())).Outcome, Is.EqualTo("no-capability"));
        }

        [Test]
        public async Task Without_create_item_a_box_check_with_no_plan_B_kit_is_no_capability_and_a_kit_check_goes_on()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f =>
            {
                f.CreateItemCapability = false;
                f.AddKitObject("envset-kit", FakeViewer.Notecard("cases-00"), FakeViewer.Notecard("cases-01"), FakeViewer.Script("harness"));
            });
            CheckRunResult result = await h.Run(Bundle(null, TestBundles.Check("08-lsl-json"), KitCheck("16-llsetenvironment", "envset-kit")));
            Assert.That(result.Runs.Select(r => r.Id + ":" + r.Outcome), Is.EqualTo(new[] { "08-lsl-json:no-capability", "16-llsetenvironment:complete" }));
            Assert.That(h.Viewer.HarnessRequests.Where(r => r.Op == "harness_put").All(r => true), Is.True);
            Assert.That(h.Viewer.RemovedObjects.Single().Kind, Is.EqualTo("kit"));
            Assert.That(h.Viewer.RemovedObjects.Single().Items.Single(i => i.Name == "cases-01").Text, Is.EqualTo("a-1|echo|s:%C3%A9\n"), "the kit's empty notecard was replaced, nothing was made");
            Assert.That(h.Log().First(l => l.GetProperty("type").GetString() == "check" && l.GetProperty("outcome").GetString() == "complete").GetProperty("created").GetInt32(), Is.Zero);
        }

        [Test]
        public async Task Plan_B_rezzes_the_plain_kit_and_puts_every_notecard_it_holds_so_no_old_case_runs()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f =>
            {
                f.CreateItemCapability = false;
                f.AddKitObject("plain-kit", FakeViewer.Notecard("cases-00", "OLD"), FakeViewer.Notecard("cases-01", "OLD"), FakeViewer.Notecard("cases-02", "OLD"), FakeViewer.Notecard("cases-03", "OLD"), FakeViewer.Script("harness"));
            });
            CheckRunResult result = await h.Run(Bundle(b => TestBundles.First(b)["plan_b_kit"] = "plain-kit"));
            Assert.That(result.Outcome, Is.EqualTo("complete"));
            FakeRequest rez = h.Viewer.HarnessRequests.First(r => r.Op == "harness_rez");
            Assert.That(rez.Data["kind"], Is.EqualTo("kit"));
            Assert.That(rez.Data["item"], Is.EqualTo("plain-kit"));
            string[] puts = h.Viewer.HarnessRequests.Where(r => r.Op == "harness_put").Select(r => (string)r.Data["name"]).ToArray();
            Assert.That(puts, Is.EqualTo(new[] { "cases-00", "cases-01", "cases-02", "cases-03", "harness" }));
            FakeHarnessObject kit = h.Viewer.RemovedObjects.Single();
            Assert.That(kit.Items.Single(i => i.Name == "cases-02").Text, Is.Empty, "an unused notecard is emptied");
            Assert.That(kit.Items.Single(i => i.Name == "cases-03").Text, Is.Empty);
            Assert.That(kit.Items.Single(i => i.Name == "cases-01").Text, Does.Contain("a-1"));
            Assert.That(h.Log()[1].GetProperty("created").GetInt32(), Is.Zero, "Plan B only replaces");
        }

        [Test]
        public async Task Create_item_unknown_is_waited_for_and_unknown_for_good_stops_the_bundle_with_a_fixed_code()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.CapabilitiesUnknownFor = 3);
            Assert.That((await h.Run(Bundle())).Outcome, Is.EqualTo("complete"));
            Assert.That(Ops(h).Count(o => o == "status"), Is.GreaterThanOrEqualTo(4));
            await using RunnerHarness g = await RunnerHarness.Create(f => f.CapabilitiesUnknownFor = int.MaxValue);
            DateTime before = g.Clock.Now;
            CheckRunResult result = await g.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("no-capability"));
            Assert.That(g.Clock.Now - before, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(15)));
            Assert.That(Ops(g), Does.Not.Contain("rez"));
            Assert.That(Ops(g), Does.Not.Contain("put"), "nothing is made before the capability is known");
        }

        // ---- retries and their bounds ----

        [Test]
        public async Task Too_soon_and_kit_loading_and_objects_still_loading_are_retried_for_a_rez()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f =>
            {
                f.FailTimes("harness_rez", "too soon", 2);
                f.FailTimes("harness_rez", "kit folder loading", 2);
                f.ObjectsLoadingFor(2);
                f.AddKitObject("gltf-kit");
            });
            CheckRunResult result = await h.Run(Bundle(null, KitCheck("17-gltf", "gltf-kit")));
            Assert.That(result.Outcome, Is.EqualTo("complete"));
            Assert.That(Ops(h).Count(o => o == "rez"), Is.EqualTo(7));
        }

        [Test]
        public async Task A_rez_that_stays_too_soon_for_twenty_seconds_is_rez_failed_and_the_next_check_still_runs()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.FailTimes("harness_rez", "too soon", 1000));
            DateTime before = h.Clock.Now;
            CheckRunResult result = await h.Run(Bundle(b => ((List<object>)b["checks"]).Add(TestBundles.Check("16-environment"))));
            Assert.That(result.Runs.Select(r => r.Outcome), Is.EqualTo(new[] { "rez-failed", "rez-failed" }));
            Assert.That(result.Runs[0].Code, Is.EqualTo("too-soon"));
            Assert.That(h.Clock.Now - before, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(40)));
        }

        [Test]
        public async Task A_kit_that_is_missing_is_rez_failed_with_its_code_and_a_rez_limit_stops_the_bundle()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.KitState = "absent");
            CheckRunResult result = await h.Run(Bundle(null, KitCheck("17-gltf", "gltf-kit"), TestBundles.Check("16-environment")));
            Assert.That(result.Runs.Select(r => r.Outcome + ":" + r.Code), Is.EqualTo(new[] { "rez-failed:kit-folder-missing", "complete:" }));
            await using RunnerHarness g = await RunnerHarness.Create(f => f.FailTimes("harness_rez", "rez limit reached", 5));
            CheckRunResult limited = await g.Run(Bundle(b => ((List<object>)b["checks"]).Add(TestBundles.Check("16-environment"))));
            Assert.That(limited.Runs, Has.Count.EqualTo(1));
            Assert.That(limited.NotRun, Is.EqualTo(1), "a limit that will not lift ends the bundle");
        }

        [Test]
        public async Task A_busy_put_is_retried_every_half_second_for_thirty_seconds()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.FailTimes("harness_put", "busy", 3));
            DateTime before = h.Clock.Now;
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("complete"));
            Assert.That(h.Viewer.HarnessRequests.Count(r => r.Op == "harness_put"), Is.EqualTo(6));
            await using RunnerHarness g = await RunnerHarness.Create(f => f.FailTimes("harness_put", "busy", 10_000));
            DateTime start = g.Clock.Now;
            CheckRunResult stuck = await g.Run(Bundle());
            Assert.That(stuck.Runs.Single().Outcome, Is.EqualTo("fault"));
            Assert.That(g.Clock.Now - start, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(29)).And.LessThan(TimeSpan.FromSeconds(40)), "thirty seconds, the sends being spaced by 1.1 s: the last one is at 29.7 s");
            Assert.That(before, Is.Not.EqualTo(default(DateTime)));
        }

        // ---- the patch's one-second rule between puts, and the reason of a check line ----

        [Test]
        public async Task A_put_that_is_too_soon_is_waited_for_and_sent_again_and_the_log_counts_the_real_puts()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.FailTimes("harness_put", "too soon", 1));
            DateTime before = h.Clock.Now;
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("complete"));
            Assert.That(h.Viewer.HarnessRequests.Count(r => r.Op == "harness_put"), Is.EqualTo(4), "the first put was sent twice");
            string[] puts = h.Viewer.HarnessRequests.Where(r => r.Op == "harness_put").Select(r => (string)r.Data["name"]).ToArray();
            Assert.That(puts, Is.EqualTo(new[] { "cases-00", "cases-00", "cases-01", "harness" }), "the same put again, then the rest in order");
            JsonElement check = h.Log()[1];
            Assert.That(check.GetProperty("puts").GetInt32(), Is.EqualTo(3), "only the puts the viewer took");
            Assert.That(check.GetProperty("created").GetInt32(), Is.EqualTo(3));
            Assert.That(check.GetProperty("reason").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(h.Clock.Now - before, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(1.2)), "about 1.2 s were waited");
        }

        [Test]
        public async Task A_put_that_is_too_soon_for_ever_ends_as_a_fault_after_ten_sends_and_is_never_a_refusal_that_stops_the_bundle()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.FailTimes("harness_put", "too soon", 10_000));
            DateTime before = h.Clock.Now;
            CheckRunResult result = await h.Run(Bundle(b => ((List<object>)b["checks"]).AddRange(new[] { TestBundles.Check("16-environment"), TestBundles.Check("17-gltf") })));
            Assert.That(result.Runs.Select(r => r.Outcome + ":" + r.Code), Is.EqualTo(new[] { "fault:too-soon", "fault:too-soon", "fault:too-soon" }));
            Assert.That(result.NotRun, Is.Zero, "too soon is not a refused upload: the bundle is not stopped");
            Assert.That(h.Viewer.HarnessRequests.Count(r => r.Op == "harness_put"), Is.EqualTo(30), "ten sends a run, never an endless loop");
            Assert.That(h.Clock.Now - before, Is.LessThan(TimeSpan.FromSeconds(120)));
            List<JsonElement> checks = h.Log().Where(l => l.GetProperty("type").GetString() == "check").ToList();
            Assert.That(checks.Select(c => c.GetProperty("reason").GetString()), Is.All.EqualTo("too-soon"));
            Assert.That(checks.Select(c => c.GetProperty("puts").GetInt32()), Is.All.Zero);
            Assert.That(h.Viewer.HarnessObjects, Is.Empty, "every object is still removed");
        }

        [Test]
        public async Task Consecutive_puts_are_spaced_by_at_least_one_and_a_tenth_of_a_second()
        {
            await using RunnerHarness spaced = await RunnerHarness.Create();
            DateTime before = spaced.Clock.Now;
            await spaced.Run(Bundle());
            TimeSpan withSpacing = spaced.Clock.Now - before;
            await using RunnerHarness none = await RunnerHarness.Create();
            DateTime start = none.Clock.Now;
            await none.Run(Bundle(), default, none.Options(timings: new CheckTimings { PutSpacing = TimeSpan.Zero }));
            TimeSpan without = none.Clock.Now - start;
            Assert.That(withSpacing - without, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(2.1)), "three puts have two gaps of 1.1 s");
        }

        [Test]
        public async Task The_check_line_names_what_ended_a_fault_a_failed_rez_and_a_missing_capability_with_a_code_and_never_the_viewers_words()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.KitState = "absent");
            await h.Run(Bundle(null, KitCheck("17-gltf", "gltf-kit")));
            JsonElement rezFailed = h.Log()[1];
            Assert.That(rezFailed.GetProperty("outcome").GetString(), Is.EqualTo("rez-failed"));
            Assert.That(rezFailed.GetProperty("reason").GetString(), Is.EqualTo("kit-folder-missing"));
            Assert.That(rezFailed.GetProperty("created").GetInt32(), Is.Zero);
            Assert.That(File.ReadAllText(Path.Combine(h.Directory, TestBundles.Run + ".check.jsonl")), Does.Not.Contain("kit folder not found"));

            await using RunnerHarness g = await RunnerHarness.Create(f => f.PutDeferredError = "refused");
            await g.Run(Bundle());
            Assert.That(g.Log()[1].GetProperty("reason").GetString(), Is.EqualTo("refused"));

            await using RunnerHarness w = await RunnerHarness.Create(f => f.FailTimes("harness_put", "a sentence of a newer patch", 1));
            await w.Run(Bundle());
            Assert.That(w.Log()[1].GetProperty("reason").GetString(), Is.EqualTo("refused"), "an unknown sentence is a refusal, whatever it says");
            Assert.That(File.ReadAllText(Path.Combine(w.Directory, TestBundles.Run + ".check.jsonl")), Does.Not.Contain("newer patch"));

            await using RunnerHarness n = await RunnerHarness.Create(f => f.CreateItemCapability = false);
            await n.Run(Bundle(null, TestBundles.Check("08-lsl-json")));
            JsonElement noCapability = n.Log()[1];
            Assert.That(noCapability.GetProperty("outcome").GetString(), Is.EqualTo("no-capability"));
            Assert.That(noCapability.GetProperty("reason").GetString(), Is.EqualTo("no-capability"));
        }

        [Test]
        public async Task A_complete_or_stalled_run_has_a_null_reason()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.TouchLines.RemoveAt(2));
            await h.Run(Bundle(b =>
            {
                TestBundles.First(b)["seconds"] = 3600;
                TestBundles.First(b)["stall_seconds"] = 10;
            }));
            JsonElement check = h.Log()[1];
            Assert.That(check.GetProperty("outcome").GetString(), Is.EqualTo("stalled"));
            Assert.That(check.GetProperty("reason").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public void The_check_log_writes_a_reason_only_from_the_closed_set_of_codes_and_an_error_never_shows_the_value()
        {
            string run = TestBundles.Run;
            foreach (string code in HarnessCodes.All)
            {
                using StringWriter good = new StringWriter();
                using CheckLogWriter w = new CheckLogWriter(good, run, "halcyon", "Firestorm-private 7.3.0.263231956", true);
                w.Check("08-lsl-json", string.Empty, "fault", 0, 0, 0, 0, 0, null, 0, 1, true, code);
                Assert.That(good.ToString(), Does.Contain("\"reason\":\"" + code + "\""));
            }

            using StringWriter bad = new StringWriter();
            using CheckLogWriter writer = new CheckLogWriter(bad, run, "halcyon", "Firestorm-private 7.3.0.263231956", true);
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => writer.Check("08-lsl-json", string.Empty, "fault", 0, 0, 0, 0, 0, null, 0, 1, true, "kit folder not found"));
            Assert.That(e.Message, Does.Not.Contain("kit folder not found"));
            Assert.That(bad.ToString(), Does.Not.Contain("kit folder"));
        }

        [Test]
        public async Task A_touch_that_is_too_soon_is_retried()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.FailTimes("harness_touch", "too soon", 2));
            Assert.That((await h.Run(Bundle())).Outcome, Is.EqualTo("complete"));
            Assert.That(h.Viewer.HarnessRequests.Count(r => r.Op == "harness_touch"), Is.EqualTo(3));
        }

        [Test]
        public async Task A_touch_that_was_accepted_but_never_answered_is_sent_once_more_and_once_only()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.IgnoreTouches = 1);
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("complete"));
            Assert.That(h.Viewer.HarnessRequests.Count(r => r.Op == "harness_touch"), Is.EqualTo(2), "ObjectGrab goes out over unreliable UDP: ok is not delivery");

            await using RunnerHarness g = await RunnerHarness.Create(f => f.IgnoreTouches = 5);
            CheckRunResult lost = await g.Run(Bundle(b =>
            {
                TestBundles.First(b)["stall_seconds"] = 60;
            }));
            Assert.That(g.Viewer.HarnessRequests.Count(r => r.Op == "harness_touch"), Is.EqualTo(2), "never a third");
            Assert.That(lost.Runs.Single().Outcome, Is.EqualTo("stalled"));
        }

        [Test]
        public async Task A_probe_is_touched_exactly_once_whatever_its_end_line_so_the_unicode_probes_public_second_touch_stays_the_owners()
        {
            foreach ((string end, string endLine) in new[] { ("U|done", "U|done"), ("G|done", "G|done"), ("E|", "E|1|2") })
            {
                await using RunnerHarness h = await RunnerHarness.Create(f =>
                {
                    f.IgnoreTouches = 1;
                    f.ScriptStartLines.Clear();
                    f.ScriptStartLines.Add(("owner", "P|probe 1|ready"));
                    f.TouchLines.Clear();
                    f.TouchLines.Add(("owner", endLine));
                });
                Dictionary<string, object> probe = TestBundles.Check("62-unicode-lsl");
                probe["ready"] = "P|";
                probe["end"] = end;
                probe["stall_seconds"] = 60;
                CheckRunResult result = await h.Run(Bundle(null, probe));
                Assert.That(h.Viewer.HarnessRequests.Count(r => r.Op == "harness_touch"), Is.EqualTo(1), end + ": a probe is never touched again by the runner");
                Assert.That(result.Runs.Single().Outcome, Is.EqualTo("stalled"), end);
            }
        }

        /// <summary>A chat file that has no room: every write is an <see cref="IOException"/> (a full disk).</summary>
        private sealed class FullDiskWriter : TextWriter
        {
            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;

            public override void Write(char value)
            {
                throw new IOException("No space left on device");
            }

            public override void Write(string value)
            {
                throw new IOException("No space left on device");
            }

            public override void Flush()
            {
                throw new IOException("No space left on device");
            }
        }

        [Test]
        public async Task A_chat_file_that_cannot_be_written_ends_the_run_as_a_fault_and_the_object_is_still_removed_and_the_bundle_stops()
        {
            await using RunnerHarness h = await RunnerHarness.Create();
            CheckRunResult result = await h.Run(Bundle(b => ((List<object>)b["checks"]).Add(TestBundles.Check("16-environment"))), default, h.Options(createChat: (_, _) => new FullDiskWriter()));
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("fault"));
            Assert.That(result.NotRun, Is.EqualTo(1), "a disk that is full is full for the next check too");
            Assert.That(Ops(h), Does.Contain("remove"), "cleanup ran: the object is removed by its handle");
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);
            Assert.That(h.Viewer.ChatOn, Is.False);
            Assert.That(result.Runs.Single().Deleted, Is.True);
            Assert.That(h.Notices, Has.Some.Contain("08-lsl-json: fault"));
            Assert.That(h.Log().Last().GetProperty("outcome").GetString(), Is.EqualTo("fault"), "the check log still ends with its outcome line");
            Assert.That(h.Notices.Concat(File.ReadAllLines(Path.Combine(h.Directory, TestBundles.Run + ".check.jsonl"))), Has.None.Contain("No space left"), "the exception's words are kept nowhere");
        }

        // ---- the patch's drops, refusals and orphans ----

        [Test]
        public async Task Dropped_lines_make_the_run_incomplete_even_when_the_end_line_came()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.DroppedLines = 3);
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("incomplete"));
            Assert.That(result.Runs.Single().Dropped, Is.EqualTo(3));
            Assert.That(h.Log()[1].GetProperty("dropped").GetInt32(), Is.EqualTo(3));
            Assert.That(h.Chat("08-lsl-json"), Does.Contain("E|1|2"), "the file is the lines that came");
        }

        [Test]
        public async Task A_refused_upload_ends_its_run_and_a_second_in_a_row_stops_the_bundle()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.PutDeferredError = "refused");
            CheckRunResult result = await h.Run(Bundle(b => ((List<object>)b["checks"]).AddRange(new[] { TestBundles.Check("16-environment"), TestBundles.Check("17-gltf") })));
            Assert.That(result.Runs.Select(r => r.Outcome), Is.EqualTo(new[] { "fault", "fault" }));
            Assert.That(result.NotRun, Is.EqualTo(1));
            Assert.That(h.Viewer.HarnessRequests.Count(r => r.Op == "harness_put"), Is.EqualTo(2), "one refused put each, never a retry: every failed upload pops an alert in the owner's viewer");
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);
        }

        [Test]
        public async Task A_refusal_the_viewer_words_in_a_way_nobody_knows_counts_as_a_refusal()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.FailTimes("harness_put", "a sentence of a newer patch", 100));
            CheckRunResult result = await h.Run(Bundle(b => ((List<object>)b["checks"]).AddRange(new[] { TestBundles.Check("16-environment"), TestBundles.Check("17-gltf") })));
            Assert.That(result.NotRun, Is.EqualTo(1));
        }

        [Test]
        public async Task A_good_put_between_two_refusals_resets_the_count()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.FailTimes("harness_put", "refused", 1));
            CheckRunResult result = await h.Run(Bundle(b => ((List<object>)b["checks"]).Add(TestBundles.Check("16-environment"))));
            Assert.That(result.Runs.Select(r => r.Outcome), Is.EqualTo(new[] { "fault", "complete" }));
            Assert.That(result.NotRun, Is.Zero);
        }

        [Test]
        public async Task The_driver_never_removes_an_object_it_has_no_handle_for_even_when_the_status_counts_strays()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.StrayCount = 2);
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("complete"));
            Assert.That(h.Viewer.HarnessRequests.Count(r => r.Op == "harness_remove"), Is.EqualTo(1), "only the object this run rezzed");
            Assert.That(h.Notices.Any(n => n.Contains("stray", StringComparison.Ordinal)), Is.False, "a stray count alone says nothing to the owner: no rez of ours is unaccounted for");
        }

        [Test]
        public async Task A_rez_that_timed_out_without_a_handle_reads_the_sweep_for_up_to_two_minutes_and_then_tells_the_owner()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f =>
            {
                f.RezDeferredError = "timed out";
                f.RezTimeoutWithoutHandle = true;
                f.StrayCount = 1;
                f.SweepingForStatusCalls = 4;
            });
            DateTime before = h.Clock.Now;
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("rez-failed"));
            Assert.That(result.Runs.Single().Code, Is.EqualTo("timed-out"));
            Assert.That(Ops(h).Count(o => o == "status"), Is.GreaterThanOrEqualTo(3), "the sweep is read until it ends");
            Assert.That(Ops(h), Does.Not.Contain("remove"), "nothing without a handle is asked to go");
            Assert.That(h.Notices, Does.Contain("lsl-check: a stray object named Object may stand near you; look for it and delete it by hand"));
            Assert.That(h.Clock.Now - before, Is.LessThan(TimeSpan.FromSeconds(120)));
        }

        [Test]
        public async Task A_sweep_that_never_ends_is_read_for_two_minutes_and_no_longer()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f =>
            {
                f.RezDeferredError = "timed out";
                f.RezTimeoutWithoutHandle = true;
                f.SweepingForStatusCalls = int.MaxValue;
            });
            DateTime before = h.Clock.Now;
            await h.Run(Bundle());
            Assert.That(h.Clock.Now - before, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(120)).And.LessThan(TimeSpan.FromSeconds(135)));
            Assert.That(h.Notices.Any(n => n.Contains("stray object named Object", StringComparison.Ordinal)), Is.True);
            Assert.That(Ops(h), Does.Not.Contain("remove"));
        }

        [Test]
        public async Task A_removal_that_deleted_nothing_is_noted_and_the_label_is_named_to_the_owner()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.RemoveDeletes = false);
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Runs.Single().Deleted, Is.False);
            Assert.That(result.Runs.Single().LeftInWorld, Is.EqualTo("json"));
            Assert.That(h.Log()[1].GetProperty("deleted").GetBoolean(), Is.False);
            Assert.That(h.Notices.Any(n => n.Contains("halcyon-check json", StringComparison.Ordinal) && n.Contains("delete", StringComparison.Ordinal)), Is.True);
        }

        [Test]
        public async Task An_object_that_leaves_the_view_still_has_its_lines_heard_and_cannot_be_deleted()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.MoveOutOfViewOnTouch = true);
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("complete"), "the lines after the touch were heard");
            Assert.That(h.Chat("08-lsl-json"), Does.Contain("E|1|2"));
            Assert.That(h.Viewer.LeftInWorld, Has.Count.EqualTo(1));
            Assert.That(result.Runs.Single().Deleted, Is.False);
        }

        // ---- the run's own shapes ----

        [Test]
        public async Task A_run_with_no_ready_line_touches_three_seconds_after_the_object_is_ready_and_puts_no_script_when_the_kit_has_one()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.AddKitObject("setpos-pair", FakeViewer.Script("setpos-probe", true)));
            CheckBundle bundle = Bundle(b =>
            {
                Dictionary<string, object> c = TestBundles.First(b);
                c["object"] = new Dictionary<string, object> { ["kind"] = "box", ["size"] = new object[] { 0.5, 0.5, 0.5 }, ["label"] = "setpos" };
                c["notecards"] = new List<object>();
                c["ready"] = "P|";
                c["runs"] = new List<object>
                {
                    new Dictionary<string, object> { ["suffix"] = "-pair", ["item"] = "setpos-pair", ["put_script"] = false, ["ready"] = string.Empty },
                };
            });
            DateTime before = h.Clock.Now;
            CheckRunResult result = await h.Run(bundle);
            Assert.That(result.Outcome, Is.EqualTo("complete"));
            Assert.That(Ops(h), Does.Not.Contain("put"));
            Assert.That(Ops(h), Does.Contain("touch"));
            Assert.That(h.Clock.Now - before, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(3)));
            Assert.That(h.Viewer.HarnessRequests.First(r => r.Op == "harness_rez").Data["kind"], Is.EqualTo("kit"));
            Assert.That(File.Exists(Path.Combine(h.Directory, TestBundles.Run + "-08-lsl-json-pair.chat.txt")), Is.True);
            Assert.That(h.Log()[1].GetProperty("suffix").GetString(), Is.EqualTo("-pair"));
            Assert.That(h.Log()[1].GetProperty("compiled").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task A_check_with_two_runs_makes_one_chat_file_for_each_and_one_object_at_a_time()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.AddKitObject("a-kit", FakeViewer.Notecard("cases-00"), FakeViewer.Notecard("cases-01"), FakeViewer.Script("harness")));
            CheckBundle bundle = Bundle(b =>
            {
                Dictionary<string, object> c = TestBundles.First(b);
                c["object"] = new Dictionary<string, object> { ["kind"] = "kit", ["label"] = "ani" };
                c["runs"] = new List<object>
                {
                    new Dictionary<string, object> { ["suffix"] = "-one", ["item"] = "a-kit" },
                    new Dictionary<string, object> { ["suffix"] = "-two", ["item"] = "a-kit" },
                };
            });
            CheckRunResult result = await h.Run(bundle);
            Assert.That(result.Runs.Select(r => r.Suffix), Is.EqualTo(new[] { "-one", "-two" }));
            Assert.That(h.Files, Does.Contain(TestBundles.Run + "-08-lsl-json-one.chat.txt").And.Contain(TestBundles.Run + "-08-lsl-json-two.chat.txt"));
            Assert.That(h.Viewer.RemovedObjects, Has.Count.EqualTo(2));
            Assert.That(h.Notices, Does.Contain("lsl-check 1/2: 08-lsl-json-one: rezzing").And.Contain("lsl-check 2/2: 08-lsl-json-two: rezzing"));
        }

        [Test]
        public async Task Only_the_check_asked_for_runs()
        {
            await using RunnerHarness h = await RunnerHarness.Create();
            CheckRunResult result = await h.Run(Bundle(b => ((List<object>)b["checks"]).Add(TestBundles.Check("16-environment"))), default, h.Options(only: "16-environment"));
            Assert.That(result.Runs.Select(r => r.Id), Is.EqualTo(new[] { "16-environment" }));
            Assert.That(h.Viewer.HarnessRequests.Count(r => r.Op == "harness_rez"), Is.EqualTo(1));
        }

        [Test]
        public async Task A_chat_file_that_exists_refuses_the_run_before_anything_is_rezzed()
        {
            await using RunnerHarness h = await RunnerHarness.Create();
            string planted = Path.Combine(h.Directory, TestBundles.Run + "-08-lsl-json.chat.txt");
            File.WriteAllText(planted, "planted");
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("refused"));
            Assert.That(File.ReadAllText(planted), Is.EqualTo("planted"), "nothing is overwritten");
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);
            Assert.That(Ops(h), Does.Not.Contain("rez"));
        }

        [Test]
        public async Task A_chat_file_that_is_a_planted_link_is_not_followed()
        {
            await using RunnerHarness h = await RunnerHarness.Create();
            string target = Path.Combine(h.Directory, "elsewhere.txt");
            File.WriteAllText(target, "kept");
            File.CreateSymbolicLink(Path.Combine(h.Directory, TestBundles.Run + "-08-lsl-json.chat.txt"), target);
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("refused"));
            Assert.That(File.ReadAllText(target), Is.EqualTo("kept"));
        }

        [TestCase("sl")]
        [TestCase("other")]
        [TestCase("agni")]
        [TestCase("secondlife")]
        public async Task The_runner_itself_refuses_an_unattended_run_for_anything_but_a_Halcyon_label_and_sends_and_writes_nothing(string grid)
        {
            await using RunnerHarness h = await RunnerHarness.Create();
            CheckRunnerOptions options = new CheckRunnerOptions
            {
                Directory = h.Directory,
                Grid = grid,
                Attended = false,
                Delay = h.Clock.Delay,
                UtcNow = () => h.Clock.Now,
            };
            CheckRunResult result = await h.Run(Bundle(), default, options);
            Assert.That(result.Outcome, Is.EqualTo("refused"));
            Assert.That(h.Viewer.HarnessRequests, Is.Empty);
            Assert.That(h.Files, Is.Empty);
        }

        [Test]
        public async Task An_unattended_run_for_a_Halcyon_label_is_allowed_by_the_runner()
        {
            await using RunnerHarness h = await RunnerHarness.Create();
            CheckRunnerOptions options = new CheckRunnerOptions { Directory = h.Directory, Grid = "halcyon", Attended = false, Delay = h.Clock.Delay, UtcNow = () => h.Clock.Now };
            Assert.That((await h.Run(Bundle(), default, options)).Outcome, Is.EqualTo("complete"));
        }

        [Test]
        public async Task A_check_log_that_exists_refuses_the_bundle_it_was_made_for_and_runs_nothing()
        {
            await using RunnerHarness h = await RunnerHarness.Create();
            File.WriteAllText(Path.Combine(h.Directory, TestBundles.Run + ".check.jsonl"), "old");
            CheckRunResult result = await h.Run(Bundle());
            Assert.That(result.Outcome, Is.EqualTo("refused"));
            Assert.That(Ops(h), Is.Empty);
        }

        [Test]
        public async Task The_chat_file_stops_at_its_bound_and_the_run_ends_as_log_limit()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f =>
            {
                f.TouchLines.Clear();
                for (int i = 0; i < 40; i++)
                    f.TouchLines.Add(("owner", "R|c-" + i.ToString(CultureInfo.InvariantCulture) + "|1/1|s:x"));
            });
            CheckRunResult result = await h.Run(Bundle(), default, h.Options(timings: new CheckTimings { MaxChatLines = 10 }));
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("log-limit"));
            Assert.That(h.Chat("08-lsl-json").Split('\n', StringSplitOptions.RemoveEmptyEntries), Has.Length.EqualTo(10));
            Assert.That(h.Viewer.HarnessObjects, Is.Empty);

            await using RunnerHarness g = await RunnerHarness.Create(f =>
            {
                f.TouchLines.Clear();
                for (int i = 0; i < 40; i++)
                    f.TouchLines.Add(("owner", "R|c-" + i.ToString(CultureInfo.InvariantCulture) + "|1/1|s:x"));
            });
            CheckRunResult bytes = await g.Run(Bundle(), default, g.Options(timings: new CheckTimings { MaxChatBytes = 300 }));
            Assert.That(bytes.Runs.Single().Outcome, Is.EqualTo("log-limit"));
            Assert.That(new FileInfo(Path.Combine(g.Directory, TestBundles.Run + "-08-lsl-json.chat.txt")).Length, Is.LessThanOrEqualTo(300));
        }

        [Test]
        public async Task A_viewer_that_ends_the_session_mid_run_is_a_fault_and_not_an_exception()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.TouchLines.RemoveAt(2));
            Task<CheckRunResult> run = h.Run(Bundle(b =>
            {
                TestBundles.First(b)["seconds"] = 3600;
                TestBundles.First(b)["stall_seconds"] = 600;
            }));
            await h.Viewer.WaitForAsync("FSTest", "harness_touch");
            h.Viewer.Exit();
            CheckRunResult result = await run;
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("fault"));
        }

        [Test]
        public async Task A_flood_of_chat_events_ends_the_session_and_the_run_is_a_fault_with_what_came_kept()
        {
            await using RunnerHarness h = await RunnerHarness.Create(f => f.TouchLines.RemoveAt(2));
            Task<CheckRunResult> run = h.Run(Bundle(b =>
            {
                TestBundles.First(b)["seconds"] = 3600;
                TestBundles.First(b)["stall_seconds"] = 600;
            }));
            await h.Viewer.WaitForAsync("FSTest", "harness_touch");
            for (int i = 0; i < 2500; i++)
                h.Viewer.SendChat(1, "owner", "R|flood-" + i.ToString(CultureInfo.InvariantCulture) + "|1/1|s:x");
            CheckRunResult result = await run;
            Assert.That(result.Runs.Single().Outcome, Is.EqualTo("fault"));
            Assert.That(File.Exists(Path.Combine(h.Directory, TestBundles.Run + "-08-lsl-json.chat.txt")), Is.True);
        }
    }
}

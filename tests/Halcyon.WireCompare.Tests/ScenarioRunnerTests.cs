using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Kit;
using Halcyon.WireCompare.Leap;
using Halcyon.WireCompare.Signature;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>A scenario built in a test from step objects, valid by the kit's own validator (so a step outside the closed set cannot be made here either).</summary>
    internal static class TestScenario
    {
        public static ScenarioFile From(params string[] steps)
        {
            string[] marks = steps.SelectMany(s => Regex.Matches(s, "\"op\": \"mark\", \"name\": \"([a-z0-9-]+)\"").Select(m => m.Groups[1].Value)).ToArray();
            string manual = string.Join(", ", (marks.Length == 0 ? new[] { "Do nothing." } : marks.Select(m => "\"Type /7041 mark " + m + ".\"")).Select(x => x.StartsWith('"') ? x : "\"" + x + "\""));
            string json = "{ \"name\": \"probe\", \"purpose\": \"A probe scenario that exists only to be run by the tests of the driver and to be broken one rule at a time.\", \"grids\": [\"halcyon\", \"sl\"], \"duration_seconds\": 3000,"
                + " \"cache\": \"warm\", \"second_avatar\": false, \"leaves_test_space\": false, \"space\": { \"radius_m\": 8, \"up_m\": 5, \"down_m\": 1 }, \"course\": [\"wall\"], \"viewer_settings\": {}, \"prerequisites\": [\"a place\"],"
                + " \"steps\": [" + string.Join(", ", steps) + "], \"manual\": [" + manual + "], \"look_at\": [\"Messages\"] }";
            List<string> problems = ScenarioKit.Validate(json, out ScenarioFile s);
            Assert.That(problems, Is.Empty, string.Join("; ", problems));
            return s;
        }

        public static string Mark(string name)
        {
            return "{ \"op\": \"mark\", \"name\": \"" + name + "\" }";
        }

        public static string Move(int at, double seconds, int yaw = 0)
        {
            return "{ \"op\": \"move\", \"at\": " + at.ToString(CultureInfo.InvariantCulture) + ", \"yaw\": " + yaw.ToString(CultureInfo.InvariantCulture) + ", \"seconds\": " + seconds.ToString(CultureInfo.InvariantCulture) + " }";
        }

        public static string Wait(double seconds)
        {
            return "{ \"op\": \"wait\", \"seconds\": " + seconds.ToString(CultureInfo.InvariantCulture) + " }";
        }
    }

    /// <summary>The driver's side of a session: a fake viewer, a session, the API, a log in memory and a runner whose waits are short.</summary>
    internal sealed class RunHarness : IAsyncDisposable
    {
        public FakeViewer Viewer { get; private set; }

        public LeapSession Session { get; private set; }

        public ViewerApi Api { get; private set; }

        public StringWriter LogText { get; } = new StringWriter(CultureInfo.InvariantCulture);

        public DriverLogWriter Log { get; private set; }

        public HandSignal Hand { get; } = new HandSignal();

        public ScenarioRunner Runner { get; private set; }

        public string RecordPump { get; private set; }

        /// <summary>The notices a run without the patch said (it has no local line: they go where the driver puts them).</summary>
        public List<string> Said { get; } = new List<string>();

        private long _clock = 1_700_000_000_000_000L;

        public static async Task<RunHarness> Create(Action<FakeViewer> configure = null, bool hasFsTest = true, double moveMargin = 5, Func<StringWriter, TextWriter> sink = null)
        {
            RunHarness h = new RunHarness { Viewer = new FakeViewer { HasFsTest = hasFsTest } };
            configure?.Invoke(h.Viewer);
            h.Viewer.Start();
            h.Session = await LeapSession.StartAsync(h.Viewer.DriverInput, h.Viewer.DriverOutput, TimeSpan.FromSeconds(5), CancellationToken.None);
            h.Api = new ViewerApi(h.Session, TimeSpan.FromSeconds(5));
            h.Log = new DriverLogWriter(sink != null ? sink(h.LogText) : h.LogText, "probe", "halcyon", "Firestorm-private 7.3.0.263231956", true, () => h._clock += 1000);
            System.Threading.Channels.ChannelReader<LlsdMap> records = null;
            if (hasFsTest)
            {
                h.RecordPump = await h.Api.NewPumpAsync("halcyon-wire.record", CancellationToken.None);
                records = h.Session.Subscribe(h.RecordPump, 4096);
            }

            h.Runner = new ScenarioRunner(h.Api, h.Log, new RunnerOptions
            {
                HasFsTest = hasFsTest,
                RecordPump = h.RecordPump,
                Records = records,
                Hand = h.Hand,
                Notice = hasFsTest ? null : (t, c) => { h.Said.Add(t); return Task.CompletedTask; },
                Delay = (t, c) => Task.Delay(TimeSpan.FromMilliseconds(Math.Max(1, t.TotalMilliseconds / 200)), c),
                MoveMargin = TimeSpan.FromSeconds(moveMargin),
                WorldPoll = TimeSpan.FromSeconds(2),
                SitByHand = TimeSpan.FromSeconds(10),
            });
            return h;
        }

        public async Task<RunOutcome> Run(ScenarioFile s, CancellationToken stop = default)
        {
            RunOutcome outcome = await Runner.RunAsync(s, stop);
            // A marker is posted and not answered: one request that is, afterwards, proves the fake has handled everything the run posted (it answers in order).
            if (!Session.Ended)
            {
                try
                {
                    await Session.RequestAsync(FakeViewer.CommandPump, "ping", null, TimeSpan.FromSeconds(5), CancellationToken.None);
                }
                catch (LeapClosedException)
                {
                }
            }

            return outcome;
        }

        public IReadOnlyList<string> Ops => Viewer.Requests.Select(r => r.Pump + "." + r.Op).ToList();

        public string[] LogLines => LogText.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            await Viewer.DisposeAsync();
        }
    }

    /// <summary>
    /// The scenario runner against the fake viewer (brief 51 stage C): every step kind of the closed set, the deferred reply of <c>move</c> and every error string of the contract, the owner's stop, a timeout, the viewer going
    /// away, the fall-back to the owner's hand, the viewer without the patch, and the log in its closed schema. The fake is built from the contract and the stock sources as read: nothing here has met a real viewer.
    /// </summary>
    [TestFixture]
    public class ScenarioRunnerTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        [Test]
        public async Task A_marker_is_one_chat_command_on_channel_7041_and_the_only_chat_the_driver_sends()
        {
            await using RunHarness h = await RunHarness.Create();
            RunOutcome outcome = await h.Run(TestScenario.From(TestScenario.Mark("wall-approach"), TestScenario.Wait(1), TestScenario.Mark("wall-end")));
            Assert.That(outcome.Complete, Is.True);
            Assert.That(h.Viewer.Chats, Is.EqualTo(new[] { (7041L, "mark wall-approach"), (7041L, "mark wall-end") }));
            FakeRequest dispatch = h.Viewer.Requests.First(r => r.Pump == "LLCommandDispatcher");
            Assert.That(dispatch.Op, Is.EqualTo("dispatch"));
            Assert.That(dispatch.Data["cmd"], Is.EqualTo("chat"));
            Assert.That(dispatch.Data["trusted"], Is.True);
            Assert.That(((List<object>)dispatch.Data["params"])[1], Is.EqualTo("mark%20wall-approach"), "the text is URL-escaped, as the stock chat command unescapes it");
            Assert.That(h.LogLines.Count(l => l.Contains("\"k\":\"mark\"")), Is.EqualTo(2));
        }

        [Test]
        public async Task A_move_is_held_through_the_patch_with_its_controls_and_its_reply_comes_when_it_ends()
        {
            await using RunHarness h = await RunHarness.Create(v => v.MoveMilliseconds = 100);
            RunOutcome outcome = await h.Run(TestScenario.From(TestScenario.Move(1, 2, yaw: -1)));
            Assert.That(outcome.Complete, Is.True);
            FakeRequest move = h.Viewer.Requests.Single(r => r.Op == "move");
            Assert.That(move.Pump, Is.EqualTo("FSTest"));
            Assert.That(move.Data["at"], Is.EqualTo(1));
            Assert.That(move.Data["yaw"], Is.EqualTo(-1));
            Assert.That(move.Data.ContainsKey("left"), Is.False, "a control at zero is not sent");
            Assert.That(move.Data["seconds"], Is.EqualTo(2.0));
            string[] steps = h.LogLines.Where(l => l.Contains("\"k\":\"step\"")).ToArray();
            Assert.That(steps, Has.Length.EqualTo(2));
            Assert.That(steps[1], Does.Contain("\"ev\":\"end\"").And.Contain("\"code\":\"ok\""));
        }

        [TestCase("replaced", "replaced")]
        [TestCase("stopped", "stopped")]
        [TestCase("teleport in progress", "teleport-in-progress")]
        [TestCase("logging out", "logging-out")]
        [TestCase("disconnected", "disconnected")]
        [TestCase("not in world", "not-in-world")]
        [TestCase("no avatar or region", "no-avatar")]
        [TestCase("the viewer is exiting", "viewer-exiting")]
        [TestCase("the LEAP child exited", "child-exited")]
        [TestCase("something the contract does not say, with a name: Canary Resident", "refused")]
        public async Task Every_error_the_move_can_reply_with_ends_the_run_incomplete_with_its_code_and_never_the_viewers_words(string viewerError, string code)
        {
            await using RunHarness h = await RunHarness.Create(v => v.Fail("move", viewerError));
            RunOutcome outcome = await h.Run(TestScenario.From(TestScenario.Move(1, 5), TestScenario.Mark("never-sent")));
            Assert.That(outcome.Complete, Is.False);
            Assert.That(outcome.FailedStep, Is.EqualTo(1));
            Assert.That(outcome.Reason, Is.EqualTo(code == "stopped" ? "stopped" : "step-failed"));
            string text = h.LogText.ToString();
            Assert.That(text, Does.Contain("\"code\":\"" + code + "\""));
            Assert.That(text, Does.Not.Contain("Canary").And.Not.Contain("something the contract"));
            Assert.That(h.Viewer.Chats, Is.Empty, "the step after the failure did not run");
        }

        [Test]
        public async Task A_failed_run_releases_the_movement_and_switches_the_record_off()
        {
            await using RunHarness h = await RunHarness.Create(v => v.Fail("move", "teleport in progress"));
            await h.Run(TestScenario.From("{ \"op\": \"record\", \"on\": true }", TestScenario.Move(1, 5)));
            Assert.That(h.Ops.TakeLast(2), Is.EqualTo(new[] { "FSTest.stop", "FSTest.record" }), "whatever ended the run, the avatar stops and the record goes off");
            Assert.That(h.Viewer.RecordPump, Is.Null);
        }

        [Test]
        public async Task A_move_the_viewer_never_ends_times_out_and_marks_the_run_incomplete()
        {
            await using RunHarness h = await RunHarness.Create(v => v.MoveMilliseconds = 60_000, moveMargin: 0.3);
            RunOutcome outcome = await h.Run(TestScenario.From(TestScenario.Move(1, 0.1)));
            Assert.That(outcome.Reason, Is.EqualTo("timeout"));
            Assert.That(h.LogText.ToString(), Does.Contain("\"code\":\"timeout\""));
        }

        [Test]
        public async Task The_owners_stop_ends_the_step_at_once_releases_the_movement_and_marks_the_run_stopped()
        {
            await using RunHarness h = await RunHarness.Create(v => v.MoveMilliseconds = 60_000);
            using CancellationTokenSource stop = new CancellationTokenSource();
            Task<RunOutcome> run = h.Run(TestScenario.From(TestScenario.Move(1, 30), TestScenario.Mark("never-sent")), stop.Token);
            await h.Viewer.WaitForAsync("FSTest", "move");
            stop.Cancel();
            RunOutcome outcome = await run.WaitAsync(Wait);
            Assert.That(outcome.Reason, Is.EqualTo("stopped"));
            Assert.That(h.Ops, Does.Contain("FSTest.stop"));
            Assert.That(h.Viewer.Chats, Is.Empty);
            Assert.That(h.LogText.ToString(), Does.Contain("\"reason\":\"stopped\"").Or.Contain("\"code\":\"stopped\""));
        }

        [Test]
        public async Task The_owners_stop_ends_a_wait_too()
        {
            await using RunHarness h = await RunHarness.Create();
            using CancellationTokenSource stop = new CancellationTokenSource(50);
            RunOutcome outcome = await h.Run(TestScenario.From(TestScenario.Wait(120), TestScenario.Mark("never-sent")), stop.Token).WaitAsync(Wait);
            Assert.That(outcome.Reason, Is.EqualTo("stopped"));
        }

        [Test]
        public async Task Fly_run_jump_and_stop_are_the_contracts_operations_with_their_arguments()
        {
            await using RunHarness h = await RunHarness.Create();
            RunOutcome outcome = await h.Run(TestScenario.From("{ \"op\": \"fly\", \"on\": true }", "{ \"op\": \"run\", \"on\": true }", "{ \"op\": \"jump\" }", "{ \"op\": \"stop\" }", "{ \"op\": \"fly\", \"on\": false }", "{ \"op\": \"run\", \"on\": false }"));
            Assert.That(outcome.Complete, Is.True);
            FakeRequest[] fs = h.Viewer.Requests.Where(r => r.Pump == "FSTest" && r.Op != "stop").ToArray();
            Assert.That(fs.Select(r => r.Op), Is.EqualTo(new[] { "fly", "run", "jump", "fly", "run" }));
            Assert.That(fs[0].Data["on"], Is.True);
            Assert.That(fs[3].Data["on"], Is.False);
            Assert.That(fs[1].Data["on"], Is.True);
            Assert.That(fs[4].Data["on"], Is.False);
        }

        [Test]
        public async Task A_refusal_of_fly_by_the_parcel_ends_the_run_with_the_code_of_a_refusal()
        {
            await using RunHarness h = await RunHarness.Create(v => v.Fail("fly", "flying is not allowed here"));
            RunOutcome outcome = await h.Run(TestScenario.From("{ \"op\": \"fly\", \"on\": true }"));
            Assert.That(outcome.Reason, Is.EqualTo("step-failed"));
            Assert.That(h.LogText.ToString(), Does.Contain("\"code\":\"refused\"").And.Not.Contain("parcel"));
        }

        [Test]
        public async Task The_record_writes_the_viewers_updates_relative_to_where_the_stay_began_and_nothing_absolute()
        {
            await using RunHarness h = await RunHarness.Create();
            Task<RunOutcome> run = h.Run(TestScenario.From("{ \"op\": \"record\", \"on\": true }", TestScenario.Wait(120), "{ \"op\": \"record\", \"on\": false }"));
            await h.Viewer.WaitUntilAsync(() => h.Viewer.RecordPump != null, "record on");
            double[] home = { 201.375, 64.8125, 33.5 };
            h.Viewer.Record(home, home, 5000, t: 1_700_000_000_500_000d);
            h.Viewer.Record(new[] { 201.875, 64.8125, 33.5 }, new[] { 201.775, 64.8125, 33.5 }, 5001, t: 1_700_000_000_520_000d);
            h.Viewer.Record(new[] { 202.0, 64.8125, 33.5 }, new[] { 201.9, 64.8125, 33.5 }, 5002, stale: true, t: 1_700_000_000_540_000d);
            RunOutcome outcome = await run.WaitAsync(Wait);
            Assert.That(outcome.Complete, Is.True);
            Assert.That(outcome.ViewerRecords, Is.EqualTo(3));
            string[] records = h.LogLines.Where(l => l.Contains("\"k\":\"vrec\"")).ToArray();
            Assert.That(records, Has.Length.EqualTo(3));
            Assert.That(records[0], Does.Contain("\"org\":true").And.Not.Contain("\"pos\""));
            Assert.That(records[1], Does.Contain("\"pos\":[0.5,0,0]").And.Contain("\"corr\":0.09999"));
            Assert.That(records[2], Does.Contain("\"stale\":true").And.Not.Contain("\"pos\""));
            string all = h.LogText.ToString();
            foreach (string absolute in new[] { "201.", "64.8", "33.5", "\"pid\":500" })
                Assert.That(all, Does.Not.Contain(absolute), absolute);
            Assert.That(all, Does.Contain("\"tus\":1700000000500000"), "the viewer's own time of the event, for the reducer to place");
            Assert.That(h.Viewer.RecordPump, Is.Null, "off again at the end");
        }

        [Test]
        public async Task An_event_that_is_not_the_contracts_shape_is_dropped_and_counted_and_the_run_goes_on()
        {
            await using RunHarness h = await RunHarness.Create();
            Task<RunOutcome> run = h.Run(TestScenario.From("{ \"op\": \"record\", \"on\": true }", TestScenario.Wait(120), "{ \"op\": \"record\", \"on\": false }"));
            await h.Viewer.WaitUntilAsync(() => h.Viewer.RecordPump != null, "record on");
            h.Viewer.Send(h.Viewer.RecordPump, new Dictionary<string, object> { ["kind"] = "terse", ["stale"] = false, ["t_us"] = 1.7e15, ["pos"] = "Canary Resident" });
            h.Viewer.Send(h.Viewer.RecordPump, new Dictionary<string, object> { ["name"] = "Canary Resident", ["id"] = "5e1f00aa-0000-4000-8000-000000000001" });
            h.Viewer.Record(new[] { 1.0, 2.0, 3.0 }, new[] { 1.0, 2.0, 3.0 }, 1, t: 1_700_000_000_500_000d);
            RunOutcome outcome = await run.WaitAsync(Wait);
            Assert.That(outcome.Complete, Is.True);
            Assert.That(outcome.BadEvents, Is.EqualTo(2));
            Assert.That(outcome.ViewerRecords, Is.EqualTo(1));
            Assert.That(h.LogText.ToString(), Does.Not.Contain("Canary").And.Not.Contain("5e1f00aa"));
        }

        [Test]
        public async Task A_record_event_with_numbers_no_avatar_has_is_dropped_and_the_run_goes_on_to_complete()
        {
            // The reviewer's input: a time dilation of 1e9 and positions of +900000 then -900000. The line writer refuses such a record, and the exception came out of the collector, was rethrown when the run cleaned up and ended the driver.
            await using RunHarness h = await RunHarness.Create();
            Task<RunOutcome> run = h.Run(TestScenario.From("{ \"op\": \"record\", \"on\": true }", TestScenario.Wait(120), "{ \"op\": \"record\", \"on\": false }"));
            await h.Viewer.WaitUntilAsync(() => h.Viewer.RecordPump != null, "record on");
            h.Viewer.Record(new[] { 900_000.0, 0.0, 0.0 }, new[] { 900_000.0, 0.0, 0.0 }, 1, t: 1_700_000_000_500_000d, timeDilation: 1e9);
            h.Viewer.Record(new[] { 900_000.0, 0.0, 0.0 }, new[] { 900_000.0, 0.0, 0.0 }, 2, t: 1_700_000_000_520_000d);
            h.Viewer.Record(new[] { -900_000.0, 0.0, 0.0 }, new[] { -900_000.0, 0.0, 0.0 }, 3, t: 1_700_000_000_540_000d);
            h.Viewer.Record(new[] { 1.0, 2.0, 3.0 }, new[] { 1.0, 2.0, 3.0 }, 4, t: 1_700_000_000_560_000d);
            RunOutcome outcome = await run.WaitAsync(Wait);
            Assert.That(outcome.Complete, Is.True);
            Assert.That(outcome.BadEvents, Is.EqualTo(3));
            Assert.That(outcome.ViewerRecords, Is.EqualTo(1));
        }

        /// <summary>A sink that refuses the way the line writer does (an InvalidOperationException) for every viewer record after the first.</summary>
        private sealed class RefusingWriter : StringWriter
        {
            private readonly StringWriter _inner;
            private int _records;

            public RefusingWriter(StringWriter inner)
                : base(CultureInfo.InvariantCulture)
            {
                _inner = inner;
            }

            public override void Write(string value)
            {
                if (value != null && value.Contains("\"k\":\"vrec\"", StringComparison.Ordinal) && ++_records > 1)
                    throw new InvalidOperationException("the record is not in the closed shape");
                _inner.Write(value);
            }
        }

        [Test]
        public async Task A_record_the_line_writer_refuses_is_counted_as_a_bad_event_and_does_not_end_the_run()
        {
            // Defence in depth behind the tracker's bounds: whatever the writer refuses, the collector counts and goes on.
            await using RunHarness h = await RunHarness.Create(sink: inner => new RefusingWriter(inner));
            Task<RunOutcome> run = h.Run(TestScenario.From("{ \"op\": \"record\", \"on\": true }", TestScenario.Wait(120), "{ \"op\": \"record\", \"on\": false }"));
            await h.Viewer.WaitUntilAsync(() => h.Viewer.RecordPump != null, "record on");
            for (int i = 0; i < 4; i++)
                h.Viewer.Record(new[] { 1.0 + 0.1 * i, 2.0, 3.0 }, new[] { 1.0 + 0.1 * i, 2.0, 3.0 }, i, t: 1_700_000_000_500_000d + i * 20_000);
            RunOutcome outcome = await run.WaitAsync(Wait);
            Assert.That(outcome.Complete, Is.True);
            Assert.That(outcome.ViewerRecords, Is.EqualTo(1));
            Assert.That(outcome.BadEvents, Is.EqualTo(3));
        }

        [Test]
        public async Task A_notice_is_one_local_line_with_the_text_the_scenario_holds()
        {
            await using RunHarness h = await RunHarness.Create();
            await h.Run(TestScenario.From("{ \"op\": \"notify\", \"text\": \"Stand still for the next step.\" }"));
            Assert.That(h.Viewer.Notices, Is.EqualTo(new[] { "Stand still for the next step." }));
        }

        [Test]
        public async Task A_hand_step_shows_the_prompt_and_waits_for_next_and_a_next_when_nothing_waits_is_refused()
        {
            await using RunHarness h = await RunHarness.Create();
            Assert.That(h.Hand.Next(), Is.False, "nothing waits");
            Task<RunOutcome> run = h.Run(TestScenario.From("{ \"op\": \"hand\", \"text\": \"Teleport to the landmark, then type /wire next.\", \"timeout_seconds\": 100 }", TestScenario.Mark("after-hand")));
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count == 1, "the prompt");
            Assert.That(h.Viewer.Chats, Is.Empty, "the step after the prompt has not run");
            Assert.That(h.Hand.Next(), Is.True);
            RunOutcome outcome = await run.WaitAsync(Wait);
            Assert.That(outcome.Complete, Is.True);
            Assert.That(h.Viewer.Notices, Is.EqualTo(new[] { "Teleport to the landmark, then type /wire next." }));
            Assert.That(h.Viewer.Chats, Has.Count.EqualTo(1));
            Assert.That(h.Hand.Next(), Is.False, "and it is over");
        }

        [Test]
        public async Task A_hand_step_nobody_answers_times_out_and_marks_the_run_incomplete()
        {
            await using RunHarness h = await RunHarness.Create();
            RunOutcome outcome = await h.Run(TestScenario.From("{ \"op\": \"hand\", \"text\": \"Do it.\", \"timeout_seconds\": 2 }", TestScenario.Mark("never-sent")));
            Assert.That(outcome.Reason, Is.EqualTo("timeout"));
            Assert.That(outcome.FailedStep, Is.EqualTo(1));
            Assert.That(h.Viewer.Chats, Is.Empty);
        }

        [Test]
        public async Task The_world_step_waits_for_the_viewer_to_say_it_is_in_the_world()
        {
            await using RunHarness h = await RunHarness.Create(v => v.InWorld = false);
            Task<RunOutcome> run = h.Run(TestScenario.From("{ \"op\": \"world\", \"timeout_seconds\": 600 }", TestScenario.Mark("login-world")));
            await h.Viewer.WaitForAsync("FSTest", "status");
            Assert.That(h.Viewer.Chats, Is.Empty);
            h.Viewer.InWorld = true;
            RunOutcome outcome = await run.WaitAsync(Wait);
            Assert.That(outcome.Complete, Is.True);
            Assert.That(h.Viewer.Chats, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task The_world_step_that_never_sees_the_world_times_out()
        {
            await using RunHarness h = await RunHarness.Create(v => v.InWorld = false);
            RunOutcome outcome = await h.Run(TestScenario.From("{ \"op\": \"world\", \"timeout_seconds\": 3 }")).WaitAsync(Wait);
            Assert.That(outcome.Reason, Is.EqualTo("timeout"));
        }

        [Test]
        public async Task A_sit_turns_the_offset_in_the_avatars_frame_into_a_region_position_and_asks_the_stock_agent_api()
        {
            // The avatar stands at (128, 64, 22) turned 90 degrees to the left (a quarter turn about up): forward is then +y.
            double s = Math.Sqrt(0.5);
            await using RunHarness h = await RunHarness.Create(v => { v.Position = new[] { 128.0, 64.0, 22.0 }; v.Rotation = new[] { 0.0, 0.0, s, s }; });
            Task<RunOutcome> sitting = h.Run(TestScenario.From("{ \"op\": \"hand\", \"text\": \"Is the seat in place? Then type /wire next.\", \"timeout_seconds\": 100 }", "{ \"op\": \"sit\", \"forward\": 2, \"left\": 1, \"up\": 0.5 }"));
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count == 1, "the seat prompt");
            Assert.That(h.Viewer.Requests.Any(r => r.Pump == "LLAgent" && r.Op == "requestSit"), Is.False, "no sit request before the owner has said the seat is in place");
            Assert.That(h.Hand.Next(), Is.True);
            RunOutcome outcome = await sitting.WaitAsync(Wait);
            Assert.That(outcome.Complete, Is.True);
            FakeRequest sit = h.Viewer.Requests.Single(r => r.Pump == "LLAgent" && r.Op == "requestSit");
            List<object> position = (List<object>)sit.Data["position"];
            Assert.That(position.Select(Convert.ToDouble), Is.EqualTo(new[] { 127.0, 66.0, 22.5 }).Within(1e-9), "forward 2 is +y and left 1 is -x after the quarter turn");
            Assert.That(h.Ops.Where(o => o.StartsWith("LLAgent", StringComparison.Ordinal)), Is.EqualTo(new[] { "LLAgent.getPosition", "LLAgent.requestSit" }));
        }

        [Test]
        public void The_offset_maths_is_the_rotation_of_the_vector_and_the_identity_leaves_it()
        {
            Assert.That(ScenarioRunner.Place(new[] { 10.0, 20.0, 30.0 }, new[] { 0.0, 0, 0, 1 }, 1, 2, 3), Is.EqualTo(new[] { 11.0, 22.0, 33.0 }).Within(1e-12));
            double s = Math.Sqrt(0.5);
            Assert.That(ScenarioRunner.Place(new[] { 0.0, 0, 0 }, new[] { 0.0, 0, s, s }, 1, 0, 0), Is.EqualTo(new[] { 0.0, 1, 0 }).Within(1e-12));
            Assert.That(ScenarioRunner.Place(new[] { 0.0, 0, 0 }, new[] { s, 0, 0, s }, 0, 1, 0), Is.EqualTo(new[] { 0.0, 0, 1 }).Within(1e-12), "a quarter turn about forward lifts left to up");
            Assert.That(ScenarioRunner.Place(new[] { 0.0, 0, 0 }, new[] { 0.0, 0, 2.0, 2.0 }, 1, 0, 0), Is.EqualTo(new[] { 0.0, 1, 0 }).Within(1e-12), "a rotation that is not unit length is normalised");
        }

        [Test]
        public async Task When_the_viewer_finds_no_seat_the_owner_is_asked_to_sit_by_hand_and_the_run_goes_on_when_they_say_so()
        {
            await using RunHarness h = await RunHarness.Create(v => v.SitError = "requestSit could not find the sit target");
            Task<RunOutcome> run = h.Run(TestScenario.From("{ \"op\": \"hand\", \"text\": \"Is the seat in place? Then type /wire next.\", \"timeout_seconds\": 100 }", "{ \"op\": \"sit\", \"forward\": 2, \"left\": 0, \"up\": 0 }", TestScenario.Mark("sit-seated")));
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count == 1, "the seat prompt");
            Assert.That(h.Hand.Next(), Is.True);
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count == 2, "the prompt");
            Assert.That(h.Viewer.Notices[1], Does.Contain("Sit on it by hand"));
            Assert.That(h.Hand.Next(), Is.True);
            Assert.That((await run.WaitAsync(Wait)).Complete, Is.True);
        }

        [Test]
        public async Task A_sit_that_is_not_immediately_after_a_hand_step_is_refused_before_a_single_step_and_asks_the_viewer_for_nothing()
        {
            // The sit request takes the nearest object in the whole region: a scenario built any other way than through the validator is held to the same rule by the runner.
            await using RunHarness h = await RunHarness.Create();
            ScenarioFile sneaky = new ScenarioFile
            {
                Name = "probe",
                Steps = new[]
                {
                    new ScenarioStep { Op = "mark", Name = "before" },
                    new ScenarioStep { Op = "wait", Seconds = 1 },
                    new ScenarioStep { Op = "sit", Forward = 2 },
                },
            };
            RunOutcome outcome = await h.Run(sneaky);
            Assert.That(outcome.Reason, Is.EqualTo("refused"));
            Assert.That(h.Viewer.Requests.Where(r => r.Pump != FakeViewer.CommandPump), Is.Empty, "nothing is asked of the viewer, not even the steps before the sit");
            Assert.That(h.Viewer.Chats, Is.Empty);
            ScenarioFile afterHand = new ScenarioFile { Name = "probe", Steps = new[] { new ScenarioStep { Op = "hand", Text = "seat?", TimeoutSeconds = 5 }, new ScenarioStep { Op = "sit", Forward = 2 } } };
            Assert.That(ScenarioKit.SitWithoutHand(afterHand.Steps), Is.False);
        }

        [Test]
        public async Task A_stand_is_the_stock_stand_request()
        {
            await using RunHarness h = await RunHarness.Create();
            Assert.That((await h.Run(TestScenario.From("{ \"op\": \"stand\" }"))).Complete, Is.True);
            Assert.That(h.Ops, Does.Contain("LLAgent.requestStand"));
        }

        [Test]
        public async Task Without_the_patch_a_scenario_that_needs_it_is_refused_before_its_first_step_and_nothing_is_sent()
        {
            await using RunHarness h = await RunHarness.Create(hasFsTest: false);
            RunOutcome outcome = await h.Run(TestScenario.From(TestScenario.Mark("a-1"), TestScenario.Move(1, 5)));
            Assert.That(outcome.Reason, Is.EqualTo("unsupported"));
            Assert.That(h.Viewer.Chats, Is.Empty, "not even the first marker was sent");
            Assert.That(h.Viewer.Requests, Is.Empty);
            Assert.That(ScenarioRunner.NeedsPatch(TestScenario.From(TestScenario.Move(1, 5), "{ \"op\": \"fly\", \"on\": true }"), false), Is.EqualTo(new[] { "move", "fly" }));
            Assert.That(ScenarioRunner.NeedsPatch(TestScenario.From(TestScenario.Move(1, 5)), true), Is.Empty);
        }

        [Test]
        public async Task Without_the_patch_the_steps_that_need_none_run()
        {
            await using RunHarness h = await RunHarness.Create(hasFsTest: false);
            RunOutcome outcome = await h.Run(TestScenario.From(TestScenario.Mark("a-1"), TestScenario.Wait(2), "{ \"op\": \"stand\" }", TestScenario.Mark("a-2")));
            Assert.That(outcome.Complete, Is.True);
            Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark a-1", "mark a-2" }));
            Assert.That(h.Ops.Any(o => o.StartsWith("FSTest.", StringComparison.Ordinal)), Is.False, "no FSTest request when there is no FSTest");
        }

        [Test]
        public async Task Without_the_patch_a_prompt_goes_where_the_driver_says_and_no_request_is_made_to_a_pump_nobody_answers()
        {
            await using RunHarness h = await RunHarness.Create(hasFsTest: false);
            Task<RunOutcome> run = h.Run(TestScenario.From("{ \"op\": \"notify\", \"text\": \"first\" }", "{ \"op\": \"hand\", \"text\": \"Do it by hand.\", \"timeout_seconds\": 100 }", TestScenario.Mark("after-hand")));
            await h.Viewer.WaitUntilAsync(() => h.Said.Count == 2, "both notices");
            Assert.That(h.Said, Is.EqualTo(new[] { "first", "Do it by hand." }));
            Assert.That(h.Hand.Next(), Is.True);
            Assert.That((await run.WaitAsync(Wait)).Complete, Is.True);
            Assert.That(h.Ops.Any(o => o.StartsWith("FSTest.", StringComparison.Ordinal)), Is.False, "a viewer without FSTest would never answer: not one request is made to it");
            Assert.That(h.Viewer.Notices, Is.Empty);
        }

        [Test]
        public async Task The_viewer_going_away_mid_run_marks_it_incomplete_with_that_reason()
        {
            await using RunHarness h = await RunHarness.Create(v => v.MoveMilliseconds = 60_000);
            Task<RunOutcome> run = h.Run(TestScenario.From(TestScenario.Move(1, 30), TestScenario.Mark("never-sent")));
            await h.Viewer.WaitForAsync("FSTest", "move");
            h.Viewer.Exit();
            RunOutcome outcome = await run.WaitAsync(Wait);
            Assert.That(outcome.Reason, Is.EqualTo("viewer-gone"));
        }

        [Test]
        public async Task Every_step_kind_of_the_closed_set_runs_in_order_in_one_scenario()
        {
            await using RunHarness h = await RunHarness.Create();
            ScenarioFile s = TestScenario.From(
                TestScenario.Mark("all-start"), TestScenario.Wait(1), TestScenario.Move(1, 2), "{ \"op\": \"stop\" }", "{ \"op\": \"fly\", \"on\": true }", "{ \"op\": \"run\", \"on\": true }", "{ \"op\": \"jump\" }",
                "{ \"op\": \"record\", \"on\": true }", "{ \"op\": \"record\", \"on\": false }", "{ \"op\": \"notify\", \"text\": \"half way\" }", "{ \"op\": \"hand\", \"text\": \"go\", \"timeout_seconds\": 100 }",
                "{ \"op\": \"world\", \"timeout_seconds\": 10 }", "{ \"op\": \"hand\", \"text\": \"seat in place\", \"timeout_seconds\": 100 }", "{ \"op\": \"sit\", \"forward\": 1, \"left\": 0, \"up\": 0 }", "{ \"op\": \"stand\" }", TestScenario.Mark("all-end"));
            Assert.That(s.Steps.Select(x => x.Op).Distinct().OrderBy(o => o, StringComparer.Ordinal), Is.EqualTo(ScenarioKit.Steps.Select(x => x.Op).OrderBy(o => o, StringComparer.Ordinal)), "the scenario holds every step of the vocabulary");
            Task<RunOutcome> run = h.Run(s);
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count >= 2, "the hand prompt");
            Assert.That(h.Hand.Next(), Is.True);
            await h.Viewer.WaitUntilAsync(() => h.Viewer.Notices.Count >= 3, "the seat prompt");
            Assert.That(h.Hand.Next(), Is.True);
            RunOutcome outcome = await run.WaitAsync(Wait);
            Assert.That(outcome.Complete, Is.True, outcome.Reason);
            Assert.That(outcome.StepsDone, Is.EqualTo(s.Steps.Count));
            string[] steps = h.LogLines.Where(l => l.Contains("\"k\":\"step\"") && l.Contains("\"ev\":\"end\"")).ToArray();
            Assert.That(steps, Has.Length.EqualTo(s.Steps.Count));
            Assert.That(steps.All(l => l.Contains("\"code\":\"ok\"")), Is.True);
            Assert.That(h.LogLines.Last(), Does.Contain("\"k\":\"outcome\"").Or.Contain("\"k\":\"step\""));
            Assert.That(h.Viewer.Chats.Select(c => c.text), Is.EqualTo(new[] { "mark all-start", "mark all-end" }));
        }

        [Test]
        public async Task A_step_outside_the_set_cannot_even_be_built_and_the_runner_refuses_one_that_gets_in()
        {
            List<string> problems = ScenarioKit.Validate("{ \"name\": \"probe\" }", out ScenarioFile none);
            Assert.That(problems, Is.Not.Empty);
            Assert.That(none, Is.Null);
            await using RunHarness h = await RunHarness.Create();
            ScenarioFile sneaky = new ScenarioFile
            {
                Name = "probe",
                Steps = new[] { new ScenarioStep { Op = "teleport", Text = "somewhere" }, new ScenarioStep { Op = "mark", Name = "never-sent" } },
            };
            RunOutcome outcome = await h.Run(sneaky);
            Assert.That(outcome.Reason, Is.EqualTo("refused"));
            Assert.That(h.Viewer.Requests.Where(r => r.Pump != FakeViewer.CommandPump), Is.Empty, "a scenario with a step outside the set does nothing at all, not even the steps before it");
            Assert.That(h.Viewer.Chats, Is.Empty);
        }
    }
}

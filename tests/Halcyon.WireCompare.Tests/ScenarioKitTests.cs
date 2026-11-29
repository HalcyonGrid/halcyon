using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Compare;
using Halcyon.WireCompare.Kit;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The scenario kit (brief 51 stage B): the files an attended run follows on both grids, in a closed step vocabulary that the LEAP driver of stage C will execute, with a manual procedure that works before
    /// the driver exists. The kit is held to its own rules: a step outside the vocabulary, a marker the manual does not type, a test space that is too big or a look-at that is no section of the report fail here.
    /// </summary>
    [TestFixture]
    public class ScenarioKitTests
    {
        private static string KitDirectory([CallerFilePath] string thisFile = "")
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile), "..", "..", "tools", "Halcyon.WireCompare", "scenarios"));
        }

        private static readonly string[] Expected = { "chat-im", "cross-region", "fall-high", "fall-low", "fall-mid", "flight-movement", "idle-60", "inventory-rez", "login-cold", "login-warm", "sit-stand", "tp-short", "walk-flat", "walk-wall" };

        [Test]
        public void The_kit_holds_the_scenarios_the_decision_names_and_the_files_are_the_embedded_ones()
        {
            Assert.That(ScenarioKit.All.Select(s => s.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(Expected));
            string[] files = Directory.GetFiles(KitDirectory(), "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.That(files, Is.EqualTo(Expected));
            foreach (string name in Expected)
                Assert.That(ScenarioKit.Find(name).Name, Is.EqualTo(name));
            Assert.That(ScenarioKit.Find("no-such"), Is.Null);
            Assert.That(ScenarioKit.Find("../walk-wall"), Is.Null, "a path is not a scenario name");
        }

        [TestCaseSource(nameof(Expected))]
        public void Every_scenario_file_is_valid(string name)
        {
            string json = File.ReadAllText(Path.Combine(KitDirectory(), name + ".json"));
            List<string> problems = ScenarioKit.Validate(json, out ScenarioFile s);
            Assert.That(problems, Is.Empty, string.Join("; ", problems));
            Assert.That(s.Name, Is.EqualTo(name));
        }

        [Test]
        public void Every_flight_measurement_requires_a_fresh_owner_confirmation()
        {
            ScenarioFile scenario = ScenarioKit.Find("flight-movement");
            var confirmed = false;
            var marked = false;
            var trials = 0;
            foreach (ScenarioStep step in scenario.Steps)
            {
                if (step.Op == "hand")
                {
                    confirmed = true;
                    marked = false;
                }
                else if (step.Op == "mark")
                {
                    Assert.That(confirmed && !marked, Is.True, step.Name);
                    marked = true;
                    trials++;
                }
                else if (step.Op is "move" or "fly")
                {
                    Assert.That(confirmed && marked, Is.True, step.Op);
                }
            }
            Assert.That(trials, Is.EqualTo(6));
        }

        [Test]
        public void The_fall_ladder_is_every_rung_three_times_with_a_held_drop_on_every_other_rung_and_each_drop_is_confirmed_and_marked()
        {
            string[] rungs = { "0p5", "1", "1p5", "2", "3", "4", "6", "8", "12", "16", "20", "30", "45" };
            List<string> marks = new List<string>();
            foreach (string name in FlightCaptureTests.LadderNames)
            {
                ScenarioFile scenario = ScenarioKit.Find(name);
                bool confirmed = false;
                string last = null;
                for (int i = 0; i < scenario.Steps.Count; i++)
                {
                    ScenarioStep step = scenario.Steps[i];
                    if (step.Op == "hand")
                        confirmed = true;
                    else if (step.Op == "mark")
                    {
                        Assert.That(confirmed, Is.True, "the owner confirms the hover before " + step.Name);
                        confirmed = false;
                        Assert.That(scenario.Steps[i + 1].Op, Is.EqualTo("wait"), "the probe's 1.25 s of preparation and its start cue");
                        Assert.That(scenario.Steps[i + 2].Op, Is.EqualTo("fly"));
                        Assert.That(scenario.Steps[i + 2].On, Is.False, "the drop is a flight-off from a hover, never a walk off a platform");
                        marks.Add(step.Name);
                        last = step.Name;
                    }
                    else if (step.Op == "move")
                        Assert.That(last, Does.Contain("-held-"), "a key goes down only in a held drop");
                }
            }

            foreach (string rung in rungs)
            {
                Assert.That(marks.Where(m => m.StartsWith("f36-fall-" + rung + "-still-", StringComparison.Ordinal)), Is.EqualTo(new[] { "f36-fall-" + rung + "-still-1", "f36-fall-" + rung + "-still-2", "f36-fall-" + rung + "-still-3" }), rung);
                Assert.That(marks.Where(m => m.StartsWith("f36-fall-" + rung + "-held-", StringComparison.Ordinal)), Is.EqualTo(Array.IndexOf(rungs, rung) % 2 == 0 ? new[] { "f36-fall-" + rung + "-held-1" } : new string[0]), rung);
            }

            Assert.That(marks, Has.Count.EqualTo(13 * 3 + 7));
        }

        [TestCaseSource(nameof(Expected))]
        public void The_manual_procedure_types_every_marker_the_steps_make_and_no_other(string name)
        {
            ScenarioFile s = ScenarioKit.Find(name);
            string[] steps = s.Steps.Where(x => x.Op == "mark").Select(x => x.Name).ToArray();
            Assert.That(steps, Is.Unique, "a marker name is used once in a scenario");
            string[] typed = s.Manual.SelectMany(l => Regex.Matches(l, @"/7041 mark ([a-z0-9-]+)").Select(m => m.Groups[1].Value)).ToArray();
            Assert.That(typed, Is.EqualTo(steps), "the manual types the markers in the order of the steps");
        }

        [TestCaseSource(nameof(Expected))]
        public void The_test_space_is_the_fixed_ten_metre_course_and_a_leaving_scenario_says_so(string name)
        {
            ScenarioFile s = ScenarioKit.Find(name);
            if (s.LeavesTestSpace)
            {
                Assert.That(s.Space, Is.Null, "a scenario that leaves the test space declares no extent");
                return;
            }

            Assert.That(s.Space, Is.Not.Null);
            Assert.That(s.Space.RadiusMetres, Is.InRange(0, ScenarioKit.TestSpaceRadius));
            Assert.That(s.Space.UpMetres, Is.InRange(0, ScenarioKit.TestSpaceUp));
            Assert.That(s.Space.DownMetres, Is.InRange(0, ScenarioKit.TestSpaceDown));
        }

        [TestCaseSource(nameof(Expected))]
        public void The_duration_covers_the_waits_and_moves_and_every_look_at_is_a_section_of_the_report(string name)
        {
            ScenarioFile s = ScenarioKit.Find(name);
            double timed = s.Steps.Where(x => x.Op == "wait").Sum(x => x.Seconds) + s.Steps.Where(x => x.Op == "move").Sum(x => x.Seconds);
            Assert.That(s.DurationSeconds, Is.GreaterThanOrEqualTo(timed));
            string[] sections = Comparer.Sections.Select(x => x.Name).ToArray();
            Assert.That(s.LookAt, Is.Not.Empty);
            Assert.That(s.LookAt, Is.SubsetOf(sections));
            Assert.That(s.Course, Is.SubsetOf(ScenarioKit.CoursePieces));
            Assert.That(s.Purpose.Length, Is.GreaterThan(60));
            Assert.That(s.Prerequisites, Is.Not.Empty);
        }

        [Test]
        public void The_scenarios_that_need_a_second_avatar_or_leave_the_test_space_say_so()
        {
            Assert.That(ScenarioKit.Find("chat-im").SecondAvatar, Is.True);
            Assert.That(ScenarioKit.Find("tp-short").LeavesTestSpace, Is.True);
            Assert.That(ScenarioKit.Find("cross-region").LeavesTestSpace, Is.True);
            Assert.That(ScenarioKit.Find("walk-wall").Course, Is.EqualTo(new[] { "wall" }));
            Assert.That(ScenarioKit.Find("sit-stand").Course, Is.EqualTo(new[] { "seat" }));
            Assert.That(ScenarioKit.Find("login-cold").Cache, Is.EqualTo("cold"));
            Assert.That(ScenarioKit.Find("login-warm").Cache, Is.EqualTo("warm"));
        }

        [Test]
        public void The_phases_of_a_login_or_a_teleport_start_with_login_or_tp_so_that_the_comparer_compares_their_order()
        {
            foreach (string name in new[] { "login-cold", "login-warm" })
                Assert.That(ScenarioKit.Find(name).Steps.Where(x => x.Op == "mark").Select(x => x.Name), Has.Some.StartWith("login"));
            Assert.That(ScenarioKit.Find("tp-short").Steps.Where(x => x.Op == "mark").Select(x => x.Name), Has.Some.StartWith("tp"));
        }

        [Test]
        public void The_steps_that_need_the_viewer_patch_and_the_ones_done_by_hand_are_told_apart()
        {
            // The contract of the viewer patch (version 1) has move, stop, fly, run, jump, record, notify and listen; there is no teleport and no chat. What the driver cannot do, the owner does at a prompt.
            Assert.That(ScenarioKit.Steps.Where(x => x.NeedsPatch).Select(x => x.Op).OrderBy(o => o, StringComparer.Ordinal), Is.EqualTo(new[] { "fly", "jump", "move", "record", "run", "stop" }));
            Assert.That(ScenarioKit.Steps.Select(x => x.Op), Is.EquivalentTo(new[] { "mark", "wait", "move", "stop", "fly", "run", "jump", "record", "notify", "hand", "world", "sit", "stand" }));
            // Stage C added three that use the viewer's own stock operations (the start-up state, the agent's sit and stand requests), so none of them needs the patch.
            Assert.That(ScenarioKit.Steps.Where(x => x.Op is "world" or "sit" or "stand").Select(x => x.NeedsPatch), Is.EqualTo(new[] { false, false, false }));
            Assert.That(ScenarioKit.Steps.Select(x => x.Op), Is.Unique);
        }

        private const string Minimal = @"{
  ""name"": ""probe"", ""purpose"": ""A probe scenario that is only here to be broken one rule at a time by the tests of the kit's validator."",
  ""grids"": [""halcyon"", ""sl""], ""duration_seconds"": 20, ""cache"": ""warm"", ""second_avatar"": false, ""leaves_test_space"": false,
  ""space"": { ""radius_m"": 5, ""up_m"": 1, ""down_m"": 0 }, ""course"": [], ""viewer_settings"": {}, ""prerequisites"": [""a place""],
  ""steps"": [ { ""op"": ""mark"", ""name"": ""probe-start"" }, { ""op"": ""wait"", ""seconds"": 5 } ],
  ""manual"": [ ""Type /7041 mark probe-start."" ], ""look_at"": [""Messages""] }";

        [Test]
        public void The_validator_accepts_a_minimal_scenario()
        {
            Assert.That(ScenarioKit.Validate(Minimal, out ScenarioFile s), Is.Empty);
            Assert.That(s.Name, Is.EqualTo("probe"));
        }

        private static List<string> Problems(string find, string replace)
        {
            Assert.That(Minimal, Does.Contain(find), "the probe has what the test changes");
            return ScenarioKit.Validate(Minimal.Replace(find, replace), out _);
        }

        [Test]
        public void The_validator_refuses_what_the_closed_vocabulary_and_the_test_space_do_not_allow()
        {
            Assert.That(Problems("{ \"op\": \"wait\", \"seconds\": 5 }", "{ \"op\": \"teleport\", \"region\": \"x\" }"), Has.Some.Contain("step"));
            Assert.That(Problems("{ \"op\": \"wait\", \"seconds\": 5 }", "{ \"op\": \"move\", \"at\": 2, \"seconds\": 5 }"), Is.Not.Empty);
            Assert.That(Problems("{ \"op\": \"wait\", \"seconds\": 5 }", "{ \"op\": \"move\", \"at\": 1, \"seconds\": 61 }"), Is.Not.Empty);
            Assert.That(Problems("{ \"op\": \"wait\", \"seconds\": 5 }", "{ \"op\": \"move\", \"at\": 1, \"seconds\": 0.01 }"), Is.Not.Empty);
            Assert.That(Problems("{ \"op\": \"wait\", \"seconds\": 5 }", "{ \"op\": \"wait\" }"), Is.Not.Empty);
            Assert.That(Problems("{ \"op\": \"wait\", \"seconds\": 5 }", "{ \"op\": \"hand\", \"text\": \"do it\" }"), Is.Not.Empty, "a hand step has a timeout");
            Assert.That(Problems("{ \"op\": \"wait\", \"seconds\": 5 }", "{ \"op\": \"notify\", \"text\": \"" + new string('x', 201) + "\" }"), Is.Not.Empty);
            Assert.That(Problems("{ \"op\": \"wait\", \"seconds\": 5 }", "{ \"op\": \"notify\", \"text\": \"a\\u0007b\" }"), Is.Not.Empty);
            Assert.That(Problems("{ \"op\": \"wait\", \"seconds\": 5 }", "{ \"op\": \"wait\", \"seconds\": 5, \"extra\": 1 }"), Is.Not.Empty, "an unknown key of a step");
            Assert.That(Problems("\"probe-start\" }", "\"Probe Start\" }"), Is.Not.Empty);
            Assert.That(Problems("\"radius_m\": 5", "\"radius_m\": 11"), Has.Some.Contain("test space"));
            Assert.That(Problems("\"up_m\": 1", "\"up_m\": 11"), Has.Some.Contain("test space"));
            Assert.That(Problems("\"down_m\": 0", "\"down_m\": 2"), Has.Some.Contain("test space"));
            Assert.That(Problems("\"course\": []", "\"course\": [\"fountain\"]"), Is.Not.Empty);
            Assert.That(Problems("\"cache\": \"warm\"", "\"cache\": \"lukewarm\""), Is.Not.Empty);
            Assert.That(Problems("\"look_at\": [\"Messages\"]", "\"look_at\": [\"Gossip\"]"), Is.Not.Empty);
            Assert.That(Problems("\"name\": \"probe\"", "\"name\": \"../probe\""), Is.Not.Empty, "a name is a label, never a path");
            Assert.That(Problems("\"name\": \"probe\",", "\"name\": \"probe\", \"surprise\": 1,"), Is.Not.Empty, "an unknown key of the file");
            Assert.That(Problems("\"duration_seconds\": 20", "\"duration_seconds\": 2"), Is.Not.Empty, "shorter than its own waits");
        }

        [Test]
        public void The_steps_of_stage_C_are_checked_like_the_others()
        {
            string wait = "{ \"op\": \"wait\", \"seconds\": 5 }";
            string seat = "{ \"op\": \"hand\", \"text\": \"Is the seat in place?\", \"timeout_seconds\": 60 }, ";
            Assert.That(Problems(wait, "{ \"op\": \"world\", \"timeout_seconds\": 60 }, " + wait), Is.Empty);
            Assert.That(Problems(wait, "{ \"op\": \"world\" }"), Is.Not.Empty, "a world step has a timeout");
            Assert.That(Problems(wait, "{ \"op\": \"world\", \"timeout_seconds\": 601 }"), Is.Not.Empty);
            Assert.That(Problems(wait, "{ \"op\": \"stand\" }, " + wait), Is.Empty);
            Assert.That(Problems(wait, "{ \"op\": \"stand\", \"extra\": 1 }"), Is.Not.Empty);
            Assert.That(Problems(wait, seat + "{ \"op\": \"sit\", \"forward\": 2, \"left\": 0, \"up\": 0 }, " + wait), Is.Empty);
            Assert.That(Problems(wait, "{ \"op\": \"sit\", \"forward\": 2, \"left\": 0, \"up\": 0 }, " + wait), Has.Some.Contain("preceded by a hand step"), "a sit takes the nearest object in the region: the owner confirms the seat first");
            Assert.That(Problems(wait, seat + wait + ", { \"op\": \"sit\", \"forward\": 2, \"left\": 0, \"up\": 0 }"), Has.Some.Contain("preceded by a hand step"), "immediately preceded: a wait between does not do");
            Assert.That(Problems(wait, "{ \"op\": \"sit\", \"forward\": 2, \"left\": 0, \"up\": 0 }, " + seat + "{ \"op\": \"sit\", \"forward\": 2, \"left\": 0, \"up\": 0 }"), Has.Some.Contain("preceded by a hand step"), "each sit has its own hand step");
            Assert.That(Problems(wait, seat + "{ \"op\": \"sit\", \"forward\": 2 }"), Is.Not.Empty, "a sit step names its place");
            Assert.That(Problems(wait, seat + "{ \"op\": \"sit\", \"forward\": 11, \"left\": 0, \"up\": 0 }"), Is.Not.Empty, "beyond the test space");
            Assert.That(Problems(wait, seat + "{ \"op\": \"sit\", \"forward\": 4, \"left\": 4, \"up\": 0 }"), Has.Some.Contain("outside the extent"), "the probe declares a radius of 5 and 4,4 is 5.7 away");
            Assert.That(Problems(wait, seat + "{ \"op\": \"sit\", \"forward\": 1, \"left\": 0, \"up\": 3 }"), Has.Some.Contain("outside the extent"), "above the declared extent");
            Assert.That(Problems(wait, seat + "{ \"op\": \"sit\", \"forward\": 1, \"left\": 0, \"up\": -0.5 }"), Has.Some.Contain("outside the extent"), "below the declared extent");
        }

        [Test]
        public void The_login_scenarios_wait_for_the_world_and_sit_stand_uses_the_stock_sit()
        {
            Assert.That(ScenarioKit.Find("login-cold").Steps[0].Op, Is.EqualTo("world"));
            Assert.That(ScenarioKit.Find("login-warm").Steps[0].Op, Is.EqualTo("world"));
            Assert.That(ScenarioKit.Find("sit-stand").Steps.Select(x => x.Op), Does.Contain("sit").And.Contain("stand"));
            ScenarioFile sitStand = ScenarioKit.Find("sit-stand");
            Assert.That(sitStand.Steps.Count(x => x.Op == "hand"), Is.EqualTo(1), "the owner confirms that the seat is in place before the sit");
            Assert.That(sitStand.Steps.Select(x => x.Op).SkipWhile(o => o != "hand").Take(2), Is.EqualTo(new[] { "hand", "sit" }));
            Assert.That(ScenarioKit.SitWithoutHand(sitStand.Steps), Is.False);
            foreach (ScenarioFile any in ScenarioKit.All)
                Assert.That(ScenarioKit.SitWithoutHand(any.Steps), Is.False, any.Name);
        }

        [Test]
        public void The_validator_holds_the_manual_to_the_steps()
        {
            Assert.That(Problems("Type /7041 mark probe-start.", "Type the marker."), Is.Not.Empty, "a marker the manual does not type");
            Assert.That(Problems("Type /7041 mark probe-start.", "Type /7041 mark probe-start and /7041 mark other."), Is.Not.Empty, "a marker the steps do not make");
            Assert.That(Problems("\"manual\": [ \"Type /7041 mark probe-start.\" ]", "\"manual\": []"), Is.Not.Empty);
        }

        [Test]
        public void A_scenario_that_leaves_the_test_space_has_no_extent_and_one_that_stays_has_one()
        {
            Assert.That(Problems("\"leaves_test_space\": false", "\"leaves_test_space\": true"), Is.Not.Empty, "it declares an extent it says it does not keep");
            Assert.That(ScenarioKit.Validate(Minimal.Replace("\"leaves_test_space\": false", "\"leaves_test_space\": true").Replace("\"space\": { \"radius_m\": 5, \"up_m\": 1, \"down_m\": 0 }", "\"space\": null"), out _), Is.Empty);
            Assert.That(Problems("\"space\": { \"radius_m\": 5, \"up_m\": 1, \"down_m\": 0 }", "\"space\": null"), Is.Not.Empty, "it says it stays and declares no extent");
        }

        [Test]
        public void The_validator_never_repeats_text_from_the_file_in_a_problem()
        {
            List<string> problems = ScenarioKit.Validate(Minimal.Replace("\"op\": \"wait\"", "\"op\": \"SECRETWORD\""), out _);
            Assert.That(problems, Is.Not.Empty);
            Assert.That(string.Join(" ", problems), Does.Not.Contain("SECRETWORD"));
            Assert.That(ScenarioKit.Validate("not json", out _), Is.Not.Empty);
            Assert.That(ScenarioKit.Validate("[1,2]", out _), Is.Not.Empty);
            Assert.That(ScenarioKit.Validate(string.Empty, out _), Is.Not.Empty);
        }

        [Test]
        public void The_scenario_verb_lists_and_shows_and_refuses_what_is_not_in_the_catalogue()
        {
            StringWriter o = new StringWriter();
            StringWriter e = new StringWriter();
            Assert.That(Program.Run(new[] { "scenario", "list" }, o, e), Is.Zero, e.ToString());
            foreach (string name in Expected)
                Assert.That(o.ToString(), Does.Contain(name));

            o = new StringWriter();
            Assert.That(Program.Run(new[] { "scenario", "show", "walk-wall" }, o, e), Is.Zero, e.ToString());
            string shown = o.ToString();
            Assert.That(shown, Does.Contain("/7041 mark wall-approach"));
            Assert.That(shown, Does.Contain("move"));
            Assert.That(shown, Does.Contain("wall"));
            Assert.That(shown.All(c => c < 128), Is.True);

            foreach (string bad in new[] { "../walk-wall", "/etc/passwd", "nope", "WALK", "walk-wall.json" })
            {
                e = new StringWriter();
                Assert.That(Program.Run(new[] { "scenario", "show", bad }, new StringWriter(), e), Is.EqualTo(2), bad);
                Assert.That(e.ToString(), Does.Not.Contain(bad).Or.Contain("no scenario"), bad);
            }

            Assert.That(Program.Run(new[] { "scenario" }, new StringWriter(), new StringWriter()), Is.EqualTo(2));
            Assert.That(Program.Run(new[] { "scenario", "show" }, new StringWriter(), new StringWriter()), Is.EqualTo(2));
            Assert.That(Program.Run(new[] { "scenario", "list", "extra" }, new StringWriter(), new StringWriter()), Is.EqualTo(2));
        }

        [Test]
        public void The_files_parse_as_plain_json_with_no_comments()
        {
            foreach (string file in Directory.GetFiles(KitDirectory(), "*.json"))
                Assert.DoesNotThrow(() => JsonDocument.Parse(File.ReadAllText(file)).Dispose(), Path.GetFileName(file));
        }
    }
}

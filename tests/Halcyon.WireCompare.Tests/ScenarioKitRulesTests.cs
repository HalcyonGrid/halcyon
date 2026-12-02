using System.Collections.Generic;
using System.Linq;
using Halcyon.WireCompare.Kit;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// More rules of the scenario validator (brief 51 stage B review): the driver acts on a scenario, so the file is read as strictly as input: a key twice is refused (a parser that kept the last would let the
    /// validator and the driver see two files), a step's text is never a chat command, a marker may be called <c>start</c>, and the steps are held to the test space they declare.
    /// </summary>
    [TestFixture]
    public class ScenarioKitRulesTests
    {
        internal static string Probe(string steps, string manual = "\"Type /7041 mark probe-start.\"", string space = "{ \"radius_m\": 5, \"up_m\": 1, \"down_m\": 0 }", string course = "", string settings = "{}")
        {
            return @"{
  ""name"": ""probe"", ""purpose"": ""A probe scenario that is only here to be broken one rule at a time by the tests of the kit's validator."",
  ""grids"": [""halcyon"", ""sl""], ""duration_seconds"": 60, ""cache"": ""warm"", ""second_avatar"": false, ""leaves_test_space"": false,
  ""space"": " + space + @", ""course"": [" + course + @"], ""viewer_settings"": " + settings + @", ""prerequisites"": [""a place""],
  ""steps"": [ { ""op"": ""mark"", ""name"": ""probe-start"" }, " + steps + @" ],
  ""manual"": [ " + manual + @" ], ""look_at"": [""Messages""] }";
        }

        private static List<string> Problems(string json)
        {
            return ScenarioKit.Validate(json, out _);
        }

        [Test]
        public void The_probe_is_valid_before_it_is_broken()
        {
            Assert.That(Problems(Probe("{ \"op\": \"wait\", \"seconds\": 5 }")), Is.Empty);
        }

        // Duplicate keys.

        [Test]
        public void A_key_twice_is_refused_wherever_it_is()
        {
            string wait = "{ \"op\": \"wait\", \"seconds\": 5 }";
            Assert.That(Problems(Probe(wait).Replace("\"cache\": \"warm\",", "\"cache\": \"warm\", \"cache\": \"cold\",")), Has.Some.Contain("twice"), "at the top");
            Assert.That(Problems(Probe(wait).Replace("\"radius_m\": 5", "\"radius_m\": 5, \"radius_m\": 9")), Has.Some.Contain("twice"), "in the space");
            Assert.That(Problems(Probe("{ \"op\": \"wait\", \"seconds\": 5, \"seconds\": 100 }")), Has.Some.Contain("twice"), "in a step");
            Assert.That(Problems(Probe(wait, settings: "{ \"AlwaysRun\": \"0\", \"AlwaysRun\": \"1\" }")), Has.Some.Contain("twice"), "in the viewer settings");
            Assert.That(Problems(Probe(wait).Replace("\"name\": \"probe\",", "\"name\": \"probe\", \"name\": \"walk-wall\",")), Has.Some.Contain("twice"));
        }

        // Text that is a chat command.

        [Test]
        public void The_text_of_a_notify_or_a_hand_never_begins_with_a_slash()
        {
            foreach (string op in new[] { "{ \"op\": \"notify\", \"text\": \"{0}\" }", "{ \"op\": \"hand\", \"text\": \"{0}\", \"timeout_seconds\": 30 }" })
            {
                Assert.That(Problems(Probe(op.Replace("{0}", "Type a line"))), Is.Empty, op);
                Assert.That(Problems(Probe(op.Replace("{0}", "A path /usr/bin is fine in the middle"))), Is.Empty, op);
                foreach (string text in new[] { "/7041 mark x", "/me waves", "  /gohome", "/" })
                    Assert.That(Problems(Probe(op.Replace("{0}", text))), Has.Some.Contain("'/'"), op + " " + text);
            }
        }

        [Test]
        public void No_shipped_step_text_begins_with_a_slash()
        {
            foreach (ScenarioStep step in ScenarioKit.All.SelectMany(s => s.Steps).Where(x => x.Text != null))
                Assert.That(step.Text.TrimStart(), Does.Not.StartWith("/"));
        }

        // A marker called start.

        [Test]
        public void A_marker_may_be_called_start()
        {
            string manual = "\"Type /7041 mark probe-start, then /7041 mark start.\"";
            Assert.That(Problems(Probe("{ \"op\": \"mark\", \"name\": \"start\" }, { \"op\": \"wait\", \"seconds\": 5 }", manual)), Is.Empty, "the implicit first phase is (start), and a marker of that name is a phase of its own");
            Assert.That(Problems(Probe("{ \"op\": \"mark\", \"name\": \"(start)\" }", manual.Replace("mark start", "mark (start)"))), Has.Some.Contain("marker name"), "(start) cannot be a marker");
        }

        // The steps and the test space.

        private static string Move(string at = "1", string seconds = "2", string extra = "")
        {
            return "{ \"op\": \"move\", \"at\": " + at + ", \"seconds\": " + seconds + extra + " }";
        }

        [Test]
        public void Moves_that_take_the_avatar_further_than_the_declared_radius_are_refused()
        {
            // Walking is 3.2 m/s: two seconds is 6.4 m.
            Assert.That(Problems(Probe(Move(seconds: "2"), space: "{ \"radius_m\": 7, \"up_m\": 1, \"down_m\": 0 }")), Is.Empty, "6.4 m within 7");
            Assert.That(Problems(Probe(Move(seconds: "2"), space: "{ \"radius_m\": 6, \"up_m\": 1, \"down_m\": 0 }")), Has.Some.Contain("radius_m"), "6.4 m beyond 6");
        }

        [Test]
        public void Running_is_faster_than_walking_whether_the_setting_or_a_step_says_so()
        {
            string space = "{ \"radius_m\": 7, \"up_m\": 1, \"down_m\": 0 }";
            Assert.That(Problems(Probe(Move(seconds: "1.5"), space: space, settings: "{ \"AlwaysRun\": \"1\" }")), Has.Some.Contain("radius_m"), "7.7 m beyond 7");
            Assert.That(Problems(Probe("{ \"op\": \"run\", \"on\": true }, " + Move(seconds: "1.5"), space: space)), Has.Some.Contain("radius_m"));
            Assert.That(Problems(Probe("{ \"op\": \"run\", \"on\": true }, { \"op\": \"run\", \"on\": false }, " + Move(seconds: "2"), space: space, settings: "{ \"AlwaysRun\": \"1\" }")), Is.Empty, "run off again: walking");
        }

        [Test]
        public void A_walk_out_and_back_is_judged_by_how_far_it_went_and_not_by_how_far_it_walked()
        {
            string space = "{ \"radius_m\": 7, \"up_m\": 1, \"down_m\": 0 }";
            Assert.That(Problems(Probe(Move(seconds: "2") + ", " + Move(at: "-1", seconds: "2") + ", " + Move(seconds: "2") + ", " + Move(at: "-1", seconds: "2"), space: space)), Is.Empty);
            Assert.That(Problems(Probe(Move(seconds: "2") + ", " + Move(seconds: "2"), space: space)), Has.Some.Contain("radius_m"), "out and on");
        }

        [Test]
        public void A_wall_in_the_course_stops_the_avatar_at_six_metres()
        {
            string space = "{ \"radius_m\": 8, \"up_m\": 1, \"down_m\": 0 }";
            Assert.That(Problems(Probe(Move(seconds: "5"), space: space)), Has.Some.Contain("radius_m"), "16 m with nothing in the way");
            Assert.That(Problems(Probe(Move(seconds: "5"), space: space, course: "\"wall\"")), Is.Empty, "stopped at the wall, 6 m in front");
        }

        [Test]
        public void A_turn_makes_the_path_the_bound_and_a_sideways_move_counts_as_well()
        {
            string space = "{ \"radius_m\": 7, \"up_m\": 1, \"down_m\": 0 }";
            Assert.That(Problems(Probe(Move(seconds: "1", extra: ", \"yaw\": 1") + ", " + Move(seconds: "1.5"), space: space)), Has.Some.Contain("radius_m"), "after a turn only the length of the path is known: 3.2 + 4.8 = 8 m");
            Assert.That(Problems(Probe("{ \"op\": \"move\", \"at\": 1, \"left\": 1, \"seconds\": 2 }", space: "{ \"radius_m\": 8, \"up_m\": 1, \"down_m\": 0 }")), Is.Empty, "forward and left at once is a diagonal of the same speed");
        }

        [Test]
        public void Flying_up_is_held_to_the_declared_height()
        {
            string fly = "{ \"op\": \"fly\", \"on\": true }, { \"op\": \"move\", \"up\": 1, \"seconds\": 3 }";
            Assert.That(Problems(Probe(fly, space: "{ \"radius_m\": 5, \"up_m\": 10, \"down_m\": 0 }")), Has.Some.Contain("up_m"), "15 m up beyond 10");
            Assert.That(Problems(Probe("{ \"op\": \"fly\", \"on\": true }, { \"op\": \"move\", \"up\": 1, \"seconds\": 1 }", space: "{ \"radius_m\": 5, \"up_m\": 6, \"down_m\": 0 }")), Is.Empty);
        }

        [Test]
        public void Every_shipped_scenario_that_stays_in_the_test_space_is_within_the_extent_it_declares()
        {
            foreach (ScenarioFile s in ScenarioKit.All.Where(x => !x.LeavesTestSpace))
            {
                ScenarioReach reach = ScenarioKit.Reach(s.Steps, s.Course, s.ViewerSettings);
                Assert.That(reach.RadiusMetres, Is.LessThanOrEqualTo(s.Space.RadiusMetres), s.Name);
                Assert.That(reach.UpMetres, Is.LessThanOrEqualTo(s.Space.UpMetres), s.Name);
            }

            ScenarioFile wall = ScenarioKit.Find("walk-wall");
            Assert.That(ScenarioKit.Reach(wall.Steps, wall.Course, wall.ViewerSettings).RadiusMetres, Is.EqualTo(6).Within(0.01), "the wall stops the walk");
            ScenarioFile flat = ScenarioKit.Find("walk-flat");
            Assert.That(ScenarioKit.Reach(flat.Steps, flat.Course, flat.ViewerSettings).RadiusMetres, Is.EqualTo(8).Within(0.01), "2.5 s at 3.2 m/s");
        }
    }
}

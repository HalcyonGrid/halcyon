using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The catalogue of automatic checks (brief 66 stage 3): every <c>check.json</c> is read in a closed schema and one bad file refuses the whole catalogue. The folder is a fake in a temporary folder; the real one is never read.</summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class LslCatalogueTests
    {
        private LslCheckKit _kit;

        [SetUp]
        public void SetUp()
        {
            _kit = new LslCheckKit();
        }

        [TearDown]
        public void TearDown()
        {
            _kit.Dispose();
        }

        private string Spec(string folder)
        {
            return Path.Combine(_kit.Checks, "requests", folder, "check.json");
        }

        /// <summary>Changes the 08-lsl-json description and loads the catalogue.</summary>
        private (LslCatalogue catalogue, IReadOnlyList<string> problems) With(Action<JsonObject> change)
        {
            JsonObject o = (JsonObject)JsonNode.Parse(File.ReadAllText(Spec("08-lsl-json")));
            change(o);
            File.WriteAllText(Spec("08-lsl-json"), o.ToJsonString());
            LslCatalogue c = LslCatalogue.Load(_kit.Checks, out IReadOnlyList<string> problems);
            return (c, problems);
        }

        [Test]
        public void The_fake_folder_is_a_valid_catalogue_in_the_order_of_the_order_key()
        {
            LslCatalogue c = LslCatalogue.Load(_kit.Checks, out IReadOnlyList<string> problems);
            Assert.That(problems, Is.Empty);
            Assert.That(c.Checks.Select(x => x.Id), Is.EqualTo(new[] { "08-lsl-json", "63-lsl-gap", "52-object-limits" }), "by order 10, 60, 80");
            Assert.That(c.Checks[0].PlanBKit, Is.EqualTo("plain-kit"), "the key session A added");
            Assert.That(c.Checks[2].Runs[1].Cases, Is.EqualTo(new[] { "requests/52-object-limits/ids.txt" }), "a probe run's own id files");
            Assert.That(c.Checks[1].LinesOnly, Is.True);
            Assert.That(c.Checks[0].LinesOnly, Is.False);
        }

        [Test]
        public void A_request_folder_with_no_description_is_a_manual_check_and_is_not_in_the_catalogue()
        {
            LslCatalogue c = LslCatalogue.Load(_kit.Checks, out _);
            Assert.That(c.Checks.Any(x => x.Id == "20-manual-only"), Is.False);
        }

        [Test]
        public void An_unknown_key_refuses_the_whole_catalogue_and_names_the_file_not_the_value()
        {
            var (c, problems) = With(o => o["surprise"] = "value-that-must-not-be-echoed");
            Assert.That(c, Is.Null);
            Assert.That(problems.Single(), Does.Contain("requests/08-lsl-json/check.json").And.Not.Contain("value-that-must-not-be-echoed"));
        }

        public static IEnumerable<TestCaseData> BadShapes()
        {
            yield return new TestCaseData("wrong schema", (Action<JsonObject>)(o => o["schema"] = 2));
            yield return new TestCaseData("id not the folder", (Action<JsonObject>)(o => o["id"] = "09-other"));
            yield return new TestCaseData("id pattern", (Action<JsonObject>)(o => o["id"] = "8-lsl-json"));
            yield return new TestCaseData("title empty", (Action<JsonObject>)(o => o["title"] = ""));
            yield return new TestCaseData("title not ascii", (Action<JsonObject>)(o => o["title"] = "café"));
            yield return new TestCaseData("title long", (Action<JsonObject>)(o => o["title"] = new string('a', 81)));
            yield return new TestCaseData("kind", (Action<JsonObject>)(o => o["kind"] = "script"));
            yield return new TestCaseData("harness without suite", (Action<JsonObject>)(o => o.Remove("suite")));
            yield return new TestCaseData("harness with a probe key", (Action<JsonObject>)(o => o["probe"] = "requests/08-lsl-json/cases-01.txt"));
            yield return new TestCaseData("suite path escapes", (Action<JsonObject>)(o => o["suite"] = "suites/../sl_checks.py"));
            yield return new TestCaseData("suite path absolute", (Action<JsonObject>)(o => o["suite"] = "/etc/passwd"));
            yield return new TestCaseData("suite not in suites", (Action<JsonObject>)(o => o["suite"] = "selftest-cases.txt"));
            yield return new TestCaseData("suite missing", (Action<JsonObject>)(o => o["suite"] = "suites/none.lsl"));
            yield return new TestCaseData("harness without cases", (Action<JsonObject>)(o => o["cases"] = new JsonArray()));
            yield return new TestCaseData("cases not strings", (Action<JsonObject>)(o => o["cases"] = new JsonArray(1)));
            yield return new TestCaseData("case in another request", (Action<JsonObject>)(o => o["cases"] = new JsonArray("requests/63-lsl-gap/gap-probe.lsl")));
            yield return new TestCaseData("case twice", (Action<JsonObject>)(o => o["cases"] = new JsonArray("requests/08-lsl-json/cases-01.txt", "requests/08-lsl-json/cases-01.txt")));
            yield return new TestCaseData("case file missing", (Action<JsonObject>)(o => o["cases"] = new JsonArray("requests/08-lsl-json/cases-09.txt")));
            yield return new TestCaseData("case path dots", (Action<JsonObject>)(o => o["cases"] = new JsonArray("requests/08-lsl-json/../63-lsl-gap/gap-probe.lsl")));
            yield return new TestCaseData("notecard named like a case card", (Action<JsonObject>)(o => o["notecards"] = new JsonArray(new JsonObject { ["name"] = "cases-07", ["description"] = "", ["text"] = "" })));
            yield return new TestCaseData("notecard named harness", (Action<JsonObject>)(o => o["notecards"] = new JsonArray(new JsonObject { ["name"] = "harness", ["description"] = "", ["text"] = "" })));
            yield return new TestCaseData("notecard text over 1000 bytes", (Action<JsonObject>)(o => o["notecards"] = new JsonArray(new JsonObject { ["name"] = "n", ["description"] = "", ["text"] = new string('x', 1001) })));
            yield return new TestCaseData("notecard name chars", (Action<JsonObject>)(o => o["notecards"] = new JsonArray(new JsonObject { ["name"] = "a/b", ["description"] = "", ["text"] = "" })));
            yield return new TestCaseData("notecard extra key", (Action<JsonObject>)(o => o["notecards"] = new JsonArray(new JsonObject { ["name"] = "n", ["description"] = "", ["text"] = "", ["x"] = 1 })));
            yield return new TestCaseData("object kind", (Action<JsonObject>)(o => o["object"] = new JsonObject { ["kind"] = "sphere" }));
            yield return new TestCaseData("box without size", (Action<JsonObject>)(o => o["object"] = new JsonObject { ["kind"] = "box" }));
            yield return new TestCaseData("box size count", (Action<JsonObject>)(o => o["object"] = new JsonObject { ["kind"] = "box", ["size"] = new JsonArray(1, 1) }));
            yield return new TestCaseData("box too big", (Action<JsonObject>)(o => o["object"] = new JsonObject { ["kind"] = "box", ["size"] = new JsonArray(0.5, 3.5, 0.5) }));
            yield return new TestCaseData("box too small", (Action<JsonObject>)(o => o["object"] = new JsonObject { ["kind"] = "box", ["size"] = new JsonArray(0.5, 0.001, 0.5) }));
            yield return new TestCaseData("box with an item", (Action<JsonObject>)(o => o["object"] = new JsonObject { ["kind"] = "box", ["size"] = new JsonArray(1, 1, 1), ["item"] = "x" }));
            yield return new TestCaseData("kit without any item", (Action<JsonObject>)(o => o["object"] = new JsonObject { ["kind"] = "kit" }));
            yield return new TestCaseData("kit item name", (Action<JsonObject>)(o => o["object"] = new JsonObject { ["kind"] = "kit", ["item"] = " kit" }));
            yield return new TestCaseData("ready line", (Action<JsonObject>)(o => o["ready"] = "hello"));
            yield return new TestCaseData("end empty", (Action<JsonObject>)(o => o["end"] = ""));
            yield return new TestCaseData("end line", (Action<JsonObject>)(o => o["end"] = "e|"));
            yield return new TestCaseData("seconds low", (Action<JsonObject>)(o => o["seconds"] = 29));
            yield return new TestCaseData("seconds high", (Action<JsonObject>)(o => o["seconds"] = 3601));
            yield return new TestCaseData("stall low", (Action<JsonObject>)(o => o["stall_seconds"] = 9));
            yield return new TestCaseData("stall high", (Action<JsonObject>)(o => o["stall_seconds"] = 601));
            yield return new TestCaseData("seconds not a number", (Action<JsonObject>)(o => o["seconds"] = "300"));
            yield return new TestCaseData("order negative", (Action<JsonObject>)(o => o["order"] = -1));
            yield return new TestCaseData("no runs", (Action<JsonObject>)(o => o["runs"] = new JsonArray()));
            yield return new TestCaseData("five runs", (Action<JsonObject>)(o => o["runs"] = new JsonArray(Enumerable.Range(1, 5).Select(i => (JsonNode)new JsonObject { ["suffix"] = "-r" + i }).ToArray())));
            yield return new TestCaseData("suffix pattern", (Action<JsonObject>)(o => o["runs"] = new JsonArray(new JsonObject { ["suffix"] = "run" })));
            yield return new TestCaseData("suffix twice", (Action<JsonObject>)(o => o["runs"] = new JsonArray(new JsonObject { ["suffix"] = "-a" }, new JsonObject { ["suffix"] = "-a" })));
            yield return new TestCaseData("run extra key", (Action<JsonObject>)(o => o["runs"] = new JsonArray(new JsonObject { ["suffix"] = "", ["x"] = 1 })));
            yield return new TestCaseData("harness run with cases", (Action<JsonObject>)(o => o["runs"] = new JsonArray(new JsonObject { ["suffix"] = "", ["cases"] = new JsonArray() })));
            yield return new TestCaseData("box run without script", (Action<JsonObject>)(o => o["runs"] = new JsonArray(new JsonObject { ["suffix"] = "", ["put_script"] = false })));
            yield return new TestCaseData("put_script not a bool", (Action<JsonObject>)(o => o["runs"] = new JsonArray(new JsonObject { ["suffix"] = "", ["item"] = "k", ["put_script"] = "no" })));
            yield return new TestCaseData("run ready line", (Action<JsonObject>)(o => o["runs"] = new JsonArray(new JsonObject { ["suffix"] = "", ["ready"] = "x" })));
            yield return new TestCaseData("fixture path", (Action<JsonObject>)(o => o["fixture"] = "tests/other/lsl-json.txt"));
            yield return new TestCaseData("fixture escapes", (Action<JsonObject>)(o => o["fixture"] = "tests/Halcyon.Scripting.Tests/Fixtures/../../x.txt"));
            yield return new TestCaseData("register empty", (Action<JsonObject>)(o => o["register"] = ""));
            yield return new TestCaseData("register with a bar", (Action<JsonObject>)(o => o["register"] = "a|b"));
            yield return new TestCaseData("register with a backtick", (Action<JsonObject>)(o => o["register"] = "a`b"));
            yield return new TestCaseData("manual not ascii", (Action<JsonObject>)(o => o["manual"] = "step é"));
            yield return new TestCaseData("manual long", (Action<JsonObject>)(o => o["manual"] = new string('m', 301)));
            yield return new TestCaseData("manual a control character", (Action<JsonObject>)(o => o["manual"] = "a\u001bb"));
            yield return new TestCaseData("needs missing", (Action<JsonObject>)(o => o.Remove("needs")));
            yield return new TestCaseData("plan b kit name", (Action<JsonObject>)(o => o["plan_b_kit"] = "bad/name"));
            yield return new TestCaseData("a key of the wrong kind", (Action<JsonObject>)(o => o["title"] = 5));
        }

        [TestCaseSource(nameof(BadShapes))]
        public void Each_bad_shape_refuses_the_whole_catalogue(string rule, Action<JsonObject> change)
        {
            var (c, problems) = With(change);
            Assert.That(c, Is.Null, rule);
            Assert.That(problems, Has.Count.EqualTo(1), rule);
            Assert.That(problems[0], Does.StartWith("requests/08-lsl-json/check.json: "), rule);
        }

        [Test]
        public void One_bad_file_refuses_the_catalogue_even_when_the_others_are_good()
        {
            File.WriteAllText(Spec("63-lsl-gap"), "{ not json");
            LslCatalogue c = LslCatalogue.Load(_kit.Checks, out IReadOnlyList<string> problems);
            Assert.That(c, Is.Null);
            Assert.That(problems.Single(), Does.Contain("63-lsl-gap"));
        }

        [Test]
        public void A_key_twice_comments_and_trailing_commas_and_deep_nesting_are_refused()
        {
            string good = File.ReadAllText(Spec("08-lsl-json"));
            foreach (string bad in new[] { good.Replace("\"schema\": 1,", "\"schema\": 1, \"schema\": 1,"), "// c\n" + good, good.Replace("\"order\": 10", "\"order\": 10,"), "[[[[[[[[[[[[[[[[[[[[1]]]]]]]]]]]]]]]]]]]]" })
            {
                File.WriteAllText(Spec("08-lsl-json"), bad);
                Assert.That(LslCatalogue.Load(_kit.Checks, out IReadOnlyList<string> p), Is.Null, bad.Substring(0, Math.Min(40, bad.Length)));
                Assert.That(p, Has.Count.EqualTo(1));
            }
        }

        [Test]
        public void A_description_over_64_KiB_is_refused()
        {
            File.WriteAllText(Spec("08-lsl-json"), new string(' ', 70 * 1024) + File.ReadAllText(Spec("08-lsl-json")));
            Assert.That(LslCatalogue.Load(_kit.Checks, out _), Is.Null);
        }

        [Test]
        public void A_case_file_that_is_a_link_or_sits_behind_a_linked_folder_is_not_a_file_of_the_folder()
        {
            string outside = Path.Combine(_kit.Root, "outside.txt");
            File.WriteAllText(outside, "x|y\n");
            File.Delete(Path.Combine(_kit.Checks, "requests", "08-lsl-json", "cases-02.txt"));
            File.CreateSymbolicLink(Path.Combine(_kit.Checks, "requests", "08-lsl-json", "cases-02.txt"), outside);
            Assert.That(LslCatalogue.Load(_kit.Checks, out IReadOnlyList<string> p), Is.Null);
            Assert.That(p.Single(), Does.Contain("cases-02.txt"));

            File.Delete(Path.Combine(_kit.Checks, "requests", "08-lsl-json", "cases-02.txt"));
            File.WriteAllText(Path.Combine(_kit.Checks, "requests", "08-lsl-json", "cases-02.txt"), "j-003|llX|s:c\n");
            Assert.That(LslCatalogue.Load(_kit.Checks, out _), Is.Not.Null);

            // The suites folder replaced by a link to another folder: its files are no longer inside the checks folder.
            string elsewhere = Path.Combine(_kit.Root, "elsewhere");
            Directory.CreateDirectory(elsewhere);
            File.WriteAllText(Path.Combine(elsewhere, "json.lsl"), "// x\n");
            Directory.Delete(Path.Combine(_kit.Checks, "suites"), true);
            Directory.CreateSymbolicLink(Path.Combine(_kit.Checks, "suites"), elsewhere);
            Assert.That(LslCatalogue.Load(_kit.Checks, out _), Is.Null);
        }

        [Test]
        public void A_case_file_that_is_a_folder_is_refused()
        {
            File.Delete(Path.Combine(_kit.Checks, "requests", "08-lsl-json", "cases-02.txt"));
            Directory.CreateDirectory(Path.Combine(_kit.Checks, "requests", "08-lsl-json", "cases-02.txt"));
            Assert.That(LslCatalogue.Load(_kit.Checks, out _), Is.Null);
        }

        [Test]
        public void Two_checks_naming_one_register_row_are_refused()
        {
            var (c, problems) = With(o => o["register"] = "../checks/requests/63-lsl-gap/");
            Assert.That(c, Is.Null);
            Assert.That(problems.Single(), Does.Contain("same register row"));
        }

        [Test]
        public void The_keys_session_A_added_are_accepted_a_probe_runs_own_files_a_kit_runs_put_script_and_ready_and_the_plan_b_kit()
        {
            var (c, problems) = With(o =>
            {
                o["object"] = new JsonObject { ["kind"] = "kit" };
                o["runs"] = new JsonArray(new JsonObject { ["suffix"] = "-a", ["item"] = "kit-a" }, new JsonObject { ["suffix"] = "-b", ["item"] = "kit-b", ["put_script"] = false, ["ready"] = "" });
            });
            Assert.That(problems, Is.Empty);
            LslCheckSpec spec = c.Checks.First(x => x.Id == "08-lsl-json");
            Assert.That(spec.Runs[1].PutScript, Is.False);
            Assert.That(spec.Runs[1].Ready, Is.EqualTo(string.Empty));
            Assert.That(spec.Runs[0].Ready, Is.Null);
        }

        [Test]
        public void A_missing_checks_folder_or_one_without_requests_is_refused_with_a_sentence()
        {
            Assert.That(LslCatalogue.Load(Path.Combine(_kit.Root, "nowhere"), out IReadOnlyList<string> p), Is.Null);
            Assert.That(p, Is.Not.Empty);
            Directory.CreateDirectory(Path.Combine(_kit.Root, "empty"));
            Assert.That(LslCatalogue.Load(Path.Combine(_kit.Root, "empty"), out p), Is.Null);
        }

        [Test]
        public void The_object_label_is_the_id_cut_to_32_characters_with_no_dash_at_the_end()
        {
            Assert.That(new LslCheckSpec { Id = "08-lsl-json" }.Label, Is.EqualTo("08-lsl-json"));
            Assert.That(new LslCheckSpec { Id = "08-" + new string('a', 29) + "-bbbbbbbb" }.Label, Has.Length.LessThanOrEqualTo(32));
            Assert.That(new LslCheckSpec { Id = "08-" + new string('a', 28) + "-bbbbbbbb" }.Label, Does.Not.EndWith("-"));
            Assert.That(HarnessLimits.IsLabel(new LslCheckSpec { Id = "08-" + new string('a', 40) }.Label), Is.True);
        }
    }
}

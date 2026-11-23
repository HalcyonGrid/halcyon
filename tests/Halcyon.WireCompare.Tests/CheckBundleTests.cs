using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The bundles of the tests: a valid one as plain dictionaries (so that a test breaks one rule at a time), written the way the orchestrator writes one.</summary>
    internal static class TestBundles
    {
        public static readonly DateTime Now = new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);
        public const string Run = "20261123T115900Z-0a1b2c3d";

        public static string Stamp(DateTime t)
        {
            return t.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        public static string RunAt(DateTime t, string suffix = "0a1b2c3d")
        {
            return t.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + suffix;
        }

        public static Dictionary<string, object> Check(string id = "08-lsl-json")
        {
            return new Dictionary<string, object>
            {
                ["id"] = id,
                ["title"] = "LSL JSON functions",
                ["object"] = new Dictionary<string, object> { ["kind"] = "box", ["size"] = new object[] { 0.5, 0.5, 0.5 }, ["label"] = "json" },
                ["notecards"] = new List<object>
                {
                    new Dictionary<string, object> { ["name"] = "cases-00", ["description"] = string.Empty, ["text"] = "st-echo|echo|s:ok\n" },
                    new Dictionary<string, object> { ["name"] = "cases-01", ["description"] = "first", ["text"] = "a-1|echo|s:%C3%A9\n" },
                },
                ["script"] = new Dictionary<string, object> { ["name"] = "harness", ["text"] = "default { state_entry() { llOwnerSay(\"H|x\"); } }" },
                ["ready"] = "H|",
                ["end"] = "E|",
                ["seconds"] = 900,
                ["stall_seconds"] = 60,
                ["runs"] = new List<object> { new Dictionary<string, object> { ["suffix"] = string.Empty } },
            };
        }

        public static Dictionary<string, object> Bundle(params Dictionary<string, object>[] checks)
        {
            return new Dictionary<string, object>
            {
                ["schema"] = 1,
                ["run"] = Run,
                ["grid"] = "halcyon",
                ["created_utc"] = Stamp(Now.AddMinutes(-1)),
                ["checks"] = checks.Length == 0 ? new List<object> { Check() } : checks.Cast<object>().ToList(),
            };
        }

        public static Dictionary<string, object> First(Dictionary<string, object> bundle)
        {
            return (Dictionary<string, object>)((List<object>)bundle["checks"])[0];
        }

        public static string Json(Dictionary<string, object> bundle)
        {
            return JsonSerializer.Serialize(bundle);
        }

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        public static string Write(string directory, string json, string run = Run, UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite)
        {
            string path = Path.Combine(directory, run + ".bundle.json");
            File.WriteAllText(path, json);
            File.SetUnixFileMode(path, mode);
            return path;
        }

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        public static string NewDirectory()
        {
            string d = Path.Combine(Path.GetTempPath(), "wire-bundle-" + Path.GetRandomFileName());
            Directory.CreateDirectory(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return d;
        }
    }

    /// <summary>
    /// The check bundle (brief 66 stage 2) as the driver reads it: from its own private directory only, through the private-file rules (a regular file, the owner's, mode 0600, not a link, at most 4 MiB), into a closed shape in which any
    /// unknown key, wrong type, pattern or bound refuses the whole bundle with a fixed sentence that repeats none of it; refused when it is older than fifteen minutes or made for another grid. Each refusal is tested to leave the
    /// viewer alone in the driver tests (<c>CheckCommandTests</c>).
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class CheckBundleTests
    {
        private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);

        private string _dir;

        [SetUp]
        public void Make()
        {
            _dir = TestBundles.NewDirectory();
        }

        [TearDown]
        public void Remove()
        {
            Directory.Delete(_dir, true);
        }

        private CheckBundle Load(Dictionary<string, object> bundle, out string refusal, string grid = "halcyon")
        {
            TestBundles.Write(_dir, TestBundles.Json(bundle));
            return CheckBundle.Load(_dir, TestBundles.Run, TestBundles.Now, grid, MaxAge, out refusal);
        }

        private CheckBundle LoadJson(string json, out string refusal)
        {
            TestBundles.Write(_dir, json);
            return CheckBundle.Load(_dir, TestBundles.Run, TestBundles.Now, "halcyon", MaxAge, out refusal);
        }

        [Test]
        public void A_valid_bundle_is_read_into_its_shape()
        {
            Dictionary<string, object> data = TestBundles.Bundle(TestBundles.Check());
            Dictionary<string, object> second = TestBundles.Check("16-llsetenvironment");
            second["object"] = new Dictionary<string, object> { ["kind"] = "kit", ["item"] = "envset-kit", ["label"] = "envset" };
            second.Remove("script");
            second["ready"] = string.Empty;
            second["end"] = "U|done";
            second["plan_b_kit"] = "plain-kit";
            second["runs"] = new List<object>
            {
                new Dictionary<string, object> { ["suffix"] = "-animated", ["item"] = "animesh-animated", ["put_script"] = false, ["ready"] = string.Empty },
                new Dictionary<string, object> { ["suffix"] = "-plain", ["item"] = "animesh-plain", ["put_script"] = false },
            };
            ((List<object>)data["checks"]).Add(second);
            CheckBundle b = Load(data, out string refusal);
            Assert.That(refusal, Is.Null);
            Assert.That(b.Run, Is.EqualTo(TestBundles.Run));
            Assert.That(b.Grid, Is.EqualTo("halcyon"));
            Assert.That(b.CreatedUtc, Is.EqualTo(TestBundles.Now.AddMinutes(-1)));
            Assert.That(b.Checks, Has.Count.EqualTo(2));
            BundleCheck c = b.Checks[0];
            Assert.That(c.Id, Is.EqualTo("08-lsl-json"));
            Assert.That(c.Title, Is.EqualTo("LSL JSON functions"));
            Assert.That(c.Object.Kind, Is.EqualTo("box"));
            Assert.That(c.Object.Size, Is.EqualTo(new[] { 0.5, 0.5, 0.5 }));
            Assert.That(c.Object.Label, Is.EqualTo("json"));
            Assert.That(c.Notecards.Select(n => n.Name), Is.EqualTo(new[] { "cases-00", "cases-01" }));
            Assert.That(c.Notecards[1].Description, Is.EqualTo("first"));
            Assert.That(c.Notecards[1].Text, Is.EqualTo("a-1|echo|s:%C3%A9\n"));
            Assert.That(c.Script.Name, Is.EqualTo("harness"));
            Assert.That(c.Ready, Is.EqualTo("H|"));
            Assert.That(c.End, Is.EqualTo("E|"));
            Assert.That(c.Seconds, Is.EqualTo(900));
            Assert.That(c.StallSeconds, Is.EqualTo(60));
            Assert.That(c.Runs.Single().Suffix, Is.Empty);
            Assert.That(c.Runs.Single().PutScript, Is.True);
            BundleCheck k = b.Checks[1];
            Assert.That(k.Object.Kind, Is.EqualTo("kit"));
            Assert.That(k.Object.Item, Is.EqualTo("envset-kit"));
            Assert.That(k.Script, Is.Null);
            Assert.That(k.PlanBKit, Is.EqualTo("plain-kit"));
            Assert.That(k.Runs.Select(r => r.Suffix), Is.EqualTo(new[] { "-animated", "-plain" }));
            Assert.That(k.Runs[0].Item, Is.EqualTo("animesh-animated"));
            Assert.That(k.Runs[0].PutScript, Is.False);
            Assert.That(k.Runs[0].Ready, Is.Empty);
            Assert.That(k.Runs[1].Ready, Is.Null);
        }

        [Test]
        public void The_files_mode_the_owner_and_the_kind_decide()
        {
            TestBundles.Write(_dir, TestBundles.Json(TestBundles.Bundle()), mode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
            Assert.That(CheckBundle.Load(_dir, TestBundles.Run, TestBundles.Now, "halcyon", MaxAge, out string refusal), Is.Null);
            Assert.That(refusal, Does.Contain("open to other users"));
            TestBundles.Write(_dir, TestBundles.Json(TestBundles.Bundle()), mode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
            Assert.That(CheckBundle.Load(_dir, TestBundles.Run, TestBundles.Now, "halcyon", MaxAge, out refusal), Is.Null);
            Assert.That(refusal, Does.Contain("open to other users"));
            TestBundles.Write(_dir, TestBundles.Json(TestBundles.Bundle()), mode: UnixFileMode.UserRead);
            Assert.That(CheckBundle.Load(_dir, TestBundles.Run, TestBundles.Now, "halcyon", MaxAge, out refusal), Is.Null, "a file the owner cannot write is not the 0600 file the orchestrator makes");
        }

        [Test]
        public void A_link_is_refused_and_not_followed()
        {
            string real = Path.Combine(_dir, "real.json");
            File.WriteAllText(real, TestBundles.Json(TestBundles.Bundle()));
            File.SetUnixFileMode(real, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.CreateSymbolicLink(Path.Combine(_dir, TestBundles.Run + ".bundle.json"), real);
            Assert.That(CheckBundle.Load(_dir, TestBundles.Run, TestBundles.Now, "halcyon", MaxAge, out string refusal), Is.Null);
            Assert.That(refusal, Does.Contain("symbolic link"));
        }

        [Test]
        public void A_directory_open_to_others_is_refused()
        {
            TestBundles.Write(_dir, TestBundles.Json(TestBundles.Bundle()));
            File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
            Assert.That(CheckBundle.Load(_dir, TestBundles.Run, TestBundles.Now, "halcyon", MaxAge, out string refusal), Is.Null);
            Assert.That(refusal, Does.Contain("directory"));
            File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        [Test]
        public void A_file_over_four_mebibytes_is_refused_without_being_parsed()
        {
            string path = Path.Combine(_dir, TestBundles.Run + ".bundle.json");
            File.WriteAllText(path, new string(' ', (int)CheckBundle.MaxBytes + 1));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.That(CheckBundle.Load(_dir, TestBundles.Run, TestBundles.Now, "halcyon", MaxAge, out string refusal), Is.Null);
            Assert.That(refusal, Does.Contain("larger"));
        }

        [Test]
        public void A_missing_file_and_a_name_that_is_not_plain_are_refused()
        {
            Assert.That(CheckBundle.Load(_dir, TestBundles.Run, TestBundles.Now, "halcyon", MaxAge, out string refusal), Is.Null);
            Assert.That(refusal, Is.Not.Null);
            foreach (string bad in new[] { "../" + TestBundles.Run, TestBundles.Run + "/../x", "x", "20261123T115900Z-ZZZZZZZZ", string.Empty })
            {
                Assert.That(CheckBundle.Load(_dir, bad, TestBundles.Now, "halcyon", MaxAge, out refusal), Is.Null, bad);
                Assert.That(refusal, Is.Not.Null);
            }
        }

        [Test]
        public void A_bundle_older_than_fifteen_minutes_or_from_the_future_is_refused()
        {
            Dictionary<string, object> old = TestBundles.Bundle();
            old["created_utc"] = TestBundles.Stamp(TestBundles.Now.AddMinutes(-15).AddSeconds(-1));
            Assert.That(Load(old, out string refusal), Is.Null);
            Assert.That(refusal, Does.Contain("too old"));
            Dictionary<string, object> edge = TestBundles.Bundle();
            edge["created_utc"] = TestBundles.Stamp(TestBundles.Now.AddMinutes(-15));
            Assert.That(Load(edge, out refusal), Is.Not.Null, "fifteen minutes to the second is still fresh");
            Dictionary<string, object> future = TestBundles.Bundle();
            future["created_utc"] = TestBundles.Stamp(TestBundles.Now.AddMinutes(6));
            Assert.That(Load(future, out refusal), Is.Null);
            Assert.That(refusal, Does.Contain("future"));
        }

        [Test]
        public void A_bundle_made_for_another_grid_label_is_refused()
        {
            Assert.That(Load(TestBundles.Bundle(), out string refusal, grid: "sl"), Is.Null);
            Assert.That(refusal, Does.Contain("another grid"));
            Dictionary<string, object> sl = TestBundles.Bundle();
            sl["grid"] = "sl";
            Assert.That(Load(sl, out refusal, grid: "halcyon"), Is.Null);
            Assert.That(refusal, Does.Contain("another grid"));
            Assert.That(Load(sl, out refusal, grid: "sl"), Is.Not.Null, "made for sl, read on sl: the bundle is fine; whether the run may start on sl is the driver's rule");
        }

        public static IEnumerable<TestCaseData> Breaks()
        {
            yield return new TestCaseData("schema 2", (Action<Dictionary<string, object>>)(b => b["schema"] = 2));
            yield return new TestCaseData("schema text", (Action<Dictionary<string, object>>)(b => b["schema"] = "1"));
            yield return new TestCaseData("no schema", (Action<Dictionary<string, object>>)(b => b.Remove("schema")));
            yield return new TestCaseData("unknown top key", (Action<Dictionary<string, object>>)(b => b["password"] = "x"));
            yield return new TestCaseData("run for another file", (Action<Dictionary<string, object>>)(b => b["run"] = "20261123T115900Z-ffffffff"));
            yield return new TestCaseData("bad run", (Action<Dictionary<string, object>>)(b => b["run"] = "x"));
            yield return new TestCaseData("grid with a capital", (Action<Dictionary<string, object>>)(b => b["grid"] = "Halcyon"));
            yield return new TestCaseData("grid empty", (Action<Dictionary<string, object>>)(b => b["grid"] = string.Empty));
            yield return new TestCaseData("bad created", (Action<Dictionary<string, object>>)(b => b["created_utc"] = "yesterday"));
            yield return new TestCaseData("created with an offset", (Action<Dictionary<string, object>>)(b => b["created_utc"] = "2026-11-23T11:59:00+01:00"));
            yield return new TestCaseData("no checks", (Action<Dictionary<string, object>>)(b => b["checks"] = new List<object>()));
            yield return new TestCaseData("checks not a list", (Action<Dictionary<string, object>>)(b => b["checks"] = "x"));
            yield return new TestCaseData("33 checks", (Action<Dictionary<string, object>>)(b => b["checks"] = Enumerable.Range(0, 33).Select(i => (object)TestBundles.Check((10 + i).ToString(CultureInfo.InvariantCulture) + "-x")).ToList()));
            yield return new TestCaseData("duplicate ids", (Action<Dictionary<string, object>>)(b => ((List<object>)b["checks"]).Add(TestBundles.Check())));
            yield return new TestCaseData("a check that is not an object", (Action<Dictionary<string, object>>)(b => ((List<object>)b["checks"])[0] = "x"));
            yield return new TestCaseData("id of capitals", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["id"] = "08-LSL"));
            yield return new TestCaseData("id with a slash", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["id"] = "08-lsl/json"));
            yield return new TestCaseData("id without its number", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["id"] = "lsl-json"));
            yield return new TestCaseData("id too long", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["id"] = "08-" + new string('a', 41)));
            yield return new TestCaseData("title with a newline", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["title"] = "a\nb"));
            yield return new TestCaseData("title not ASCII", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["title"] = "café"));
            yield return new TestCaseData("title of 81", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["title"] = new string('t', 81)));
            yield return new TestCaseData("unknown key in a check", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["extra"] = 1));
            yield return new TestCaseData("no object", (Action<Dictionary<string, object>>)(b => TestBundles.First(b).Remove("object")));
            yield return new TestCaseData("object kind cube", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["object"])["kind"] = "cube"));
            yield return new TestCaseData("box with an item", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["object"])["item"] = "kit"));
            yield return new TestCaseData("box without a size", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["object"]).Remove("size")));
            yield return new TestCaseData("size of two", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["object"])["size"] = new object[] { 1, 1 }));
            yield return new TestCaseData("size over 10", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["object"])["size"] = new object[] { 1, 11, 1 }));
            yield return new TestCaseData("size under 0.01", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["object"])["size"] = new object[] { 0.001, 1, 1 }));
            yield return new TestCaseData("size as text", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["object"])["size"] = new object[] { "1", 1, 1 }));
            yield return new TestCaseData("label with a capital", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["object"])["label"] = "Json"));
            yield return new TestCaseData("label of 33", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["object"])["label"] = new string('a', 33)));
            yield return new TestCaseData("kit without any item", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["object"] = new Dictionary<string, object> { ["kind"] = "kit", ["label"] = "k" }));
            yield return new TestCaseData("kit with a size", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["object"] = new Dictionary<string, object> { ["kind"] = "kit", ["item"] = "k", ["size"] = new object[] { 1, 1, 1 }, ["label"] = "k" }));
            yield return new TestCaseData("kit item with a slash", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["object"] = new Dictionary<string, object> { ["kind"] = "kit", ["item"] = "a/b", ["label"] = "k" }));
            yield return new TestCaseData("kit item with a leading space", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["object"] = new Dictionary<string, object> { ["kind"] = "kit", ["item"] = " a", ["label"] = "k" }));
            yield return new TestCaseData("17 notecards", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["notecards"] = Enumerable.Range(0, 17).Select(i => (object)new Dictionary<string, object> { ["name"] = "n" + i.ToString(CultureInfo.InvariantCulture), ["description"] = string.Empty, ["text"] = "x" }).ToList()));
            yield return new TestCaseData("notecard name with a slash", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["notecards"])[0])["name"] = "../x"));
            yield return new TestCaseData("notecard name of 64", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["notecards"])[0])["name"] = new string('n', 64)));
            yield return new TestCaseData("notecard name taken twice", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["notecards"])[1])["name"] = "cases-00"));
            yield return new TestCaseData("notecard description with a semicolon", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["notecards"])[0])["description"] = "a;b"));
            yield return new TestCaseData("notecard text over 63,000 bytes", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["notecards"])[0])["text"] = new string('x', 63_001)));
            yield return new TestCaseData("notecard text in bytes not characters", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["notecards"])[0])["text"] = new string('é', 31_501)));
            yield return new TestCaseData("notecard text with a NUL", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["notecards"])[0])["text"] = "a\0b"));
            yield return new TestCaseData("notecard text a number", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["notecards"])[0])["text"] = 5));
            yield return new TestCaseData("notecard with an extra key", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["notecards"])[0])["x"] = 1));
            yield return new TestCaseData("script text empty", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["script"])["text"] = string.Empty));
            yield return new TestCaseData("script text over 64,000 bytes", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["script"])["text"] = new string('x', 64_001)));
            yield return new TestCaseData("script name bad", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)TestBundles.First(b)["script"])["name"] = "a?b"));
            yield return new TestCaseData("no script and a run that puts one", (Action<Dictionary<string, object>>)(b => TestBundles.First(b).Remove("script")));
            yield return new TestCaseData("ready in lowercase", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["ready"] = "h|"));
            yield return new TestCaseData("ready without its bar", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["ready"] = "H"));
            yield return new TestCaseData("ready with a control character", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["ready"] = "H|\n"));
            yield return new TestCaseData("end empty", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["end"] = string.Empty));
            yield return new TestCaseData("end too long", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["end"] = "E|" + new string('a', 31)));
            yield return new TestCaseData("seconds 29", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["seconds"] = 29));
            yield return new TestCaseData("seconds 3601", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["seconds"] = 3601));
            yield return new TestCaseData("seconds a real", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["seconds"] = 60.5));
            yield return new TestCaseData("seconds text", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["seconds"] = "60"));
            yield return new TestCaseData("stall 9", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["stall_seconds"] = 9));
            yield return new TestCaseData("stall 601", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["stall_seconds"] = 601));
            yield return new TestCaseData("no runs", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["runs"] = new List<object>()));
            yield return new TestCaseData("five runs", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["runs"] = Enumerable.Range(0, 5).Select(i => (object)new Dictionary<string, object> { ["suffix"] = "-r" + i.ToString(CultureInfo.InvariantCulture) }).ToList()));
            yield return new TestCaseData("run suffix without a dash", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["runs"])[0])["suffix"] = "a"));
            yield return new TestCaseData("run suffix with a slash", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["runs"])[0])["suffix"] = "-a/b"));
            yield return new TestCaseData("run suffix of 18", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["runs"])[0])["suffix"] = "-" + new string('a', 17)));
            yield return new TestCaseData("two runs with one suffix", (Action<Dictionary<string, object>>)(b => ((List<object>)TestBundles.First(b)["runs"]).Add(new Dictionary<string, object> { ["suffix"] = string.Empty })));
            yield return new TestCaseData("run with an unknown key", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["runs"])[0])["x"] = 1));
            yield return new TestCaseData("run put_script text", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["runs"])[0])["put_script"] = "no"));
            yield return new TestCaseData("run ready bad", (Action<Dictionary<string, object>>)(b => ((Dictionary<string, object>)((List<object>)TestBundles.First(b)["runs"])[0])["ready"] = "x"));
            yield return new TestCaseData("plan B kit bad", (Action<Dictionary<string, object>>)(b => TestBundles.First(b)["plan_b_kit"] = "a/b"));
        }

        [TestCaseSource(nameof(Breaks))]
        public void One_rule_broken_refuses_the_whole_bundle_with_a_sentence_that_repeats_none_of_it(string what, Action<Dictionary<string, object>> mutate)
        {
            Dictionary<string, object> data = TestBundles.Bundle();
            mutate(data);
            CheckBundle b = Load(data, out string refusal);
            Assert.That(b, Is.Null, what);
            Assert.That(refusal, Does.Contain("not in the closed form"), what);
            Assert.That(refusal.Length, Is.LessThan(200), what);
        }

        [Test]
        public void A_refusal_names_the_slot_and_never_the_value()
        {
            Dictionary<string, object> data = TestBundles.Bundle();
            TestBundles.First(data)["title"] = "SECRET-VALUE-XYZ\n";
            Assert.That(Load(data, out string refusal), Is.Null);
            Assert.That(refusal, Does.Contain("checks[0].title"));
            Assert.That(refusal, Does.Not.Contain("SECRET"));
            data = TestBundles.Bundle();
            TestBundles.First(data)["SECRET-KEY-XYZ"] = 1;
            Assert.That(Load(data, out refusal), Is.Null);
            Assert.That(refusal, Does.Not.Contain("SECRET"), "the name of an unknown key is not repeated either");
        }

        [Test]
        public void Damaged_json_refuses()
        {
            foreach (string json in new[] { string.Empty, "[]", "null", "{", "{\"schema\":1}{", TestBundles.Json(TestBundles.Bundle()) + " x", "{\"schema\":1,\"schema\":1}", "{\"run\":\"" + TestBundles.Run + "\",\"run\":\"" + TestBundles.Run + "\"}" })
            {
                Assert.That(LoadJson(json, out string refusal), Is.Null, json);
                Assert.That(refusal, Is.Not.Null);
            }
        }

        [Test]
        public void A_duplicate_key_anywhere_refuses()
        {
            string json = TestBundles.Json(TestBundles.Bundle()).Replace("\"seconds\":900", "\"seconds\":900,\"seconds\":901", StringComparison.Ordinal);
            Assert.That(LoadJson(json, out string refusal), Is.Null);
            Assert.That(refusal, Does.Contain("not in the closed form"));
        }

        [Test]
        public void Nesting_deeper_than_sixteen_refuses()
        {
            string deep = string.Concat(Enumerable.Repeat("[", 40)) + string.Concat(Enumerable.Repeat("]", 40));
            Dictionary<string, object> data = TestBundles.Bundle();
            string json = TestBundles.Json(data).Replace("\"checks\":", "\"x\":" + deep + ",\"checks\":", StringComparison.Ordinal);
            Assert.That(LoadJson(json, out string refusal), Is.Null);
            Assert.That(refusal, Is.Not.Null);
        }

        [Test]
        public void A_lone_surrogate_in_a_text_refuses_and_does_not_throw()
        {
            string json = TestBundles.Json(TestBundles.Bundle()).Replace("st-echo", "\\ud800", StringComparison.Ordinal);
            Assert.That(LoadJson(json, out string refusal), Is.Null);
            Assert.That(refusal, Is.Not.Null);
        }

        [Test]
        public void The_bounds_themselves_are_allowed()
        {
            Dictionary<string, object> data = TestBundles.Bundle();
            Dictionary<string, object> c = TestBundles.First(data);
            c["id"] = "08a-" + new string('a', 40);
            c["title"] = new string('t', 80);
            c["seconds"] = 3600;
            c["stall_seconds"] = 10;
            c["end"] = "G|done";
            c["ready"] = "P|" + new string('a', 30);
            ((Dictionary<string, object>)c["object"])["size"] = new object[] { 0.01, 10, 10 };
            ((Dictionary<string, object>)c["object"])["label"] = new string('l', 32);
            ((Dictionary<string, object>)((List<object>)c["notecards"])[0])["text"] = new string('x', 63_000);
            ((Dictionary<string, object>)c["script"])["text"] = new string('x', 64_000);
            c["runs"] = Enumerable.Range(0, 4).Select(i => (object)new Dictionary<string, object> { ["suffix"] = i == 0 ? string.Empty : "-" + new string((char)('a' + i), 16) }).ToList();
            Assert.That(Load(data, out string refusal), Is.Not.Null, refusal);
        }

        [Test]
        public void A_kit_check_may_name_its_item_in_each_run_and_a_script_may_be_left_out_when_no_run_puts_one()
        {
            Dictionary<string, object> data = TestBundles.Bundle();
            Dictionary<string, object> c = TestBundles.First(data);
            c["object"] = new Dictionary<string, object> { ["kind"] = "kit", ["label"] = "setpos" };
            c.Remove("script");
            c["runs"] = new List<object>
            {
                new Dictionary<string, object> { ["suffix"] = "-a", ["item"] = "kit-a", ["put_script"] = false },
                new Dictionary<string, object> { ["suffix"] = "-b", ["item"] = "kit-b", ["put_script"] = false },
            };
            Assert.That(Load(data, out string refusal), Is.Not.Null, refusal);
        }

        [Test]
        public void The_newest_bundle_is_the_one_used_and_an_older_one_is_not_a_fallback()
        {
            string older = TestBundles.RunAt(TestBundles.Now.AddMinutes(-5));
            string newer = TestBundles.RunAt(TestBundles.Now.AddMinutes(-2), "ffffffff");
            Dictionary<string, object> a = TestBundles.Bundle();
            a["run"] = older;
            Dictionary<string, object> b = TestBundles.Bundle();
            b["run"] = newer;
            TestBundles.Write(_dir, TestBundles.Json(a), older);
            TestBundles.Write(_dir, TestBundles.Json(b), newer);
            Assert.That(CheckBundle.LoadNewest(_dir, TestBundles.Now, "halcyon", MaxAge, out string refusal).Run, Is.EqualTo(newer), refusal);
            // The newest is damaged: the older, good one is not taken in its place.
            TestBundles.Write(_dir, "{", newer, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.That(CheckBundle.LoadNewest(_dir, TestBundles.Now, "halcyon", MaxAge, out refusal), Is.Null);
            Assert.That(refusal, Is.Not.Null);
        }

        [Test]
        public void Files_that_are_not_bundles_are_ignored_and_a_directory_with_none_says_so()
        {
            File.WriteAllText(Path.Combine(_dir, "notes.bundle.json"), "x");
            File.WriteAllText(Path.Combine(_dir, "20261123T115900Z-0a1b2c3d.check.jsonl"), "x");
            Assert.That(CheckBundle.LoadNewest(_dir, TestBundles.Now, "halcyon", MaxAge, out string refusal), Is.Null);
            Assert.That(refusal, Does.Contain("No bundle"));
        }

        [Test]
        public void A_bundle_the_driver_already_ran_is_not_a_bundle_to_run_again()
        {
            TestBundles.Write(_dir, TestBundles.Json(TestBundles.Bundle()));
            File.WriteAllText(Path.Combine(_dir, TestBundles.Run + ".check.jsonl"), "x");
            Assert.That(CheckBundle.LoadNewest(_dir, TestBundles.Now, "halcyon", MaxAge, out string refusal), Is.Null);
            Assert.That(refusal, Does.Contain("already"));
        }
    }
}

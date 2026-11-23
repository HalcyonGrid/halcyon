using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Leap;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>The bundle the orchestrator writes is exactly what the driver's reader takes (brief 66 stage 3, decision 3), and a bundle outside what the reader takes is refused here.</summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class LslBundleWriterTests
    {
        private const string Run = "20261123T200000Z-abcd0123";
        private static readonly DateTime Created = new DateTime(2026, 11, 23, 20, 0, 0, DateTimeKind.Utc);

        private static LslCheckSpec Spec(Func<LslCheckSpec, LslCheckSpec> unused = null)
        {
            return new LslCheckSpec
            {
                Id = "08-lsl-json",
                Title = "LSL JSON",
                Kind = "harness",
                Suite = "suites/json.lsl",
                Cases = new[] { "x" },
                Notecards = new LslNotecardSpec[0],
                ObjectKind = "box",
                Size = new[] { 0.5, 0.5, 0.5 },
                Ready = "H|",
                End = "E|",
                Seconds = 900,
                StallSeconds = 60,
                Runs = new[] { new LslRunSpec { Suffix = string.Empty } },
                Register = "r",
                Manual = "none",
                Needs = "n",
            };
        }

        private static PreparedCheck Prepared(LslCheckSpec spec, params string[] cards)
        {
            return new PreparedCheck
            {
                Spec = spec,
                ScriptName = "harness",
                ScriptText = "default { }",
                Notecards = cards.Select((c, i) => new BundleNotecard { Name = "cases-" + i.ToString("00"), Description = string.Empty, Text = c }).ToList(),
            };
        }

        [Test]
        public void The_run_id_has_the_pattern_the_driver_reads_and_the_time_in_it()
        {
            string id = LslBundleWriter.RunId(Created, new byte[] { 0xab, 0xcd, 0x01, 0x23, 9, 9, 9, 9 });
            Assert.That(id, Is.EqualTo("20261123T200000Z-abcd0123"));
            Assert.That(CheckBundle.IsRunId(id), Is.True);
            Assert.That(Regex.IsMatch(id, "^[0-9]{8}T[0-9]{6}Z-[0-9a-f]{8}$"), Is.True);
        }

        [Test]
        public void A_box_check_is_written_in_the_shape_the_reader_takes_and_reads_back()
        {
            byte[] bytes = LslBundleWriter.Build(Run, "sl", Created, new[] { Prepared(Spec(), "#st\nst-001|echo|s:x\n", "j-001|llX\n") }, out string problem);
            Assert.That(problem, Is.Null);
            JsonObject o = (JsonObject)JsonNode.Parse(bytes);
            Assert.That(o.Select(p => p.Key), Is.EqualTo(new[] { "schema", "run", "grid", "created_utc", "checks" }));
            Assert.That((string)o["created_utc"], Is.EqualTo("2026-11-23T20:00:00Z"));
            JsonObject check = (JsonObject)o["checks"][0];
            Assert.That(check.Select(p => p.Key), Is.EqualTo(new[] { "id", "title", "object", "notecards", "script", "ready", "end", "seconds", "stall_seconds", "runs" }));
            Assert.That(((JsonObject)check["object"]).Select(p => p.Key), Is.EqualTo(new[] { "kind", "size", "label" }));
            Assert.That((string)check["object"]["label"], Is.EqualTo("08-lsl-json"));
            Assert.That(((JsonObject)check["runs"][0]).Select(p => p.Key), Is.EqualTo(new[] { "suffix" }), "defaults are not written");

            CheckBundle b = CheckBundle.Parse(bytes, Run);
            Assert.That(b.Grid, Is.EqualTo("sl"));
            Assert.That(b.Checks[0].Notecards.Select(n => n.Name), Is.EqualTo(new[] { "cases-00", "cases-01" }));
            Assert.That(b.Checks[0].Script.Name, Is.EqualTo("harness"));
        }

        [Test]
        public void A_kit_check_with_runs_of_its_own_writes_the_optional_keys_session_A_added()
        {
            LslCheckSpec spec = new LslCheckSpec
            {
                Id = "50-setpos-motion", Title = "t", Kind = "probe", Probe = "p", Cases = new string[0], Notecards = new LslNotecardSpec[0], ObjectKind = "box", Size = new[] { 0.5, 0.5, 0.5 }, Ready = "P|", End = "E|", Seconds = 300, StallSeconds = 60,
                PlanBKit = "plain-kit",
                Runs = new[] { new LslRunSpec { Suffix = "-a" }, new LslRunSpec { Suffix = "-child", Item = "setpos-pair", PutScript = false, Ready = string.Empty } },
                Register = "r", Manual = "m", Needs = "n",
            };
            byte[] bytes = LslBundleWriter.Build(Run, "sl-beta", Created, new[] { Prepared(spec) }, out string problem);
            Assert.That(problem, Is.Null);
            CheckBundle b = CheckBundle.Parse(bytes, Run);
            Assert.That(b.Grid, Is.EqualTo("sl-beta"));
            Assert.That(b.Checks[0].PlanBKit, Is.EqualTo("plain-kit"));
            BundleRun child = b.Checks[0].Runs[1];
            Assert.That(child.Item, Is.EqualTo("setpos-pair"));
            Assert.That(child.PutScript, Is.False);
            Assert.That(child.Ready, Is.EqualTo(string.Empty), "the empty ready line is written, not dropped");
            Assert.That(b.Checks[0].Runs[0].Ready, Is.Null);
            Assert.That(b.Checks[0].Runs[0].PutScript, Is.True);
        }

        [Test]
        public void A_kit_whose_runs_each_name_their_item_has_no_item_at_the_top()
        {
            LslCheckSpec spec = new LslCheckSpec
            {
                Id = "15-animesh", Title = "t", Kind = "harness", Suite = "s", Cases = new[] { "c" }, Notecards = new LslNotecardSpec[0], ObjectKind = "kit", Ready = "H|", End = "E|", Seconds = 600, StallSeconds = 60,
                Runs = new[] { new LslRunSpec { Suffix = "-animated", Item = "animesh-animated" }, new LslRunSpec { Suffix = "-plain", Item = "animesh-plain" } },
                Register = "r", Manual = "m", Needs = "n",
            };
            byte[] bytes = LslBundleWriter.Build(Run, "sl", Created, new[] { Prepared(spec) }, out string problem);
            Assert.That(problem, Is.Null);
            Assert.That(CheckBundle.Parse(bytes, Run).Checks[0].Object.Item, Is.Null);
        }

        [Test]
        public void Text_with_quotes_control_characters_and_non_ascii_survives_the_round_trip_exactly()
        {
            string tricky = "a \"quote\" and \\ backslash\ttab\nnewline é \U0001F600 </script>";
            byte[] bytes = LslBundleWriter.Build(Run, "sl", Created, new[] { Prepared(Spec(), tricky) }, out string problem);
            Assert.That(problem, Is.Null);
            Assert.That(CheckBundle.Parse(bytes, Run).Checks[0].Notecards[0].Text, Is.EqualTo(tricky));
            Assert.That(bytes.All(b => b < 0x80), Is.True, "plain ASCII on the wire");
        }

        [Test]
        public void A_bundle_over_4_MiB_or_outside_the_readers_form_is_refused_before_anything_is_written()
        {
            string big = new string('x', 60_000);
            PreparedCheck[] many = Enumerable.Range(0, 30).Select(i => Prepared(new LslCheckSpec
            {
                Id = "0" + (i % 10) + "-c" + i, Title = "t", Kind = "harness", Suite = "s", Cases = new[] { "c" }, Notecards = new LslNotecardSpec[0], ObjectKind = "box", Size = new[] { 0.5, 0.5, 0.5 }, Ready = "H|", End = "E|", Seconds = 100, StallSeconds = 60,
                Runs = new[] { new LslRunSpec() }, Register = "r" + i, Manual = "m", Needs = "n",
            }, big, big, big, big)).ToArray();
            Assert.That(LslBundleWriter.Build(Run, "sl", Created, many, out string problem), Is.Null);
            Assert.That(problem, Does.Contain("4 MiB"));

            LslCheckSpec bad = Spec();
            PreparedCheck wrongName = new PreparedCheck { Spec = bad, ScriptName = "bad/name", ScriptText = "x", Notecards = new BundleNotecard[0] };
            Assert.That(LslBundleWriter.Build(Run, "sl", Created, new[] { wrongName }, out problem), Is.Null);
            Assert.That(problem, Does.Contain("not in the form the driver reads"));
            Assert.That(LslBundleWriter.Build(Run, "Not A Label", Created, new[] { Prepared(Spec()) }, out problem), Is.Null);
        }
    }
}

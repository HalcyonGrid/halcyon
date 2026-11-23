using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Leap;
using Halcyon.WireCompare.Signature;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The driver log (brief 51 stage C): the one file the driver writes, in a closed schema, beside the capture in the owner's private directory, and the only thing the reducer reads of the driver's run. Step starts and ends,
    /// the markers it sent, the viewer's start-up states, the viewer's update records (relative, by the tracker) and the outcome: no whole message, no reply it did not ask for, no name, no id, no free text. The writer refuses
    /// a value outside the closed sets, the reader refuses a line outside the schema, and both are bounded.
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class DriverLogTests
    {
        private static long _clock;

        private static DriverLogWriter Writer(StringWriter text, bool attended = true)
        {
            _clock = 1_700_000_000_000_000L;
            return new DriverLogWriter(text, "walk-wall", "halcyon", "Firestorm-private 7.3.0.263231956", attended, () => _clock += 1000);
        }

        [Test]
        public void A_log_holds_a_header_steps_markers_states_records_and_an_outcome_one_to_a_line()
        {
            StringWriter text = new StringWriter(CultureInfo.InvariantCulture);
            using (DriverLogWriter w = Writer(text))
            {
                w.State("STATE_STARTED");
                w.StepStart(1, "mark");
                w.Mark("wall-approach");
                w.StepEnd(1, "mark", "ok");
                ViewerUpdateRecord r = new ViewerUpdateTracker().Next(ViewerUpdateTests.Event(ViewerUpdateTests.At(0), ViewerUpdateTests.At(0)));
                w.Viewer(1_700_000_000_500_000L, r);
                w.Outcome("complete", 1, 1, 0, 0);
            }

            string[] lines = text.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines.Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement.GetProperty("k").GetString()), Is.EqualTo(new[] { "dheader", "state", "step", "mark", "step", "vrec", "outcome" }));
            Assert.That(lines[0], Does.Contain("\"scenario\":\"walk-wall\"").And.Contain("\"mode\":\"attended\""));
            Assert.That(lines[2], Does.Contain("\"ev\":\"start\"").And.Contain("\"op\":\"mark\""));
            Assert.That(lines[4], Does.Contain("\"ev\":\"end\"").And.Contain("\"code\":\"ok\""));
            Assert.That(lines[5], Does.Contain("\"tus\":1700000000500000"));
            Assert.That(lines[6], Does.Contain("\"reason\":\"complete\"").And.Contain("\"complete\":true"));
        }

        [Test]
        public void The_reader_gives_back_the_records_the_marks_and_the_outcome()
        {
            StringWriter text = new StringWriter(CultureInfo.InvariantCulture);
            ViewerUpdateTracker tracker = new ViewerUpdateTracker();
            using (DriverLogWriter w = Writer(text, attended: false))
            {
                w.Mark("a-1");
                w.Viewer(1_700_000_000_100_000L, tracker.Next(ViewerUpdateTests.Event(ViewerUpdateTests.At(0), ViewerUpdateTests.At(0))));
                w.Viewer(1_700_000_000_120_000L, tracker.Next(ViewerUpdateTests.Event(ViewerUpdateTests.At(0.3), ViewerUpdateTests.At(0.28), packet: 5001)));
                w.Mark("a-2");
                w.Outcome("step-failed", 3, 2, 4, 1);
            }

            DriverLogData data = DriverLogReader.Read(new StringReader(text.ToString()));
            Assert.That(data.Refusal, Is.Null);
            Assert.That(data.Scenario, Is.EqualTo("walk-wall"));
            Assert.That(data.Attended, Is.False);
            Assert.That(data.Marks.Select(m => m.Name), Is.EqualTo(new[] { "a-1", "a-2" }));
            Assert.That(data.Marks[0].Micros, Is.GreaterThan(1_700_000_000_000_000L));
            Assert.That(data.Records.Select(r => r.Micros), Is.EqualTo(new[] { 1_700_000_000_100_000L, 1_700_000_000_120_000L }));
            Assert.That(data.Records[1].Record.Position[0], Is.EqualTo(0.3f).Within(1e-5));
            Assert.That(data.Records[0].Record.StartsOrigin, Is.True);
            Assert.That(data.Reason, Is.EqualTo("step-failed"));
            Assert.That(data.Complete, Is.False);
            Assert.That(data.DroppedMessages, Is.EqualTo(4));
        }

        [Test]
        public void A_log_with_no_outcome_is_an_interrupted_run()
        {
            StringWriter text = new StringWriter(CultureInfo.InvariantCulture);
            using (DriverLogWriter w = Writer(text))
                w.Mark("a-1");
            DriverLogData data = DriverLogReader.Read(new StringReader(text.ToString()));
            Assert.That(data.Reason, Is.Null);
            Assert.That(data.HasOutcome, Is.False);
        }

        [Test]
        public void The_writer_refuses_what_is_outside_the_closed_sets_and_never_names_the_value()
        {
            StringWriter text = new StringWriter(CultureInfo.InvariantCulture);
            using DriverLogWriter w = Writer(text);
            foreach (Action bad in new Action[]
            {
                () => w.Mark("Canary Resident"),
                () => w.Mark(new string('a', 33)),
                () => w.StepStart(1, "teleport"),
                () => w.StepEnd(1, "mark", "Canary Resident"),
                () => w.State("Canary Resident"),
                () => w.Outcome("whatever", 1, 1, 0, 0),
                () => w.StepStart(-1, "mark"),
                () => w.Viewer(1, new ViewerUpdateRecord { Position = new[] { 1f, 2f, 3f }, TimeDilation = 1 }),
            })
            {
                InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => bad());
                Assert.That(e.Message, Does.Not.Contain("Canary").And.Not.Contain("teleport"));
            }

            Assert.That(text.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries), Has.Length.EqualTo(1), "only the header was written");
        }

        [Test]
        public void A_header_label_outside_its_alphabet_stops_the_writer_before_anything_is_written()
        {
            StringWriter text = new StringWriter();
            Assert.Throws<InvalidOperationException>(() => new DriverLogWriter(text, "Walk Wall", "halcyon", "viewer", true, () => 0));
            Assert.Throws<InvalidOperationException>(() => new DriverLogWriter(text, "walk-wall", "sl", "viewer\nname", true, () => 0));
            Assert.That(text.ToString(), Is.Empty);
        }

        [Test]
        public void The_reader_refuses_a_log_that_is_not_the_schema_and_counts_what_it_skips()
        {
            string header = "{\"k\":\"dheader\",\"schema\":1,\"tool\":\"halcyon-wire\",\"scenario\":\"s\",\"grid\":\"g\",\"viewer\":\"v\",\"mode\":\"attended\"}\n";
            Assert.That(DriverLogReader.Read(new StringReader("{\"k\":\"mark\",\"tus\":1,\"name\":\"a\"}\n")).Refusal, Is.Not.Null, "no header");
            Assert.That(DriverLogReader.Read(new StringReader(header.Replace("\"schema\":1", "\"schema\":2"))).Refusal, Does.Contain("schema"));
            Assert.That(DriverLogReader.Read(new StringReader("not json\n")).Refusal, Is.Not.Null);
            DriverLogData data = DriverLogReader.Read(new StringReader(header
                + "{\"k\":\"mark\",\"tus\":1,\"name\":\"Canary Resident\"}\n"
                + "{\"k\":\"step\",\"tus\":1,\"n\":1,\"op\":\"teleport\",\"ev\":\"start\"}\n"
                + "{\"k\":\"vrec\",\"tus\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":false,\"dil\":1,\"pos\":[1e30,0,0],\"pred\":[0,0,0],\"corr\":0}\n"
                + "{\"k\":\"unknown\",\"x\":1}\n"
                + "{\"k\":\"mark\",\"tus\":2,\"name\":\"fine\"}\n"));
            Assert.That(data.Refusal, Is.Null);
            Assert.That(data.Rejected, Is.EqualTo(3), "a mark with a name outside the alphabet, a step outside the vocabulary and a record outside the closed shape");
            Assert.That(data.UnknownKinds, Is.EqualTo(1));
            Assert.That(data.Marks.Select(m => m.Name), Is.EqualTo(new[] { "fine" }));
        }

        [Test]
        public void The_reader_is_bounded_by_the_length_of_a_line_and_the_number_of_records()
        {
            string header = "{\"k\":\"dheader\",\"schema\":1,\"tool\":\"halcyon-wire\",\"scenario\":\"s\",\"grid\":\"g\",\"viewer\":\"v\",\"mode\":\"attended\"}\n";
            DriverLogData longLine = DriverLogReader.Read(new StringReader(header + "{\"k\":\"mark\",\"tus\":1,\"name\":\"" + new string('a', 10_000) + "\"}\n"));
            Assert.That(longLine.Refusal, Does.Contain("longer"));
            string record = "{\"k\":\"vrec\",\"tus\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":true,\"dil\":1}\n";
            System.Text.StringBuilder many = new System.Text.StringBuilder(header);
            for (int i = 0; i < DriverLogReader.MaxRecords + 5; i++)
                many.Append(record);
            DriverLogData tooMany = DriverLogReader.Read(new StringReader(many.ToString()));
            Assert.That(tooMany.Refusal, Does.Contain("more than"));
        }

        [Test]
        public void The_file_is_created_private_and_never_replaces_another_and_follows_no_link()
        {
            string directory = Path.Combine(Path.GetTempPath(), "wire-dlog-" + Path.GetRandomFileName());
            Directory.CreateDirectory(directory);
            try
            {
                string path = Path.Combine(directory, "a.driver.jsonl");
                using (FileStream f = DriverLogWriter.CreatePrivate(path))
                    f.WriteByte((byte)'x');
                if (!OperatingSystem.IsWindows())
                    Assert.That(File.GetUnixFileMode(path), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
                Assert.Throws<IOException>(() => DriverLogWriter.CreatePrivate(path).Dispose(), "an existing file is never opened");
                string target = Path.Combine(directory, "target");
                File.WriteAllText(target, "precious");
                string link = Path.Combine(directory, "link.driver.jsonl");
                File.CreateSymbolicLink(link, target);
                Assert.Throws<IOException>(() => DriverLogWriter.CreatePrivate(link).Dispose());
                Assert.That(File.ReadAllText(target), Is.EqualTo("precious"));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The viewer's update records merged into a signature (brief 51 stage C): the driver's records carry the wall clock; the reducer relates it to the capture (both are the owner's one machine's clock, the capture's
    /// first packet is the origin), writes <c>t</c> relative to it and never the wall clock, keeps the time order, and says how many records it could not place.
    /// </summary>
    [TestFixture]
    public class ReducerViewerMergeTests
    {
        private const long Base = 1_700_000_000_000_000L;
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        private static SessionBuilder Session3()
        {
            // Packets at T = 0, 1000 and 2000 microseconds.
            return new SessionBuilder()
                .At(0).Out(Msg.UseCircuitCode(0xC0DE1234, Session, Agent), reliable: true)
                .At(1000).Out(Msg.AgentUpdate(Agent, Session))
                .At(2000).Out(Msg.AgentUpdate(Agent, Session));
        }

        private static TimedViewerRecord Record(long microsAfterBase, int pid = 0)
        {
            return new TimedViewerRecord(Base + microsAfterBase, new ViewerUpdateRecord { PacketId = pid, StartsOrigin = true, Velocity = new[] { 1f, 0, 0 }, Acceleration = new[] { 0f, 0, 0 }, Rotation = new[] { 0f, 0, 0, 1 }, TimeDilation = 1 });
        }

        private static SignatureFile Reduce(SessionBuilder s, IEnumerable<TimedViewerRecord> records, ViewerMergeInfo info = null, Action<ReduceOptionsBuilder> configure = null, IEnumerable<DriverMark> marks = null, string incomplete = null)
        {
            ReduceOptionsBuilder b = new ReduceOptionsBuilder();
            configure?.Invoke(b);
            ReduceOptions o = b.Build();
            return Reducer.Reduce(new MemoryStream(s.ToPcapng()), new ReduceOptions
            {
                Scenario = o.Scenario, Grid = o.Grid, Run = o.Run, Port = o.Port, HalcyonCommit = o.HalcyonCommit, Viewer = o.Viewer, TimeResolutionMs = o.TimeResolutionMs,
                ViewerRecords = records.ToList(), DriverMarks = (marks ?? Array.Empty<DriverMark>()).ToList(), Merge = info, Incomplete = incomplete,
            });
        }

        [Test]
        public void A_record_is_placed_between_the_packets_by_its_time_from_the_first_packet()
        {
            SignatureFile f = Reduce(Session3(), new[] { Record(1500), Record(2500), Record(500) });
            Assert.That(f.Records.Select(r => r.GetType().Name), Is.EqualTo(new[]
            {
                nameof(PacketRecord), nameof(ViewerUpdateRecord), nameof(PacketRecord), nameof(ViewerUpdateRecord), nameof(PacketRecord), nameof(ViewerUpdateRecord),
            }));
            Assert.That(f.Records.Select(r => r.T), Is.EqualTo(new long[] { 0, 500, 1000, 1500, 2000, 2500 }), "in time order, whatever order they were given");
        }

        [Test]
        public void The_wall_clock_is_never_written()
        {
            string text = SignatureWriter.ToText(Reduce(Session3(), new[] { Record(1500), Record(2500) }));
            Assert.That(text, Does.Not.Contain("17000"), "neither the capture's start nor a record's own time");
            Assert.That(text, Does.Contain("\"k\":\"vrec\",\"t\":1500,"));
        }

        [Test]
        public void A_record_a_little_before_or_after_the_capture_is_kept_and_one_far_outside_is_dropped_and_counted()
        {
            ViewerMergeInfo info = new ViewerMergeInfo();
            SignatureFile f = Reduce(Session3(), new[] { Record(-3_000_000), Record(2_000 + 4_000_000), Record(-9_000_000), Record(2_000 + 6_000_000), Record(1500) }, info);
            ViewerUpdateRecord[] v = f.Records.OfType<ViewerUpdateRecord>().ToArray();
            Assert.That(v.Select(r => r.T), Is.EqualTo(new long[] { 0, 1500, 4_002_000 }), "one 3 s before the capture is placed at its start; one 4 s after the last packet is kept");
            Assert.That(info.Merged, Is.EqualTo(3));
            Assert.That(info.Dropped, Is.EqualTo(2));
        }

        [Test]
        public void With_no_packets_there_is_no_origin_and_every_record_is_dropped()
        {
            ViewerMergeInfo info = new ViewerMergeInfo();
            SignatureFile f = Reduce(new SessionBuilder(), new[] { Record(0), Record(1000) }, info);
            Assert.That(f.Records, Is.Empty);
            Assert.That(info.Dropped, Is.EqualTo(2));
        }

        [Test]
        public void The_time_resolution_applies_to_the_viewer_records_as_to_the_packets()
        {
            SessionBuilder s = new SessionBuilder().At(0).Out(Msg.AgentUpdate(Agent, Session)).At(95_000).Out(Msg.AgentUpdate(Agent, Session));
            SignatureFile f = Reduce(s, new[] { Record(37_123), Record(61_999) }, configure: b => b.TimeResolutionMs = 10);
            Assert.That(f.Records.OfType<ViewerUpdateRecord>().Select(r => r.T), Is.EqualTo(new long[] { 30_000, 60_000 }));
        }

        [Test]
        public void A_marker_the_driver_sent_and_the_capture_saw_gives_the_lag_between_them()
        {
            SessionBuilder s = Session3().At(3000).Out(Msg.Chat(Agent, Session, "mark walk-start", 7041)).At(9000).Out(Msg.Chat(Agent, Session, "mark walk-end", 7041)).At(9500).Out(Msg.Chat(Agent, Session, "mark lonely", 7041));
            ViewerMergeInfo info = new ViewerMergeInfo();
            Reduce(s, new[] { Record(1000) }, info, marks: new[] { new DriverMark("walk-start", Base + 2400), new DriverMark("walk-end", Base + 8000) });
            Assert.That(info.MarkersMatched, Is.EqualTo(2));
            Assert.That(info.MarkersUnmatched, Is.EqualTo(1), "a marker in the capture that the driver did not send (typed by hand, or sent by another run)");
            Assert.That(info.MaxMarkerLagMs, Is.EqualTo(1.0).Within(1e-9), "the larger of 0.6 ms and 1.0 ms");
        }

        [Test]
        public void An_incomplete_run_is_said_in_the_header()
        {
            SignatureFile f = Reduce(Session3(), Array.Empty<TimedViewerRecord>(), incomplete: "stopped");
            Assert.That(f.Header.Incomplete, Is.EqualTo("stopped"));
            Assert.That(SignatureWriter.ToText(f), Does.Contain("\"incomplete\":\"stopped\""));
            Assert.That(Reduce(Session3(), Array.Empty<TimedViewerRecord>()).Header.Incomplete, Is.Null);
        }

        [Test]
        public void The_streaming_path_writes_the_same_lines_as_the_in_memory_one()
        {
            SessionBuilder s = Session3();
            List<TimedViewerRecord> records = new List<TimedViewerRecord> { Record(500), Record(1500), Record(2500) };
            ReduceOptions options = new ReduceOptions { Scenario = "walk-wall", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234", ViewerRecords = records, Incomplete = "timeout" };
            string memory = SignatureWriter.ToText(Reducer.Reduce(new MemoryStream(s.ToPcapng()), options));
            StringWriter w = new StringWriter();
            (SignatureHeader header, int count) = Reducer.ReduceTo(new MemoryStream(s.ToPcapng()), options, w);
            Assert.That(w.ToString(), Is.EqualTo(memory));
            Assert.That(count, Is.EqualTo(6));
            Assert.That(header.Incomplete, Is.EqualTo("timeout"));
        }
    }
}

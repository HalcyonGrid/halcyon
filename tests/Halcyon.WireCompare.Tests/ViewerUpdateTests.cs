using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.WireCompare.Signature;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The second record kind of a signature (brief 51 stage C): what the viewer did with each update of the owner's own avatar. The tracker turns the patch's absolute events into records whose positions are relative per
    /// stay; the writer and the reader keep to a closed shape. None of it may hold an absolute position or an absolute time.
    /// </summary>
    [TestFixture]
    public class ViewerUpdateTests
    {
        // Absolute places and times the viewer would report: they must never reach a line.
        private static readonly double[] Home = { 201.375, 64.8125, 33.5 };
        private const double WallClock = 1_700_000_123_456_789d;

        internal static ViewerEvent Event(double[] position, double[] predicted, long packet = 5000, long regionSeq = 0, bool full = false, bool stale = false, double? correction = null, double time = WallClock)
        {
            double distance = Math.Sqrt(Math.Pow(position[0] - predicted[0], 2) + Math.Pow(position[1] - predicted[1], 2) + Math.Pow(position[2] - predicted[2], 2));
            return new ViewerEvent
            {
                TimeMicros = time,
                PacketId = packet,
                RegionSeq = regionSeq,
                Full = full,
                Stale = stale,
                Position = position,
                Velocity = new[] { 3.0, 0, 0 },
                Acceleration = new[] { 0.0, 0, 0 },
                Rotation = new[] { 0.0, 0, 0, 1 },
                Predicted = predicted,
                Correction = correction ?? distance,
                TimeDilation = 1.0,
            };
        }

        internal static double[] At(double dx, double dy = 0, double dz = 0)
        {
            return new[] { Home[0] + dx, Home[1] + dy, Home[2] + dz };
        }

        private static string Line(ViewerUpdateRecord r)
        {
            StringWriter w = new StringWriter(CultureInfo.InvariantCulture);
            SignatureWriter.WriteRecord(r, 1, w);
            return w.ToString();
        }

        [Test]
        public void The_first_update_of_a_stay_is_the_origin_and_carries_no_position()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            ViewerUpdateRecord first = t.Next(Event(At(0), At(-0.01)));
            Assert.That(first.StartsOrigin, Is.True);
            Assert.That(first.Position, Is.Null);
            Assert.That(first.Predicted, Is.Null);
            Assert.That(first.Correction, Is.Null);
            Assert.That(first.Velocity, Is.EqualTo(new[] { 3f, 0, 0 }));
        }

        [Test]
        public void Later_positions_are_relative_to_the_origin_of_the_stay_and_so_is_the_prediction()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            t.Next(Event(At(0), At(-0.01)));
            ViewerUpdateRecord second = t.Next(Event(At(0.5, 0.25, 0.0), At(0.4, 0.25, 0.0), packet: 5001));
            Assert.That(second.StartsOrigin, Is.False);
            Assert.That(second.Position, Is.EqualTo(new[] { 0.5f, 0.25f, 0f }).Within(1e-5));
            Assert.That(second.Predicted, Is.EqualTo(new[] { 0.4f, 0.25f, 0f }).Within(1e-5));
            Assert.That(second.Correction.Value, Is.EqualTo(0.1).Within(1e-9));
        }

        [Test]
        public void No_absolute_position_and_no_absolute_time_reaches_a_written_line()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            StringBuilder all = new StringBuilder();
            for (int i = 0; i < 20; i++)
            {
                ViewerUpdateRecord r = t.Next(Event(At(0.1 * i, 0.02 * i, 0.01 * i), At(0.1 * i - 0.02, 0.02 * i, 0.01 * i), packet: 5000 + i, time: WallClock + i * 20_000));
                r.T = i * 20_000;
                all.Append(Line(r));
            }

            string text = all.ToString();
            foreach (double home in Home)
            {
                List<string> forms = new List<string> { home.ToString("R", CultureInfo.InvariantCulture) };
                for (int decimals = 1; decimals <= 4; decimals++)
                    forms.Add(home.ToString("F" + decimals, CultureInfo.InvariantCulture));
                foreach (string form in forms)
                    Assert.That(System.Text.RegularExpressions.Regex.IsMatch(text, "(?<![0-9.])" + System.Text.RegularExpressions.Regex.Escape(form)), Is.False, "the absolute value " + form);
            }

            Assert.That(text, Does.Not.Contain("1700000123"), "the wall clock");
            Assert.That(text, Does.Not.Contain("5000\""), "the absolute packet number");
        }

        [Test]
        public void Packet_numbers_are_relative_to_the_first_of_the_same_circuit_count()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            Assert.That(t.Next(Event(At(0), At(0), packet: 90_000)).PacketId, Is.Zero);
            Assert.That(t.Next(Event(At(1), At(1), packet: 90_007)).PacketId, Is.EqualTo(7));
            Assert.That(t.Next(Event(At(2), At(2), packet: 12, regionSeq: 1)).PacketId, Is.Zero, "a new circuit starts its numbers again");
            Assert.That(t.Next(Event(At(3), At(3), packet: 15, regionSeq: 1)).PacketId, Is.EqualTo(3));
        }

        [Test]
        public void A_change_of_region_count_begins_a_new_stay_because_the_frame_changed()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            t.Next(Event(At(0), At(0)));
            t.Next(Event(At(1), At(1), packet: 5001));
            ViewerUpdateRecord crossing = t.Next(Event(new[] { 2.0, 130.0, 22.0 }, new[] { 258.0, 130.0, 22.0 }, packet: 3, regionSeq: 1));
            Assert.That(crossing.StartsOrigin, Is.True, "the prediction is in the old region's frame: its distance is not a correction");
            Assert.That(crossing.Position, Is.Null);
            Assert.That(crossing.Correction, Is.Null);
            ViewerUpdateRecord next = t.Next(Event(new[] { 3.0, 130.0, 22.0 }, new[] { 2.9, 130.0, 22.0 }, packet: 4, regionSeq: 1));
            Assert.That(next.Position, Is.EqualTo(new[] { 1f, 0f, 0f }).Within(1e-5), "relative to the first update on the new circuit");
        }

        [Test]
        public void A_jump_beyond_the_snap_distance_is_a_snap_without_numbers_and_the_next_update_begins_a_stay()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            t.Next(Event(At(0), At(0)));
            ViewerUpdateRecord snap = t.Next(Event(At(180), At(0), packet: 5001));
            Assert.That(snap.Snap, Is.True);
            Assert.That(snap.Position, Is.Null);
            Assert.That(snap.Predicted, Is.Null);
            Assert.That(snap.Correction, Is.Null, "the length of a jump is where the owner went");
            ViewerUpdateRecord after = t.Next(Event(At(181), At(180.9), packet: 5002));
            Assert.That(after.StartsOrigin, Is.True);
            Assert.That(Line(snap), Does.Not.Contain("180").And.Not.Contain("181"));
        }

        [Test]
        public void A_correction_just_inside_the_snap_distance_is_a_correction()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            t.Next(Event(At(0), At(0)));
            ViewerUpdateRecord r = t.Next(Event(At(4.9), At(0), packet: 5001));
            Assert.That(r.Snap, Is.False);
            Assert.That(r.Correction.Value, Is.EqualTo(4.9).Within(1e-9));
        }

        [Test]
        public void A_stale_update_carries_no_numbers_and_never_begins_a_stay()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            ViewerUpdateRecord stale = t.Next(Event(At(40), At(0), stale: true));
            Assert.That(stale.Stale, Is.True);
            Assert.That(stale.Position, Is.Null);
            Assert.That(stale.Velocity, Is.Null);
            Assert.That(stale.StartsOrigin, Is.False);
            ViewerUpdateRecord first = t.Next(Event(At(0), At(0), packet: 5001));
            Assert.That(first.StartsOrigin, Is.True, "the origin is the first update the viewer applied");
            Assert.That(Line(stale), Does.Not.Contain("\"pos\"").And.Not.Contain("\"vel\""));
        }

        [Test]
        public void An_event_that_is_not_the_contracts_shape_is_dropped_and_counted()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            ViewerEvent bad = Event(At(0), At(0));
            bad.Position = new[] { double.NaN, 0, 0 };
            Assert.That(t.Next(bad), Is.Null);
            bad = Event(At(0), At(0));
            bad.Position = new[] { 1.0, 2.0 };
            Assert.That(t.Next(bad), Is.Null);
            bad = Event(At(0), At(0));
            bad.RegionSeq = -1;
            Assert.That(t.Next(bad), Is.Null);
            bad = Event(At(0), At(0));
            bad.RegionSeq = ViewerUpdateRecord.MaxRegionSeq + 1;
            Assert.That(t.Next(bad), Is.Null);
            bad = Event(At(0), At(0));
            bad.Velocity = new[] { 1e9, 0, 0 };
            Assert.That(t.Next(bad), Is.Null);
            bad = Event(At(0), At(0));
            bad.Rotation = null;
            Assert.That(t.Next(bad), Is.Null);
            bad = Event(At(0), At(0));
            bad.TimeDilation = double.PositiveInfinity;
            Assert.That(t.Next(bad), Is.Null);
            Assert.That(t.Dropped, Is.EqualTo(7));
            Assert.That(t.Next(Event(At(0), At(0))).StartsOrigin, Is.True, "a dropped event changed nothing");
        }

        // ---- A frame change inside the old snap distance (F5): a seat, a local teleport ----

        [Test]
        public void An_avatar_that_sits_near_the_region_corner_is_a_snap_and_the_stays_origin_and_distance_are_not_written()
        {
            // The reviewer's numbers: the avatar stood at (20, 20, 25); the seat's frame puts its position at (0.2, 0, 0.4) in the parent's frame, and the viewer's prediction is still in the old frame: a "correction" of 37.4 m.
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            t.Next(Event(new[] { 20.0, 20.0, 25.0 }, new[] { 20.0, 20.0, 25.0 }));
            ViewerUpdateRecord seated = t.Next(Event(new[] { 0.2, 0.0, 0.4 }, new[] { 20.0, 20.0, 25.0 }, packet: 5001));
            Assert.That(seated.Snap, Is.True);
            Assert.That(seated.Position, Is.Null);
            Assert.That(seated.Predicted, Is.Null);
            Assert.That(seated.Correction, Is.Null);
            string line = Line(seated);
            Assert.That(line, Does.Not.Contain("-19.8").And.Not.Contain("37.4").And.Not.Contain("\"pos\"").And.Not.Contain("\"corr\""));
            ViewerUpdateRecord after = t.Next(Event(new[] { 0.3, 0.0, 0.4 }, new[] { 0.2, 0.0, 0.4 }, packet: 5002));
            Assert.That(after.StartsOrigin, Is.True, "the seat's frame is a new stay");
            Assert.That(t.Next(Event(new[] { 0.35, 0.0, 0.4 }, new[] { 0.3, 0.0, 0.4 }, packet: 5003)).Position, Is.EqualTo(new[] { 0.05f, 0f, 0f }).Within(1e-5));
        }

        [Test]
        public void A_local_teleport_and_any_jump_beyond_the_bound_is_a_snap_even_when_the_viewer_predicted_it()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            t.Next(Event(At(0), At(0)));
            ViewerUpdateRecord moved = t.Next(Event(At(30, 12, 0), At(30, 12, 0), packet: 5001));
            Assert.That(moved.Snap, Is.True, "a 32 m move with no correction at all is a frame change or a teleport");
            Assert.That(Line(moved), Does.Not.Contain("\"pos\"").And.Not.Contain("\"pred\"").And.Not.Contain("\"corr\""));
        }

        [Test]
        public void A_correction_beyond_the_bound_is_never_written_as_a_number_and_a_walk_still_is()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            t.Next(Event(At(0), At(0)));
            Assert.That(t.Next(Event(At(1), At(0.2), packet: 5001)).Position, Is.Not.Null, "a walk's step and a correction of under a metre");
            Assert.That(t.Next(Event(At(2.5), At(1.1), packet: 5002)).Position, Is.Not.Null);
            ViewerUpdateRecord big = t.Next(Event(At(3), At(9), packet: 5003));
            Assert.That(big.Snap, Is.True, "a correction of 6 m is larger than any avatar's walk");
            Assert.That(big.Correction, Is.Null);
            Assert.That(ViewerUpdateRecord.SnapMetres, Is.LessThanOrEqualTo(5));
        }

        // ---- Numbers a hostile or buggy viewer sends (F6) ----

        [Test]
        public void Events_with_numbers_no_avatar_has_are_dropped_and_none_can_reach_the_writers_limit()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            ViewerEvent dilated = Event(At(0), At(0));
            dilated.TimeDilation = 1e9;
            Assert.That(t.Next(dilated), Is.Null, "a time dilation is 0 to 1 (a little more with a clock fault)");
            ViewerEvent negative = Event(At(0), At(0));
            negative.TimeDilation = -0.5;
            Assert.That(t.Next(negative), Is.Null);
            foreach (double far in new[] { 900_000.0, -900_000.0 })
            {
                ViewerEvent e = Event(new[] { far, 0.0, 0.0 }, new[] { far, 0.0, 0.0 });
                Assert.That(t.Next(e), Is.Null, "a position of " + far.ToString(CultureInfo.InvariantCulture));
            }

            ViewerEvent id = Event(At(0), At(0), packet: -5);
            Assert.That(t.Next(id), Is.Null, "a packet number is not negative");
            ViewerEvent fast = Event(At(0), At(0));
            fast.Velocity = new[] { 50_000.0, 0, 0 };
            Assert.That(t.Next(fast), Is.Null);
            ViewerEvent correction = Event(At(0), At(0), correction: 900_000);
            Assert.That(t.Next(correction), Is.Null);
            Assert.That(t.Dropped, Is.EqualTo(7));
            // Whatever the tracker lets through can be written: a position at the largest the bound allows, then at its opposite.
            ViewerUpdateTracker u = new ViewerUpdateTracker();
            ViewerUpdateRecord a = u.Next(Event(new[] { 20_000.0, 20_000.0, 20_000.0 }, new[] { 20_000.0, 20_000.0, 20_000.0 }));
            ViewerUpdateRecord b = u.Next(Event(new[] { -20_000.0, -20_000.0, -20_000.0 }, new[] { -20_000.0, -20_000.0, -20_000.0 }, packet: 5001));
            Assert.That(Line(a) + Line(b), Is.Not.Empty);
        }

        [Test]
        public void The_writer_and_the_reader_round_trip_every_shape_of_record()
        {
            ViewerUpdateTracker t = new ViewerUpdateTracker();
            List<ViewerUpdateRecord> records = new List<ViewerUpdateRecord>
            {
                t.Next(Event(At(0), At(0))),
                t.Next(Event(At(0.5, 0.1), At(0.45, 0.1), packet: 5001, full: true)),
                t.Next(Event(At(1), At(1), packet: 5002, stale: true)),
                t.Next(Event(At(90), At(0), packet: 5003)),
                t.Next(Event(At(91), At(91), packet: 5004)),
            };
            for (int i = 0; i < records.Count; i++)
                records[i].T = i * 1000 + 17;

            StringBuilder text = new StringBuilder();
            StringWriter w = new StringWriter(text, CultureInfo.InvariantCulture);
            SignatureWriter.WriteHeader(new SignatureHeader { Date = "unknown", Scenario = "s", Grid = "g", Run = 1, Tool = "halcyon-wire", Packets = 0 }, w);
            int n = 0;
            foreach (ViewerUpdateRecord r in records)
                SignatureWriter.WriteRecord(r, ++n, w);

            SignatureFile read = SignatureReader.Read(new StringReader(text.ToString()));
            ViewerUpdateRecord[] back = read.Records.OfType<ViewerUpdateRecord>().ToArray();
            Assert.That(back, Has.Length.EqualTo(5));
            for (int i = 0; i < 5; i++)
            {
                Assert.That(back[i].T, Is.EqualTo(records[i].T));
                Assert.That(back[i].RegionSeq, Is.EqualTo(records[i].RegionSeq));
                Assert.That(back[i].PacketId, Is.EqualTo(records[i].PacketId));
                Assert.That(back[i].Full, Is.EqualTo(records[i].Full));
                Assert.That(back[i].Stale, Is.EqualTo(records[i].Stale));
                Assert.That(back[i].StartsOrigin, Is.EqualTo(records[i].StartsOrigin));
                Assert.That(back[i].Snap, Is.EqualTo(records[i].Snap));
                Assert.That(back[i].Position, Is.EqualTo(records[i].Position));
                Assert.That(back[i].Predicted, Is.EqualTo(records[i].Predicted));
                Assert.That(back[i].Correction, Is.EqualTo(records[i].Correction));
                Assert.That(back[i].Velocity, Is.EqualTo(records[i].Velocity));
                Assert.That(back[i].Rotation, Is.EqualTo(records[i].Rotation));
            }
        }

        [Test]
        public void The_header_carries_the_schema_that_has_this_record_and_the_reader_refuses_the_one_before()
        {
            Assert.That(SignatureHeader.CurrentSchema, Is.EqualTo(4));
            string text = "{\"k\":\"header\",\"schema\":3,\"scenario\":\"s\",\"grid\":\"g\",\"run\":1,\"tool\":\"halcyon-wire\"}\n{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":false,\"org\":true,\"dil\":1}\n";
            SignatureFile read = SignatureReader.Read(new StringReader(text));
            Assert.That(read.UnsupportedSchema, Is.EqualTo(3));
            Assert.That(read.Records, Is.Empty, "a file of another schema is not half read");
        }

        [Test]
        public void The_writer_refuses_a_record_outside_the_closed_shape_and_names_no_value()
        {
            ViewerUpdateRecord good = new ViewerUpdateTracker().Next(Event(At(0), At(0)));
            good.T = 1;
            foreach (Action<ViewerUpdateRecord> spoil in new Action<ViewerUpdateRecord>[]
            {
                r => r.Position = new[] { 7.5f, 0, 0 },
                r => r.Velocity = new[] { float.NaN, 0, 0 },
                r => r.Velocity = new[] { 1f, 2f },
                r => r.RegionSeq = -1,
                r => r.TimeDilation = double.NaN,
                r => { r.Stale = true; },
            })
            {
                ViewerUpdateRecord spoiled = new ViewerUpdateRecord { T = 1, StartsOrigin = true, Velocity = good.Velocity, Acceleration = good.Acceleration, Rotation = good.Rotation, TimeDilation = 1 };
                spoil(spoiled);
                InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => SignatureWriter.WriteRecord(spoiled, 9, new StringWriter()));
                Assert.That(e.Message, Does.Contain("record 9").And.Not.Contain("7.5"));
            }
        }

        [Test]
        public void The_reader_refuses_a_line_outside_the_closed_shape_whole()
        {
            string header = "{\"k\":\"header\",\"schema\":4,\"scenario\":\"s\",\"grid\":\"g\",\"run\":1,\"tool\":\"halcyon-wire\"}\n";
            string[] bad =
            {
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"Canary Resident\",\"stale\":false,\"dil\":1}",
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":\"yes\",\"dil\":1}",
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":false,\"dil\":1,\"pos\":[1,2,3]}",
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":false,\"dil\":1,\"pos\":[1,2],\"pred\":[1,2,3],\"corr\":0}",
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":-4,\"pid\":0,\"kind\":\"terse\",\"stale\":false,\"dil\":1}",
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":false}",
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":false,\"dil\":1,\"vel\":[1e30,0,0]}",
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":true,\"dil\":1,\"vel\":[1,0,0]}",
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":false,\"dil\":1,\"extra\":\"Canary Resident\"}",
                "{\"k\":\"vrec\",\"t\":1,\"rseq\":0,\"pid\":0,\"kind\":\"terse\",\"stale\":false,\"dil\":1,\"name\":1}",
            };
            foreach (string line in bad)
            {
                int accepted = 0;
                ReadSummary summary = SignatureReader.Stream(new StringReader(header + line + "\n"), _ => { }, _ => accepted++);
                Assert.That(accepted, Is.Zero, line);
                Assert.That(summary.Rejected, Is.EqualTo(1), line);
            }
        }

        [Test]
        public void An_incomplete_run_says_why_in_its_header_and_the_code_is_in_the_closed_set()
        {
            SignatureHeader h = new SignatureHeader { Date = "unknown", Scenario = "s", Grid = "g", Run = 1, Tool = "halcyon-wire", Incomplete = "step-failed" };
            string text = SignatureWriter.ToText(new SignatureFile { Header = h });
            Assert.That(text, Does.Contain("\"incomplete\":\"step-failed\""));
            Assert.That(SignatureReader.Read(new StringReader(text)).Header.Incomplete, Is.EqualTo("step-failed"));
            Assert.That(SignatureReader.Read(new StringReader(text.Replace("step-failed", "Canary Resident"))).Header.Scenario, Is.Null, "a code outside the set refuses the header");
            h.Incomplete = "Canary Resident";
            Assert.Throws<InvalidOperationException>(() => SignatureWriter.ToText(new SignatureFile { Header = h }));
        }
    }
}

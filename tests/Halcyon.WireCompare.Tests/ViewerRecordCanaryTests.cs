using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Halcyon.WireCompare.Compare;
using Halcyon.WireCompare.Signature;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The canary extended to the second record kind (ADR 0041, "Security and privacy" point 3; brief 51 stage C). The viewer patch's record events carry **absolute** region positions and the wall clock; the driver turns
    /// them into relative records before it writes anything, and the reducer places them by the capture's clock and drops it. The canary seeds events at absolute positions (<see cref="CanaryCapture.ViewerPositions"/>)
    /// and wall-clock times, runs them through the tracker, merges them into the canary capture, and asserts that neither the signature nor a report holds a position at any rounding, nor a time of day.
    /// </summary>
    [TestFixture]
    public class ViewerRecordCanaryTests
    {
        private CanaryCapture _canary;
        private SignatureFile _without;
        private SignatureFile _with;
        private SignatureFile _safe;
        private List<long> _wallClocks;
        private int _recordCount;

        [OneTimeSetUp]
        public void Reduce()
        {
            _canary = new CanaryCapture();
            _without = Reducer.Reduce(new MemoryStream(_canary.Bytes), new ReduceOptions { Scenario = "canary", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234" });
            long start = _without.StartMicros.Value;
            ViewerUpdateTracker tracker = new ViewerUpdateTracker();
            List<TimedViewerRecord> records = new List<TimedViewerRecord>();
            _wallClocks = new List<long>();
            float[] home = _canary.ViewerPositions.ToArray();
            for (int i = 0; i < 60; i++)
            {
                long wall = start + 1_000_000 + i * 20_000L;
                _wallClocks.Add(wall);
                // A walk along x from the seeded absolute position; a crossing at 30 (the circuit count changes and the prediction is in the old frame); a stale update every 7th.
                bool after = i >= 30;
                double x = home[0] + 0.1 * (i % 30) + (after ? 0 : 0);
                double[] position = after ? new[] { 3.0 + 0.1 * (i - 30), (double)home[1], (double)home[2] } : new[] { x, (double)home[1], (double)home[2] };
                double[] predicted = after ? new[] { i == 30 ? 259.0 : position[0] - 0.01, position[1], position[2] } : new[] { position[0] - 0.01, position[1], position[2] };
                ViewerEvent e = ViewerUpdateTests.Event(position, predicted, packet: 880_000 + i, regionSeq: after ? 1 : 0, stale: i % 7 == 6, time: wall);
                ViewerUpdateRecord r = tracker.Next(e);
                records.Add(new TimedViewerRecord(wall, r));
            }

            // Then the reviewer's case: the avatar stands near the region corner (the seat origin) and sits down; the seat's frame puts its position next to zero while the viewer's prediction is still in the old frame, 33 m away: a "correction"
            // below the old 50 m snap bound, whose position would have been minus the stay's absolute origin.
            double[] corner = _canary.SeatOrigin.Select(v => (double)v).ToArray();
            double[][] seated =
            {
                corner,
                new[] { 0.0, 0.0, 0.0 },
                new[] { 0.05, 0.0, 0.0 },
                new[] { 0.1, 0.0, 0.0 },
                new[] { 0.15, 0.0, 0.0 },
            };
            double[][] seatedPredicted = { corner, corner, new[] { 0.0, 0.0, 0.0 }, new[] { 0.05, 0.0, 0.0 }, new[] { 0.1, 0.0, 0.0 } };
            for (int j = 0; j < seated.Length; j++)
            {
                long wall = start + 1_000_000 + (60 + j) * 20_000L;
                _wallClocks.Add(wall);
                ViewerUpdateRecord r = tracker.Next(ViewerUpdateTests.Event(seated[j], seatedPredicted[j], packet: 890_000 + j, regionSeq: 2, time: wall));
                records.Add(new TimedViewerRecord(wall, r));
            }

            _recordCount = records.Count;

            _with = Reducer.Reduce(new MemoryStream(_canary.Bytes), new ReduceOptions { Scenario = "canary", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234", ViewerRecords = records });
            _safe = Reducer.Reduce(new MemoryStream(_canary.Bytes), new ReduceOptions { Scenario = "canary", Grid = "sl", Run = 1, ShareSafe = true, NoDate = true, TimeResolutionMs = 10, ViewerRecords = records });
        }

        private IEnumerable<string> ClockForms()
        {
            long start = _without.StartMicros.Value;
            foreach (long wall in _wallClocks.Append(start))
            {
                yield return wall.ToString(CultureInfo.InvariantCulture);
                yield return (wall / 1000).ToString(CultureInfo.InvariantCulture);
                yield return (wall / 1_000_000).ToString(CultureInfo.InvariantCulture);
            }
        }

        [Test]
        public void The_signature_holds_the_records_so_that_the_canary_is_not_vacuous()
        {
            Assert.That(_with.Records.OfType<ViewerUpdateRecord>().Count(), Is.EqualTo(_recordCount));
            Assert.That(_safe.Records.OfType<ViewerUpdateRecord>().Count(), Is.EqualTo(_recordCount), "share-safe keeps the viewer's own record: it is the owner's own avatar's, and relative");
            Assert.That(_with.Records.OfType<ViewerUpdateRecord>().Count(r => r.Position != null), Is.GreaterThan(30), "and numbers are written");
        }

        [Test]
        public void No_absolute_position_and_no_time_of_day_is_in_the_signature_in_any_form()
        {
            foreach (SignatureFile file in new[] { _with, _safe })
            {
                string text = SignatureWriter.ToText(file);
                Assert.That(CanaryTests.Findings(text, _canary), Is.Empty);
                foreach (string clock in ClockForms())
                    Assert.That(text, Does.Not.Contain(clock), "a time of day: " + clock);
                Assert.That(text, Does.Not.Contain("\"pid\":88"), "the packet numbers are relative");
            }
        }

        [Test]
        public void No_absolute_position_and_no_time_of_day_is_in_a_report()
        {
            string withText = SignatureWriter.ToText(_with);
            string safeText = SignatureWriter.ToText(_safe);
            string withoutText = SignatureWriter.ToText(_without);
            foreach ((string a, string b) in new[] { (withText, safeText), (safeText, withText), (withText, withText), (withText, withoutText), (withoutText, withText) })
            {
                CompareResult r = Cmp.Run(a, b);
                Assert.That(r.ExitCode, Is.AnyOf(0, 1), r.Refusal);
                Assert.That(CanaryTests.Findings(r.Report, _canary), Is.Empty);
                foreach (string clock in ClockForms())
                    Assert.That(r.Report, Does.Not.Contain(clock));
            }
        }

        [Test]
        public void The_checker_finds_an_absolute_position_spliced_into_the_signature_so_the_canary_can_fail()
        {
            string text = SignatureWriter.ToText(_with);
            foreach (float v in _canary.ViewerPositions)
            {
                Assert.That(CanaryTests.Findings(text + "\n{\"pos\":[" + v.ToString("R", CultureInfo.InvariantCulture) + "]}", _canary), Is.Not.Empty, v.ToString(CultureInfo.InvariantCulture));
                Assert.That(CanaryTests.Findings(text + "\n" + Math.Round(v, 2).ToString("F2", CultureInfo.InvariantCulture), _canary), Is.Not.Empty);
            }
        }

        [Test]
        public void The_crossing_and_the_stale_updates_leave_no_number_a_place_could_be_read_from()
        {
            ViewerUpdateRecord[] records = _with.Records.OfType<ViewerUpdateRecord>().ToArray();
            Assert.That(records.Where(r => r.Stale).All(r => r.Position == null && r.Velocity == null), Is.True);
            ViewerUpdateRecord first = records.First(r => r.RegionSeq == 1 && !r.Stale);
            Assert.That(first.StartsOrigin, Is.True);
            Assert.That(first.Position, Is.Null);
            Assert.That(records.Where(r => r.Position != null).All(r => Math.Abs(r.Position[0]) < 10 && Math.Abs(r.Position[1]) < 1 && Math.Abs(r.Position[2]) < 1), Is.True, "every written position is a small displacement");
        }

        [Test]
        public void A_seat_near_the_region_corner_writes_neither_the_stays_origin_nor_its_distance_from_the_corner()
        {
            ViewerUpdateRecord[] records = _with.Records.OfType<ViewerUpdateRecord>().Where(r => r.RegionSeq == 2).ToArray();
            Assert.That(records[0].StartsOrigin, Is.True);
            Assert.That(records[1].Snap, Is.True, "the frame change is a snap: no number");
            Assert.That(records[1].Position, Is.Null);
            Assert.That(records[1].Correction, Is.Null, "the distance from the corner is the position");
            Assert.That(records[2].StartsOrigin, Is.True, "the seat's frame begins a stay");
            Assert.That(records.Where(r => r.Position != null).All(r => Math.Abs(r.Position[0]) < 1 && Math.Abs(r.Position[1]) < 1), Is.True);
            foreach (SignatureFile file in new[] { _with, _safe })
            {
                string text = SignatureWriter.ToText(file);
                foreach (float v in _canary.SeatOrigin)
                    Assert.That(CanaryTests.Findings(text, _canary).Where(f => f.Contains(v.ToString("F2", CultureInfo.InvariantCulture), StringComparison.Ordinal)), Is.Empty, v.ToString(CultureInfo.InvariantCulture));
                Assert.That(CanaryTests.Findings(text, _canary), Is.Empty);
                Assert.That(text, Does.Not.Contain("32.").Or.Not.Contain("\"corr\":32"), "the distance of the seat from the old position");
            }

            Assert.That(CanaryTests.Findings(SignatureWriter.ToText(_with) + "\n-21.4375", _canary), Is.Not.Empty, "the checker sees the origin negated, which is what the old tracker wrote");
        }
    }
}
using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.WireCompare.Compare;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The plain functions of the comparison, on synthetic own-avatar samples with known answers (brief 51, stage 3). The viewer's formula is stated here, from ADR 0041 Background B rule 4:
    /// <c>p1 = p0 + (v0 + 0.5 * (dt - 1/45) * a0) * dt</c>, with <c>dt = (t1 - t0) * timeDilation0</c>, is where the viewer's extrapolation of the first update has put the avatar when the second arrives;
    /// the distance from the second update's own position to it is the correction the viewer shows.
    /// </summary>
    [TestFixture]
    public class AnalysisTests
    {
        private static OwnSample S(double tMs, double x, double vx, double ax = 0, double dil = 1.0, long seq = 0, int segment = 0, double y = 0, double vy = 0, int index = 0)
        {
            return new OwnSample
            {
                T = (long)Math.Round(tMs * 1000),
                PacketIndex = index,
                Circuit = 1,
                Segment = segment,
                Sequence = seq,
                Position = new[] { x, y, 0.0 },
                Velocity = new[] { vx, vy, 0.0 },
                Acceleration = new[] { ax, 0.0, 0.0 },
                Dilation = dil,
            };
        }

        /// <summary>A walk at 3 m/s, an update every 100 ms: each update lands exactly where the viewer's extrapolation of the last one put the avatar.</summary>
        private static List<OwnSample> Steady(int count = 10, double gapMs = 100, double speed = 3.0)
        {
            return Enumerable.Range(0, count).Select(i => S(i * gapMs, speed * i * gapMs / 1000.0, speed, seq: i, index: i)).ToList();
        }

        [Test]
        public void The_nearest_rank_percentile_of_a_sorted_list()
        {
            List<double> v = Enumerable.Range(1, 10).Select(i => (double)i).ToList();
            Assert.That(Analysis.Percentile(v, 50), Is.EqualTo(5));
            Assert.That(Analysis.Percentile(v, 95), Is.EqualTo(10));
            Assert.That(Analysis.Percentile(v, 100), Is.EqualTo(10));
            Assert.That(Analysis.Percentile(v, 0), Is.EqualTo(1));
            Assert.That(Analysis.Percentile(new List<double> { 7 }, 95), Is.EqualTo(7));
        }

        [Test]
        public void The_gaps_between_own_updates_are_in_microseconds_in_the_order_given()
        {
            List<double> gaps = Analysis.Intervals(new[] { S(0, 0, 0), S(40, 0, 0), S(100, 0, 0), S(105, 0, 0) });
            Assert.That(gaps, Is.EqualTo(new[] { 40_000.0, 60_000.0, 5_000.0 }));
            Assert.That(Analysis.Intervals(new[] { S(0, 0, 0) }), Is.Empty);
        }

        [Test]
        public void The_extrapolation_error_of_a_run_at_constant_velocity_is_zero()
        {
            ExtrapolationResult r = Analysis.Extrapolation(Steady());
            Assert.That(r.Pairs, Is.EqualTo(9));
            Assert.That(r.AboveSmall, Is.EqualTo(0));
            Assert.That(r.AboveSnap, Is.EqualTo(0));
            Assert.That(r.Largest[0].Metres, Is.LessThan(1e-9));
        }

        [Test]
        public void A_run_with_one_jump_of_one_metre_gives_one_correction_with_its_time_and_sequence_number()
        {
            // From the sixth update on, every position is a metre further: the update that lands there is the one correction (the later updates follow the new path).
            List<OwnSample> samples = Steady().Select((s, i) => i < 5 ? s : S(s.T / 1000.0, s.Position[0] + 1.0, 3.0, seq: i, index: i)).ToList();
            ExtrapolationResult r = Analysis.Extrapolation(samples);
            Assert.That(r.Pairs, Is.EqualTo(9));
            Assert.That(r.AboveSmall, Is.EqualTo(1));
            Assert.That(r.AboveSnap, Is.EqualTo(1));
            Assert.That(r.Largest[0].Metres, Is.EqualTo(1.0).Within(1e-9));
            Assert.That(r.Largest[0].T, Is.EqualTo(500_000), "the time of the update that landed off the prediction");
            Assert.That(r.Largest[0].Sequence, Is.EqualTo(5));
        }

        [Test]
        public void The_time_dilation_of_the_first_update_scales_the_elapsed_time()
        {
            // At a dilation of 0.5 the viewer's clock for the avatar runs at half: 3 m/s over 100 ms wall time is 0.15 m.
            List<OwnSample> samples = Enumerable.Range(0, 5).Select(i => S(i * 100, 0.15 * i, 3.0, dil: 0.5, seq: i, index: i)).ToList();
            Assert.That(Analysis.Extrapolation(samples).Largest[0].Metres, Is.LessThan(1e-9));
        }

        [Test]
        public void The_acceleration_term_is_the_viewers_formula()
        {
            // dt = 0.1 s, a0 = 2 m/s^2, v0 = 3: p0 + (3 + 0.5 * (0.1 - 1/45) * 2) * 0.1.
            double dt = 0.1;
            double predicted = (3.0 + 0.5 * (dt - 1.0 / 45.0) * 2.0) * dt;
            OwnSample first = S(0, 0, 3.0, ax: 2.0, seq: 0, index: 0);
            ExtrapolationResult exact = Analysis.Extrapolation(new[] { first, S(100, predicted, 3.2, seq: 1, index: 1) });
            Assert.That(exact.Largest[0].Metres, Is.LessThan(1e-9));
            ExtrapolationResult off = Analysis.Extrapolation(new[] { first, S(100, predicted + 0.25, 3.2, seq: 1, index: 1) });
            Assert.That(off.Largest[0].Metres, Is.EqualTo(0.25).Within(1e-9));
            Assert.That(off.AboveSmall, Is.EqualTo(1));
            Assert.That(off.AboveSnap, Is.EqualTo(0));
        }

        [Test]
        public void Two_updates_in_different_origins_are_never_a_pair()
        {
            // The second segment starts at its own origin (a crossing or a teleport): a pair across it would be an error of the whole distance between two origins, which the signature does not even hold.
            List<OwnSample> samples = Steady(5).Concat(Steady(5).Select(s => S(s.T / 1000.0 + 500, s.Position[0], 3.0, seq: 5 + s.Sequence, segment: 1, index: 5 + s.PacketIndex))).ToList();
            ExtrapolationResult r = Analysis.Extrapolation(samples);
            Assert.That(r.Pairs, Is.EqualTo(8), "four pairs in each segment, none across");
            Assert.That(r.AboveSmall, Is.EqualTo(0));
            Assert.That(Analysis.PathLength(samples), Is.EqualTo(2 * 1.2).Within(1e-6), "the path is summed per segment");
        }

        [Test]
        public void A_gap_over_a_quarter_of_a_second_after_an_update_that_was_moving_is_a_stall()
        {
            List<OwnSample> moving = new List<OwnSample> { S(0, 0, 3), S(100, 0.3, 3), S(500, 1.5, 3), S(600, 1.8, 3) };
            Assert.That(Analysis.Stalls(moving), Is.EqualTo(1));
            List<OwnSample> standing = new List<OwnSample> { S(0, 0, 0), S(100, 0, 0), S(500, 0, 0), S(600, 0, 0) };
            Assert.That(Analysis.Stalls(standing), Is.EqualTo(0), "a gap while the avatar stands is the region saving its breath");
            Assert.That(Analysis.Stalls(new[] { S(0, 0, 3), S(250, 0.75, 3) }), Is.EqualTo(0), "exactly 250 ms is not over it");
            Assert.That(Analysis.Stalls(new[] { S(0, 0, 3), S(260, 0.78, 3) }), Is.EqualTo(1));
        }

        [Test]
        public void An_avatar_that_moves_at_a_third_of_the_speed_it_reports_glides()
        {
            // Reported 3 m/s; the positions advance 0.1 m per 100 ms, which is 1 m/s.
            List<OwnSample> gliding = Enumerable.Range(0, 6).Select(i => S(i * 100, 0.1 * i, 3.0, seq: i, index: i)).ToList();
            VelocityResult g = Analysis.VelocityConsistency(gliding);
            Assert.That(g.Moving, Is.EqualTo(5));
            Assert.That(g.Glides, Is.EqualTo(5));
            Assert.That(g.MeanRatio, Is.EqualTo(1.0 / 3.0).Within(1e-6));

            VelocityResult honest = Analysis.VelocityConsistency(Steady(6));
            Assert.That(honest.Moving, Is.EqualTo(5));
            Assert.That(honest.Glides, Is.EqualTo(0));
            Assert.That(honest.MeanRatio, Is.EqualTo(1.0).Within(1e-6));

            Assert.That(Analysis.VelocityConsistency(new[] { S(0, 0, 0), S(100, 0, 0) }).Moving, Is.EqualTo(0), "a standing avatar has no ratio");
        }

        [Test]
        public void The_horizontal_path_ignores_height()
        {
            OwnSample a = S(0, 0, 0);
            OwnSample b = new OwnSample { T = 100_000, Segment = 0, Circuit = 1, Position = new[] { 3.0, 4.0, 50.0 }, Velocity = new[] { 0.0, 0, 0 }, Acceleration = new[] { 0.0, 0, 0 }, Dilation = 1 };
            Assert.That(Analysis.PathLength(new[] { a, b }), Is.EqualTo(5.0).Within(1e-9));
        }

        [Test]
        public void A_sample_with_no_dilation_is_skipped_rather_than_divided_by()
        {
            List<OwnSample> samples = Enumerable.Range(0, 4).Select(i => S(i * 100, 0.3 * i, 3.0, dil: 0.0, seq: i, index: i)).ToList();
            Assert.That(Analysis.Extrapolation(samples).Pairs, Is.EqualTo(0));
            Assert.That(Analysis.VelocityConsistency(samples).Moving, Is.EqualTo(0));
        }

        [Test]
        public void Two_samples_out_of_time_order_are_not_a_pair()
        {
            Assert.That(Analysis.Extrapolation(new[] { S(200, 0.6, 3), S(100, 0.3, 3) }).Pairs, Is.EqualTo(0));
            Assert.That(Analysis.Stalls(new[] { S(900, 2.7, 3), S(100, 0.3, 3) }), Is.EqualTo(0));
        }

        [Test]
        public void The_request_and_response_table_names_only_messages_that_exist()
        {
            Assert.That(ResponsePairs.All, Is.Not.Empty);
            HashSet<string> names = new HashSet<string>(Enum.GetNames<LibreMetaverse.Packets.PacketType>());
            foreach (ResponsePair p in ResponsePairs.All)
            {
                Assert.That(names, Does.Contain(p.Request), p.Label);
                Assert.That(names, Does.Contain(p.Response), p.Label);
            }

            Assert.That(ResponsePairs.All.Select(p => p.Label), Is.Unique);
        }
    }
}

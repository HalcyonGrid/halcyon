using System;
using System.Collections.Generic;
using System.Linq;

namespace Halcyon.WireCompare.Compare
{
    /// <summary>One own-avatar update as a signature holds it: time, position relative to its origin, velocity, acceleration and the time dilation of its packet.</summary>
    internal sealed class OwnSample
    {
        /// <summary>Microseconds since the first packet of the run.</summary>
        public long T { get; init; }

        /// <summary>The index of the packet in the run, so that the phase a sample belongs to is a range check.</summary>
        public int PacketIndex { get; init; }

        public int Circuit { get; init; }

        /// <summary>Counts the origins of the run. Positions are comparable only inside one segment (one circuit and one origin).</summary>
        public int Segment { get; init; }

        /// <summary>The packet's relative sequence number.</summary>
        public long Sequence { get; init; }

        public double[] Position { get; init; }

        public double[] Velocity { get; init; }

        public double[] Acceleration { get; init; }

        /// <summary>The packet's time dilation, 0 to 1.</summary>
        public double Dilation { get; init; }
    }

    internal sealed class Correction
    {
        public long T { get; init; }

        public long Sequence { get; init; }

        public double Metres { get; init; }
    }

    internal sealed class ExtrapolationResult
    {
        public int Pairs { get; init; }

        public int AboveSmall { get; init; }

        public int AboveSnap { get; init; }

        /// <summary>The largest corrections, largest first, at most <see cref="Thresholds.LargestCorrections"/>.</summary>
        public IReadOnlyList<Correction> Largest { get; init; } = Array.Empty<Correction>();
    }

    internal sealed class VelocityResult
    {
        /// <summary>Pairs whose first update reported a horizontal speed of at least <see cref="Thresholds.MovingSpeed"/>.</summary>
        public int Moving { get; init; }

        /// <summary>Of those, the pairs whose implied speed was under <see cref="Thresholds.GlideRatio"/> of the reported one.</summary>
        public int Glides { get; init; }

        /// <summary>The mean of implied over reported speed.</summary>
        public double MeanRatio { get; init; }
    }

    /// <summary>The plain functions of the comparison, over the records of a run: no state, no input but their arguments.</summary>
    internal static class Analysis
    {
        /// <summary>A reported speed at or under this is a standing avatar (the encoded velocity's step is 0.004 m/s).</summary>
        private const double ZeroSpeed = 0.01;

        /// <summary>The nearest-rank percentile of a sorted list (the one <c>show</c> uses).</summary>
        public static double Percentile(List<double> sorted, double percent)
        {
            if (sorted.Count == 0)
                return 0;
            int rank = (int)Math.Ceiling(percent / 100.0 * sorted.Count);
            return sorted[Math.Clamp(rank - 1, 0, sorted.Count - 1)];
        }

        /// <summary>The gaps between consecutive own updates, in microseconds, in the order the samples are given. A pair whose times step backwards has no gap.</summary>
        public static List<double> Intervals(IReadOnlyList<OwnSample> samples)
        {
            List<double> gaps = new List<double>();
            for (int i = 1; i < samples.Count; i++)
            {
                long gap = samples[i].T - samples[i - 1].T;
                if (gap >= 0)
                    gaps.Add(gap);
            }

            return gaps;
        }

        /// <summary>The consecutive pairs inside one segment (one circuit and one origin), the only pairs whose positions can be compared, with the elapsed wall time in seconds.</summary>
        private static IEnumerable<(OwnSample first, OwnSample second, double wall)> Pairs(IReadOnlyList<OwnSample> samples)
        {
            for (int i = 1; i < samples.Count; i++)
            {
                OwnSample a = samples[i - 1];
                OwnSample b = samples[i];
                if (a.Segment != b.Segment || a.Circuit != b.Circuit)
                    continue;
                double wall = (b.T - a.T) / 1_000_000.0;
                if (wall <= 0)
                    continue;
                yield return (a, b, wall);
            }
        }

        private static double Distance(double[] a, double[] b)
        {
            double dx = a[0] - b[0];
            double dy = a[1] - b[1];
            double dz = a[2] - b[2];
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private static double Horizontal(double[] v)
        {
            return Math.Sqrt(v[0] * v[0] + v[1] * v[1]);
        }

        /// <summary>
        /// The viewer's extrapolation error (ADR 0041, Background B, rule 4): for two consecutive updates of one segment, the distance between the position the viewer's extrapolation of the first one reaches,
        /// <c>p0 + (v0 + 0.5 * (dt - 1/45) * a0) * dt</c> with <c>dt = (t1 - t0) * timeDilation0</c>, and the position of the second. The correction is attributed to the update that landed.
        /// </summary>
        public static ExtrapolationResult Extrapolation(IReadOnlyList<OwnSample> samples)
        {
            int pairs = 0;
            int small = 0;
            int snap = 0;
            List<Correction> all = new List<Correction>();
            foreach ((OwnSample a, OwnSample b, double wall) in Pairs(samples))
            {
                if (a.Dilation <= 0)
                    continue;
                double dt = wall * a.Dilation;
                double[] predicted = new double[3];
                for (int axis = 0; axis < 3; axis++)
                    predicted[axis] = a.Position[axis] + (a.Velocity[axis] + 0.5 * (dt - Thresholds.PhysicsStep) * a.Acceleration[axis]) * dt;
                double error = Distance(predicted, b.Position);
                pairs++;
                if (error > Thresholds.CorrectionSmall)
                    small++;
                if (error > Thresholds.CorrectionSnap)
                    snap++;
                all.Add(new Correction { T = b.T, Sequence = b.Sequence, Metres = error });
            }

            return new ExtrapolationResult
            {
                Pairs = pairs,
                AboveSmall = small,
                AboveSnap = snap,
                Largest = all.OrderByDescending(c => c.Metres).ThenBy(c => c.T).Take(Thresholds.LargestCorrections).ToList(),
            };
        }

        /// <summary>Gaps over <see cref="Thresholds.StallGapMs"/> after an update that reported a moving avatar.</summary>
        public static int Stalls(IReadOnlyList<OwnSample> samples)
        {
            int stalls = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                double gapMs = (samples[i].T - samples[i - 1].T) / 1000.0;
                double[] v = samples[i - 1].Velocity;
                double speed = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
                if (gapMs > Thresholds.StallGapMs && speed > ZeroSpeed)
                    stalls++;
            }

            return stalls;
        }

        /// <summary>
        /// Per pair of updates of one segment whose first reported a horizontal speed of at least <see cref="Thresholds.MovingSpeed"/>, the implied horizontal speed (distance over the dilated elapsed time) over
        /// the reported one. The viewer paces the walk animation from the reported velocity, so a low ratio while moving is a glide.
        /// </summary>
        public static VelocityResult VelocityConsistency(IReadOnlyList<OwnSample> samples)
        {
            int moving = 0;
            int glides = 0;
            double sum = 0;
            foreach ((OwnSample a, OwnSample b, double wall) in Pairs(samples))
            {
                double reported = Horizontal(a.Velocity);
                if (reported < Thresholds.MovingSpeed || a.Dilation <= 0)
                    continue;
                double dx = b.Position[0] - a.Position[0];
                double dy = b.Position[1] - a.Position[1];
                double implied = Math.Sqrt(dx * dx + dy * dy) / (wall * a.Dilation);
                double ratio = implied / reported;
                moving++;
                sum += ratio;
                if (ratio < Thresholds.GlideRatio)
                    glides++;
            }

            return new VelocityResult { Moving = moving, Glides = glides, MeanRatio = moving == 0 ? 0 : sum / moving };
        }

        /// <summary>The horizontal path the avatar covered inside each segment, summed.</summary>
        public static double PathLength(IReadOnlyList<OwnSample> samples)
        {
            double length = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                OwnSample a = samples[i - 1];
                OwnSample b = samples[i];
                if (a.Segment != b.Segment || a.Circuit != b.Circuit)
                    continue;
                double dx = b.Position[0] - a.Position[0];
                double dy = b.Position[1] - a.Position[1];
                length += Math.Sqrt(dx * dx + dy * dy);
            }

            return length;
        }
    }
}

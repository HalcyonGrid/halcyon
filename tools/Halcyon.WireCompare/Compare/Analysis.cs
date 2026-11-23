using System;
using System.Collections.Generic;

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
        /// <summary>The nearest-rank percentile of a sorted list (the one <c>show</c> uses).</summary>
        public static double Percentile(List<double> sorted, double percent)
        {
            throw new NotImplementedException();
        }

        /// <summary>The gaps between consecutive own updates, in microseconds, in the order the samples are given.</summary>
        public static List<double> Intervals(IReadOnlyList<OwnSample> samples)
        {
            throw new NotImplementedException();
        }

        /// <summary>
        /// The viewer's extrapolation error (ADR 0041, Background B, rule 4): for two consecutive updates of one segment, the distance between the position the viewer's extrapolation of the first one reaches,
        /// <c>p0 + (v0 + 0.5 * (dt - 1/45) * a0) * dt</c> with <c>dt = (t1 - t0) * timeDilation0</c>, and the position of the second.
        /// </summary>
        public static ExtrapolationResult Extrapolation(IReadOnlyList<OwnSample> samples)
        {
            throw new NotImplementedException();
        }

        /// <summary>Gaps over <see cref="Thresholds.StallGapMs"/> after an update that reported a moving avatar.</summary>
        public static int Stalls(IReadOnlyList<OwnSample> samples)
        {
            throw new NotImplementedException();
        }

        public static VelocityResult VelocityConsistency(IReadOnlyList<OwnSample> samples)
        {
            throw new NotImplementedException();
        }

        /// <summary>The horizontal path the avatar covered inside each segment, summed.</summary>
        public static double PathLength(IReadOnlyList<OwnSample> samples)
        {
            throw new NotImplementedException();
        }
    }
}

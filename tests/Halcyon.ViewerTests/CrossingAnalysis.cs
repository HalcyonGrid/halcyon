using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>One update of a body (an avatar, or a vehicle) as the viewer heard it: when it arrived (seconds on the viewer's clock), which region sent it, whether it was a full update, and the position (global metres from the south-west corner of the first region) and velocity.</summary>
    internal readonly record struct CrossingSample(double T, string Region, bool Full, double X, double Y, double Z, double Vx, double Vy, double Vz);

    /// <summary>
    /// What one crossing looked like from the viewer's side (docs/crossings.md "What the harness measures"). All of it is computed from the updates the
    /// viewer received, with the arrival times of the viewer's own clock, because that is what a viewer draws: a viewer walks its avatar on the last velocity it was told for the time
    /// since the last update arrived, so the pop below is the jump a viewer would show when the next update lands.
    /// </summary>
    internal sealed class CrossingAnalysis
    {
        /// <summary>The window around the crossing, in seconds before and after the moment the body passed the border, in which a pop, a dip and the other numbers are looked for.</summary>
        public const double WindowBefore = 1.0, WindowAfter = 3.0;

        public int Updates;
        public int UpdatesInWindow;

        /// <summary>When the body passed the border line, by the last update before it and its velocity (viewer clock); NaN when no update shows it crossing.</summary>
        public double BorderTime = double.NaN;

        /// <summary>From the body passing the border to the first update from the region it entered (seconds; negative when that region spoke before the body had passed, which is the neighbour sending ahead).</summary>
        public double BorderToFirstUpdate = double.NaN;

        /// <summary>From the last update of the region it left to the first one from the region it entered.</summary>
        public double LastOldToFirstNew = double.NaN;

        /// <summary>The largest difference, in metres, between a position and the one predicted from the update before it (position plus velocity times the time since it arrived), over the updates that arrived in the window.</summary>
        public double MaxPop, MaxHorizontalPop, MaxVerticalPop;

        /// <summary>The same measure over the updates that are not in the window and are at least 20 m from the border: what the steady motion's own noise is, to read the crossing's pop against.</summary>
        public double SteadyMaxPop;

        /// <summary>The height the body held away from the border, minus the lowest height in the window: positive is a dip.</summary>
        public double Dip;

        /// <summary>The horizontal speed the viewer had 0.5 s before the body passed the border, 0.5 s after, and the second minus the first.</summary>
        public double SpeedBefore, SpeedAfter, SpeedChange;

        /// <summary>The seconds on each side of the border over which <see cref="MeanSpeedChange"/> takes its means.</summary>
        public const double MeanSpeedSeconds = 1.0;

        /// <summary>The mean horizontal speed the viewer had in the second after the body passed the border, minus the mean of the second before it (each speed weighs the time it was in force): the change of a body whose speed swings about a steady one, where <see cref="SpeedChange"/> reads two moments of the swing.</summary>
        public double MeanSpeedChange;

        /// <summary>The fastest horizontal speed the viewer was given in the second after the body passed the border, minus <see cref="SpeedBefore"/>: a burst of speed too short for <see cref="SpeedChange"/> to see. 0 when it never went faster.</summary>
        public double SpeedBurst;

        /// <summary>The longest time between two updates that arrived in the window.</summary>
        public double LongestGapInWindow;

        /// <summary>Backwards steps (the body reported behind the update before it, against its own velocity) and repeated updates (the same position and velocity twice), in the window.</summary>
        public int OutOfOrder, Duplicates;

        /// <summary>How many times the track passed the border line (1 is a crossing; more is a bounce).</summary>
        public int BorderPasses;

        public double LowestZ, HighestZ, FinalX, FinalY, FinalZ;

        public string Describe()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "updates {0} ({1} in window), border at t={2:0.00}, border to first new-region update {3:0.000} s, last old to first new {4:0.000} s, pop {5:0.00} m (horizontal {6:0.00}, vertical {7:0.00}; steady {8:0.00}), dip {9:0.00} m, speed {10:0.00} to {11:0.00} ({12:+0.00;-0.00}, burst {22:0.00}), longest gap in window {13:0.000} s, out of order {14}, duplicates {15}, border passes {16}, z {17:0.0} to {18:0.0}, ends at {19:0.0},{20:0.0},{21:0.0}",
                Updates, UpdatesInWindow, BorderTime, BorderToFirstUpdate, LastOldToFirstNew, MaxPop, MaxHorizontalPop, MaxVerticalPop, SteadyMaxPop, Dip, SpeedBefore, SpeedAfter, SpeedChange, LongestGapInWindow,
                OutOfOrder, Duplicates, BorderPasses, LowestZ, HighestZ, FinalX, FinalY, FinalZ, SpeedBurst);
        }

        private static double Horizontal(CrossingSample s) { return Math.Sqrt(s.Vx * s.Vx + s.Vy * s.Vy); }

        /// <summary>The sample in force at a time: the last one at or before it (the first, when none is).</summary>
        private static CrossingSample InForce(IReadOnlyList<CrossingSample> series, double t)
        {
            CrossingSample found = series[0];
            foreach (CrossingSample s in series)
            {
                if (s.T > t)
                    break;
                found = s;
            }
            return found;
        }

        /// <summary>
        /// Analyses a body's track across the border line at global x = <paramref name="border"/>. <paramref name="series"/> is in order of arrival; <paramref name="eastwards"/> is the direction the body travels;
        /// <paramref name="oldRegion"/> and <paramref name="newRegion"/> are the names of the region it leaves and the one it enters.
        /// </summary>
        public static CrossingAnalysis Analyse(IReadOnlyList<CrossingSample> series, bool eastwards, string oldRegion, string newRegion, double border = 256.0)
        {
            CrossingAnalysis a = new CrossingAnalysis { Updates = series.Count };
            if (series.Count == 0)
                return a;

            double sign = eastwards ? 1.0 : -1.0;
            a.LowestZ = series.Min(s => s.Z);
            a.HighestZ = series.Max(s => s.Z);
            a.FinalX = series[^1].X;
            a.FinalY = series[^1].Y;
            a.FinalZ = series[^1].Z;

            // Passes of the border line, with a little hysteresis so that noise at the line is not a pass.
            int side = 0;
            foreach (CrossingSample s in series)
            {
                int now = (s.X - border) * sign > 0.5 ? 1 : (s.X - border) * sign < -0.5 ? -1 : 0;
                if (now != 0 && now != side)
                {
                    if (side != 0)
                        a.BorderPasses++;
                    side = now;
                }
            }

            // The moment the body passed: the last update from the old region, extrapolated on its velocity to the line.
            int firstNew = -1;
            for (int i = 0; i < series.Count; i++)
            {
                if (series[i].Region == newRegion)
                {
                    firstNew = i;
                    break;
                }
            }

            int lastOld = -1;
            for (int i = 0; i < series.Count && (firstNew < 0 || i < firstNew); i++)
            {
                if (series[i].Region == oldRegion)
                    lastOld = i;
            }

            if (lastOld >= 0)
            {
                CrossingSample s = series[lastOld];
                double v = s.Vx * sign;
                // A body that was held still at the line when its last update from the old region was sent (a platform frozen at the border while the neighbour takes it over) has no speed to extrapolate on: it passed when it stopped.
                double reached = v > 0.1 ? s.T + (border - s.X) * sign / v : Math.Abs(border - s.X) <= 1.0 ? s.T : double.NaN;
                if (!double.IsNaN(reached))
                {
                    double limit = firstNew >= 0 ? series[firstNew].T : double.MaxValue;
                    a.BorderTime = Math.Max(s.T, Math.Min(reached, limit));
                }
            }

            if (firstNew >= 0)
            {
                if (!double.IsNaN(a.BorderTime))
                    a.BorderToFirstUpdate = series[firstNew].T - a.BorderTime;
                if (lastOld >= 0)
                    a.LastOldToFirstNew = series[firstNew].T - series[lastOld].T;
            }

            double centre = double.IsNaN(a.BorderTime) ? (firstNew >= 0 ? series[firstNew].T : series[0].T) : a.BorderTime;
            Func<CrossingSample, bool> inWindow = s => s.T >= centre - WindowBefore && s.T <= centre + WindowAfter;
            List<CrossingSample> window = series.Where(inWindow).ToList();
            a.UpdatesInWindow = window.Count;

            // Pops: each update against the one before it, extrapolated on the one before's velocity for the time between their arrivals.
            for (int i = 1; i < series.Count; i++)
            {
                CrossingSample p = series[i - 1], n = series[i];
                double dt = n.T - p.T;
                double dx = n.X - (p.X + p.Vx * dt), dy = n.Y - (p.Y + p.Vy * dt), dz = n.Z - (p.Z + p.Vz * dt);
                double horizontal = Math.Sqrt(dx * dx + dy * dy), vertical = Math.Abs(dz), total = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (inWindow(n))
                {
                    a.MaxPop = Math.Max(a.MaxPop, total);
                    a.MaxHorizontalPop = Math.Max(a.MaxHorizontalPop, horizontal);
                    a.MaxVerticalPop = Math.Max(a.MaxVerticalPop, vertical);
                    if (Math.Abs(p.Vx) + Math.Abs(p.Vy) > 1.0 && (n.X - p.X) * sign < -0.25)
                        a.OutOfOrder++;
                    if (Math.Abs(n.X - p.X) < 1e-4 && Math.Abs(n.Y - p.Y) < 1e-4 && Math.Abs(n.Z - p.Z) < 1e-4 && Math.Abs(n.Vx - p.Vx) < 1e-4 && Math.Abs(n.Vy - p.Vy) < 1e-4 && Math.Abs(n.Vz - p.Vz) < 1e-4 && n.Region == p.Region)
                        a.Duplicates++;
                    a.LongestGapInWindow = Math.Max(a.LongestGapInWindow, dt);
                }
                else if (Math.Abs(n.X - border) >= 20 && Math.Abs(p.X - border) >= 20)
                {
                    a.SteadyMaxPop = Math.Max(a.SteadyMaxPop, total);
                }
            }

            // The height held away from the border, and the lowest height in the window.
            List<double> away = series.Where(s => Math.Abs(s.X - border) > 14).Select(s => s.Z).OrderBy(z => z).ToList();
            double baseline = away.Count > 0 ? away[away.Count / 2] : series[0].Z;
            if (window.Count > 0)
                a.Dip = baseline - window.Min(s => s.Z);

            if (!double.IsNaN(a.BorderTime))
            {
                a.SpeedBefore = Horizontal(InForce(series, a.BorderTime - 0.5));
                a.SpeedAfter = Horizontal(InForce(series, a.BorderTime + 0.5));
                a.SpeedChange = a.SpeedAfter - a.SpeedBefore;
                a.MeanSpeedChange = MeanSpeed(series, a.BorderTime, a.BorderTime + MeanSpeedSeconds) - MeanSpeed(series, a.BorderTime - MeanSpeedSeconds, a.BorderTime);
                a.SpeedBurst = Math.Max(0.0, series.Where(s => s.T >= a.BorderTime && s.T <= a.BorderTime + 1.0).Select(Horizontal).DefaultIfEmpty(0.0).Max() - a.SpeedBefore);
            }

            return a;
        }

        /// <summary>The mean horizontal speed in force from one time to another, each speed weighing the time it was in force.</summary>
        private static double MeanSpeed(IReadOnlyList<CrossingSample> series, double from, double to)
        {
            double metres = 0, t = from, speed = Horizontal(InForce(series, from));
            foreach (CrossingSample s in series.Where(s => s.T > from && s.T < to))
            {
                metres += speed * (s.T - t);
                t = s.T;
                speed = Horizontal(s);
            }
            return (metres + speed * (to - t)) / (to - from);
        }

        /// <summary>The smallest, middle and largest of a list of numbers (NaN values are left out), for a table of repeated crossings.</summary>
        public static (double Min, double Median, double Max) Spread(IEnumerable<double> values)
        {
            double[] sorted = values.Where(v => !double.IsNaN(v)).OrderBy(v => v).ToArray();
            if (sorted.Length == 0)
                return (double.NaN, double.NaN, double.NaN);
            double median = sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2.0;
            return (sorted[0], median, sorted[^1]);
        }
    }
    /// <summary>
    /// Where a standing rider is on the deck it rode across a border: its place on the deck in the second before the border, and 2 s after it, both as the viewer draws them (the last update in force,
    /// moved on its velocity to the time asked), so that what is measured is what the owner sees. <see cref="PlaceError"/> is the distance between the two places on the deck: how far the rider is from where it stood.
    /// </summary>
    internal sealed class RiderOnDeck
    {
        /// <summary>The seconds after the border at which the rider's place is read.</summary>
        public const double SettleSeconds = 2.0;

        /// <summary>The rider's place on the deck before the border: the middle of its offsets from the deck from 1.5 s to 0.5 s before it, metres east and north. NaN when either was not told.</summary>
        public (double X, double Y) OffsetBefore = (double.NaN, double.NaN);

        /// <summary>The same 2 s after the border.</summary>
        public (double X, double Y) OffsetAfter = (double.NaN, double.NaN);

        /// <summary>The distance between the two places on the deck, in metres; NaN when one is not known.</summary>
        public double PlaceError = double.NaN;

        /// <summary>The distance between the rider and the deck at the end of the track, in metres (an upper bound of whether it is still with it).</summary>
        public double Apart = double.NaN;

        /// <summary>The rider is within <paramref name="limit"/> metres of its place on the deck 2 s after the border. False when that was never told.</summary>
        public bool OnTheDeck(double limit)
        {
            return !double.IsNaN(PlaceError) && PlaceError <= limit;
        }

        private static (double X, double Y) At(IReadOnlyList<CrossingSample> series, double t)
        {
            CrossingSample s = InForce(series, t);
            double dt = Math.Max(0.0, Math.Min(t - s.T, 1.0));
            return (s.X + s.Vx * dt, s.Y + s.Vy * dt);
        }

        private static double Middle(List<double> values)
        {
            values.Sort();
            return values.Count == 0 ? double.NaN : values[values.Count / 2];
        }

        /// <summary>
        /// The rider's place on the deck, from the deck's and the rider's updates in order of arrival. <paramref name="borderTime"/> is when the deck passed the border (<see cref="CrossingAnalysis.BorderTime"/>; NaN when it did not).
        /// A rider with no update at or before the time asked is not placed there.
        /// </summary>
        public static RiderOnDeck Analyse(IReadOnlyList<CrossingSample> deck, IReadOnlyList<CrossingSample> rider, double borderTime)
        {
            RiderOnDeck r = new RiderOnDeck();
            if (deck.Count == 0 || rider.Count == 0 || double.IsNaN(borderTime))
                return r;

            List<double> xs = new List<double>(), ys = new List<double>();
            for (double t = borderTime - 1.5; t <= borderTime - 0.5 + 1e-9; t += 0.1)
            {
                if (rider[0].T > t || deck[0].T > t)
                    continue;
                (double rx, double ry) = At(rider, t);
                (double dx, double dy) = At(deck, t);
                xs.Add(rx - dx);
                ys.Add(ry - dy);
            }
            if (xs.Count > 0)
                r.OffsetBefore = (Middle(xs), Middle(ys));

            double after = borderTime + SettleSeconds;
            if (rider[^1].T >= after && deck[^1].T >= after)
            {
                (double rx, double ry) = At(rider, after);
                (double dx, double dy) = At(deck, after);
                r.OffsetAfter = (rx - dx, ry - dy);
            }

            if (!double.IsNaN(r.OffsetBefore.X) && !double.IsNaN(r.OffsetAfter.X))
                r.PlaceError = Math.Sqrt((r.OffsetAfter.X - r.OffsetBefore.X) * (r.OffsetAfter.X - r.OffsetBefore.X) + (r.OffsetAfter.Y - r.OffsetBefore.Y) * (r.OffsetAfter.Y - r.OffsetBefore.Y));

            CrossingSample last = rider[^1], carrier = deck[^1];
            r.Apart = Math.Sqrt((last.X - carrier.X) * (last.X - carrier.X) + (last.Y - carrier.Y) * (last.Y - carrier.Y));
            return r;
        }

        private static CrossingSample InForce(IReadOnlyList<CrossingSample> series, double t)
        {
            CrossingSample found = series[0];
            foreach (CrossingSample s in series)
            {
                if (s.T > t)
                    break;
                found = s;
            }
            return found;
        }
    }
}

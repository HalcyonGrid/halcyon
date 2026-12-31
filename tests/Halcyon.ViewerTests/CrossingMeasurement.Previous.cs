namespace Halcyon.IntegrationTests.Viewer
{
    public abstract partial class CrossingMeasurement
    {
        /// <summary>
        /// The limits of a crossing with a neighbour of an earlier release (<see cref="CrossingPreviousNeighbourTests"/>): the new crossing cannot happen with an older region on the other side, so the crossing falls back to the old one, and its numbers
        /// must be no worse than the baseline of that release: the 63c-0 era figures of docs/crossings.md (a 10.0.x region with a 10.0.x neighbour: the 0 ms rows of "Latency", 2026-11-22, and the corrected 63a2 baseline of "The baseline"), not the build's own, which the
        /// <see cref="Guard"/> keeps. A limit is the rule of the guard (1.5 times the largest value any crossing of those baselines had, plus a floor of 0.3 m, 0.3 m/s, 0.1 s and 0.3 s; the dip limit is the 0.35 m of every guard here) over the larger of the two baselines of the
        /// scenario, and so it is as tight as the baseline: the speed change of walking, running, jumping and flying is held to the floor (the baseline had 0.00), where <see cref="Guard"/> keeps the 63a limits of runs in which a flier went at twice its speed.
        /// The cruise speeds are those of <see cref="Guard"/> (the gait that 10.0.x has too).
        /// </summary>
        internal static class PreviousGuard
        {
            // walk: baseline 0 ms (6) and corrected 63a2 (8): largest pop 0.21 m, speed change 0.00 m/s, border to first update 0.088 s
            public static readonly Guard.Limits Walk = new Guard.Limits(0.62, 0.35, 0.30, 0.23, double.NaN, 1.1, 1.95, Burst: 0.30);
            // run: largest pop 0.46 m, speed change 0.00 m/s, first update 0.070 s
            public static readonly Guard.Limits Run = new Guard.Limits(0.99, 0.35, 0.30, 0.21, double.NaN, 2.3, 3.9, Burst: 0.30);
            // fly: largest pop 0.90 m, speed change 0.00 m/s, first update 0.065 s
            public static readonly Guard.Limits Fly = new Guard.Limits(1.65, 0.35, 0.30, 0.20, double.NaN, 14.4, 16.4);
            // fly boosted (63a2 only): largest pop 0.91 m, speed change 0.00 m/s, first update 0.064 s
            public static readonly Guard.Limits FlyBoosted = new Guard.Limits(1.67, 0.35, 0.30, 0.20, double.NaN, 14.4, 16.4);
            // jump (63a2 only): largest pop 0.97 m, speed change 0.00 m/s, first update 0.053 s
            public static readonly Guard.Limits Jump = new Guard.Limits(1.76, 0.35, 0.30, 0.18, double.NaN, 2.3, 3.9, Burst: 0.30);
            /// <summary>
            /// A runner that enters a 10.0.x region: that region gives the new character the run's whole speed as the walk its keys ask for and doubles it for the run, until the viewer's controls arrive (docs/crossings.md "Crossings with an older neighbour"). The avatar is
            /// lifted 0.1 m as it is made, and has the double speed from the air to the ground and slows from there: 1.80 m/s over its speed half a second after the border, and 3.16 (its own speed once more) at the most. The limits are the rule's: 1.5 times the first plus the floor,
            /// and the second plus the floor for the fastest a run of the cruise range can be given. Nothing in this build can change it; into this build's region the limits of <see cref="Run"/> and <see cref="Jump"/> hold.
            /// </summary>
            public static Guard.Limits IntoTheEarlierRegion(Guard.Limits onFoot) { return onFoot with { SpeedChange = 3.00, Burst = 4.20 }; }

            // vehicle 5 m/s (63a2 only): largest pop 0.11 m, speed change 0.01 m/s, first update 0.018 s, gap 0.97 s
            public static readonly Guard.Limits Vehicle5 = new Guard.Limits(0.47, 0.35, 0.32, 0.13, 1.76);
            // vehicle 10 m/s: largest pop 0.24 m, speed change 0.18 m/s, first update 0.115 s, gap 1.00 s
            public static readonly Guard.Limits Vehicle10 = new Guard.Limits(0.66, 0.35, 0.57, 0.27, 1.80);
            // vehicle 20 m/s: largest pop 0.49 m, speed change 0.53 m/s, first update 0.051 s, gap 0.99 s
            public static readonly Guard.Limits Vehicle20 = new Guard.Limits(1.04, 0.35, 1.10, 0.18, 1.79);
            // vehicle 40 m/s: largest pop 0.98 m, speed change 1.36 m/s, first update 0.047 s, gap 1.00 s
            public static readonly Guard.Limits Vehicle40 = new Guard.Limits(1.77, 0.35, 2.34, 0.17, 1.80);
            // vehicle 20 m/s at 30 degrees (63a2 only): largest pop 0.29 m, speed change 0.32 m/s, first update 0.043 s, gap 0.99 s
            public static readonly Guard.Limits VehicleAngled = new Guard.Limits(0.74, 0.35, 0.78, 0.17, 1.79);
        }
    }
}

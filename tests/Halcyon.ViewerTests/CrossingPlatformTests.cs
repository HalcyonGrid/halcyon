using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A rider on the seed world's ride platform across the border (handoff brief 63d, stage A; <see cref="CrossingMeasurement"/>, docs/crossings.md "Riding a platform across a border"): characterisations, all <c>[Explicit]</c>, that print
    /// their tables and assert only that the harness ran. They become guards in stage C, with limits from the baseline the owner's run of them gives. Each takes the machine's load before every session and waits for it to be quiet; every
    /// session is an east crossing and, a minute later, a west one (the platform runs 60 m out and back at 2 m/s over the border), so <c>HALCYON_CROSSING_LATENCY_REPETITIONS</c> (3) sessions give three crossings each way.
    /// Run each alone on a quiet machine: <c>HALCYON_CROSSING_LATENCY_MS=100</c> for the one delay of a run.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingPlatformTests : CrossingMeasurement
    {
        private async Task RunAt(PlatformRide ride, string delays, double speed = PlatformSpeed, RiderMotion motion = null)
        {
            List<CrossingRun> all = new List<CrossingRun>();
            try
            {
                foreach (double delay in LatenciesFromEnvironment(delays))
                {
                    m_latency = new CrossingLatency(delay, 0);
                    all.AddRange(await MeasurePlatform(ride, speed: speed, motion: motion));
                }
            }
            finally
            {
                m_latency = CrossingLatency.None;
            }

            Assert.That(all.Where(run => run.Avatar != null), Is.Not.Empty, "the harness ran");
            TestContext.Out.WriteLine(Table(all));
            TestContext.Out.WriteLine(PlatformTable(all));
            if (ride == PlatformRide.Standing)
                TestContext.Out.WriteLine(StandingTable(all));
            if (ride == PlatformRide.Moving)
                TestContext.Out.WriteLine(MovingTable(all));
        }

        /// <summary>Seated on the platform ("Ride", the click action), at 0 and 100 ms one way (the owner's seated jerk, hypotheses h1 to h4 of brief 63d).</summary>
        [Test]
        [Explicit("Characterisation, not a guard: seated on the ride platform across the border, 3 sessions (an east and a west crossing each) at 0 ms and at 100 ms one way; prints the tables and writes the messages. About 10 minutes.")]
        public async Task SeatedOnThePlatform()
        {
            await RunAt(PlatformRide.Seated, "0,100");
        }

        /// <summary>
        /// Standing still at the middle of the platform (the owner's "hit a wall" and left behind standing on the boundary), at the platform's speed of 2, 10 and 20 m/s (its description <c>&lt;speed, travel, trips&gt;</c>), brief 63d stage C5.
        /// The baseline of the stage is 16 east crossings at each speed at 0 ms: <c>HALCYON_CROSSING_LATENCY_REPETITIONS=16</c> (a session is an east crossing and, a minute later, a west one that is reported and not asserted).
        /// </summary>
        [TestCase(2.0)]
        [TestCase(10.0)]
        [TestCase(20.0)]
        [Explicit("Characterisation, not a guard (the guards are CrossingSmoothnessStandingTests): standing on the ride platform across the border at 2, 10 and 20 m/s, 3 sessions each; prints the tables and the outcome of each crossing (rode across, left behind, fell, stopped at the line) and where the rider is on the deck 2 s after the border. About 5 minutes a speed; HALCYON_CROSSING_LATENCY_REPETITIONS=16 for the baseline.")]
        public async Task StandingOnThePlatform(double speed)
        {
            await RunAt(PlatformRide.Standing, "0", speed);
        }

        /// <summary>
        /// A rider walking or running on the deck during the crossing (brief 123 item A5), at 2, 10 and 20 m/s: the keys go down 0.6 s before the platform reaches the border and are held for 0.8 s (a walk) or 0.6 s (a run), no jump; on a deck 10 m
        /// by 8 m, towards the line (the platform's way), away from it and along it, and, on the default 2 m deck, walking north off its edge. The rider's walk on the deck while it stood still is the control: its place on the deck 2 s after the
        /// border is to be where its walk took it (<c>walk error</c> in the table, 0.5 m), never left behind (clean), its dip at most 0.35 m, no update out of order; the rider that walks off is a walker on the far side, not carried. East crossing only.
        /// </summary>
        [Test]
        [Explicit("Characterisation: a rider walking and running on the ride platform during the east crossing, at 2, 10 and 20 m/s and in seven motions (towards, away, along; walk and run; walking off the edge), 3 sessions each; prints the tables. About 4 minutes a case.")]
        public async Task MovingOnThePlatform([Values(2.0, 10.0, 20.0)] double speed, [Values("walk-towards", "walk-away", "walk-along", "run-towards", "run-away", "run-along", "walk-off")] string motion)
        {
            await RunAt(PlatformRide.Moving, "0", speed, RiderMotion.Named(motion));
        }

        /// <summary>No rider: the reference for the move target of the platform's own script (h1).</summary>
        [Test]
        [Explicit("Characterisation, not a guard: the ride platform alone across the border, 3 sessions; prints the tables. About 5 minutes.")]
        public async Task AloneOnThePlatformTheReference()
        {
            await RunAt(PlatformRide.Alone, "0");
        }
    }
}

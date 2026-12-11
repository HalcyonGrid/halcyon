using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The guards of the crossing measurement (<see cref="CrossingMeasurement"/>) for an avatar on foot: walking, running and jumping into the border. About 4.5 minutes with the default 3 crossings each way (handoff brief 63a3).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingSmoothnessOnFootTests : CrossingMeasurement
    {
        [Test]
        public async Task Walking()
        {
            AssertWithin(await Measure(Walk), Guard.Walk);
        }

        [Test]
        public async Task Running()
        {
            AssertWithin(await Measure(Run), Guard.Run);
        }

        [Test]
        public async Task JumpingIntoTheBorder()
        {
            AssertWithin(await Measure(Jump), Guard.Jump);
        }
    }

    /// <summary>
    /// The guards of the crossing measurement (<see cref="CrossingMeasurement"/>) for flight: flying, and flying with the viewer's boost; and the <c>[Explicit]</c> characterisation of the scenarios through a network with latency. About 4.5 minutes without the characterisation (handoff brief 63a3).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingSmoothnessFlightTests : CrossingMeasurement
    {
        [Test]
        public async Task Flying()
        {
            AssertWithin(await Measure(Fly), Guard.Fly);
        }

        [Test]
        public async Task FlyingWithTheBoost()
        {
            // The viewer's boost is the SetAlwaysRun message with FAST_AT on every forward key; the region's flight ignores the run state (ScenePresence.AddNewMovement multiplies by 4 for a flier, JoltCharacter doubles only a walker),
            // so this is flying as a viewer boosts, at the same 15.36 m/s as without it, in both directions: the guard is the speed (docs/crossings.md "The fly boost").
            AssertWithin(await Measure(FlyFast), Guard.FlyBoosted);
        }

        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------
        // Characterisations: they print their numbers and assert only that the harness ran.
        // ---------------------------------------------------------------------------------------------------------------------------------------------------------------

        /// <summary>
        /// The scenarios through a network with latency (handoff brief 63a2, docs/crossings.md "Latency"): walk, run, fly and the vehicles at 10, 20 and 40 m/s, once at each one-way delay in <c>HALCYON_CROSSING_LATENCY_MS</c>
        /// (default <c>0,50,100</c>), with <c>HALCYON_CROSSING_JITTER_MS</c> (default 0) added to each delay as plus or minus, <c>HALCYON_CROSSING_LATENCY_REPETITIONS</c> each way (default 3). It asserts nothing: the table is the result,
        /// and it is the input stage 63b needs (<c>viewer_arrival</c> and the time the avatar is not simulated). Run it alone, on a quiet machine, one delay at a time to keep each run short.
        /// </summary>
        [Test]
        [Explicit("Characterisation, not a guard: the scenarios with a one-way delay between the viewer and the regions; prints the table. Takes about 20 minutes a delay.")]
        public async Task TheScenariosWithLatency()
        {
            string delays = Environment.GetEnvironmentVariable("HALCYON_CROSSING_LATENCY_MS");
            double jitter = double.TryParse(Environment.GetEnvironmentVariable("HALCYON_CROSSING_JITTER_MS"), NumberStyles.Float, CultureInfo.InvariantCulture, out double j) ? j : 0.0;
            int repetitions = int.TryParse(Environment.GetEnvironmentVariable("HALCYON_CROSSING_LATENCY_REPETITIONS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) && r > 0 ? r : 3;
            string only = Environment.GetEnvironmentVariable("HALCYON_CROSSING_LATENCY_SCENARIOS");   // for example "walk,fly"

            List<CrossingRun> all = new List<CrossingRun>();
            try
            {
                foreach (string text in (string.IsNullOrEmpty(delays) ? "0,50,100" : delays).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    m_latency = new CrossingLatency(double.Parse(text, CultureInfo.InvariantCulture), jitter);
                    foreach (Scenario scenario in new[] { Walk, Run, Fly, VehicleAt(10), VehicleAt(20), VehicleAt(40) })
                    {
                        if (!string.IsNullOrEmpty(only) && !only.Split(',', StringSplitOptions.TrimEntries).Contains(scenario.Name.Split(' ')[0]) && !only.Split(',', StringSplitOptions.TrimEntries).Contains(scenario.Name))
                            continue;
                        all.AddRange(await Measure(scenario, repetitions, retryHarnessFailures: true));   // waits for a quiet machine before each crossing, retries one the harness could not make, stops when the regions stop answering
                    }
                }
            }
            finally
            {
                m_latency = CrossingLatency.None;
            }

            Assert.That(all.Where(run => run.Avatar != null), Is.Not.Empty, "the harness ran");
            TestContext.Out.WriteLine(Table(all));
        }
    }

    /// <summary>
    /// The guards of the crossing measurement (<see cref="CrossingMeasurement"/>) for a scripted vehicle that holds 5 and 10 m/s. About 4.5 minutes (handoff brief 63a3).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingSmoothnessSlowVehicleTests : CrossingMeasurement
    {
        [Test]
        public async Task AVehicleAt5MetresASecond()
        {
            AssertWithin(await Measure(VehicleAt(5)), Guard.Vehicle5);
        }

        [Test]
        public async Task AVehicleAt10MetresASecond()
        {
            AssertWithin(await Measure(VehicleAt(10)), Guard.Vehicle10);
        }
    }

    /// <summary>
    /// The guards of the crossing measurement (<see cref="CrossingMeasurement"/>) for a scripted vehicle that holds 20 and 40 m/s, and one at 20 m/s that crosses at an angle of 30 degrees. About 6 minutes (handoff brief 63a3).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingSmoothnessFastVehicleTests : CrossingMeasurement
    {
        [Test]
        public async Task AVehicleAt20MetresASecond()
        {
            AssertWithin(await Measure(VehicleAt(20)), Guard.Vehicle20);
        }

        [Test]
        public async Task AVehicleAt40MetresASecond()
        {
            AssertWithin(await Measure(VehicleAt(40)), Guard.Vehicle40);
        }

        [Test]
        public async Task AVehicleCrossingAtAnAngle()
        {
            AssertWithin(await Measure(VehicleAt(20, 30)), Guard.VehicleAngled);
        }
    }

    /// <summary>
    /// The guards of a standing rider on the ride platform across the border (handoff brief 63d stage C5, ADR 0050), one for each speed of the platform: 2, 10 and 20 m/s. A guard run is as long as the vehicle guards' (3 sessions,
    /// <c>HALCYON_CROSSING_REPETITIONS</c>; each is an east crossing, asserted, and a west one a minute later, reported); the 16-crossing baseline is <c>CrossingPlatformTests.StandingOnThePlatform</c>. The limits are
    /// <see cref="CrossingMeasurement.Guard.Standing2"/>, <see cref="CrossingMeasurement.Guard.Standing10"/> and <see cref="CrossingMeasurement.Guard.Standing20"/> and the acceptance numbers of the stage; see docs/crossings.md "A standing rider crosses with its ride".
    /// <para>The 2 m/s and 10 m/s guards passed three runs in a row (brief 123 item A5, the displacement carry); the limits are 1.5 times the largest value of the 16-crossing baseline, with the floors of docs/crossings.md. The 20 m/s guard stays <c>[Explicit]</c>: the acceptance (the rider within 0.5 m of its place, no update out of order, every crossing clean) is not met at that speed, and is not relaxed.</para>
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingSmoothnessStandingTests : CrossingMeasurement
    {
        [Test]
        public async Task AStandingRiderOnAPlatformAt2MetresASecond()
        {
            AssertStandingRidersRode(await MeasurePlatform(PlatformRide.Standing, Repetitions, 2.0), CrossingMeasurement.Guard.Standing2);
        }

        [Test]
        public async Task AStandingRiderOnAPlatformAt10MetresASecond()
        {
            AssertStandingRidersRode(await MeasurePlatform(PlatformRide.Standing, Repetitions, 10.0), CrossingMeasurement.Guard.Standing10);
        }

        [Test]
        [Explicit("Not met (brief 123 item A5): in the 16-crossing baseline of the displacement carry 5 east crossings put the rider over 0.5 m from its place and 4 had one of the rider's updates out of order, and a 3-session run of this guard left one rider behind; the guard stays explicit until the deck's hold at the border is carried through (docs/crossings.md).")]
        public async Task AStandingRiderOnAPlatformAt20MetresASecond()
        {
            AssertStandingRidersRode(await MeasurePlatform(PlatformRide.Standing, Repetitions, 20.0), CrossingMeasurement.Guard.Standing20);
        }
    }
}

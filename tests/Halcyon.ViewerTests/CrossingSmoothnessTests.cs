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
}

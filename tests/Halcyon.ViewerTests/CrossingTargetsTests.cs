using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// What ADR 0045 targets, measured (handoff brief 63c-0, docs/crossings.md "What ADR 0045 targets, measured"): characterisations of what the guards of <see cref="CrossingMeasurement"/> do not drive, all <c>[Explicit]</c>, all
    /// printing a table and asserting only that the harness ran: a stop at the border, a turn of a vehicle at the border, and an avatar that crosses wearing scripted attachments. (The 250 ms row, the fourth item, is
    /// <see cref="CrossingSmoothnessFlightTests.TheScenariosWithLatency"/> with <c>HALCYON_CROSSING_LATENCY_MS=250</c>.) Each takes the machine's load before every cell and waits for it to be quiet
    /// (<see cref="CrossingMeasurement.WaitForQuietMachine"/>): the numbers are of timing, and a crossing under a load of 16 does not cross at all (the spike of ADR 0045 did that).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingSmoothnessTargetsTests : CrossingMeasurement
    {
        /// <summary>
        /// A flier (15.36 m/s) and a walker (3.84 m/s), east and west, let go of the forward key (a) in open air 15 m before the border and (b) at the border, when the viewer's own extrapolation has them 1 m past it, at each delay of
        /// <c>HALCYON_CROSSING_LATENCY_MS</c> (default <c>0,50,100</c>), <c>HALCYON_CROSSING_LATENCY_REPETITIONS</c> (3) each way, and (c) timed to the crossing: the placements are <c>HALCYON_CROSSING_STOP_PLACEMENTS</c> (default
        /// <c>open,border,timed</c>) and the bodies <c>HALCYON_CROSSING_STOP_BODIES</c> (<c>fly,walk</c>). Prints the overshoot (from the release to rest), the extra overshoot of (b) over (a), and the controls
        /// blackout (from the viewer's change to the region applying it, minus the one-way delay: the regions log the time they applied a change). A crossing the harness could not make is retried once and said so.
        /// </summary>
        [Test]
        [Explicit("Characterisation, not a guard: a stop in open air and at the border, at 0, 50 and 100 ms one way; prints the tables. About 12 minutes a delay.")]
        public async Task AStopAtTheBorder()
        {
            string[] bodyNames = (Environment.GetEnvironmentVariable("HALCYON_CROSSING_STOP_BODIES") ?? "fly,walk").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool[] bodies = bodyNames.Select(b => b == "fly").ToArray();
            string[] placementNames = (Environment.GetEnvironmentVariable("HALCYON_CROSSING_STOP_PLACEMENTS") ?? "open,border,timed").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            StopPlacement[] placements = placementNames.Select(p => p == "open" ? StopPlacement.OpenAir : p == "border" ? StopPlacement.AtTheBorder : StopPlacement.TimedToTheCrossing).ToArray();
            List<CrossingRun> all = new List<CrossingRun>();
            try
            {
                foreach (double delay in LatenciesFromEnvironment("0,50,100"))
                {
                    m_latency = new CrossingLatency(delay, 0);
                    foreach (bool fly in bodies)
                    {
                        foreach (StopPlacement placement in placements)
                        {
                            double load = await WaitForQuietMachine();
                            Scenario scenario = StopScenario(fly, placement);
                            TestContext.Out.WriteLine("cell: " + scenario.Name + " at " + delay.ToString("0", CultureInfo.InvariantCulture) + " ms, load " + F(load));
                            all.AddRange(await Measure(scenario, CharacterisationRepetitions, retryHarnessFailures: true));
                        }
                    }
                }
            }
            finally
            {
                m_latency = CrossingLatency.None;
            }

            Assert.That(all.Where(run => run.Avatar != null), Is.Not.Empty, "the harness ran");
            TestContext.Out.WriteLine(StopTable(all));
        }

        /// <summary>
        /// The vehicle of crossing-vehicle.lsl at 20 and 40 m/s (<c>HALCYON_CROSSING_TURN_SPEEDS</c>), its driver's rotate-left key going down (a) in open air, early enough for the one-second window to end before the border, and
        /// (b) when the vehicle passes the border by the viewer's view, at <c>HALCYON_CROSSING_LATENCY_MS</c> (default <c>0,100</c>). The script takes the control with <c>llTakeControls</c> and turns left for 0.6 s with the angular
        /// motor. Prints the heading change and sideways offset one second (plus the round trip) after the command, against the open-air turn. If the script never receives the key through the crossing, the heading does not change: that is the finding.
        /// </summary>
        [Test]
        [Explicit("Characterisation, not a guard: a scripted turn of a vehicle in open air and at the border; prints the tables. About 15 minutes a delay.")]
        public async Task ATurnAtTheBorderWithAVehicle()
        {
            double[] speeds = (Environment.GetEnvironmentVariable("HALCYON_CROSSING_TURN_SPEEDS") ?? "20,40").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => double.Parse(t, CultureInfo.InvariantCulture)).ToArray();
            List<CrossingRun> all = new List<CrossingRun>();
            try
            {
                foreach (double delay in LatenciesFromEnvironment("0,100"))
                {
                    m_latency = new CrossingLatency(delay, 0);
                    foreach (double speed in speeds)
                    {
                        foreach (bool atBorder in new[] { false, true })
                        {
                            double load = await WaitForQuietMachine();
                            TestContext.Out.WriteLine("cell: vehicle " + speed + " m/s turn " + (atBorder ? "at the border" : "in open air") + " at " + delay.ToString("0", CultureInfo.InvariantCulture) + " ms, load " + F(load));
                            all.AddRange(await Measure(SteerableVehicle(speed, atBorder), CharacterisationRepetitions, during: TurnAt(atBorder), retryHarnessFailures: true));
                        }
                    }
                }
            }
            finally
            {
                m_latency = CrossingLatency.None;
            }

            Assert.That(all.Where(run => run.Avatar != null), Is.Not.Empty, "the harness ran");
            TestContext.Out.WriteLine(TurnTable(all));
        }

        /// <summary>
        /// An avatar that wears <c>HALCYON_CROSSING_ATTACHMENTS</c> attachments (default 10), <c>HALCYON_CROSSING_SCRIPTED_ATTACHMENTS</c> of them scripted (default 5), walks across the border, east and west, 3 each way, each in a session of its own that wears them first. Prints the arrival's <c>attachments</c> phase and, for each worn script, the time from its start being requested to its running in the region entered (every script is a new asset, so each is compiled for the first time; the first crossing in a region process also carries its warm-up). The question it answers is whether a script pre-warm (ADR 0045) or the bytecode question (ADR 0046) matters.
        /// </summary>
        [Test]
        [Explicit("Characterisation, not a guard: the arrival of an avatar with scripted attachments; prints the table. About 8 minutes.")]
        public async Task AnAvatarWithScriptedAttachmentsCrosses()
        {
            int count = int.TryParse(Environment.GetEnvironmentVariable("HALCYON_CROSSING_ATTACHMENTS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) && c > 0 ? c : 10;
            int scripted = int.TryParse(Environment.GetEnvironmentVariable("HALCYON_CROSSING_SCRIPTED_ATTACHMENTS"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s) && s >= 0 ? s : 5;
            await WaitForQuietMachine();
            List<CrossingRun> runs = await Measure(WalkWithAttachments, CharacterisationRepetitions, setup: visitor => WearAttachments(visitor, count, scripted), retryHarnessFailures: true);

            Assert.That(runs.Where(run => run.Avatar != null), Is.Not.Empty, "the harness ran");
            TestContext.Out.WriteLine(AttachmentsTable(runs));
        }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Compare;
using Halcyon.WireCompare.Kit;
using Halcyon.WireCompare.Leap;
using Halcyon.WireCompare.Signature;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.WireCompare.Tests
{
    /// <summary>
    /// The first run sheet exercises the stage's main feature (F9): no shipped scenario used to turn the viewer's per-update record on, so <c>run walk-wall</c> produced no <c>vrec</c> line and the report's Viewer updates section was empty.
    /// The walking and the idle scenarios now switch it on at the start and off at the end, and a session of the fake viewer shows the whole chain: the driver log, the reduced signature and the comparer's section.
    /// </summary>
    [TestFixture]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public class ShippedScenarioRecordTests
    {
        private const long Base = 1_700_000_000_000_000L;
        private static readonly UUID Agent = new UUID("11111111-2222-3333-4444-555555555555");
        private static readonly UUID Session = new UUID("66666666-7777-8888-9999-aaaaaaaaaaaa");

        [TestCase("walk-wall")]
        [TestCase("walk-flat")]
        [TestCase("idle-60")]
        public void The_walking_and_idle_scenarios_switch_the_record_on_first_and_off_last(string name)
        {
            ScenarioFile s = ScenarioKit.Find(name);
            Assert.That(s.Steps.Select(x => x.Op == "record" ? "record " + (x.On ? "on" : "off") : x.Op).First(), Is.EqualTo("record on"));
            Assert.That(s.Steps.Select(x => x.Op == "record" ? "record " + (x.On ? "on" : "off") : x.Op).Last(), Is.EqualTo("record off"));
            Assert.That(s.Steps.Count(x => x.Op == "record"), Is.EqualTo(2));
            Assert.That(string.Join(" ", s.Manual), Does.Contain("by hand there is no record"), "the manual procedure says what a hand-run lacks");
        }

        [Test]
        public async Task A_session_of_walk_wall_against_the_fake_viewer_yields_vrec_lines_in_the_reduced_signature_and_a_viewer_updates_section_in_the_report()
        {
            await using DriverHarness h = await DriverHarness.Start(v => v.MoveMilliseconds = 20);
            await h.WaitForNotice("ready:");
            h.Viewer.Wire("walk-wall");
            using CancellationTokenSource done = new CancellationTokenSource();
            Task feeder = Task.Run(async () =>
            {
                for (int i = 0; !done.IsCancellationRequested; i++)
                {
                    try
                    {
                        // A walk: 5 cm a step along x, back to the start every 40 steps (a viewer correction is metres at most), the wall clock of the capture's own machine.
                        double x = 201.0 + 0.05 * (i % 40);
                        h.Viewer.Record(new[] { x, 64.0, 33.0 }, new[] { x - 0.01, 64.0, 33.0 }, 5000 + i, t: Base + 100_000 + i * 20_000d);
                    }
                    catch (InvalidOperationException)
                    {
                        // not recording (yet, or any more)
                    }

                    await Task.Delay(2).ConfigureAwait(false);
                }
            });
            await h.WaitForNotice("walk-wall on halcyon: run 1 of 1 complete");
            done.Cancel();
            await feeder;
            DriverLogData data;
            using (StreamReader reader = new StreamReader(h.DriverLogs.Single()))
                data = DriverLogReader.Read(reader);
            Assert.That(data.Complete, Is.True);
            Assert.That(data.Records.Count, Is.GreaterThan(5), "the scenario turned the record on: the log holds the viewer's updates");

            SessionBuilder capture = new SessionBuilder().At(0).Out(Msg.UseCircuitCode(0xC0DE1234, Session, Agent), reliable: true);
            for (int i = 1; i < 400; i++)
                capture.At(i * 20_000L).Out(Msg.AgentUpdate(Agent, Session));
            byte[] bytes = capture.ToPcapng();
            SignatureFile halcyon = Reducer.Reduce(new MemoryStream(bytes), new ReduceOptions { Scenario = "walk-wall", Grid = "halcyon", Run = 1, HalcyonCommit = "abc1234", ViewerRecords = data.Records, DriverMarks = data.Marks });
            SignatureFile other = Reducer.Reduce(new MemoryStream(bytes), new ReduceOptions { Scenario = "walk-wall", Grid = "sl", Run = 1, ViewerRecords = data.Records, DriverMarks = data.Marks });
            Assert.That(halcyon.Records.OfType<ViewerUpdateRecord>().Count(), Is.GreaterThan(5), "the reduced signature has a vrec section");
            Assert.That(SignatureWriter.ToText(halcyon), Does.Contain("\"k\":\"vrec\""));

            CompareResult r = Cmp.Run(SignatureWriter.ToText(halcyon), SignatureWriter.ToText(other), "walk-wall");
            Match line = Regex.Match(r.Report, @"Viewer updates: (\d+) applied and \d+ stale on A, (\d+) applied and \d+ stale on B");
            Assert.That(line.Success, Is.True, "the section is in the report");
            Assert.That(int.Parse(line.Groups[1].Value), Is.GreaterThan(5));
            Assert.That(int.Parse(line.Groups[2].Value), Is.GreaterThan(5));
        }
    }
}

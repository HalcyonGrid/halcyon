using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Walking over the border on the seed world's two bridges (handoff: the crossing bridge of the owner's request of 2026-11-19). Two regions next to each other are started with the seed world's
    /// own archives (<c>Halcyon.SeedBuilder</c> writes them, as <c>mise run seed:build</c> does): region A and region B, with the trench under the border, the border path (tiles that each region owns
    /// and that meet at the border) at y = 128, and the crossing bridge (two overlapped planks, one in each region, the one in B transparent) at y = 122. A headless viewer logs in in region A, walks east
    /// over the border and back, at walking pace and at running pace, once along each bridge, with the viewer's own movement controls, and records every update of its avatar's position.
    ///
    /// What is asserted is the fall a crossing can have: the avatar stays at the height of the bridge (within a small bound, not the metres of the trench) through the whole crossing, ends each leg standing on
    /// the bridge, and really changed region each way. The numbers (lowest height, the bridge height, how many updates, the region that sent each) are written to the test output. The trench is 5 m deep and an
    /// avatar that falls through lands on its floor, 5 m lower: no judgement about "a small dip" is needed to tell it from standing on the bridge.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("CrossingMeasurement")]
    public class CrossingBridgeTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private const float PathY = 128f, BridgeY = 122f;

        /// <summary>The bridge surface's height in metres (land 25 m and a plank 0.2 m thick on it), and how far below the standing height an avatar may dip through a crossing.</summary>
        private const double SurfaceZ = 25.2, TrenchFloorZ = 20.0, SmallDip = 0.35;

        private ChildProcess m_regionA, m_regionB;
        private string m_nameA, m_nameB, m_seedDirectory;

        [OneTimeSetUp]
        public async Task StartTheSeedWorldInTwoRegions()
        {
            m_seedDirectory = Path.Combine(Path.GetTempPath(), "halcyon-crossing-" + Guid.NewGuid().ToString("N"));
            using (ChildProcess builder = new ChildProcess("Halcyon.SeedBuilder", HalcyonDatabase.RepositoryRoot, "--content", Path.Combine("deploy", "compose", "seed"), "--output", m_seedDirectory))
            {
                Assert.That(builder.WaitForExit(TimeSpan.FromMinutes(2)), Is.True, "the seed builder did not finish\n" + builder.OutputTail());
                Assert.That(builder.ExitCode, Is.EqualTo(0), builder.OutputTail());
            }

            int x = TestGrid.UniqueRegionXBlock(6) + 2;   // two unused locations on each side
            m_nameA = "Bridge A " + x;
            m_nameB = "Bridge B " + (x + 1);
            m_regionB = await World.StartRegion(m_nameB, x + 1, config => config.Configs["Startup"].Set("seed_oar", Path.Combine(m_seedDirectory, "region-b.oar")));
            m_regionA = await World.StartRegion(m_nameA, x, config => config.Configs["Startup"].Set("seed_oar", Path.Combine(m_seedDirectory, "region-a.oar")));
        }

        [OneTimeTearDown]
        public void RemoveTheArchives()
        {
            if (m_seedDirectory != null && Directory.Exists(m_seedDirectory))
                Directory.Delete(m_seedDirectory, true);
        }

        /// <summary>One report of the avatar's own position: when it arrived, which region sent it, and where it is in global metres.</summary>
        private readonly record struct Report(double T, string Region, double X, double Y, double Z, double Vx, double Vz);

        private sealed class Walk : IDisposable
        {
            private readonly GridClient m_client;
            private readonly Stopwatch m_clock = Stopwatch.StartNew();
            private readonly List<Report> m_reports = new List<Report>();

            private readonly double m_originX, m_originY;

            /// <summary>Reports are in metres from the south-west corner of the first region (region A: the shift is 0 for a session that logged in there and -256 for one that logged in to B), so that region A's x is 0 to 256 and region B's is 256 to 512.</summary>
            public Walk(GridClient client, double originShiftX)
            {
                m_client = client;
                Utils.LongToUInts(client.Network.CurrentSim.Handle, out uint originX, out uint originY);
                m_originX = originX + originShiftX;
                m_originY = originY;
                client.Objects.TerseObjectUpdate += Terse;
                client.Self.Movement.UpdateInterval = 0;   // this session sends its own updates, when it says
            }

            public double Now { get { return m_clock.Elapsed.TotalSeconds; } }

            private void Add(Simulator sim, Vector3 position, Vector3 velocity)
            {
                Utils.LongToUInts(sim.Handle, out uint west, out uint south);
                lock (m_reports)
                    m_reports.Add(new Report(Now, sim.Name, west - m_originX + position.X, south - m_originY + position.Y, position.Z, velocity.X, velocity.Z));
            }

            private void Terse(object sender, TerseObjectUpdateEventArgs e)
            {
                if (e.Update.Avatar)
                    Add(e.Simulator, e.Update.Position, e.Update.Velocity);
            }

            public Report[] Reports { get { lock (m_reports) return m_reports.ToArray(); } }

            public Report Last { get { lock (m_reports) return m_reports.Count == 0 ? default : m_reports[^1]; } }

            /// <summary>Sends one AgentUpdate with these flags, the body facing <paramref name="yaw"/> radians (0 is east), as a viewer does for a held key.</summary>
            public void Send(AgentManager.ControlFlags flags, double yaw, bool alwaysRun)
            {
                AgentManager.AgentMovement movement = m_client.Self.Movement;
                movement.BodyRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)yaw);
                movement.HeadRotation = movement.BodyRotation;
                movement.Camera.SetPositionOrientation(m_client.Self.SimPosition + new Vector3(0, 0, 1), 0f, 0f, (float)yaw);
                if (movement.AlwaysRun != alwaysRun)
                    movement.AlwaysRun = alwaysRun;
                movement.ResetControlFlags();
                movement.AtPos = flags.HasFlag(AgentManager.ControlFlags.AGENT_CONTROL_AT_POS);
                movement.FastAt = flags.HasFlag(AgentManager.ControlFlags.AGENT_CONTROL_FAST_AT);
                movement.SendUpdate(false);
            }

            public void Dispose()
            {
                m_client.Objects.TerseObjectUpdate -= Terse;
            }
        }

        private const AgentManager.ControlFlags WalkFlags = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;
        private const AgentManager.ControlFlags RunFlags = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | AgentManager.ControlFlags.AGENT_CONTROL_FAST_AT;

        /// <summary>Holds forward (facing east or west) until the avatar's global x is past <paramref name="targetX"/> or the time runs out; then releases and lets it come to rest. Returns the reports of the leg.</summary>
        private async Task<Report[]> Leg(Walk walk, bool east, double targetX, bool run)
        {
            int before = walk.Reports.Length;
            double began = walk.Now;
            double yaw = east ? 0.0 : Math.PI;
            while (walk.Now - began < 90)
            {
                // The region sends an update when the avatar's motion changes, not while it walks steadily (the viewer extrapolates), so where the avatar is now is its last report plus the time since at the velocity it gave.
                Report last = walk.Last;
                double now = last.X + last.Vx * (walk.Now - last.T);
                if (walk.Reports.Length > before && (east ? now >= targetX : now <= targetX))
                    break;
                walk.Send(run ? RunFlags : WalkFlags, yaw, run);
                await Task.Delay(100);
            }

            // Released: the region reports the avatar standing (a change of motion). Wait for that report, which is from the region the avatar stopped in, not for a fixed time:
            // the reports of a steadily walking avatar are few and the stop can be a second or more behind.
            double released = walk.Now;
            walk.Send(AgentManager.ControlFlags.NONE, yaw, run);
            // An avatar released just over the border is reported by the region it was in until the crossing has happened: wait for the report from the region its x is in.
            while (walk.Now - released < 15 && !(walk.Last.T > released && Math.Abs(walk.Last.Vx) < 0.1 && (walk.Last.X < 256) == (walk.Last.Region == m_nameA)))
            {
                walk.Send(AgentManager.ControlFlags.NONE, yaw, run);
                await Task.Delay(100);
            }
            await Task.Delay(500);
            return walk.Reports.Skip(before).ToArray();
        }

        private static string Summary(string label, Report[] leg, double lowest, double baseline)
        {
            StringBuilder text = new StringBuilder();
            text.AppendFormat("{0}: {1} reports, regions {2}, x {3:0.0} to {4:0.0}, standing z {5:0.00}, lowest z across the crossing {6:0.00} (dip {7:0.00}), ends at z {8:0.00}",
                label, leg.Length, string.Join("/", leg.Select(r => r.Region).Distinct()), leg.First().X, leg.Last().X, baseline, lowest, baseline - lowest, leg.Last().Z);
            return text.ToString();
        }

        /// <summary>
        /// Walks a lane over the border four times: east at walking pace, west at walking pace, east running, west running, asserting that the avatar never falls. Each crossing is the first of a
        /// session of its own (a new account, logged in on the side it starts from): LibreMetaverse 3.3.0 does not always send the new region its <c>CompleteAgentMovement</c> after the second or third
        /// crossing of one session (the region logs the handover and then waits for a message that does not come), which is the harness's client and not what is under test.
        /// </summary>
        private async Task WalkTheLane(string label, float laneY, bool noHitch)
        {
            foreach ((bool run, bool east, double target, string name) in new[]
            {
                (false, true, 268.0, "walking east, A to B"), (false, false, 244.0, "walking west, B to A"),
                (true, true, 264.0, "running east, A to B"), (true, false, 248.0, "running west, B to A"),
            })
            {
                // East legs start 20 m west of the border (A 236); west legs 20 m east of it (B 20): both on the bridge, whose planks run from global x 228 to 284.
                string home = east ? m_nameA : m_nameB, other = east ? m_nameB : m_nameA;
                ViewerAccount account = await World.CreateReturningAccount();
                await using (ViewerSession viewer = await ViewerSession.LogIn(World, account, "uri:" + home + "&" + (east ? 236 : 20) + "&" + laneY + "&27", client => EventQueueTap.Attach(client, connectNeighbours: true)))
                {
                    Assert.That(await EventQueueTap.WaitForSimulator(viewer.Client, other), Is.Not.Null, "the viewer did not connect to " + other + "\n" + World.Logs(m_regionB));
                    await Task.Delay(4000);   // the avatar has finished arriving and has landed

                    using (Walk walk = new Walk(viewer.Client, east ? 0 : -256))
                    {
                        Report[] leg = await Leg(walk, east, target, run);
                        Assert.That(leg, Is.Not.Empty, label + " " + name + ": the viewer heard nothing from its avatar\n" + World.Logs(m_regionA));

                        // The window of the crossing: 12 m each side of the border (global x 256). The baseline is the height of the avatar standing on the bridge, away from it.
                        Report[] near = leg.Where(r => Math.Abs(r.X - 256) <= 12).ToArray();
                        Report[] away = leg.Where(r => Math.Abs(r.X - 256) > 14).ToArray();
                        double baseline = away.Length > 0 ? Median(away.Select(r => r.Z)) : leg.First().Z;
                        double lowest = near.Length > 0 ? near.Min(r => r.Z) : double.NaN;
                        TestContext.Out.WriteLine(Summary(label + " " + name, leg, lowest, baseline));
                        TestContext.Out.WriteLine("  trace within 14 m of the border (t, region, x, z, vz): " + string.Join("; ", leg.Where(r => Math.Abs(r.X - 256) <= 14).Select(r => string.Format("{0:0.00} {1} {2:0.00} {3:0.00} {4:0.00}", r.T, r.Region.Split(' ')[1], r.X, r.Z, r.Vz))));
                        double[] gaps = leg.Skip(1).Select((r, i) => r.T - leg[i].T).OrderBy(g => g).ToArray();
                        TestContext.Out.WriteLine("  seconds between reports: median {0:0.00}, 90% {1:0.00}, longest {2:0.00}", gaps[gaps.Length / 2], gaps[gaps.Length * 9 / 10], gaps[^1]);

                        Assert.That(near, Is.Not.Empty, label + " " + name + ": no reports near the border");
                        Assert.That(leg.Select(r => r.Region).Distinct(), Is.EquivalentTo(new[] { m_nameA, m_nameB }), label + " " + name + ": the avatar crossed the border, so both regions sent its updates\n" + string.Join("\n", leg.Select(r => string.Format("{0:0.00} {1} {2:0.00},{3:0.00},{4:0.00} v {5:0.00},{6:0.00}", r.T, r.Region, r.X, r.Y, r.Z, r.Vx, r.Vz))) + "\n" + CrossingLog(viewer.Client));
                        Assert.That(leg.Min(r => r.Z), Is.GreaterThan(TrenchFloorZ + 3.0), label + " " + name + ": the avatar fell into the trench");
                        Assert.That(baseline - lowest, Is.LessThanOrEqualTo(SmallDip), label + " " + name + ": dipped below the bridge at the crossing");
                        Assert.That(leg.Last().Z, Is.GreaterThan(baseline - SmallDip), label + " " + name + ": does not end standing on the bridge");
                        Assert.That(leg.Last().Y, Is.InRange(laneY - 1.5, laneY + 1.5), label + " " + name + ": left the lane");
                        Assert.That(east ? leg.Last().X >= target - 1.0 : leg.Last().X <= target + 1.0, Is.True, label + " " + name + ": stopped short, at x " + leg.Last().X);
                        Assert.That(leg.Last().X, Is.InRange(229, 283), label + " " + name + ": ended off the bridge's planks, so its height says nothing");
                        double fastest = leg.Max(r => Math.Abs(r.Vz));
                        if (fastest >= 1.5)
                            TestContext.Out.WriteLine("  HITCH at the crossing: a vertical speed of {0:0.00} m/s reported (the avatar dipped {1:0.00} m before the handover caught it)", fastest, baseline - lowest);
                        if (noHitch)
                            Assert.That(fastest, Is.LessThan(1.5), label + " " + name + ": a vertical velocity a walker on a flat bridge does not have (the start of a fall)");
                    }
                }
            }
        }

        /// <summary>The lines of the two regions' logs that are about a crossing, for a failure message.</summary>
        private string CrossingLog(GridClient client)
        {
            Func<string, string> pick = text => string.Join("\n", text.Split('\n').Where(l => l.Contains("ross") || l.Contains("ransit") || l.Contains("REMOTEPRESENCE")).TakeLast(40));
            string sims = "client: current " + client.Network.CurrentSim.Name + "; simulators " + string.Join(", ", client.Network.Simulators.Select(s => s.Name + (s.Connected ? " up" : " down") + (s.HandshakeComplete ? " handshaken" : "")));
            string tail(string text) { return string.Join("\n", text.Split('\n').TakeLast(25)); }
            return sims + "\nregion A log:\n" + pick(m_regionA.Output()) + "\n--tail\n" + tail(m_regionA.Output()) + "\nregion B log:\n" + pick(m_regionB.Output()) + "\n--tail\n" + tail(m_regionB.Output());
        }

        private static double Median(IEnumerable<double> values)
        {
            double[] sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }

        [Test]
        public async Task WalkingAndRunningOverTheBorderOnThePathOfTilesEachRegionOwnsNeverDropsTheAvatar()
        {
            await WalkTheLane("path of tiles (y 128)", PathY, noHitch: false);
        }

        [Test]
        public async Task WalkingAndRunningOverTheBorderOnTheTwoOverlappedPlanksNeverDropsTheAvatarFromEitherSide()
        {
            await WalkTheLane("overlapped planks (y 122)", BridgeY, noHitch: true);
        }
    }
}

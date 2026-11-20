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

            /// <summary>Reports are in metres from the south-west corner of the first region (the one the avatar logged in to), so that region A's x is 0 to 256 and region B's is 256 to 512.</summary>
            public Walk(GridClient client)
            {
                m_client = client;
                Utils.LongToUInts(client.Network.CurrentSim.Handle, out uint originX, out uint originY);
                m_originX = originX;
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

        /// <summary>Walks a lane from region A east over the border and back at walking pace, then the same at running pace, asserting the avatar never falls.</summary>
        private async Task WalkTheLane(string label, float laneY)
        {
            ViewerAccount account = await World.CreateReturningAccount();
            EventQueueTap tap = null;
            await using (ViewerSession viewer = await ViewerSession.LogIn(World, account, "uri:" + m_nameA + "&232&" + laneY + "&27", client => tap = EventQueueTap.Attach(client, connectNeighbours: true)))
            {
                Assert.That(await EventQueueTap.WaitForSimulator(viewer.Client, m_nameB), Is.Not.Null, "the viewer did not connect to region B\n" + World.Logs(m_regionB));
                await Task.Delay(4000);   // the avatar has finished arriving and has landed

                using (Walk walk = new Walk(viewer.Client))
                {
                    Assert.That(m_nameA, Is.EqualTo(viewer.Client.Network.CurrentSim.Name));
                    foreach ((bool run, bool east, double target, string name) in new[]
                    {
                        (false, true, 268.0, "walking east, A to B"), (false, false, 244.0, "walking west, B to A"),
                        (true, true, 264.0, "running east, A to B"), (true, false, 248.0, "running west, B to A"),
                    })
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
                        Assert.That(leg.Select(r => r.Region).Distinct(), Is.EquivalentTo(new[] { m_nameA, m_nameB }), label + " " + name + ": the avatar crossed the border, so both regions sent its updates");
                        Assert.That(leg.Min(r => r.Z), Is.GreaterThan(TrenchFloorZ + 3.0), label + " " + name + ": the avatar fell into the trench");
                        Assert.That(baseline - lowest, Is.LessThanOrEqualTo(SmallDip), label + " " + name + ": dipped below the bridge at the crossing");
                        Assert.That(leg.Last().Z, Is.GreaterThan(baseline - SmallDip), label + " " + name + ": does not end standing on the bridge");
                        Assert.That(leg.Last().Y, Is.InRange(laneY - 1.5, laneY + 1.5), label + " " + name + ": left the lane");
                        Assert.That(east ? leg.Last().X >= target - 1.0 : leg.Last().X <= target + 1.0, Is.True, label + " " + name + ": stopped short, at x " + leg.Last().X);
                        Assert.That(leg.Last().X, Is.InRange(229, 283), label + " " + name + ": ended off the bridge's planks, so its height says nothing");
                        Assert.That(leg.Max(r => Math.Abs(r.Vz)), Is.LessThan(1.5), label + " " + name + ": a vertical velocity a walker on a flat bridge does not have (a fall)");
                    }
                }
            }
        }

        private static double Median(IEnumerable<double> values)
        {
            double[] sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }

        [Test]
        public async Task WalkingAndRunningOverTheBorderOnThePathOfTilesEachRegionOwnsNeverDropsTheAvatar()
        {
            await WalkTheLane("path of tiles (y 128)", PathY);
        }

        [Test]
        public async Task WalkingAndRunningOverTheBorderOnTheTwoOverlappedPlanksNeverDropsTheAvatarFromEitherSide()
        {
            await WalkTheLane("overlapped planks (y 122)", BridgeY);
        }
    }
}

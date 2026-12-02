using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// Click-to-walk as a viewer's "Go here" does it: the <c>autopilot</c> generic message (the client's own <c>AutoPilotLocal</c>, so the real wire message), after which the region walks the avatar. The region's
    /// walk is a straight line to the target with no path-finding; what these tests pin is the observable result for a viewer: where the avatar ends and in how long, how straight its path is, that a movement
    /// control of its own stops it at once, and that a wall in the way stops it in front of the wall.
    /// </summary>
    [TestFixture]
    public class AutopilotTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private readonly record struct Fix(double T, Vector3 Position);

        /// <summary>Logs in, goes to the open ground of the test region and waits for the avatar to settle on it.</summary>
        private static async Task<ViewerSession> Start(float x, float y)
        {
            ViewerAccount account = await World.CreateAccount();
            ViewerSession viewer = await ViewerSession.LogIn(World, account);
            await Task.Delay(4000);   // the avatar has finished arriving
            Simulator sim = viewer.Client.Network.CurrentSim;
            bool arrived = await viewer.Client.Self.TeleportAsync(sim.Handle, new Vector3(x, y, 40f));
            Assert.That(arrived, Is.True, "The teleport failed: " + viewer.Client.Self.TeleportMessage + "\n" + World.Logs());
            await Settle(viewer);
            return viewer;
        }

        /// <summary>Waits until the avatar has not changed height for a second (it has landed).</summary>
        private static async Task Settle(ViewerSession viewer)
        {
            float last = float.NaN;
            int steady = 0;
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (steady < 10)
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "the avatar never settled; at " + viewer.Client.Self.SimPosition);
                float z = viewer.Client.Self.SimPosition.Z;
                steady = Math.Abs(z - last) < 0.02f ? steady + 1 : 0;
                last = z;
                await Task.Delay(100);
            }
        }

        private static double Horizontal(Vector3 a, Vector3 b)
        {
            return Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        }

        /// <summary>The distance of a point from the straight line through two others, on the horizontal plane.</summary>
        private static double Deviation(Vector3 from, Vector3 to, Vector3 point)
        {
            double dx = to.X - from.X, dy = to.Y - from.Y;
            double length = Math.Sqrt(dx * dx + dy * dy);
            return Math.Abs(dx * (from.Y - point.Y) - (from.X - point.X) * dy) / length;
        }

        /// <summary>Samples the avatar's position every 100 ms until <paramref name="done"/> or <paramref name="seconds"/> pass.</summary>
        private static async Task<List<Fix>> Record(ViewerSession viewer, double seconds, Func<List<Fix>, bool> done)
        {
            List<Fix> fixes = new List<Fix>();
            DateTime began = DateTime.UtcNow;
            while ((DateTime.UtcNow - began).TotalSeconds < seconds)
            {
                fixes.Add(new Fix((DateTime.UtcNow - began).TotalSeconds, viewer.Client.Self.SimPosition));
                if (done(fixes))
                    break;
                await Task.Delay(100);
            }
            return fixes;
        }

        /// <summary>True when the last <paramref name="seconds"/> of the record moved less than <paramref name="metres"/>.</summary>
        private static bool Still(List<Fix> fixes, double seconds, double metres)
        {
            Fix last = fixes[^1];
            Fix then = fixes.FirstOrDefault(f => last.T - f.T <= seconds);
            return last.T >= seconds && Horizontal(then.Position, last.Position) < metres;
        }

        [Test]
        public async Task GoHereWalksTheAvatarInAStraightLineToTheTarget()
        {
            await using (ViewerSession viewer = await Start(60f, 128f))
            {
                Vector3 from = viewer.Client.Self.SimPosition;
                Vector3 target = new Vector3(130f, 140f, from.Z);

                viewer.Client.Self.AutoPilotLocal((int)target.X, (int)target.Y, target.Z);
                List<Fix> fixes = await Record(viewer, 60, f => f.Count > 20 && Horizontal(f[^1].Position, target) < 0.8 && Still(f, 1.0, 0.1));

                Vector3 end = viewer.Client.Self.SimPosition;
                double distance = Horizontal(from, target);
                double took = fixes[^1].T;
                double maxDeviation = fixes.Max(f => Deviation(from, target, f.Position));
                TestContext.Out.WriteLine("from {0} to {1}: {2:0.0} m, ended at {3} ({4:0.00} m short), {5:0.0} s, {6:0.0} m/s on average, at most {7:0.00} m off the line", from, target, distance, end, Horizontal(end, target), took, distance / took, maxDeviation);

                // The region walks at the speed of a held key (AutoWalkPresenceTests.TheWalkPushesAtTheSpeedOfAHeldKey), which is the avatar's own gait (ADR physics/0007 item 8): sqrt(0.25 g L) for its hip height L,
                // from the shape this viewer sent (the starter outfit's: 1.57 m/s), with the region's default gravity. Measured on this line, which climbs 18 m over 71 m (cos 14 degrees is 0.97 of the speed along
                // the ground), with the traction-limited start and stop and the second of standing the record ends with: 47.6 s, 1.5 m/s on average, 0.95 of the walk. The bound is 0.85 of the walk plus 3 s.
                // Before the gait (2026-11-24) the walk was 3.84 m/s and this bound was 2.8 m/s. The region's earlier handling of the message (the scripted attachment's move-to-target, which steered only when
                // a viewer update arrived) went at about 0.55 of the walk and 0.73 m off the line on this same walk, which these bounds refuse.
                const double Gravity = 9.8;   // the region's default ([Physics] gravity), which the test grid keeps
                double walk = Halcyon.Framework.AvatarBody.WalkSpeed(Halcyon.Framework.AvatarBody.HipHeight(viewer.Client.Appearance.MyVisualParameters), (float)Gravity);
                TestContext.Out.WriteLine("the avatar's walk: {0:0.00} m/s (hip height {1:0.000} m)", walk, Halcyon.Framework.AvatarBody.HipHeight(viewer.Client.Appearance.MyVisualParameters));
                Assert.That(Horizontal(end, target), Is.LessThan(1.5), "the avatar ends within 1.5 m of the target (the region's tolerance is 0.75 m); ended at " + end);
                Assert.That(took, Is.GreaterThan(distance / (2.0 * walk * 1.1)), "not faster than a run (twice the walk)");
                Assert.That(took, Is.LessThan(distance / (0.85 * walk) + 3.0), "in the time of a walk: the average speed is at least 0.85 of the avatar's walk, " + (0.85 * walk).ToString("0.00") + " m/s");
                // 0.7 m, not 0.6: at the gait's 1.5 m/s the walk measured 0.61 m off the line on this 71 m climb (a viewer update every step steers a slower walk a little less finely); the scripted attachment's steering this replaced was 0.73 m off, which 0.7 still refuses.
                Assert.That(maxDeviation, Is.LessThan(0.7), "a straight line: the most the path is off it");
            }
        }

        /// <summary>The seconds until the record first comes within <paramref name="metres"/> of the point, or NaN.</summary>
        private static double TimeWithin(List<Fix> fixes, Vector3 point, double metres)
        {
            Fix hit = fixes.FirstOrDefault(f => Horizontal(f.Position, point) < metres);
            return hit.T > 0 ? hit.T : double.NaN;
        }

        [Test]
        public async Task GoHereRunsWhenAlwaysRunIsOnAndSoGoesFasterThanAWalk()
        {
            await using (ViewerSession viewer = await Start(60f, 100f))
            {
                Vector3 from = viewer.Client.Self.SimPosition;
                Vector3 target = new Vector3(130f, 100f, from.Z);
                double distance = Horizontal(from, target);

                viewer.Client.Self.AutoPilotLocal((int)target.X, (int)target.Y, target.Z);
                List<Fix> walked = await Record(viewer, 60, f => Horizontal(f[^1].Position, target) < 2.5);
                Assert.That(Horizontal(viewer.Client.Self.SimPosition, target), Is.LessThan(2.5), "the walk arrived");
                double walkTime = TimeWithin(walked, target, 2.5);

                // Back again, with always-run on: the region runs the avatar, as it does for a held key.
                await Task.Delay(1500);
                viewer.Client.Self.Movement.AlwaysRun = true;
                viewer.Client.Self.Movement.SendUpdate(true);
                await Task.Delay(500);
                viewer.Client.Self.AutoPilotLocal((int)from.X, (int)from.Y, from.Z);
                List<Fix> ran = await Record(viewer, 60, f => Horizontal(f[^1].Position, from) < 2.5);
                Assert.That(Horizontal(viewer.Client.Self.SimPosition, from), Is.LessThan(2.5), "the run arrived");
                double runTime = TimeWithin(ran, from, 2.5);

                TestContext.Out.WriteLine("walk {0:0.0} s ({1:0.0} m/s), run {2:0.0} s ({3:0.0} m/s) over {4:0.0} m (to within 2.5 m)", walkTime, distance / walkTime, runTime, distance / runTime, distance);
                Assert.That(distance / runTime, Is.GreaterThan(1.5 * distance / walkTime), "the run is at least half as fast again as the walk");
            }
        }

        [Test]
        public async Task AMovementControlOfTheAvatarsOwnStopsTheWalk()
        {
            await using (ViewerSession viewer = await Start(60f, 160f))
            {
                Vector3 from = viewer.Client.Self.SimPosition;
                Vector3 target = new Vector3(200f, 160f, from.Z);

                viewer.Client.Self.AutoPilotLocal((int)target.X, (int)target.Y, target.Z);
                await Task.Delay(3000);
                Assert.That(Horizontal(viewer.Client.Self.SimPosition, from), Is.GreaterThan(3.0), "the walk is under way");

                // One tap of the back key and then no key: a viewer's update.
                AgentManager.AgentMovement movement = viewer.Client.Self.Movement;
                movement.AtNeg = true;
                movement.SendUpdate(true);
                await Task.Delay(100);
                movement.AtNeg = false;
                movement.SendUpdate(true);

                await Task.Delay(1500);   // it comes to rest
                List<Fix> after = await Record(viewer, 6, f => false);
                Vector3 end = viewer.Client.Self.SimPosition;
                TestContext.Out.WriteLine("from {0}, stopped at {1}, {2:0.0} m from the target; moved {3:0.00} m in the last 6 s", from, end, Horizontal(end, target), Horizontal(after[0].Position, after[^1].Position));

                Assert.That(Horizontal(after[0].Position, after[^1].Position), Is.LessThan(0.3), "the avatar stands still: the walk was cancelled, not resumed");
                Assert.That(Horizontal(end, target), Is.GreaterThan(30.0), "far short of the target");
            }
        }

        [Test]
        public async Task AWallAcrossTheLineStopsTheAvatarInFrontOfIt()
        {
            await using (ViewerSession viewer = await Start(60f, 200f))
            {
                Vector3 from = viewer.Client.Self.SimPosition;
                Simulator sim = viewer.Client.Network.CurrentSim;
                float wallX = 90f;
                Vector3 target = new Vector3(130f, 200f, from.Z);

                // A wall 1 m thick, 12 m wide and 12 m high across the line between them, whose near face is at x = 89.5.
                List<Primitive> seen = new List<Primitive>();
                viewer.Client.Objects.ObjectUpdate += (s, e) => { lock (seen) { if (e.Prim.OwnerID == viewer.Account.Id || e.Prim.Properties?.OwnerID == viewer.Account.Id) seen.Add(e.Prim); } };
                viewer.Client.Objects.AddPrim(sim, RegionTests.Box(), UUID.Zero, new Vector3(wallX, 200f, from.Z + 5f), new Vector3(1f, 12f, 12f), Quaternion.Identity);
                await LoginTests.WaitFor(() => { lock (seen) return seen.Count > 0; }, "the wall to be rezzed");
                await Task.Delay(1500);   // its physics shape is made

                viewer.Client.Self.AutoPilotLocal((int)target.X, (int)target.Y, target.Z);
                List<Fix> fixes = await Record(viewer, 40, f => f.Count > 20 && Still(f, 4.0, 0.15));

                Vector3 end = viewer.Client.Self.SimPosition;
                double furthest = fixes.Max(f => f.Position.X);
                TestContext.Out.WriteLine("from {0} towards {1}, wall's near face at x = {2}; stopped at {3} after {4:0.0} s; furthest x {5:0.00}", from, target, wallX - 0.5f, end, fixes[^1].T, furthest);

                Assert.That(furthest, Is.LessThan(wallX - 0.5), "the avatar never got through (or into) the wall");
                Assert.That(end.X, Is.GreaterThan(wallX - 3.0), "it walked up to the wall: stopped at " + end);
                Assert.That(Horizontal(end, target), Is.GreaterThan(30.0), "and stopped there, short of the target");
                Assert.That(Still(fixes, 4.0, 0.15), Is.True, "it came to rest");
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A rider whose viewer is late through two borders (ADR 0048 point 4): three regions in a row, a scripted sled that holds 20 m/s east, and a driver whose viewer's handling of <c>CrossedRegion</c> is held back for
    /// longer than the sled takes to cross the second region, so that the vehicle has crossed both borders (its avatar is held in the third region) before the viewer's <c>CompleteAgentMovement</c> reaches the first. What a
    /// viewer then does is what the regions send it: the first region asks along its pointer and sends it a <c>TeleportFinish</c> to the third, whose circuit for it takes the held avatar over. The headless viewer follows a
    /// <c>TeleportFinish</c> as a viewer does. The test asserts what the regions did (the second sent the late viewer on to the third, the third's held avatar was taken over by it) and that the viewer was sent a TeleportFinish; where the headless viewer ends is printed, not asserted; it prints what the regions logged of the crossings (agent ids only).
    /// Explicit: it is a characterisation of a path that needs a slow viewer, and takes about four minutes.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("CrossingMeasurement")]
    public class CrossingHeldBackViewerTests
    {
        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private ChildProcess m_regionA, m_regionB, m_regionC;
        private string m_nameA, m_nameB, m_nameC, m_seedDirectory;

        /// <summary>How much each region had printed when a test began. The regions run for the whole class (<see cref="StartThreeRegionsInARow"/>), so a test that read all of a log would find what an earlier test of the class made them print and pass or fail by the order the tests ran in.</summary>
        private (int A, int B, int C) Marks()
        {
            return (m_regionA.Output().Length, m_regionB.Output().Length, m_regionC.Output().Length);
        }

        /// <summary>What <paramref name="region"/> printed after <paramref name="mark"/>.</summary>
        private static string Since(ChildProcess region, int mark)
        {
            string all = region.Output();
            return mark >= all.Length ? string.Empty : all.Substring(mark);
        }

        [OneTimeSetUp]
        public async Task StartThreeRegionsInARow()
        {
            m_seedDirectory = Path.Combine(Path.GetTempPath(), "halcyon-held-back-" + Guid.NewGuid().ToString("N"));
            using (ChildProcess builder = new ChildProcess("Halcyon.SeedBuilder", HalcyonDatabase.RepositoryRoot, "--content", Path.Combine("deploy", "compose", "seed"), "--output", m_seedDirectory))
            {
                Assert.That(builder.WaitForExit(TimeSpan.FromMinutes(2)), Is.True, "the seed builder did not finish\n" + builder.OutputTail());
                Assert.That(builder.ExitCode, Is.EqualTo(0), builder.OutputTail());
            }

            int blockX = TestGrid.UniqueRegionXBlock(6) + 2;
            m_nameA = "Held back A " + blockX;
            m_nameB = "Held back B " + (blockX + 1);
            m_nameC = "Held back C " + (blockX + 2);
            m_regionB = await World.StartRegion(m_nameB, blockX + 1, config =>
            {
                config.Configs["Startup"].Set("seed_oar", Path.Combine(m_seedDirectory, "region-b.oar"));
                config.Configs["Startup"].Set("AllowScriptCrossing", true);
            });
            m_regionA = await World.StartRegion(m_nameA, blockX, config =>
            {
                config.Configs["Startup"].Set("seed_oar", Path.Combine(m_seedDirectory, "region-a.oar"));
                config.Configs["Startup"].Set("AllowScriptCrossing", true);
            });
            m_regionC = await World.StartRegion(m_nameC, blockX + 2, config =>
            {
                config.Configs["Startup"].Set("AllowScriptCrossing", true);
            });
        }

        [OneTimeTearDown]
        public void RemoveTheArchives()
        {
            if (m_seedDirectory != null && Directory.Exists(m_seedDirectory))
                Directory.Delete(m_seedDirectory, true);
        }

        /// <summary>The viewer's handling of <c>CrossedRegion</c> is held for this long (as the harness does for a delay of the network, <see cref="CrossingMeasurement"/>): its <c>CompleteAgentMovement</c> to the new region is sent after it.</summary>
        private static void HoldCrossedRegion(GridClient client, TimeSpan hold)
        {
            System.Reflection.MethodInfo method = typeof(AgentManager).GetMethod("CrossedRegionEventHandler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, "LibreMetaverse's handler of CrossedRegion (this harness is written for 3.3.0)");
            Caps.EventQueueCallback original = (Caps.EventQueueCallback)Delegate.CreateDelegate(typeof(Caps.EventQueueCallback), client.Self, method);
            client.Network.UnregisterEventCallback("CrossedRegion", original);
            client.Network.RegisterEventCallback("CrossedRegion", (name, message, simulator) =>
            {
                System.Threading.Thread.Sleep(hold);
                original(name, message, simulator);
            });
        }

        [Test]
        [Explicit("Characterisation: a driver whose viewer is held back for 20 s while the sled crosses two borders at 20 m/s; prints what the regions logged. About 4 minutes.")]
        public async Task ADriverWhoseViewerArrivesAfterTheSledHasCrossedTwoBorders()
        {
            const double speed = 20.0;
            TimeSpan hold = TimeSpan.FromSeconds(20);
            var marks = Marks();
            ViewerAccount account = await World.CreateReturningAccount();
            string start = string.Format(CultureInfo.InvariantCulture, "{0:0}&{1:0}&{2:0}", 200, 128, 30);   // 56 m from the east border of the first region
            EventQueueTap tap = null;
            GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(account, m_nameA, start, client =>
            {
                tap = EventQueueTap.Attach(client, connectNeighbours: true);
                HoldCrossedRegion(client, hold);
            });
            try
            {
                GridClient client = visitor.Viewer.Client;
                Assert.That(await EventQueueTap.WaitForSimulator(client, m_nameB), Is.Not.Null, "the viewer did not connect to " + m_nameB);
                await Task.Delay(3000);

                string text = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "tests", "Halcyon.ViewerTests", "crossing-vehicle.lsl"))
                    .Replace("float SPEED = 10.0;", "float SPEED = " + speed.ToString("0.0###", CultureInfo.InvariantCulture) + ";")
                    .Replace("float HEADING = 0.0;", "float HEADING = 0.0;")
                    .Replace("float LIFE = 20.0;", "float LIFE = 120.0;")
                    .Replace("integer STEERABLE = 0;", "integer STEERABLE = 0;");
                LibreMetaverse.Primitive box = await GodRezObjectTests.RezBox(visitor.Viewer, visitor.Account);
                client.Objects.SetPosition(client.Network.CurrentSim, box.LocalID, client.Self.SimPosition + new Vector3(0, 1.5f, 5.0f));
                await Task.Delay(500);
                await GodRezObjectTests.InstallScriptInto(visitor, box, text);

                DateTime began = DateTime.UtcNow;
                client.Self.RequestSit(box.ID, Vector3.Zero);
                client.Self.Sit();
                await LoginTests.WaitFor(() => visitor.HasHeard("seated"), "the vehicle's script to see the avatar sit");
                await LoginTests.WaitFor(() => visitor.HasHeard("driving"), "the vehicle to start");

                // The sled crosses two borders in about 4 + 13 s; the viewer's CompleteAgentMovement to the second region is sent 20 s after the first border, that is after the vehicle has gone through the third.
                DateTime deadline = DateTime.UtcNow.AddSeconds(70);
                while (DateTime.UtcNow < deadline && !(client.Network.CurrentSim != null && client.Network.CurrentSim.Name == m_nameC && client.Self.SittingOn != 0))
                    await Task.Delay(250);
                double seconds = (DateTime.UtcNow - began).TotalSeconds;

                string where = client.Network.CurrentSim?.Name;
                bool teleportFinish = tap != null && tap.Messages.Any(m => m.Name == "TeleportFinish");
                TestContext.Out.WriteLine("the viewer is in '" + where + "', sitting on " + client.Self.SittingOn + ", " + seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s after the sit; a TeleportFinish was sent to it: " + teleportFinish
                    + "; the event queue's messages: " + string.Join(", ", tap?.Messages.Select(m => m.Name) ?? Array.Empty<string>()));
                foreach ((ChildProcess region, int mark) in new[] { (m_regionA, marks.A), (m_regionB, marks.B), (m_regionC, marks.C) })
                {
                    string[] lines = Since(region, mark).Split('\n').Where(l => l.Contains("[CROSSING]") && l.Contains(account.Id.ToString())).Select(l => Regex.Replace(l, @"^\S+ \S+ ", "")).ToArray();
                    TestContext.Out.WriteLine("--- " + region.Name + ": " + lines.Length + " crossing lines of the avatar ---\n" + string.Join("\n", lines.Take(40)));
                }

                // What the regions did is the finding. The headless viewer's own crossing machine (LibreMetaverse's, which waits for the MovementComplete of the region it crossed into) does not follow a TeleportFinish that arrives
                // inside a crossing: it sends its CompleteAgentMovement to the third region, receives the MovementComplete and drops it as "from unexpected simulator", so where it ends is not asserted.
                string logB = Since(m_regionB, marks.B), logC = Since(m_regionC, marks.C);
                Assert.That(logB, Does.Contain("after its avatar went on: sent on to region"), "the second region sent the late viewer on to the third\n" + World.Logs(m_regionB));
                Assert.That(logC, Does.Contain("taken over by its viewer in " + m_nameC), "the third region's held avatar was taken over by the redirected viewer\n" + World.Logs(m_regionC));
                Assert.That(teleportFinish, Is.True, "the viewer was sent a TeleportFinish");
            }
            finally
            {
                await visitor.DisposeAsync();
            }
        }

        [Test]
        [Explicit("Characterisation: an avatar flying east at full speed whose viewer is held back for 20 s while it crosses the first border and reaches the second (ADR 0048 point 12). About 4 minutes.")]
        public async Task AFlyingAvatarWhoseViewerArrivesAfterItHasReachedTheSecondBorder()
        {
            TimeSpan hold = TimeSpan.FromSeconds(20);
            var marks = Marks();
            ViewerAccount account = await World.CreateReturningAccount();
            string start = string.Format(CultureInfo.InvariantCulture, "{0:0}&{1:0}&{2:0}", 200, 128, 80);   // 56 m from the east border of the first region, high above its ground
            EventQueueTap tap = null;
            GodRezObjectTests.Visitor visitor = await GodRezObjectTests.Visitor.Enter(account, m_nameA, start, client =>
            {
                tap = EventQueueTap.Attach(client, connectNeighbours: true);
                HoldCrossedRegion(client, hold);
            });
            try
            {
                GridClient client = visitor.Viewer.Client;
                Assert.That(await EventQueueTap.WaitForSimulator(client, m_nameB), Is.Not.Null, "the viewer did not connect to " + m_nameB);
                await Task.Delay(3000);

                AgentManager.AgentMovement movement = client.Self.Movement;
                movement.UpdateInterval = 0;   // this test sends its own updates
                client.Self.Fly(true);
                await Task.Delay(1500);

                // The key is held down, as a viewer holds it: an update with the forward key and flight every 250 ms, to the region the viewer is in (the region left, once the avatar has crossed: it forwards them).
                DateTime began = DateTime.UtcNow;
                DateTime deadline = began.AddSeconds(75);
                while (DateTime.UtcNow < deadline && !Since(m_regionC, marks.C).Contains("taken over by its viewer in " + m_nameC))
                {
                    movement.BodyRotation = Quaternion.Identity;   // east
                    movement.HeadRotation = Quaternion.Identity;
                    movement.ResetControlFlags();
                    movement.AtPos = true;
                    movement.FastAt = true;
                    movement.Fly = true;
                    movement.SendUpdate(false);
                    await Task.Delay(250);
                }
                double seconds = (DateTime.UtcNow - began).TotalSeconds;

                bool teleportFinish = tap != null && tap.Messages.Any(m => m.Name == "TeleportFinish");
                TestContext.Out.WriteLine("the viewer is in '" + client.Network.CurrentSim?.Name + "', " + seconds.ToString("0.0", CultureInfo.InvariantCulture) + " s after the first key; a TeleportFinish was sent to it: " + teleportFinish
                    + "; the event queue's messages: " + string.Join(", ", tap?.Messages.Select(m => m.Name) ?? Array.Empty<string>()));
                foreach ((ChildProcess region, int mark) in new[] { (m_regionA, marks.A), (m_regionB, marks.B), (m_regionC, marks.C) })
                {
                    string[] lines = Since(region, mark).Split('\n').Where(l => l.Contains("[CROSSING]") && l.Contains(account.Id.ToString())).Select(l => Regex.Replace(l, @"^\S+ \S+ ", "")).ToArray();
                    TestContext.Out.WriteLine("--- " + region.Name + ": " + lines.Length + " crossing lines of the avatar ---\n" + string.Join("\n", lines.Take(40)));
                }

                // What the regions did is the finding (as for the sled): the second region held the avatar's provisional root at its border until the first region's crossing was committed, then sent it on alone; the third made it
                // held, standing; the viewer, late at the second, was sent on to the third, whose circuit for it took the avatar over.
                string logB = Since(m_regionB, marks.B), logC = Since(m_regionC, marks.C);
                Assert.That(logB, Does.Contain("went on alone from " + m_nameB), "the second region passed the walker on alone\n" + World.Logs(m_regionB));
                Assert.That(logC, Does.Contain("held standing, having crossed on foot"), "the third region held it, standing\n" + World.Logs(m_regionC));
                Assert.That(logB, Does.Contain("after its avatar went on: sent on to region"), "the second region sent the late viewer on to the third\n" + World.Logs(m_regionB));
                Assert.That(logC, Does.Contain("taken over by its viewer in " + m_nameC), "the third region's held avatar was taken over by the redirected viewer\n" + World.Logs(m_regionC));
                Assert.That(teleportFinish, Is.True, "the viewer was sent a TeleportFinish");
            }
            finally
            {
                await visitor.DisposeAsync();
            }
        }
    }
}

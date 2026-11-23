using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using Halcyon.Testing;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The statistics packet the viewer's statistics bar reads is a contract with the viewer (ADR 0038; brief 45): 21 stat blocks, each
    /// with its ID and a value derived from what the scene reported, and the same whatever the metrics read. The expected values are
    /// worked out from the reporter's own rules (a three second interval; most counts are per second, the packets in are not divided).
    /// </summary>
    [TestFixture]
    public class SimStatsPacketTests
    {
        private static ushort FreePort()
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return (ushort)((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static void Beat(SimStatsReporter reporter)
        {
            typeof(SimStatsReporter).GetMethod("statsHeartBeat", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(reporter, new object[] { null, null });
        }

        [Test]
        public void TheStatBlocksKeepTheirIdsAndValuesForAKnownScene()
        {
            Scene scene = SceneHelper.CreateFullScene(FreePort(), 1000, 1000);
            try
            {
                SimStatsReporter reporter = scene.StatsReporter;
                // The reporter's own timer would send one at three seconds: this test sends it when it chooses.
                ((System.Timers.Timer)typeof(SimStatsReporter).GetField("m_report", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(reporter)).Stop();

                SimStats sent = null;
                reporter.OnSendStatsResult += stats => sent = stats;

                reporter.AddTimeDilation(0.8f);
                reporter.AddFPS(30);
                reporter.SetPhysicsFPS(45f);
                reporter.AddAgentUpdates(60);
                reporter.SetRootAgents(2);
                reporter.SetChildAgents(5);
                reporter.SetObjects(1234);
                reporter.SetActiveObjects(56);
                reporter.addFrameMS(90);
                reporter.addNetMS(30);
                reporter.addPhysicsMS(15);
                reporter.addImageMS(6);
                reporter.addOtherMS(21);
                reporter.AddInPackets(100);
                reporter.AddOutPackets(150);
                reporter.AddunAckedBytes(4000);
                reporter.AddAgentTime(12); // adds 12 to the frame time as well as the agent time
                reporter.AddPendingDownloads(7);
                reporter.SetActiveScripts(33);
                reporter.addScriptLines(300);

                Beat(reporter);

                Assert.That(sent, Is.Not.Null);
                Assert.That(sent.RegionX, Is.EqualTo(1000u));
                Assert.That(sent.RegionY, Is.EqualTo(1000u));
                Assert.That(sent.ObjectCapacity, Is.EqualTo((uint)scene.RegionInfo.PrimLimit), "the region's own prim count limit (PrimLimitCapacityReportTests sets one)");
                Assert.That(sent.StatsBlock, Has.Length.EqualTo(21));

                // StatID, StatValue, in the order the packet carries them.
                (uint Id, float Value)[] expected =
                {
                    (0, 0.8f),     // time dilation
                    (1, 10f),      // sim FPS: 30 frames over 3 s
                    (2, 45f),      // physics FPS
                    (3, 20f),      // agent updates per second
                    (13, 2f),      // root agents
                    (14, 5f),      // child agents
                    (11, 1234f),   // prims
                    (12, 56f),     // active prims
                    (4, 34f),      // frame ms per second: (90 + 12) / 3
                    (5, 10f),      // net ms per second
                    (7, 5f),       // physics ms per second
                    (9, 2f),       // image ms per second
                    (6, 7f),       // other ms per second
                    (17, 100f),    // packets in: a count, not divided
                    (18, 50f),     // packets out per second
                    (24, 4000f),   // unacked bytes
                    (8, 4f),       // agent ms per second
                    (19, 7f),      // pending downloads
                    (20, 0f),      // pending uploads
                    (15, 33f),     // active scripts
                    (16, 100f),    // script lines per second
                };

                for (int i = 0; i < expected.Length; i++)
                {
                    Assert.That(sent.StatsBlock[i].StatID, Is.EqualTo(expected[i].Id), "the ID of block " + i);
                    Assert.That(sent.StatsBlock[i].StatValue, Is.EqualTo(expected[i].Value).Within(1e-4), "the value of block " + i + " (stat " + expected[i].Id + ")");
                }

                // What is added over an interval starts again from zero for the next; what is a level stays.
                sent = null;
                Beat(reporter);
                Assert.That(sent.StatsBlock.Single(b => b.StatID == 13).StatValue, Is.EqualTo(2f), "root agents are a level");
                Assert.That(sent.StatsBlock.Single(b => b.StatID == 1).StatValue, Is.EqualTo(0f), "frames are counted per interval");
                Assert.That(sent.StatsBlock.Single(b => b.StatID == 17).StatValue, Is.EqualTo(0f), "packets are counted per interval");
            }
            finally
            {
                SceneHelper.TearDownScene(scene);
            }
        }
    }
}

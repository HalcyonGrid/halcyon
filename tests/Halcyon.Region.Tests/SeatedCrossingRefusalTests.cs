using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Threading;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Brief 63d stage A, the lambda bug: <c>SceneObjectGroup.TestForAndBeginCrossing</c> checked each sitter inside a <c>ForEachSittingAvatar</c> lambda, where a <c>return</c> leaves only the lambda. A sitter who cannot leave yet got the
    /// object forced back into the region, and the crossing started anyway (and failed its precheck, and forced the object back a second time: a ridden object snapped back 1 to 2 m at the border for as long as the check failed).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class SeatedCrossingRefusalTests
    {
        private Scene m_scene;
        private int m_begun;

        [OneTimeSetUp]
        public void StartThePool()
        {
            // A crossing runs on the simulator's pool (FireAndForget); a unit test has none until it starts one.
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19341, 1000, 1000);
            AddNeighbourAt(1001, 1000);
            m_begun = 0;
            m_scene.EventManager.OnGroupBeginInTransit += group => Interlocked.Increment(ref m_begun);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        // The scene's neighbour table is filled by the grid's messages; a test puts the east neighbour straight into it.
        private void AddNeighbourAt(uint x, uint y)
        {
            SimpleRegionInfo neighbour = new SimpleRegionInfo(x, y, new IPEndPoint(IPAddress.Loopback, 9002), "127.0.0.1");
            FieldInfo field = typeof(SurroundingRegionManager).GetField("_knownNeighbors", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "the neighbour table");
            Dictionary<ulong, KnownNeighborRegion> known = (Dictionary<ulong, KnownNeighborRegion>)field.GetValue(m_scene.SurroundingRegions);
            lock (known)
                known[neighbour.RegionHandle] = new KnownNeighborRegion { RegionInfo = neighbour, LastPingReceivedOn = Util.GetLongTickCount() };
        }

        private SceneObjectGroup Platform()
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.Scale = new Vector3(2f, 2f, 0.5f);
            SceneObjectPart part = new SceneObjectPart(UUID.Random(), shape, new Vector3(255f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false);
            part.Name = "Platform";
            SceneObjectGroup group = new SceneObjectGroup(part);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private ScenePresence Sitter(SceneObjectGroup group, AgentInRegionFlags flags)
        {
            ScenePresence presence = new ScenePresence(m_scene, 256f, new MockClientAPI { AgentId = UUID.Random() });
            presence.IsChildAgent = false;
            presence.AgentInRegion = flags;
            group.AddSeatedAvatar(group.RootPart.UUID, presence, false);
            return presence;
        }

        // Where the physics or a script asks the group to be: just past the east edge.
        private static readonly Vector3 PastTheEdge = new Vector3(257f, 100f, 40f);

        [Test]
        public void ASitterWhoCannotLeaveYetForcesTheObjectBackOnceAndNoTransitStarts()
        {
            SceneObjectGroup group = Platform();
            Sitter(group, AgentInRegionFlags.None);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(m_begun, Is.EqualTo(0), "no transit: the group's physics is not suspended and no crossing is started");
            Assert.That(group.InTransit, Is.False);
            Assert.That(group.ForcedBackCount, Is.EqualTo(1), "the object is put back into the region once");
        }

        [Test]
        public void SeveralSittersWhoCannotLeaveForceItBackOnceNotOnceEach()
        {
            SceneObjectGroup group = Platform();
            Sitter(group, AgentInRegionFlags.None);
            Sitter(group, AgentInRegionFlags.None);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(m_begun, Is.EqualTo(0));
            Assert.That(group.ForcedBackCount, Is.EqualTo(1));
        }

        [Test]
        public void OneSitterWhoCannotLeaveAmongSittersWhoCanStillRefusesTheWholeCrossing()
        {
            SceneObjectGroup group = Platform();
            Sitter(group, AgentInRegionFlags.CanExitRegion);
            Sitter(group, AgentInRegionFlags.None);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(m_begun, Is.EqualTo(0));
            Assert.That(group.ForcedBackCount, Is.EqualTo(1));
        }

        [Test]
        public void SittersWhoCanLeaveLetTheCrossingStartAndTheObjectIsNotForcedBackByTheCheck()
        {
            SceneObjectGroup group = Platform();
            Sitter(group, AgentInRegionFlags.CanExitRegion);

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(m_begun, Is.EqualTo(1), "the crossing begins");
            Assert.That(group.ForcedBackCount, Is.EqualTo(0), "and the sitters' check put nothing back");

            // The crossing runs on a thread of its own and fails against the made-up neighbour; let it finish before the scene goes.
            for (int i = 0; i < 200 && group.InTransit; i++)
                Thread.Sleep(25);
        }

        [Test]
        public void AnObjectWithNoSittersCrossesAsBefore()
        {
            SceneObjectGroup group = Platform();

            group.SetAbsolutePosition(PastTheEdge, false);

            Assert.That(m_begun, Is.EqualTo(1));
            Assert.That(group.ForcedBackCount, Is.EqualTo(0));
            for (int i = 0; i < 200 && group.InTransit; i++)
                Thread.Sleep(25);
        }
    }
}

using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The gate's repair (ADR 0050 point 3, handoff brief 63d-c stage C2). <c>Scene.IncomingChildAgentDataUpdate2</c> made the parcel check of an arriving avatar on foot at its arriving position, and a position outside
    /// 0 to 256 finds no parcel, which the check reads as "allowed": an avatar sent across at x = -0.5 entered with no parcel check at all. The check is now made at the position clamped into the region, so the parcel at
    /// the edge answers for it. A seated arrival is unchanged.
    /// </summary>
    [TestFixture]
    public class ArrivalGateParcelCheckTests
    {
        private const ulong Left = 1000UL << 40 | 1001UL << 8;

        private Scene m_scene;
        private PrivacyWorld m_world;
        private MockClientAPI m_client;
        private ScenePresence m_presence;

        [OneTimeSetUp]
        public void StartThePool()
        {
            // The crossing's acknowledgement is released on the simulator's pool (FireAndForget); a unit test has none until it starts one.
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(0, 1000, 1000, UUID.Random(), "Gate");
            m_world = new PrivacyWorld(m_scene);
            // a scene with no permissions module bypasses every check and calls every account a god: the checks under test are the region's own
            m_scene.Permissions.OnBypassPermissions += () => false;
            m_scene.Permissions.OnIsGod += (user, scene) => false;
            m_client = new MockClientAPI { AgentId = UUID.Random(), Scene = m_scene };
            m_presence = ControlsTestKit.Present(m_scene, m_client, child: true);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private ILandObject ParcelBanningTheAvatar(int west, int south, int east, int north)
        {
            ILandObject parcel = m_world.MakeParcel(west, south, east, north);
            parcel.landData.SetAccessEntry(m_client.AgentId, AccessList.Ban, default(DateTime));
            return parcel;
        }

        private ChildAgentUpdate2Response Arrive(Vector3 position, UUID? seatedOn = null)
        {
            AgentData update = ControlsTestKit.CrossingUpdate(m_client.AgentId, Left, 3);
            update.Position = position;
            if (seatedOn.HasValue)
            {
                update.SatOnGroup = seatedOn.Value;
                update.SatOnPrim = UUID.Random();
            }
            return m_scene.IncomingChildAgentDataUpdate2(update);
        }

        // the four edges and a corner: where the avatar arrives (outside, by half a metre) and a parcel at that edge

        [TestCase(-0.5f, 100.5f, 0, 96, 8, 112, TestName = "West")]
        [TestCase(256.5f, 100.5f, 248, 96, 256, 112, TestName = "East")]
        [TestCase(100.5f, -0.5f, 96, 0, 112, 8, TestName = "South")]
        [TestCase(100.5f, 256.5f, 96, 248, 112, 256, TestName = "North")]
        [TestCase(-0.5f, -0.5f, 0, 0, 8, 8, TestName = "SouthWestCorner")]
        [TestCase(256.5f, 256.5f, 248, 248, 256, 256, TestName = "NorthEastCorner")]
        public void AnAvatarOnFootArrivingOutsideTheRegionIsRefusedWhenTheEdgeParcelBansIt(float x, float y, int west, int south, int east, int north)
        {
            ParcelBanningTheAvatar(west, south, east, north);

            Assert.That(Arrive(new Vector3(x, y, 30f)), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied), "the parcel at the edge answers for an avatar half a metre past it");
        }

        [Test]
        public void AnAvatarOnFootArrivingInsideIsCheckedAsBefore()
        {
            ParcelBanningTheAvatar(0, 96, 8, 112);

            Assert.That(Arrive(new Vector3(2f, 100.5f, 30f)), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied));
        }

        [Test]
        public void AnAvatarOnFootArrivingOutsideIsLetInWhereTheEdgeParcelDoesNotBanIt()
        {
            m_world.MakeParcel(0, 96, 8, 112);   // a parcel at the edge, with no ban

            Assert.That(Arrive(new Vector3(-0.5f, 100.5f, 30f)), Is.EqualTo(ChildAgentUpdate2Response.Ok));
        }

        [Test]
        public void AnotherAvatarsBanDoesNotRefuseIt()
        {
            ILandObject parcel = m_world.MakeParcel(0, 96, 8, 112);
            parcel.landData.SetAccessEntry(UUID.Random(), AccessList.Ban, default(DateTime));

            Assert.That(Arrive(new Vector3(-0.5f, 100.5f, 30f)), Is.EqualTo(ChildAgentUpdate2Response.Ok));
        }

        [Test]
        public void ABanThatHasRunOutDoesNotRefuseIt()
        {
            ILandObject parcel = m_world.MakeParcel(0, 96, 8, 112);
            parcel.landData.SetAccessEntry(m_client.AgentId, AccessList.Ban, DateTime.UtcNow.AddMinutes(-1));

            Assert.That(Arrive(new Vector3(-0.5f, 100.5f, 30f)), Is.EqualTo(ChildAgentUpdate2Response.Ok));
        }

        [Test]
        public void AParcelThatKeepsTheAvatarOutOnAnAccessListRefusesItAtTheEdge()
        {
            ILandObject parcel = m_world.MakeParcel(0, 96, 8, 112);
            parcel.landData.Flags |= (uint)ParcelFlags.UseAccessList;

            Assert.That(Arrive(new Vector3(-0.5f, 100.5f, 30f)), Is.EqualTo(ChildAgentUpdate2Response.AccessDenied));
        }

        [Test]
        public void TheParcelsHeightRuleAppliesAtTheEdgeToo()
        {
            ParcelBanningTheAvatar(0, 96, 8, 112);

            Assert.That(Arrive(new Vector3(-0.5f, 100.5f, 6000f)), Is.EqualTo(ChildAgentUpdate2Response.Ok), "above the ban height of 5000 m nothing is restricted, as inside");
        }

        [Test]
        public void ASeatedArrivalIsUnchanged()
        {
            ParcelBanningTheAvatar(0, 96, 8, 112);

            Assert.That(Arrive(new Vector3(-0.5f, 100.5f, 30f), seatedOn: UUID.Random()), Is.EqualTo(ChildAgentUpdate2Response.Ok), "a seated arrival is let in as it was (the object's own check tested its sitters)");
        }
    }
}

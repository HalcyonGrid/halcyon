using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A ride that crosses near a corner of the region with a rider over the third region (ADR 0050 point 14, handoff brief 63d-c stage C7): four regions, the one left and its east, north and north-east neighbours, each
    /// with its copy of its edge in the region left. A rider outside the region is allowed or not by the copy of the region that owns the place it stands at, not by the copy of the region the ride crosses into.
    /// </summary>
    [TestFixture]
    public class RideAlongCornerTests : RideAlongRig
    {
        private AccessCopyWorld m_north;
        private AccessCopyWorld m_northEast;

        [TearDown]
        public void TearDownTheCorner()
        {
            m_north?.Dispose();
            m_northEast?.Dispose();
            m_north = null;
            m_northEast = null;
        }

        /// <summary>The deck's root is at (253, 252), 8 m by 8 m, and is shoved 4 m east and 2 m north: it then reaches 250 to 258 in y and the line in both axes. The neighbours' parcels at their corners are each over 16 m by 16 m of the edge.</summary>
        private void Arrange(Action<AccessCopyWorld> eastBefore = null, Action<AccessCopyWorld> northBefore = null, Action<AccessCopyWorld> northEastBefore = null)
        {
            WithNeighbourToTheEast(eastBefore);
            m_north = new AccessCopyWorld(1000, 1001);
            m_northEast = new AccessCopyWorld(1001, 1001);
            northBefore?.Invoke(m_north);
            northEastBefore?.Invoke(m_northEast);
            Scene.AccessCopies.Set(m_north.Handle, m_north.Scene.BuildAccessSnapshot(0, -1, 1));
            Scene.AccessCopies.Set(m_northEast.Handle, m_northEast.Scene.BuildAccessSnapshot(-1, -1, 1));
            Deck = MakeDeck(new Vector3(253f, 252f, DeckTop), new Vector3(8f, 8f, 0.5f));
        }

        private ScenePresence RiderAt(float east, float north, MockClientAPI client = null)
        {
            ScenePresence rider = MakeRoot(client ?? new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene }, new Vector3(253f + east, 252f + north, DeckTop + 1.25f));
            Seconds(1.5f);
            Establish(rider);
            rider.UpdateRide();
            Assert.That(rider.RidingGroupId, Is.EqualTo(Deck.UUID), "the setup: the rider stands on the deck and rides it");
            return rider;
        }

        private void ShoveOver(params ScenePresence[] riders)
        {
            Vector3 by = new Vector3(4f, 2f, 0f);
            JoltPrim body = Deck.RootPart.PhysActor;
            body.Position = body.Position + by;
            foreach (ScenePresence rider in riders)
                rider.PhysicsActor.Position = rider.PhysicsActor.Position + by;
            Step(2);
        }

        [Test]
        public void ARiderOverTheCornerRegionIsAnsweredByTheCopyOfTheCornerRegionAndNotByTheCopyOfTheRegionTheRideCrossesInto()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Arrange(northEastBefore: ne => ne.World.MakeParcel(0, 0, 16, 16).landData.SetAccessEntry(client.AgentId, AccessList.Ban, default(DateTime)));
            ScenePresence rider = RiderAt(east: 1f, north: 3f, client: client);
            ShoveOver(rider);

            Vector3 at = rider.PhysicsActor.Position;
            Assert.That(at.X, Is.GreaterThan(256f).And.LessThan(260f), "the setup: over the east side of the line");
            Assert.That(at.Y, Is.GreaterThan(256f).And.LessThan(260f), "and over the north side of the line: the corner region's");

            Assert.That(Scene.CollectStandingRiders(Deck, East), Is.Empty, "banned over the parcel at the corner region's own corner: it is not taken, though the region entered would let it in");
            Assert.That(rider.RideAlongEnded, Is.True, "refused where it stands");
        }

        [Test]
        public void TheSameRiderIsTakenWhenOnlyTheCopyOfTheNorthRegionRefusesIt()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Arrange(northBefore: n => n.World.MakeParcel(240, 0, 256, 16).landData.SetAccessEntry(client.AgentId, AccessList.Ban, default(DateTime)));
            ScenePresence rider = RiderAt(east: 1f, north: 3f, client: client);
            ShoveOver(rider);

            Assert.That(Scene.CollectStandingRiders(Deck, East), Has.Count.EqualTo(1), "the place is in the corner region: the north region's copy has no say over it");
        }

        [Test]
        public void ARiderOverTheNorthRegionIsAnsweredByTheCopyOfTheNorthRegion()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Arrange(northBefore: n => n.World.MakeParcel(240, 0, 256, 16).landData.SetAccessEntry(client.AgentId, AccessList.Ban, default(DateTime)));
            ScenePresence rider = RiderAt(east: -2f, north: 3f, client: client);
            ShoveOver(rider);

            Vector3 at = rider.PhysicsActor.Position;
            Assert.That(at.X, Is.LessThan(256f), "the setup: still inside in x");
            Assert.That(at.Y, Is.GreaterThan(256f), "and over the north side of the line: the north region's");
            Assert.That(Scene.CollectStandingRiders(Deck, East), Is.Empty, "banned over the north region's parcel there");
        }

        [Test]
        public void ARiderOverTheNorthRegionIsTakenWhenOnlyTheCornerRegionsCopyRefusesIt()
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Arrange(northEastBefore: ne => ne.World.MakeParcel(0, 0, 16, 16).landData.SetAccessEntry(client.AgentId, AccessList.Ban, default(DateTime)));
            ScenePresence rider = RiderAt(east: -2f, north: 3f, client: client);
            ShoveOver(rider);

            Assert.That(Scene.CollectStandingRiders(Deck, East), Has.Count.EqualTo(1), "the place is in the north region: the corner region's copy has no say over it");
        }
    }
}

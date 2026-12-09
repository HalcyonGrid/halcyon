using System;
using Halcyon.Framework;
using Halcyon.Region.ClientStack.LindenUDP;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Every lookup of ADR 0050 point 10 that a rider outside 0 to 256 reaches, each with a banned rider where the lookup is about entry (handoff brief 63d-c stage C4). The lookups a script makes are in
    /// <c>Halcyon.Scripting.Tests</c>. The rider is 2 m outside the east edge of a region on a deck whose root is inside, over the parcel at the west edge of the region to the east, which the copy has.
    /// </summary>
    [TestFixture]
    public class RiderOutsideLookupsTests : RideRig
    {
        private const float Y = 100.5f;
        private SceneObjectGroup m_deck;

        private float DeckTop { get { return AccessCopyWorld.Z; } }

        private void TheRiderIsOutside(Action<AccessCopyWorld> theNeighbourBefore = null, float east = 258f)
        {
            WithNeighbourToTheEast(theNeighbourBefore);
            m_deck = MakeDeck(new Vector3(253f, Y, DeckTop), new Vector3(14f, 6f, 0.5f));
            Root(new Vector3(east, Y, DeckTop + 1.25f));
            Presence.StartRiding(m_deck.UUID);
            Presence.SetAgentPositionInfo(true, new Vector3(east, Y, DeckTop + 1.25f), null, Vector3.Zero);
        }

        private void BanTheRider(AccessCopyWorld neighbour)
        {
            neighbour.Band.landData.SetAccessEntry(Client.AgentId, AccessList.Ban, default(DateTime));
        }

        // ---- the per-move check and SetAgentPositionInfo ask MayOccupy at the real position

        [Test]
        public void ThePositionIsKeptOutsideWhenTheNeighboursParcelAllowsTheRider()
        {
            TheRiderIsOutside();

            Assert.That(Presence.AbsolutePosition.X, Is.EqualTo(258f).Within(0.01f));
            Assert.That(Presence.RideAlongEnded, Is.False);
        }

        [Test]
        public void ABannedRiderIsNotKeptOutsideBySetAgentPositionInfoAndItsRideAlongEnds()
        {
            TheRiderIsOutside(BanTheRider);

            Assert.That(Presence.AbsolutePosition.X, Is.LessThan(256f), "banned over the neighbour's band parcel: put back inside as any position outside is");
            Assert.That(Presence.RideAlongEnded, Is.True);
        }

        [Test]
        public void ThePerMoveCheckEndsTheRideAlongOfABannedRiderAndNotOfAnAllowedOne()
        {
            TheRiderIsOutside();
            Presence.Update();
            Assert.That(Presence.RideAlongEnded, Is.False, "allowed: the check leaves it");

            Neighbour.Band.landData.SetAccessEntry(Client.AgentId, AccessList.Ban, default(DateTime));
            HoldTheNeighboursCopy();
            Presence.Update();

            Assert.That(Presence.RideAlongEnded, Is.True, "the copy now says banned: the move's check ends the ride-along");
        }

        // ---- what the viewer is sent

        [Test]
        public void TheParcelPropertiesTheViewerIsSentComeFromTheEdgeParcelOfTheRegionThatHoldsTheRider()
        {
            ILandObject edge = Holder.Parcel(248, 96, 256, 112);
            TheRiderIsOutside();

            Holder.World.Land.RefreshParcelInfo(Client, true);

            Assert.That(Client.LandPropertiesSent, Is.Not.Empty, "before, no parcel was found outside the region and nothing was sent");
            Assert.That(Client.LandPropertiesSent[Client.LandPropertiesSent.Count - 1].Parcel.GlobalID, Is.EqualTo(edge.landData.GlobalID), "the parcel the rider is next to, as its privacy zone already is");
        }

        [Test]
        public void TheBanLineTheViewerIsSentComesFromTheEdgeParcelEvenAtTheFullReach()
        {
            ILandObject edge = Holder.Parcel(248, 96, 256, 112);
            edge.landData.SetAccessEntry(Client.AgentId, AccessList.Ban, default(DateTime));
            TheRiderIsOutside(east: 260f);

            Holder.World.Land.SendOutNearestBanLine(Client);

            Assert.That(Client.LandPropertiesSent, Is.Not.Empty, "a ban line is sent: the nearest parcel that bans it is the edge parcel (4 m from the rider on each side was 256 and found none)");
            Assert.That(Client.LandPropertiesSent[0].Parcel.GlobalID, Is.EqualTo(edge.landData.GlobalID));
        }

        // ---- the coarse location, the stored position

        [TestCase(-2.5f, 0)]
        [TestCase(-0.0001f, 0)]
        [TestCase(0f, 0)]
        [TestCase(100.7f, 100)]
        [TestCase(255.9f, 255)]
        [TestCase(258f, 255)]
        [TestCase(260f, 255)]
        [TestCase(float.NaN, 0)]
        public void ACoarseLocationIsClampedToTheRegionsBytesAndNeverWrapsToTheFarSide(float metres, int expected)
        {
            Assert.That(LLClientView.CoarseCoordinate(metres), Is.EqualTo((byte)expected));
        }

        [Test]
        public void ThePositionStoredAtALogoutIsClampedIntoTheRegionThatHeldTheRider()
        {
            TheRiderIsOutside();

            Vector3 stored = Presence.LogoutPosition;

            Assert.That(Presence.AbsolutePosition.X, Is.EqualTo(258f).Within(0.01f), "the setup: it is outside");
            Assert.That(stored.X, Is.LessThan(256f), "a login at 258 would find no parcel and no region");
            Assert.That(stored.X, Is.GreaterThan(255f));
            Assert.That(stored.Y, Is.EqualTo(Y).Within(0.01f));
        }

        [Test]
        public void ThePositionStoredAtALogoutOfAnAvatarInsideIsUnchanged()
        {
            Root(new Vector3(100f, 100f, DeckTop + 5f), settle: false);

            Assert.That(Presence.LogoutPosition, Is.EqualTo(Presence.AbsolutePosition));
        }
    }
}

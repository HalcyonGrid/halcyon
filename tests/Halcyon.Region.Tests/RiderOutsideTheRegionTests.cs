using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A rider outside 0 to 256 (ADR 0050 points 5, 8 and 10, handoff brief 63d-c stage C4): a riding avatar may be up to 4 m outside the region that holds it, if the neighbour's copy lets it be there. Nothing pulls it
    /// back in (the provisional root's clamps, the heartbeat's, the takeover's, <c>ForceAgentPositionInRegion</c>); its own border check starts no crossing while it rides, is within the reach and is allowed, and starts
    /// one, in that heartbeat, when any of the three ends. Beyond the reach, or not a number, today's behaviour. The deck is 14 m long with its root at x = 253 (inside) and the rider on its far end, 258 m east, over the
    /// parcel at the west edge of the region to the east. A real scene, two regions in one process, a real character, the physics stepped by the test.
    /// </summary>
    [TestFixture]
    public class RiderOutsideTheRegionTests : RideRig
    {
        private const float Y = 100.5f;   // the parcel at the neighbour's west edge, over cells 24 to 27 (AccessCopyWorld.Band)
        private SceneObjectGroup m_deck;

        private float DeckTop { get { return AccessCopyWorld.Z; } }

        /// <summary>A deck that reaches over the line: <paramref name="length"/> m long, its root at 253.</summary>
        private void MakeTheDeck(float length = 14f)
        {
            m_deck = MakeDeck(new Vector3(253f, Y, DeckTop), new Vector3(length, 6f, 0.5f));
        }

        private Vector3 Place(float east) { return new Vector3(east, 0f, 0.25f + 1.0f); }

        /// <summary>A rider that arrived on the deck, 5 m east of its root (258 m), by the ride's crossing; its character runs.</summary>
        private ScenePresence ArriveOutside(float east = 5f)
        {
            return Arrive(m_deck.UUID, Place(east), new Vector3(100f, 100f, 40f));
        }

        // ---- the clamps

        [Test]
        public void AProvisionalRiderIsNotPulledBackInsideByTheStartOfItsCharacter()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();

            ScenePresence rider = ArriveOutside();

            Assert.That(rider.PhysicsActor.Position.X, Is.EqualTo(258f).Within(0.1f), "BeginProvisionalRoot left it where the deck carries it, 2 m outside");
            Assert.That(rider.AbsolutePosition.X, Is.GreaterThan(256f));
        }

        [Test]
        public void AProvisionalRiderIsNotPulledInByTheHeartbeat()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = ArriveOutside();
            Seconds(0.5f);

            rider.Update();

            Assert.That(rider.PhysicsActor.Position.X, Is.EqualTo(258f).Within(0.3f), "the keep-inside of a provisional avatar is not applied to a rider within the reach");
        }

        [Test]
        public void TheTakeoverKeepsARiderThatIsWithinTheReachWhereItIsAndDoesNotSendItToTheEmergencyPosition()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            ScenePresence rider = ArriveOutside();
            Seconds(0.5f);

            rider.MakeRootAgent(rider.PhysicsActor.Position);

            Assert.That(rider.IsChildAgent, Is.False, "the setup: the viewer's arrival made it a root");
            Assert.That(rider.AbsolutePosition.X, Is.EqualTo(258f).Within(0.3f));
            Assert.That(rider.AbsolutePosition, Is.Not.EqualTo(new Vector3(128f, 128f, 128f)), "not the emergency position");
        }

        [Test]
        public void ARiderBeyondTheReachIsKeptInsideAsEverByTheProvisionalRoot()
        {
            WithNeighbourToTheEast();
            MakeTheDeck(length: 24f);   // 253 + 9 = 262: 6 m outside, beyond the reach of 4

            ScenePresence rider = Arrive(m_deck.UUID, Place(9f), new Vector3(100f, 100f, 40f));

            Assert.That(rider.PhysicsActor.Position.X, Is.LessThan(256f), "the provisional root is kept inside, as ever");
            Assert.That(rider.RidingGroupId, Is.EqualTo(UUID.Zero), "and it is put inside, off the deck: it rides nothing");
        }

        [Test]
        public void ARiderBeyondTheReachGetsTheEmergencyPositionAtTheTakeoverAsEver()
        {
            WithNeighbourToTheEast();
            MakeTheDeck(length: 24f);
            Presence = ControlsTestKit.Present(Scene, Client, child: true);   // a child that arrives by the viewer: no provisional character
            Presence.StartRiding(m_deck.UUID);

            Presence.MakeRootAgent(new Vector3(262f, Y, DeckTop + 1.25f));

            Assert.That(Presence.AbsolutePosition, Is.EqualTo(new Vector3(128f, 128f, 128f)), "6 m outside, beyond the reach: an illegal position at the takeover is the emergency position, as ever");
        }

        [Test]
        public void SetAgentPositionInfoLeavesARiderWithinTheReachWhereItIsAndPullsOneBeyondItIn()
        {
            WithNeighbourToTheEast();
            MakeTheDeck(length: 24f);
            Root(new Vector3(258f, Y, DeckTop + 1.25f));
            Presence.StartRiding(m_deck.UUID);

            Presence.SetAgentPositionInfo(true, new Vector3(258f, Y, DeckTop + 1.25f), null, Vector3.Zero);
            Assert.That(Presence.AbsolutePosition.X, Is.EqualTo(258f).Within(0.01f), "2 m outside, riding, allowed: where it was put");

            Presence.SetAgentPositionInfo(true, new Vector3(262f, Y, DeckTop + 1.25f), null, Vector3.Zero);
            Step(2);   // the character takes the position it was given, and the copy it makes of it for the presence is that one
            Assert.That(Presence.AbsolutePosition.X, Is.LessThan(256f), "6 m outside is beyond the reach: brought back in, as today");
        }

        [Test]
        public void ForceAgentPositionInRegionBringsInAnAvatarThatRidesNothing()
        {
            WithNeighbourToTheEast();
            Root(new Vector3(100f, Y, DeckTop + 5f), settle: false);
            Presence.SetAgentPositionInfo(true, new Vector3(258f, Y, DeckTop + 5f), null, Vector3.Zero);

            Assert.That(Presence.AbsolutePosition.X, Is.LessThan(256f), "not riding: today's rule");
        }

        [Test]
        public void ANotANumberPositionIsNeverGrantedTheExemption()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            Root(new Vector3(258f, Y, DeckTop + 1.25f));
            Presence.StartRiding(m_deck.UUID);

            Assert.That(Presence.MayStayOutside(new Vector3(float.NaN, Y, DeckTop)), Is.False);
            Assert.That(Presence.MayStayOutside(new Vector3(258f, float.NaN, DeckTop)), Is.False);
            Assert.That(Presence.MayStayOutside(new Vector3(258f, Y, DeckTop)), Is.True, "a number within the reach is");
        }

        // ---- the avatar's own border check

        /// <summary>A root that rides the deck and stands <paramref name="east"/> metres east of its root, put there by the physics (the border check reads the character).</summary>
        private void PlaceTheRiderOnTheDeck(float east)
        {
            Root(new Vector3(253f, Y, DeckTop + 1.25f));
            Presence.StartRiding(m_deck.UUID);
            Presence.PhysicsActor.Position = new Vector3(253f + east, Y, DeckTop + 1.25f);
        }

        [Test]
        public void AControlThatRidesNothingStartsACrossingOfItsOwn()
        {
            WithNeighbourToTheEast();
            Root(new Vector3(253f, Y, DeckTop + 1.25f), settle: false);
            Presence.PhysicsActor.Position = new Vector3(258f, Y, DeckTop + 1.25f);

            Presence.Update();

            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(1), "the setup: a walker 2 m past the line crosses, and the count sees it");
        }

        [Test]
        public void ARiderWithinTheReachWhoseRideIsAllowedStartsNoCrossingOfItsOwn()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);

            Presence.Update();
            Presence.Update();

            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(0), "its ride's crossing carries it, not its own position");
            Assert.That(Presence.AbsolutePosition.X, Is.GreaterThan(256f), "and nothing brought it back");
        }

        [Test]
        public void WhenTheRideEndsTheRiderCrossesByItsOwnPositionInThatHeartbeat()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);
            Presence.Update();
            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(0), "the setup");

            Scene.DeleteSceneObject(m_deck, false);
            Presence.Update();

            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(1));
        }

        [Test]
        public void BeyondTheReachTheRiderCrossesByItsOwnPositionInThatHeartbeat()
        {
            WithNeighbourToTheEast();
            m_deck = MakeDeck(new Vector3(253f, Y, DeckTop), new Vector3(24f, 6f, 0.5f));
            PlaceTheRiderOnTheDeck(8.5f);   // 261.5: 5.5 m outside

            Presence.Update();

            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(1));
        }

        [Test]
        public void WhenTheNeighbourWouldRefuseTheRiderItCrossesByItsOwnPositionAndTheRideAlongHasEnded()
        {
            WithNeighbourToTheEast(east => east.Band.landData.SetAccessEntry(Client.AgentId, AccessList.Ban, default(DateTime)));   // the parcel at its west edge bans this avatar
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);

            Presence.Update();

            Assert.That(Presence.RideAlongEnded, Is.True, "the per-move check asked MayOccupy at the real position: banned over the neighbour's band parcel");
            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(1), "so its own position crosses, and the region entered answers it as a walker");
        }

        [Test]
        public void WhenTheCopyIsGoneNobodyRidesAlongAndTheRiderCrossesByItsOwnPosition()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);
            Scene.AccessCopies.Drop(Neighbour.Handle);

            Presence.Update();

            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(1), "no copy means refused");
        }

        [Test]
        public void AnAllowedRiderIsNotMarkedAsEnded()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);

            Presence.Update();

            Assert.That(Presence.RideAlongEnded, Is.False);
        }

        // ---- the bound in time (ADR 0050 point 3, the note of 2026-12-11): a ride that does not cross does not keep its rider outside

        /// <summary>The ride-along has no clock of its own the test could step: the rider's own clock is the one it measures its time outside on, and the tests move it on in one go.</summary>
        [Test]
        public void ARiderOnADeckThatHasParkedOverTheLineIsLetGoAndCrossesByItsOwnPosition()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);
            Presence.Update();
            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(0), "the setup: for now its ride keeps it, 2 m outside");

            AdvanceRideClock(60000);   // a minute: far beyond any bound a few seconds long
            Presence.Update();

            Assert.That(Presence.RideAlongEnded, Is.True, "the ride has not crossed in all that time: nothing keeps the rider outside the line");
            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(1), "it crosses through the gate of the region entered as any avatar does");
        }

        [Test]
        public void ARiderOnAStoppedRideIsLetGoWithinAFewSecondsAndOnAMovingOneIsNot()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);
            Presence.Update();

            AdvanceRideClock(300);
            Presence.Update();
            Assert.That(Presence.RideAlongEnded, Is.False, "a ride that stops a moment at the line (its script is held there for about a tenth of a second) keeps its rider");

            AdvanceRideClock(2700);   // three seconds in all
            Presence.Update();
            Assert.That(Presence.RideAlongEnded, Is.True, "stopped for three seconds with its rider outside the line: let go");
        }

        [Test]
        public void ARiderOnADeckThatMovesButDoesNotCrossIsLetGoAfterTheLimitAndNotBefore()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);
            Drive(m_deck, new Vector3(0f, 3f, 0f));   // along the line: the deck moves, and its root never crosses it
            Step(10);
            Presence.Update();

            AdvanceRideClock(2000);
            Presence.Update();
            Assert.That(Presence.RideAlongEnded, Is.False, "two seconds outside on a moving ride: kept");
            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(0));

            AdvanceRideClock(60000);
            Presence.Update();
            Assert.That(Presence.RideAlongEnded, Is.True, "a ride that moves and does not cross is no reason to keep a rider outside for a minute");
            Assert.That(Presence.CrossingsStartedByPosition, Is.EqualTo(1));
        }

        [Test]
        public void ARiderThatCameInsideAndGoesOutAgainHasItsTimeOutsideCountedFromThen()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);
            Drive(m_deck, new Vector3(0f, 3f, 0f));
            Step(10);
            Presence.Update();
            AdvanceRideClock(60000);

            Assert.That(Presence.MayStayOutside(new Vector3(250f, Y, DeckTop + 1.25f)), Is.True, "inside the region: not outside, and nothing to bound");
            Assert.That(Presence.MayStayOutside(new Vector3(258f, Y, DeckTop + 1.25f)), Is.True, "the minute outside was not this one: a ride's rider that steps back out is given the time again");
        }

        [Test]
        public void ABotNeverRidesAlong()
        {
            WithNeighbourToTheEast();
            MakeTheDeck();
            PlaceTheRiderOnTheDeck(5f);
            Presence.IsBot = true;
            Assert.That(Presence.MayStayOutside(new Vector3(258f, Y, DeckTop + 1.25f)), Is.False, "a bot is not a rider (ADR 0050 point 2)");
        }
    }
}

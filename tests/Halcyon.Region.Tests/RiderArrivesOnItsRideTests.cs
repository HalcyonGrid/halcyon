using System;
using Halcyon.Framework;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The receiving side (ADR 0050 point 6, handoff brief 63d-c stage C4): an avatar that arrives with a ride that is in the scene and physical becomes a provisional root at the ride's pose now times the place it
    /// stood at, and rides from its first step; a place outside the ride's bounding box grown by 2 m is ignored, and a ride that is not there makes the arrival a walker's: clamped inside, with the whole own
    /// velocity. The gate checks the position the avatar is put at. A real scene, a real character, the physics stepped by the test.
    /// </summary>
    [TestFixture]
    public class RiderArrivesOnItsRideTests : RideRig
    {
        private SceneObjectGroup m_deck;

        private Vector3 OnTheDeck(Vector3 place) { return new Vector3(place.X, place.Y, 0.25f + 0.78f + place.Z); }

        private void MakeTheDeck(Quaternion? rotation = null, bool physical = true)
        {
            m_deck = MakeDeck(new Vector3(128f, 128f, GroundAt(128, 128) + 3f), new Vector3(6f, 6f, 0.5f), rotation, physical);
        }

        [Test]
        public void ARiderIsPutOnItsRideAtTheRidesPoseTimesThePlaceItStoodAt()
        {
            MakeTheDeck(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.PI / 2f));
            Vector3 place = OnTheDeck(new Vector3(1.5f, -1f, 0f));

            ScenePresence rider = Arrive(m_deck.UUID, place, new Vector3(5f, 5f, 300f));

            Vector3 expected = PointOn(m_deck, place);
            Assert.That(rider.PhysicsActor.Position.X, Is.EqualTo(expected.X).Within(0.1f), "on the turned deck, where it stood on it (the position the message carried, 5 m from the corner, is not where it is put)");
            Assert.That(rider.PhysicsActor.Position.Y, Is.EqualTo(expected.Y).Within(0.1f));
            Assert.That(rider.PhysicsActor.Position.Z, Is.EqualTo(expected.Z).Within(0.1f));
            Assert.That(rider.RidingGroupId, Is.EqualTo(m_deck.UUID), "and it is its rider from the start");
            Assert.That(rider.IsProvisionalRoot, Is.True);
        }

        [Test]
        public void ItMovesWithTheDeckFromItsFirstStep()
        {
            MakeTheDeck();
            Drive(m_deck, new Vector3(8f, 0f, 0f));
            Step(3);
            Vector3 place = OnTheDeck(new Vector3(1f, 0.5f, 0f));

            ScenePresence rider = Arrive(m_deck.UUID, place, new Vector3(5f, 5f, 300f), velocity: new Vector3(8f, 0f, 0f), own: new Vector3(8f, 0f, 0f), floor: new Vector3(8f, 0f, 0f));
            Seconds(1.5f);

            Vector3 now = PlaceOn(m_deck, rider.PhysicsActor.Position);
            Assert.That(now.X, Is.EqualTo(place.X).Within(0.4f), "after a second and a half at 8 m/s it is still where it stood on the deck: it was carried from the first moves (the ride rule of physics registers at the first touch, so a step or two), and not left behind (12 m) or thrown ahead");
            Assert.That(now.Y, Is.EqualTo(place.Y).Within(0.3f));
            Assert.That(now.Z, Is.EqualTo(place.Z).Within(0.3f), "and on it");
        }

        [Test]
        public void ARiderThatArrivesWithTheDecksSpeedAsItsOwnAndTheFloorsShareIsNotCountedTwice()
        {
            MakeTheDeck();
            Drive(m_deck, new Vector3(5f, 0f, 0f));
            Step(3);
            Vector3 place = OnTheDeck(new Vector3(0f, 0f, 0f));

            ScenePresence rider = Arrive(m_deck.UUID, place, new Vector3(5f, 5f, 300f), velocity: new Vector3(5f, 0f, 0f), own: new Vector3(5f, 0f, 0f), floor: new Vector3(5f, 0f, 0f));
            Seconds(1.5f);

            Assert.That(PlaceOn(m_deck, rider.PhysicsActor.Position).X, Is.EqualTo(place.X).Within(0.6f), "the deck gives that speed each step: seeded on top of it the rider would be 7 m ahead of the deck");
        }

        [Test]
        public void APlaceOutsideTheBoxGrownByTwoMetresIsIgnoredAndTheAvatarArrivesAsAWalker()
        {
            MakeTheDeck();
            Vector3 place = OnTheDeck(new Vector3(9f, 0f, 0f));   // the deck is 6 m wide: 3 m, and 2 more

            ScenePresence rider = Arrive(m_deck.UUID, place, new Vector3(100f, 100f, GroundAt(100, 100) + 2f));

            Assert.That(rider.RidingGroupId, Is.EqualTo(UUID.Zero));
            Assert.That(rider.PhysicsActor.Position.X, Is.EqualTo(100f).Within(0.1f), "at the position the message carried: a walker");
            Assert.That(rider.PhysicsActor.Position.Y, Is.EqualTo(100f).Within(0.1f));
        }

        [Test]
        public void APlaceJustInsideTheGrownBoxIsTaken()
        {
            MakeTheDeck();
            Vector3 place = OnTheDeck(new Vector3(4.5f, 0f, 0f));   // 1.5 m past the deck's edge

            ScenePresence rider = Arrive(m_deck.UUID, place, new Vector3(100f, 100f, GroundAt(100, 100) + 2f));

            Assert.That(rider.RidingGroupId, Is.EqualTo(m_deck.UUID));
            Assert.That(rider.PhysicsActor.Position.X, Is.EqualTo(128f + 4.5f).Within(0.1f));
        }

        [Test]
        public void ARideThatIsNotThereMakesAWalkersArrivalClampedInsideWithTheWholeOwnVelocity()
        {
            float ground = GroundAt(1, 128);

            ScenePresence rider = Arrive(UUID.Random(), new Vector3(1f, 0f, 1.2f), new Vector3(-2f, 128f, ground + 0.78f + 0.05f), velocity: new Vector3(6f, 0f, 0f), own: new Vector3(6f, 0f, 0f));

            Assert.That(rider.RidingGroupId, Is.EqualTo(UUID.Zero));
            Assert.That(rider.PhysicsActor.Position.X, Is.InRange(0f, 1f), "kept inside the region as a walker is");
            Step(6);
            Assert.That(rider.PhysicsActor.Velocity.X, Is.GreaterThan(3f), "and carries the whole own velocity as the arrival of stage C1 does");
        }

        [Test]
        public void ADeckThatIsNotPhysicalIsNoRide()
        {
            MakeTheDeck(physical: false);

            ScenePresence rider = Arrive(m_deck.UUID, OnTheDeck(Vector3.Zero), new Vector3(100f, 100f, GroundAt(100, 100) + 2f));

            Assert.That(rider.RidingGroupId, Is.EqualTo(UUID.Zero));
            Assert.That(rider.PhysicsActor.Position.X, Is.EqualTo(100f).Within(0.1f), "a walker's arrival");
        }

        [Test]
        public void TheGateChecksThePositionTheRiderIsPutAtAndNotTheOneTheMessageCarried()
        {
            m_deck = MakeDeck(new Vector3(4f, 100.5f, AccessCopyWorld.Z - 1.25f), new Vector3(6f, 6f, 0.5f));
            Holder.Band.landData.SetAccessEntry(Client.AgentId, AccessList.Ban, default(DateTime));   // the parcel at x 0 to 8, y 96 to 112

            ChildAgentUpdate2Response answer = ArriveRaw(m_deck.UUID, OnTheDeck(Vector3.Zero), new Vector3(128f, 128f, AccessCopyWorld.Z));

            Assert.That(answer, Is.EqualTo(ChildAgentUpdate2Response.AccessDenied), "the avatar would stand over the parcel that bans it: a rider is not let in by claiming to stand somewhere else");
        }
    }
}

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

        /// <summary>A teleport is no crossing: its update may carry the ride fields of an avatar that was standing on a ride (the packing of an update does), and a ride in the destination with the same root id (an OAR loaded into two regions) is not what the teleport lands on (review of A5, L3).</summary>
        [Test]
        public void ATeleportUpdateThatNamesARideThatIsHereIsCheckedAtTheTeleportsPositionAndNotAtThatRidesPlace()
        {
            m_deck = MakeDeck(new Vector3(4f, 100.5f, AccessCopyWorld.Z - 1.25f), new Vector3(6f, 6f, 0.5f));
            Holder.Band.landData.SetAccessEntry(Client.AgentId, AccessList.Ban, default(DateTime));   // the parcel at x 0 to 8, y 96 to 112

            ChildAgentUpdate2Response answer = ArriveRaw(m_deck.UUID, OnTheDeck(Vector3.Zero), new Vector3(128f, 128f, AccessCopyWorld.Z), flags: AgentLocomotionFlags.Teleport);

            Assert.That(answer, Is.EqualTo(ChildAgentUpdate2Response.Ok), "the teleport lands at 128, 128, which no parcel bans from: the ride's place is not asked about");
        }

        /// <summary>Where a character that stands on the deck rests, from a settled root avatar of another client over its middle: the place a rider that stood on it is sent with, and the height a standing character has over it.</summary>
        private Vector3 SettledStandingPlace(out Vector3 world)
        {
            MockClientAPI other = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            ScenePresence settled = MakeRoot(other, new Vector3(128f, 128f, GroundAt(128, 128) + 3f + 0.25f + 0.78f + 0.05f));
            Seconds(2f);
            Assert.That(settled.PhysicsActor.CollidingGround, Is.True, "the setup: it stands on the deck");
            world = settled.PhysicsActor.Position;
            Vector3 place = PlaceOn(m_deck, world);
            Scene.RemoveClient(other.AgentId);
            Seconds(0.2f);
            return place;
        }

        /// <summary>
        /// The place a sender records is where its character rested on the deck; the deck in the region entered is the same deck within the rounding of a float, so the place can be a hair inside the deck's top (sunk
        /// by a millimetre or two). The character's own placing used to lift such an arrival by a fixed 0.1 m, which left it falling onto a deck that was moving off (brief 123 item A5): the rider is put in contact, and
        /// not above it, whatever hair it is inside by.
        /// </summary>
        [TestCase(0f, 0f)]
        [TestCase(10f, 0f)]
        [TestCase(20f, 0f)]
        [TestCase(0f, 0.003f)]
        [TestCase(10f, 0.005f)]
        [TestCase(20f, 0.003f)]
        public void ARiderIsPutInContactWithTheDeckAsAStandingCharacterIsAndNotAboveIt(float speed, float sunkBy)
        {
            MakeTheDeck();
            Drive(m_deck, new Vector3(speed, 0f, 0f));
            Step(3);
            // a character at rest on the deck, and the height it has over the deck when it stands (the same deck, the same body: nothing is assumed of the character's height or padding)
            Drive(m_deck, Vector3.Zero);
            Seconds(0.2f);
            Vector3 place = SettledStandingPlace(out Vector3 standingAt);
            Vector3 recorded = new Vector3(place.X, place.Y, place.Z - sunkBy);
            Drive(m_deck, new Vector3(speed, 0f, 0f));
            Step(3);

            ScenePresence rider = Arrive(m_deck.UUID, recorded, new Vector3(5f, 5f, 300f), velocity: new Vector3(speed, 0f, 0f), own: new Vector3(speed, 0f, 0f), floor: new Vector3(speed, 0f, 0f));

            float over = PlaceOn(m_deck, rider.PhysicsActor.Position).Z;
            Assert.That(over, Is.EqualTo(place.Z).Within(0.01f), "put at its place on the deck, with no gap over it: its height over the deck is the standing height (" + place.Z.ToString("F3") + "), not " + (place.Z + 0.1f).ToString("F3"));
            Step(1);
            Assert.That(PlaceOn(m_deck, rider.PhysicsActor.Position).Z, Is.EqualTo(place.Z).Within(0.02f), "and it stays so one step on: it does not drop onto the deck, nor is it lifted off it");
            Assert.That(rider.PhysicsActor.CollidingGround, Is.True, "standing on the deck from its first step: no fall to wait for");
        }

        [Test]
        public void ARiderIsCarriedFromItsFirstStepAndRidesTheDeckAtOnce()
        {
            MakeTheDeck();
            Drive(m_deck, Vector3.Zero);
            Seconds(0.2f);
            Vector3 place = SettledStandingPlace(out Vector3 _);
            Drive(m_deck, new Vector3(10f, 0f, 0f));
            Step(3);

            ScenePresence rider = Arrive(m_deck.UUID, place, new Vector3(5f, 5f, 300f), velocity: new Vector3(10f, 0f, 0f), own: new Vector3(10f, 0f, 0f), floor: new Vector3(10f, 0f, 0f));
            Vector3 before = PlaceOn(m_deck, rider.PhysicsActor.Position);
            Step(1);
            Vector3 after = PlaceOn(m_deck, rider.PhysicsActor.Position);

            Assert.That(after.X - before.X, Is.EqualTo(0f).Within(0.04f), "the deck goes 0.15 m in a step at 10 m/s: the rider goes with it in its first, and is not left 0.15 m behind until the ride rule takes hold");
            Assert.That(rider.RidingGroupId, Is.EqualTo(m_deck.UUID));
        }
    }
}

using System;
using Halcyon.Framework;
using Halcyon.Physics;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The sending side (ADR 0050 points 2 and 6, handoff brief 63d-c stage C4): the avatar's message names the link set it rides and its place in the frame of that link set's root, for any crossing avatar that rides.
    /// A rider is the avatar the character says stands on a physical prim that carries it; a jump on deck keeps the ride for the air grace (1.5 s, the crossing's own clock) while the avatar is over the deck and has
    /// touched nothing else; anything else ends it. A real scene, a real presence, a real character and a real deck, the physics stepped and the grace clock driven by the test.
    /// </summary>
    [TestFixture]
    public class RiderSendsItsRideTests : RideRig
    {
        private SceneObjectGroup m_deck;

        private float Top { get { return GroundAt(128, 128) + 3.25f; } }

        private ScenePresence StandOnTheDeck(Vector3? offsetOnTheDeck = null, Quaternion? deckRotation = null)
        {
            float ground = GroundAt(128, 128);
            m_deck = MakeDeck(new Vector3(128f, 128f, ground + 3f), new Vector3(6f, 6f, 0.5f), deckRotation);
            Vector3 offset = offsetOnTheDeck ?? Vector3.Zero;
            ScenePresence rider = Root(PointOn(m_deck, new Vector3(offset.X, offset.Y, 0.25f + 1.0f)), settle: true);
            Assert.That(rider.PhysicsActor.CollidingGround, Is.True, "the setup: it stands");
            rider.UpdateRide();
            return rider;
        }

        [Test]
        public void AnAvatarStandingOnAPhysicalDeckSendsTheGroupAndItsPlaceInTheRootsFrame()
        {
            StandOnTheDeck(new Vector3(1.5f, -1f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)Math.PI / 2f));

            AgentData data = Pack();

            Assert.That(data.StandingOnGroup, Is.EqualTo(m_deck.UUID), "the ride is the link set, by its id");
            Vector3 expected = PlaceOn(m_deck, Presence.PhysicsActor.Position);
            Assert.That(data.StandingOffset.X, Is.EqualTo(expected.X).Within(0.05f), "its place in the root's frame: the deck is turned a quarter, and the place is where it stands on the deck");
            Assert.That(data.StandingOffset.Y, Is.EqualTo(expected.Y).Within(0.05f));
            Assert.That(data.StandingOffset.Z, Is.EqualTo(expected.Z).Within(0.05f));
            Assert.That(data.StandingOffset.X, Is.EqualTo(1.5f).Within(0.3f), "(and it is about where it was put)");
            Assert.That(data.SatOnGroup, Is.EqualTo(UUID.Zero), "it is not seated");
        }

        [Test]
        public void AnAvatarOnTheGroundSendsNoRide()
        {
            float ground = GroundAt(60, 60);
            Root(new Vector3(60f, 60f, ground + 1.2f), settle: true);
            Presence.UpdateRide();

            AgentData data = Pack();

            Assert.That(Presence.PhysicsActor.CollidingGround, Is.True, "the setup: it stands");
            Assert.That(data.StandingOnGroup, Is.EqualTo(UUID.Zero));
            Assert.That(data.StandingOffset, Is.EqualTo(Vector3.Zero));
        }

        [Test]
        public void AJumpOnDeckKeepsTheRideForOneAndAHalfSecondsAndNoLonger()
        {
            ScenePresence rider = StandOnTheDeck();
            rider.PhysicsActor.Jump(AvatarBody.JumpSpeed(1.006f, 9.8f));
            Step(8);
            Assert.That(rider.PhysicsActor.CollidingGround, Is.False, "the setup: in the air");

            Assert.That(Pack().StandingOnGroup, Is.EqualTo(m_deck.UUID), "in the air, over the deck, having touched nothing else: still its rider");
            AdvanceRideClock(1000);
            Assert.That(Pack().StandingOnGroup, Is.EqualTo(m_deck.UUID), "a second on");
            AdvanceRideClock(600);   // 1.6 s since it was last on the deck
            Assert.That(Pack().StandingOnGroup, Is.EqualTo(UUID.Zero), "past the grace the ride is over");
        }

        [Test]
        public void AnAirGraceOfOneAndAHalfSecondsIsTheConstant()
        {
            Assert.That(RideAlong.AirGrace, Is.EqualTo(TimeSpan.FromSeconds(1.5)));
        }

        [Test]
        public void AnAvatarThatLeavesTheSideOfTheDeckInTheAirStopsRidingAtOnce()
        {
            ScenePresence rider = StandOnTheDeck();
            Vector3 over = PointOn(m_deck, new Vector3(9f, 0f, 6f));   // 6 m wide: 3 m either side of the root
            rider.PhysicsActor.Position = over;
            Seconds(0.3f);
            Assert.That(rider.PhysicsActor.CollidingGround, Is.False, "the setup: in the air");

            Assert.That(Pack().StandingOnGroup, Is.EqualTo(UUID.Zero), "off the side of the deck, within the grace: no longer its rider");
        }

        [Test]
        public void AnAvatarThatLandsOnTheGroundAfterTheDeckRidesNothing()
        {
            ScenePresence rider = StandOnTheDeck();
            float ground = GroundAt(60, 60);
            rider.PhysicsActor.Position = new Vector3(60f, 60f, ground + 3f);
            Seconds(1.5f);
            Assert.That(rider.PhysicsActor.CollidingGround, Is.True, "the setup: on the ground");

            Assert.That(Pack().StandingOnGroup, Is.EqualTo(UUID.Zero), "it stands on anything else: the ride has ended");
        }

        [Test]
        public void AFlyingAvatarRidesNothing()
        {
            ScenePresence rider = StandOnTheDeck();
            rider.PhysicsActor.Flying = true;
            Step(3);

            Assert.That(Pack().StandingOnGroup, Is.EqualTo(UUID.Zero), "an avatar that flies is nobody's rider");
        }

        [Test]
        public void ADeckThatIsDeletedEndsTheRideAndNothingFailsForIt()
        {
            ScenePresence rider = StandOnTheDeck();

            Scene.DeleteSceneObject(m_deck, false);
            Step(2);

            Assert.DoesNotThrow(() => Pack());
            Assert.That(Pack().StandingOnGroup, Is.EqualTo(UUID.Zero), "the ride is not there");
        }

        [Test]
        public void ARideThatMovesIsStillThePlaceOnItTheAvatarStandsOn()
        {
            ScenePresence rider = StandOnTheDeck(new Vector3(1f, 0f, 0f));
            Drive(m_deck, new Vector3(8f, 0f, 0f));
            Seconds(1f);
            rider.UpdateRide();

            AgentData data = Pack();

            Assert.That(data.StandingOnGroup, Is.EqualTo(m_deck.UUID));
            Assert.That(data.StandingOffset.X, Is.EqualTo(1f).Within(0.4f), "it keeps its place on the deck as the deck moves: the place is in the deck's frame, not the world's");
        }
    }
}

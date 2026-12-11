using System;
using System.Collections.Generic;
using System.Net;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A rider that walks or runs on its deck while the ride crosses (the owner's requirement of 2026-12-09, handoff brief 63d-c, brief 123 item A5; ADR 0050 point 9; no jump). The deck stops about 0.1 s at the border and
    /// sets off at its full speed (the ride's script is held there), and the rider's walk is its own: the place it has on the deck afterwards is where its walk took it, whatever the deck did meanwhile, the rider
    /// is never left behind, and one that walks off the edge is a walker and is not carried. A real scene, real characters, the physics stepped by the test with a driven clock.
    /// </summary>
    [TestFixture]
    public class RiderMovingOnItsRideTests : RideRig
    {
        private static readonly Vector3 Far = new Vector3(5f, 5f, 300f);

        private SceneObjectGroup MakeABigDeck(float y)
        {
            return MakeDeck(new Vector3(128f, y, GroundAt(128, (int)y) + 3f), new Vector3(12f, 8f, 0.5f));
        }

        /// <summary>The place a character that stands on the deck rests at, in the frame of the deck's root: found as the other tests of the arrival find it, from a settled avatar of another client.</summary>
        private Vector3 StandingPlace(SceneObjectGroup deck, Vector3 east)
        {
            MockClientAPI other = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            Vector3 centre = PoseOf(deck).Position;
            ScenePresence settled = MakeRoot(other, new Vector3(centre.X + east.X, centre.Y + east.Y, centre.Z + 0.25f + 0.78f + 0.05f));
            Seconds(2f);
            Assert.That(settled.PhysicsActor.CollidingGround, Is.True, "the setup: it stands on the deck");
            Vector3 place = PlaceOn(deck, settled.PhysicsActor.Position);
            Scene.RemoveClient(other.AgentId);
            Seconds(0.2f);
            return place;
        }

        private ScenePresence ArriveOn(SceneObjectGroup deck, Vector3 place, Vector3 deckVelocity)
        {
            Client = new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene };
            return Arrive(deck.UUID, place, Far, velocity: deckVelocity, own: deckVelocity, floor: deckVelocity);
        }

        private Scene m_knownIn;
        private readonly Dictionary<UUID, (uint, float)> _last = new Dictionary<UUID, (uint, float)>();
        private readonly Dictionary<UUID, uint> _sequences = new Dictionary<UUID, uint>();

        /// <summary>
        /// What the viewer's keys are to an avatar that has arrived on a ride and whose viewer has not come yet: a provisional root is a child agent here, and runs on the keys the region it left forwards
        /// (ADR 0045 point 8), the same message the region left sends, with the epoch and the sender the arrival carried.
        /// </summary>
        private void Keys(ScenePresence rider, MockClientAPI client, uint flags, float yawDegrees)
        {
            if (!ReferenceEquals(m_knownIn, Scene))
            {
                SimpleRegionInfo west = new SimpleRegionInfo(999, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
                Scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { west });
                m_knownIn = Scene;
            }
            // A key is sent when it changes, as the region left sends it (and a region takes no more than forty a second): the avatar keeps the keys it was given until it is given others.
            (uint, float) now = (flags, yawDegrees);
            if (_last.TryGetValue(client.AgentId, out (uint, float) last) && last.Equals(now))
            {
                rider.UpdateMovement();
                return;
            }
            _last[client.AgentId] = now;
            Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)(yawDegrees * Math.PI / 180.0));
            _sequences.TryGetValue(client.AgentId, out uint sequence);
            _sequences[client.AgentId] = ++sequence;
            ControlsOutcome outcome = Scene.IncomingForwardedControls(client.AgentId, new ControlsForwardMessage
            {
                SenderRegion = 999UL << 40 | 1000UL << 8, Epoch = 3, Sequence = sequence, ControlFlags = flags,
                BodyRotation = rotation, HeadRotation = rotation, Far = 64f,
                CameraAtAxis = Vector3.UnitX * rotation, CameraLeftAxis = Vector3.UnitY * rotation, CameraUpAxis = Vector3.UnitZ,
            });
            Assert.That(outcome, Is.EqualTo(ControlsOutcome.Delivered), "the keys reach the avatar");
            rider.UpdateMovement();
        }

        private void Walk(ScenePresence rider, MockClientAPI client, float yawDegrees, bool run)
        {
            AgentManager.ControlFlags flags = AgentManager.ControlFlags.AGENT_CONTROL_AT_POS | (run ? AgentManager.ControlFlags.AGENT_CONTROL_FAST_AT : 0);
            Keys(rider, client, (uint)flags, yawDegrees);
        }

        private void Stand(ScenePresence rider, MockClientAPI client)
        {
            Keys(rider, client, 0u, 0f);
        }

        /// <summary>
        /// Two decks and two riders that each arrive on theirs and walk: one deck goes on at its speed, the other stops for five steps (a tenth of a second, about) and sets off again. The rider of the second is
        /// where the rider of the first is on its deck, within 0.1 m: its place is where its walk took it, whether the deck stopped or not.
        /// </summary>
        [TestCase(10f, 0f, false, 0)]
        [TestCase(10f, 0f, false, 1)]
        [TestCase(10f, 180f, false, 0)]
        [TestCase(10f, 90f, false, 1)]
        [TestCase(10f, 0f, true, 0)]
        [TestCase(10f, 180f, true, 1)]
        [TestCase(20f, 0f, false, 0)]
        [TestCase(20f, 0f, false, 1)]
        [TestCase(20f, 180f, false, 0)]
        [TestCase(20f, 90f, false, 1)]
        [TestCase(20f, 0f, true, 0)]
        [TestCase(20f, 180f, true, 1)]
        [TestCase(2f, 0f, false, 0)]
        [TestCase(2f, 90f, true, 1)]
        public void ARiderWalkingOrRunningOnADeckThatStopsAtTheBorderAndSetsOffKeepsTheOffsetItsWalkGaveIt(float speed, float yawDegrees, bool run, int extraStep)
        {
            SceneObjectGroup steady = MakeABigDeck(100f), held = MakeABigDeck(160f);
            Vector3 along = new Vector3(speed, 0f, 0f);
            Drive(steady, Vector3.Zero);
            Drive(held, Vector3.Zero);
            Seconds(0.3f);
            Vector3 start = StandingPlace(steady, new Vector3(-2.5f * (float)Math.Cos(yawDegrees * Math.PI / 180.0), -2.5f * (float)Math.Sin(yawDegrees * Math.PI / 180.0), 0f));
            Vector3 startHeld = StandingPlace(held, new Vector3(-2.5f * (float)Math.Cos(yawDegrees * Math.PI / 180.0), -2.5f * (float)Math.Sin(yawDegrees * Math.PI / 180.0), 0f));
            Drive(steady, along);
            Drive(held, along);
            Step(3);

            ScenePresence a = ArriveOn(steady, start, along);
            MockClientAPI clientA = Client;
            ScenePresence b = ArriveOn(held, startHeld, along);
            MockClientAPI clientB = Client;

            void Frames(int count, Vector3 heldVelocity)
            {
                Drive(held, heldVelocity);
                for (int i = 0; i < count; i++)
                {
                    if (i % 3 == 0)
                    {
                        Walk(a, clientA, yawDegrees, run);
                        Walk(b, clientB, yawDegrees, run);
                    }
                    Step(1);
                }
            }

            Frames(45 + extraStep, along);
            Frames(5, Vector3.Zero);      // the ride's script is held at the border: the deck stops about a tenth of a second
            Frames(30, along);            // and sets off at full speed
            Stand(a, clientA);
            Stand(b, clientB);
            Seconds(0.4f);

            Vector3 placeA = PlaceOn(steady, a.PhysicsActor.Position), placeB = PlaceOn(held, b.PhysicsActor.Position);
            Assert.That(Math.Abs(placeA.X - start.X) + Math.Abs(placeA.Y - start.Y), Is.GreaterThan(1.0f), "the setup: it walked");
            Assert.That(new Vector2(placeB.X - placeA.X, placeB.Y - placeA.Y).Length(), Is.LessThan(0.1f), "the place its walk took it to, as if the deck had not stopped (the walk's own offset, " + new Vector2(placeA.X - start.X, placeA.Y - start.Y) + ")");
            Assert.That(b.RidingGroupId, Is.EqualTo(held.UUID), "never left behind: it still rides its deck");
        }

        /// <summary>A rider that walks off the edge of its deck (the deck at its speed, stopping a tenth of a second at the border) is a walker from the step it is off: the deck's ride does not take it any more.</summary>
        [TestCase(10f)]
        [TestCase(20f)]
        public void ARiderThatWalksOffTheDecksEdgeAsItStopsAndSetsOffIsAWalkerAndIsNotCarried(float speed)
        {
            SceneObjectGroup deck = MakeABigDeck(100f);
            Vector3 along = new Vector3(speed, 0f, 0f);
            Drive(deck, Vector3.Zero);
            Seconds(0.3f);
            Vector3 start = StandingPlace(deck, new Vector3(0f, 3.4f, 0f));   // 0.6 m from the north edge
            Drive(deck, along);
            Step(3);
            ScenePresence rider = ArriveOn(deck, start, along);
            MockClientAPI client = Client;

            for (int i = 0; i < 12; i++)
            {
                if (i % 3 == 0)
                    Walk(rider, client, 90f, false);   // north, off the edge
                Step(1);
                AdvanceRideClock(15);
                rider.UpdateRide();
            }
            Drive(deck, Vector3.Zero);
            for (int i = 0; i < 5; i++)
            {
                if (i % 3 == 0)
                    Walk(rider, client, 90f, false);
                Step(1);
                AdvanceRideClock(15);
                rider.UpdateRide();
            }
            Drive(deck, along);
            for (int i = 0; i < 60; i++)
            {
                if (i % 3 == 0)
                    Walk(rider, client, 90f, false);
                Step(1);
                AdvanceRideClock(15);
                rider.UpdateRide();
            }

            Assert.That(PlaceOn(deck, rider.PhysicsActor.Position).Y, Is.GreaterThan(4f), "it is off the deck's edge (north of it)");
            Assert.That(PoseOf(deck).Position.X - rider.PhysicsActor.Position.X, Is.GreaterThan(3f), "and the deck went on without it: it is not carried");
            Drive(deck, Vector3.Zero);
            Stand(rider, client);
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                AdvanceRideClock(15);
                rider.UpdateRide();
            }
            // the air grace of a rider that has stepped off is a second and a half
            Assert.That(rider.RidingGroupId, Is.EqualTo(UUID.Zero), "it rides nothing now: a walker");
        }

        /// <summary>
        /// A rider that arrives up to the reach outside the edge of the region it enters, on its deck, and walks away from the line on the deck (ADR 0050 point 5). It is put on its ride, and the character has not found the ground
        /// under it in its first move or two: until it has, it is its ride's rider (the ride is not ended by a move that has not yet reported the ride, with the ground flag held), so that it is not brought inside the region
        /// as a walker the ride no longer carries (the provisional root's clamp, the takeover's emergency position, a crossing of its own back that fails and bounces it).
        /// </summary>
        [TestCase(2f, 0)]
        [TestCase(2f, 1)]
        [TestCase(2f, 2)]
        [TestCase(10f, 0)]
        [TestCase(10f, 1)]
        [TestCase(10f, 2)]
        [TestCase(20f, 0)]
        [TestCase(20f, 1)]
        public void AnArrivalOutsideTheEdgeOnItsDeckThatWalksAwayFromTheLineKeepsItsRideFromItsFirstStep(float speed, int lead)
        {
            WithNeighbourToTheWest();
            SceneObjectGroup deck = MakeDeck(new Vector3(3f, 100f, GroundAt(3, 100) + 3f), new Vector3(12f, 8f, 0.5f));
            Vector3 along = new Vector3(speed, 0f, 0f);
            Drive(deck, Vector3.Zero);
            Seconds(0.3f);
            Vector3 centre = StandingPlace(deck, Vector3.Zero);
            Drive(deck, along);
            Step(3 + lead);
            Vector3 place = new Vector3(-1f - PoseOf(deck).Position.X, centre.Y, centre.Z);   // 1 m outside the west edge of the region, where the deck is now

            ScenePresence rider = ArriveOn(deck, place, along);
            MockClientAPI client = Client;
            Assert.That(rider.PhysicsActor.Position.X, Is.LessThan(-0.5f), "the setup: it is put outside the edge, where its ride took it");

            for (int i = 0; i < 24; i++)
            {
                if (i % 3 == 0)
                    Walk(rider, client, 180f, false);   // away from the line on the deck: west, against the deck's way
                Step(1);
                AdvanceRideClock(15);
                rider.Update();

                Assert.That(rider.RidingGroupId, Is.EqualTo(deck.UUID), "it rides its deck at frame " + i + " (x " + rider.PhysicsActor.Position.X + ")");
                Vector3 onTheDeck = PlaceOn(deck, rider.PhysicsActor.Position);
                Assert.That(onTheDeck.X, Is.EqualTo(place.X).Within(1f), "and it stands where its walk took it on the deck, not brought inside the region at frame " + i + ": " + onTheDeck);
            }
        }

        /// <summary>The same arrival after its viewer has come (the provisional root is a root): its own border check finds its ride, and starts no crossing of its own back; it is not bounced to where it came from.</summary>
        [TestCase(2f)]
        [TestCase(10f)]
        public void ARiderOutsideTheEdgeOnItsDeckThatHasBecomeARootStartsNoCrossingOfItsOwn(float speed)
        {
            WithNeighbourToTheWest();
            SceneObjectGroup deck = MakeDeck(new Vector3(3f, 100f, GroundAt(3, 100) + 3f), new Vector3(12f, 8f, 0.5f));
            Vector3 along = new Vector3(speed, 0f, 0f);
            Drive(deck, Vector3.Zero);
            Seconds(0.3f);
            Vector3 centre = StandingPlace(deck, Vector3.Zero);
            Drive(deck, along);
            Step(3);
            Vector3 place = new Vector3(-1f - PoseOf(deck).Position.X, centre.Y, centre.Z);

            ScenePresence rider = ArriveOn(deck, place, along);
            MockClientAPI client = Client;
            SceneObjectPart parent = rider.MakeRootAgent(rider.PhysicsActor.Position);
            rider.PostProcessMakeRootAgent(parent, false);
            Assert.That(rider.IsChildAgent, Is.False, "the setup: its viewer has come");

            for (int i = 0; i < 24; i++)
            {
                if (i % 3 == 0)
                    Walk(rider, client, 180f, false);
                Step(1);
                AdvanceRideClock(15);
                rider.Update();

                Assert.That(rider.CrossingsStartedByPosition, Is.EqualTo(0), "its own position started no crossing at frame " + i);
                Assert.That(rider.RidingGroupId, Is.EqualTo(deck.UUID), "it rides its deck at frame " + i);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The place a standing rider is recorded at (ADR 0050 point 6 item 3, handoff brief 63d-c stage C8): where the rider stands on the ride, in the ride root's frame, at the step the crossing begins. The character moves every
    /// second step and the deck every step; the record is read from the character's follow point on the deck, so that at any step, and at any speed, it is the place the rider stood at on the deck and not a step of the deck behind it
    /// (0.28 m at 20 m/s: the region entered put the rider that far behind the deck's middle).
    /// </summary>
    [TestFixture]
    public class StandingRiderPlaceTests : RideAlongRig
    {
        /// <summary>A deck that starts well back from the line and is driven east at the speed; the rider has stood on it at rest, one metre east of the root. Returns the rider and its place at rest.</summary>
        private ScenePresence DriveTowardsTheLine(float speed, out Vector3 placeAtRest)
        {
            WithNeighbourToTheEast();
            Deck = MakeDeck(new Vector3(232f, Y, DeckTop), new Vector3(8f, 6f, 0.5f));
            ScenePresence rider = MakeRoot(new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene }, new Vector3(233f, Y, DeckTop + 1.25f));
            Seconds(1.5f);
            Establish(rider);
            rider.UpdateRide();
            Assert.That(rider.RidingGroupId, Is.EqualTo(Deck.UUID), "the setup: the rider stands on the deck and rides it");
            placeAtRest = PlaceOn(Deck, rider.PhysicsActor.Position);

            Drive(Deck, new Vector3(speed, 0f, 0f));
            // until the rider is within the reach of the line, on the move
            for (int i = 0; i < 2000 && rider.PhysicsActor.Position.X < 252.5f; i++)
                Step();
            Assert.That(rider.PhysicsActor.Position.X, Is.GreaterThan(252f), "the setup: the ride has come up to the line");
            return rider;
        }

        [TestCase(2f)]
        [TestCase(10f)]
        [TestCase(20f)]
        public void TheRecordedPlaceIsWhereTheRiderStandsOnTheDeckAtEveryStep(float speed)
        {
            ScenePresence rider = DriveTowardsTheLine(speed, out Vector3 placeAtRest);
            Assert.That(PlaceOn(Deck, rider.PhysicsActor.Position).X, Is.EqualTo(placeAtRest.X).Within(0.1f), "the setup: the rider is carried, at the step the record will be taken");

            List<string> worst = new List<string>();
            float largest = 0f;
            for (int step = 0; step < 8; step++)
            {
                List<StandingRider> taken = Collect();
                if (taken.Count == 1)
                {
                    float error = Math.Abs(taken[0].Place.X - placeAtRest.X);
                    largest = Math.Max(largest, error);
                    if (error > 0.05f)
                        worst.Add(string.Format("step {0}: place x {1:F3} against {2:F3} at rest", step, taken[0].Place.X, placeAtRest.X));
                }
                else
                    worst.Add("step " + step + ": " + taken.Count + " riders taken");
                Step();
            }

            Assert.That(worst, Is.Empty, "at " + speed + " m/s the place recorded is the one the rider stands at on the deck (largest " + largest.ToString("F3") + " m)");
        }

        // ---- the place a rider that is not recorded names in its message (review of A5, L1)

        /// <summary>A rider that stands on a deck driven east at the speed, 1 m east of its root, and the place it stands at on it.</summary>
        private ScenePresence StandOnADeckThatMoves(float speed, out Vector3 placeAtRest)
        {
            WithNeighbourToTheEast();
            Deck = MakeDeck(new Vector3(180f, Y, DeckTop), new Vector3(8f, 6f, 0.5f));   // well back from the line: this ride does not cross
            ScenePresence rider = MakeRoot(new MockClientAPI { AgentId = UUID.Random(), SessionId = UUID.Random(), Scene = Scene }, new Vector3(181f, Y, DeckTop + 1.25f));
            Seconds(1.5f);
            Establish(rider);
            rider.UpdateRide();
            Assert.That(rider.RidingGroupId, Is.EqualTo(Deck.UUID), "the setup: the rider stands on the deck and rides it");
            placeAtRest = PlaceOn(Deck, rider.PhysicsActor.Position);
            Drive(Deck, new Vector3(speed, 0f, 0f));
            Step(20);
            Assert.That(PlaceOn(Deck, rider.PhysicsActor.Position).X, Is.EqualTo(placeAtRest.X).Within(0.1f), "the setup: the rider is carried");
            Presence = rider;
            return rider;
        }

        /// <summary>The message of a rider whose own transit has suspended its character while its ride (which is not crossing) goes on: the place it names is where it stood on the deck when it was suspended, not where the deck has gone since.</summary>
        [TestCase(10f)]
        [TestCase(20f)]
        public void TheMessageOfASuspendedRiderNamesTheDeckPlaceItWasSuspendedAt(float speed)
        {
            ScenePresence rider = StandOnADeckThatMoves(speed, out Vector3 placeAtRest);
            rider.PhysicsActor.Suspend();
            Step(6);   // the deck goes on for about 0.1 s while the avatar's transit packs its message: 1 m at 10 m/s, 2 m at 20

            AgentData data = Pack();

            Assert.That(data.StandingOnGroup, Is.EqualTo(Deck.UUID), "it still names its ride " + rider.PhysicsActor.RideRootUuid + " " + rider.RidingGroupId + " " + rider.PhysicsActor.CollidingGround + " " + rider.PhysicsActor.Flying);
            Assert.That(data.StandingOffset.X, Is.EqualTo(placeAtRest.X).Within(0.1f), "where it stood on the deck, not where the deck has gone since (" + speed + " m/s)");
            Assert.That(data.StandingOffset.Y, Is.EqualTo(placeAtRest.Y).Within(0.1f));
        }

        /// <summary>When the character follows no point of the deck (a suspended one is not renewed), no place is sent that could be off by more than the box margin: the rider names no ride, and walks.</summary>
        [Test]
        public void ARiderWhoseDeckPointIsOldNamesNoRideAndWalks()
        {
            ScenePresence rider = StandOnADeckThatMoves(10f, out Vector3 placeAtRest);
            rider.PhysicsActor.Suspend();
            Seconds(1.5f);   // the record is renewed with each move: a suspended character's is long out of date, and the deck is 15 m on

            AgentData data = Pack();

            Assert.That(data.StandingOnGroup, Is.EqualTo(UUID.Zero), "a place that may be metres off is not sent");
        }
    }
}

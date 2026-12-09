using System;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A ride and its standing riders cross together (ADR 0050 points 6 and 7, handoff brief 63d-c stage C5): the object's physics and its riders' characters are suspended in one command (no step runs with one suspended and
    /// the other not), resumed in one, and put back inside by one displacement. The model of a rider is brief 79d's and is not changed here.
    /// </summary>
    public partial class JoltPrimTests
    {
        private (JoltPrim Deck, JoltCharacter Rider) StandOnADeck(Vector3 deckPosition)
        {
            JoltPrim deck = AddDeck(deckPosition, UUID.Random());
            JoltCharacter rider = AddAvatar(new Vector3(deckPosition.X, deckPosition.Y, deckPosition.Z + 0.25f + StandingCentre + 0.05f), false, 70f, 1.006f);
            Seconds(1f);
            Assert.That(rider.CollidingGround, Is.True, "the setup: it stands");
            return (deck, rider);
        }

        [Test]
        public void ARideAndItsRidersAreSuspendedInOneCommand()
        {
            (JoltPrim deck, JoltCharacter rider) = StandOnADeck(new Vector3(128f, 60f, Ground + 5f));
            long before = m_scene.QueuedCommandCount;

            deck.Suspend(new[] { rider });
            long queued = m_scene.QueuedCommandCount - before;
            Step(1);

            Assert.That(queued, Is.EqualTo(1), "one command does both, so that no step can run between them");
            Assert.That(rider.IsSuspended, Is.True, "the rider is frozen");
            Vector3 stopped = rider.Position;
            deck.Velocity = new Vector3(5f, 0f, 0f);
            Step(10);
            Assert.That(rider.Position, Is.EqualTo(stopped), "and does not move while the ride is suspended");
        }

        [Test]
        public void ARideAndItsRidersAreResumedInOneCommand()
        {
            (JoltPrim deck, JoltCharacter rider) = StandOnADeck(new Vector3(128f, 60f, Ground + 5f));
            rider.Suspend();
            deck.Suspend();
            Step(1);
            Assert.That(rider.IsSuspended, Is.True, "the setup");
            long before = m_scene.QueuedCommandCount;

            deck.Resume(new[] { rider });
            long queued = m_scene.QueuedCommandCount - before;
            Step(1);

            Assert.That(queued, Is.EqualTo(1));
            Assert.That(rider.IsSuspended, Is.False, "the rider runs again with the ride");
        }

        [Test]
        public void ARideWithNoRidersIsSuspendedAsEver()
        {
            (JoltPrim deck, JoltCharacter rider) = StandOnADeck(new Vector3(128f, 60f, Ground + 5f));

            deck.Suspend(Array.Empty<JoltCharacter>());
            Step(1);

            Assert.That(rider.IsSuspended, Is.False, "nobody was named");
        }

        [Test]
        public void ARideThatIsPutBackInsideMovesItsRidersByTheSameDisplacementInTheSameCommand()
        {
            (JoltPrim deck, JoltCharacter rider) = StandOnADeck(new Vector3(128f, 60f, Ground + 5f));
            deck.Position = new Vector3(257f, 60f, Ground + 5f);
            rider.Position = new Vector3(257.5f, 60.5f, Ground + 5f + 0.25f + StandingCentre + 0.05f);
            Step(2);
            Vector3 offset = rider.Position - deck.Position;
            long before = m_scene.QueuedCommandCount;

            deck.CrossingFailure(new[] { rider });
            long queued = m_scene.QueuedCommandCount - before;
            Step(1);

            Assert.That(queued, Is.EqualTo(1));
            Assert.That(deck.Position.X, Is.LessThan(256f), "the ride is back inside");
            Vector3 after = rider.Position - deck.Position;
            Assert.That(after.X, Is.EqualTo(offset.X).Within(0.05f), "and the rider is where it was on it");
            Assert.That(after.Y, Is.EqualTo(offset.Y).Within(0.05f));
            Assert.That(after.Z, Is.EqualTo(offset.Z).Within(0.05f));
        }
    }
}

using System;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A standing rider is carried by the deck's displacement between two moves, not by the deck's velocity as of its last move (handoff brief 63d-c, brief 123 item A5; the owner's decision of 2026-12-10, a
    /// workaround that departs from ADR physics/0008's riding rule, kept in one place in <c>JoltCharacter</c>). At a border the ride's script is held about 0.1 s and the deck stops and sets off again at full speed;
    /// a character moves every second step (30 per second), so the deck's velocity at the character's move is the velocity of one step in the two the move covers. The deck here is driven by the test at the
    /// step, so every change of its velocity falls on a step the test chooses; the frame counter of the fixture is reset, so that the steps the characters move on are the same in every run of a test.
    /// </summary>
    public partial class JoltPrimTests
    {
        private const float DeckLimitOfPlace = 0.1f;

        /// <summary>
        /// The fixture's frame counter (<c>m_frame</c>) is never reset, and the characters move on its even frames, so a test that runs a number of steps changes the frame every later test of the fixture starts on, and
        /// some of those (the raft, a platform driven by a script) are sensitive to it. These tests put it back as they found it.
        /// </summary>
        private IDisposable KeepTheFrameCounter()
        {
            return new FrameCounterKeeper(this, m_frame);
        }

        private sealed class FrameCounterKeeper : IDisposable
        {
            private readonly JoltPrimTests _fixture;
            private readonly uint _frame;

            public FrameCounterKeeper(JoltPrimTests fixture, uint frame)
            {
                _fixture = fixture;
                _frame = frame;
            }

            public void Dispose()
            {
                _fixture.m_frame = _frame;
            }
        }

        /// <summary>A deck of 6 x 6 x 0.5 m (or the given size) held level that the test drives (a velocity along x or y, a spin about z), and a rider standing on it at an offset of its centre.</summary>
        private (JoltPrim deck, Action<Vector3, float> drive, JoltCharacter rider) RiderOnADriven(Vector3 deckPosition, Vector3 offset, float length = 6f, float width = 6f)
        {
            var d = (deck: AddPhysicalBox(deckPosition, new Vector3(length, width, 0.5f), new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, 1000f / (length * width * 0.5f))), 0);
            d.deck.Uuid = UUID.Random();
            Action<Vector3, float> drive = (v, spin) => RunSync(scene =>
            {
                scene.World.Bodies.SetGravityFactor(d.deck.Body, 0f);
                scene.World.Bodies.SetLinearAndAngularVelocity(d.deck.Body, new System.Numerics.Vector3(v.X, v.Y, v.Z), new System.Numerics.Vector3(0f, 0f, spin));
            });

            JoltCharacter rider = AddAvatar(new Vector3(deckPosition.X + offset.X, deckPosition.Y + offset.Y, deckPosition.Z + 0.25f + StandingCentre + 0.05f), false, 70f, 1.006f);
            Seconds(1f);
            Assert.That(rider.CollidingGround, Is.True, "the setup: it stands");
            return (d.deck, drive, rider);
        }

        private Vector3 DeckAt(JoltPrim deck)
        {
            Vector3 at = Vector3.Zero;
            RunSync(scene =>
            {
                System.Numerics.Vector3 p = scene.World.Bodies.GetPosition(deck.Body);
                at = new Vector3(p.X, p.Y, p.Z);
            });
            return at;
        }

        /// <summary>Steps with the deck driven at the velocity until the next step to run is of the given parity (the characters move on even steps), then returns.</summary>
        private void StepToParity(Action<Vector3, float> drive, Vector3 velocity, bool nextIsEven)
        {
            while ((m_frame % 2 == 0) != nextIsEven)
            {
                drive(velocity, 0f);
                Step(1);
            }
        }

        /// <summary>Steps on, with the deck driven at the velocity, until the step just run was one that ends a move of the characters: the rider is then where its move put it, and not a step behind the deck (a character moves every second step).</summary>
        private void StepToJustAfterAMove(Action<Vector3, float> drive, Vector3 velocity)
        {
            do
            {
                drive(velocity, 0f);
                Step(1);
            }
            while (m_frame % 2 == 0);
        }

        /// <summary>The rider's place on the deck, in the deck's x and y (the deck is held level and does not turn in these tests).</summary>
        private Vector2 PlaceOnTheDeck(JoltPrim deck, JoltCharacter rider)
        {
            Vector3 d = DeckAt(deck);
            Vector3 r = Where(rider);
            return new Vector2(r.X - d.X, r.Y - d.Y);
        }

        /// <summary>
        /// A deck that stops for about 0.1 s and sets off again at its full speed keeps its rider where it stood. The hold is five steps, so that one of its two changes of velocity falls inside a move of the rider,
        /// whichever step the hold starts on (a hold of an even number of steps puts both on the same side of a move and the two errors cancel). With the deck's velocity at the move the rider lags (or runs ahead of) the deck by the
        /// distance of one step of the deck: 0.033 m at 2 m/s, 0.17 m at 10, 0.33 at 20.
        /// </summary>
        [TestCase(2f, true)]
        [TestCase(2f, false)]
        [TestCase(10f, true)]
        [TestCase(10f, false)]
        [TestCase(20f, true)]
        [TestCase(20f, false)]
        public void ADeckThatStopsForATenthOfASecondAndSetsOffAtFullSpeedKeepsItsRiderWithinATenthOfAMetreOfItsPlace(float speed, bool holdStartsOnAMoveStep)
        {
            using (KeepTheFrameCounter())
            {
                var r = RiderOnADriven(new Vector3(20f, 60f, Ground + 5f), Vector3.Zero);
                Vector3 along = new Vector3(speed, 0f, 0f);
                r.drive(along, 0f);
                Seconds(0.5f);
                StepToJustAfterAMove(r.drive, along);
                Vector2 before = PlaceOnTheDeck(r.deck, r.rider);

                StepToParity(r.drive, along, holdStartsOnAMoveStep);
                for (int i = 0; i < 5; i++)
                {
                    r.drive(Vector3.Zero, 0f);
                    Step(1);
                }

                for (int i = 0; i < 60; i++)
                {
                    r.drive(along, 0f);
                    Step(1);
                }

                StepToJustAfterAMove(r.drive, along);
                Vector2 after = PlaceOnTheDeck(r.deck, r.rider);
                Assert.That(Vector2.Distance(after, before), Is.LessThan(DeckLimitOfPlace), "it is where it stood on the deck: the deck's own displacement carried it through the stop and the start");
                Assert.That(r.rider.RideRootUuid, Is.Not.EqualTo(UUID.Zero), "and it still rides");
            }
        }

        /// <summary>A deck set going from rest at full speed in one step and stopped again in one step: the displacement carries the rider, the velocity at the move over-reaches by a step on the one change that is inside a move.</summary>
        [TestCase(2f)]
        [TestCase(10f)]
        [TestCase(20f)]
        public void ADeckThatAcceleratesHardAndBrakesHardKeepsItsRiderWithinATenthOfAMetreOfItsPlace(float speed)
        {
            using (KeepTheFrameCounter())
            {
                var r = RiderOnADriven(new Vector3(20f, 60f, Ground + 5f), Vector3.Zero);
                StepToJustAfterAMove(r.drive, Vector3.Zero);
                Vector2 before = PlaceOnTheDeck(r.deck, r.rider);
                Vector3 along = new Vector3(speed, 0f, 0f);

                // set off on a step that a move ends (the move covers the step before it too, in which the deck was at rest), hold an odd number of steps (the stop falls between moves), and stop
                StepToParity(r.drive, Vector3.Zero, true);
                for (int i = 0; i < 61; i++)
                {
                    r.drive(along, 0f);
                    Step(1);
                }

                for (int i = 0; i < 61; i++)
                {
                    r.drive(Vector3.Zero, 0f);
                    Step(1);
                }

                StepToJustAfterAMove(r.drive, Vector3.Zero);
                Vector2 after = PlaceOnTheDeck(r.deck, r.rider);
                Assert.That(Vector2.Distance(after, before), Is.LessThan(DeckLimitOfPlace), "it moved with the deck and stopped with it");
            }
        }

        /// <summary>
        /// A turning deck carries its rider round at the deck's own displacement. The rider's own tangent velocity at its last place, taken for a whole move, takes it in a straight line off the circle (the radius grows by a factor of
        /// 1 / cos of the angle of a move at each move): about 0.08 m over two seconds at 2.5 m from the centre and 1.5 rad/s, measured.
        /// </summary>
        [Test]
        public void ATurningDeckKeepsItsRiderAtItsPlaceOnTheDeck()
        {
            using (KeepTheFrameCounter())
            {
                var r = RiderOnADriven(new Vector3(100f, 60f, Ground + 5f), new Vector3(2.5f, 0f, 0f));
                float spin = 1.5f;

                for (int i = 0; i < 120; i++)
                {
                    r.drive(Vector3.Zero, spin);
                    Step(1);
                }

                System.Numerics.Quaternion q = System.Numerics.Quaternion.Identity;
                RunSync(scene => q = scene.World.Bodies.GetRotation(r.deck.Body));
                Vector3 rel = Where(r.rider) - DeckAt(r.deck);
                System.Numerics.Vector3 local = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(rel.X, rel.Y, rel.Z), System.Numerics.Quaternion.Inverse(q));

                Assert.That(new System.Numerics.Vector2(local.X, local.Y).Length(), Is.EqualTo(2.5f).Within(0.05f), "it is as far from the centre as it was: carried round, not off along the tangent");
                Assert.That(local.X, Is.EqualTo(2.5f).Within(0.08f), "and at the same place on the deck");
                Assert.That(Math.Abs(local.Y), Is.LessThan(0.08f));
            }
        }

        /// <summary>
        /// The owner's requirement of 2026-12-09 (a rider moving on the deck while the ride crosses; no jump): a rider walking or running on the deck as it stops and sets off keeps the place its walk took it to. Two decks side by side,
        /// the one never stopped and the one that is, each with a rider given the same command at the same moment: the second's place on its deck is the first's, within 0.1 m. Walking is towards the direction of travel (where the
        /// line is), away from it, and along the line; running is the same at a run's speed.
        /// </summary>
        [TestCase(10f, 3.2f, 1f, 0f)]
        [TestCase(10f, 3.2f, -1f, 0f)]
        [TestCase(10f, 3.2f, 0f, 1f)]
        [TestCase(10f, 5.1f, 1f, 0f)]
        [TestCase(10f, 5.1f, -1f, 0f)]
        [TestCase(10f, 5.1f, 0f, 1f)]
        [TestCase(20f, 3.2f, 1f, 0f)]
        [TestCase(20f, 3.2f, -1f, 0f)]
        [TestCase(20f, 3.2f, 0f, 1f)]
        [TestCase(20f, 5.1f, 1f, 0f)]
        [TestCase(20f, 5.1f, -1f, 0f)]
        [TestCase(20f, 5.1f, 0f, 1f)]
        [TestCase(2f, 3.2f, 1f, 0f)]
        [TestCase(2f, 5.1f, -1f, 0f)]
        public void ARiderWalkingOrRunningOnADeckThatStopsAndSetsOffKeepsTheOffsetItsWalkGaveIt(float deckSpeed, float gait, float dirX, float dirY)
        {
            using (KeepTheFrameCounter())
            {
                // a deck of 12 x 8 m, and the rider starts 3 m back from the centre along its walk: a run of a second does not leave the deck, and it is far from the edge that the deck's move of a move (0.67 m at 20 m/s) takes from under it
                Vector3 start = new Vector3(-3f * dirX, -2.5f * dirY, 0f);
                var steady = RiderOnADriven(new Vector3(20f, 60f, Ground + 5f), start, 12f, 8f);
                var held = RiderOnADriven(new Vector3(20f, 120f, Ground + 5f), start, 12f, 8f);
                Vector3 along = new Vector3(deckSpeed, 0f, 0f);

                steady.drive(along, 0f);
                held.drive(along, 0f);
                Seconds(0.5f);

                Vector3 walk = new Vector3(dirX * gait, dirY * gait, 0f);
                steady.rider.Velocity = walk;
                held.rider.Velocity = walk;
                StepBoth(steady.drive, held.drive, along, along, 12);

                // the hold, started on a step a move ends, so that the change of velocity is inside a move
                while (m_frame % 2 != 0)
                {
                    StepBoth(steady.drive, held.drive, along, along, 1);
                }

                StepBoth(steady.drive, held.drive, along, Vector3.Zero, 5);
                StepBoth(steady.drive, held.drive, along, along, 36);

                do { StepBoth(steady.drive, held.drive, along, along, 1); } while (m_frame % 2 == 0);
                Vector2 a = PlaceOnTheDeck(steady.deck, steady.rider);
                Vector2 b = PlaceOnTheDeck(held.deck, held.rider);
                Assert.That(Vector2.Distance(a, b), Is.LessThan(DeckLimitOfPlace), "the place its walk took it to, as if the deck had not stopped");
                Assert.That(held.rider.RideRootUuid, Is.Not.EqualTo(UUID.Zero), "still on the deck");
                Assert.That(Math.Abs(a.X - start.X) + Math.Abs(a.Y - start.Y), Is.GreaterThan(1.5f), "the setup: it walked");
            }
        }

        private void StepBoth(Action<Vector3, float> driveA, Action<Vector3, float> driveB, Vector3 a, Vector3 b, int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                driveA(a, 0f);
                driveB(b, 0f);
                Step(1);
            }
        }

        /// <summary>
        /// A rider who walks off the edge of the deck while it stops and sets off is a walker from the step it is off: it is not carried by the deck after it (the ride ends at once, ADR 0050 point 2), and it falls to the
        /// ground behind the deck's path.
        /// </summary>
        [TestCase(10f)]
        [TestCase(20f)]
        public void ARiderWhoWalksOffTheDecksEdgeWhileItStopsAndSetsOffIsNotCarriedByItAfterwards(float deckSpeed)
        {
            using (KeepTheFrameCounter())
            {
                // at the back edge, walking back: it is off in a fraction of a second, with the deck moving away ahead
                var r = RiderOnADriven(new Vector3(60f, 60f, Ground + 5f), new Vector3(-2.7f, 0f, 0f));
                Vector3 along = new Vector3(deckSpeed, 0f, 0f);
                r.drive(along, 0f);
                Seconds(0.5f);

                r.rider.Velocity = new Vector3(-3.2f, 0f, 0f);
                while (m_frame % 2 != 0)
                {
                    r.drive(along, 0f);
                    Step(1);
                }

                for (int i = 0; i < 5; i++)
                {
                    r.drive(Vector3.Zero, 0f);
                    Step(1);
                }

                for (int i = 0; i < 120; i++)
                {
                    r.drive(along, 0f);
                    Step(1);
                }

                Assert.That(r.rider.RideRootUuid, Is.EqualTo(UUID.Zero), "it is not riding the deck any more");
                Assert.That(Where(r.rider).Z, Is.LessThan(Ground + 5f - 2f), "it fell from the deck");
                Assert.That(DeckAt(r.deck).X - Where(r.rider).X, Is.GreaterThan(10f), "and the deck went on without it: it is behind");
            }
        }

        /// <summary>A deck that is placed (set to a position some metres away, as a script's llSetPos or a teleport does) is not a deck that drove there: its rider is not taken with it by the displacement carry, as it was not before it.</summary>
        [Test]
        public void ADeckThatIsPlacedFarAwayDoesNotTakeItsRiderWithIt()
        {
            using (KeepTheFrameCounter())
            {
                var r = RiderOnADriven(new Vector3(20f, 60f, Ground + 5f), Vector3.Zero);
                r.drive(Vector3.Zero, 0f);
                Seconds(0.5f);
                Vector3 rider = Where(r.rider);

                r.deck.Position = r.deck.Position + new Vector3(6f, 0f, 0f);
                for (int i = 0; i < 6; i++)
                {
                    r.drive(Vector3.Zero, 0f);
                    Step(1);
                }

                Assert.That(Math.Abs(Where(r.rider).X - rider.X), Is.LessThan(1f), "it is where it was: the deck was placed, not driven");
            }
        }

        /// <summary>
        /// What the viewer is told of a rider is its place at the time it is read, which is any step: the character moves every second step and the deck every step, so a rider that is carried by its own moves alone is a step
        /// of the deck behind it between them (0.3 m at 20 m/s). Its place on the deck is the same at every step, steady and through a stop of a tenth of a second and a start again.
        /// </summary>
        [TestCase(10f)]
        [TestCase(20f)]
        public void ARiderIsAtItsPlaceOnTheDeckAtEveryStepAndNotOnlyAfterItsMove(float deckSpeed)
        {
            using (KeepTheFrameCounter())
            {
                var r = RiderOnADriven(new Vector3(20f, 60f, Ground + 5f), Vector3.Zero);
                Vector3 along = new Vector3(deckSpeed, 0f, 0f);
                r.drive(along, 0f);
                Seconds(0.5f);
                StepToJustAfterAMove(r.drive, along);
                Vector2 start = PlaceOnTheDeck(r.deck, r.rider);
                float worst = 0f;
                for (int i = 0; i < 60; i++)
                {
                    r.drive(i >= 20 && i < 25 ? Vector3.Zero : along, 0f);
                    Step(1);
                    worst = Math.Max(worst, (PlaceOnTheDeck(r.deck, r.rider) - start).Length());
                }

                Assert.That(worst, Is.LessThan(0.06f), "at no step is it more than a hair from its place on the deck (the largest distance in 60 steps, a stop in the middle)");
            }
        }

        /// <summary>A deck whose pose jumps by more than it could have driven in the step (a fault, a pose set in the middle of a move) is not followed by the displacement carry: the rider does not take the jump as the deck's motion (and is not reported flying at 60 m/s).</summary>
        [Test]
        public void ADeckThatJumpsFurtherThanItCouldDriveIsNotFollowedByItsRiderAndTheRidersVelocityIsNotTheJump()
        {
            using (KeepTheFrameCounter())
            {
                var r = RiderOnADriven(new Vector3(20f, 60f, Ground + 5f), Vector3.Zero);
                Vector3 along = new Vector3(10f, 0f, 0f);
                r.drive(along, 0f);
                Seconds(0.5f);
                StepToJustAfterAMove(r.drive, along);
                Vector2 before = PlaceOnTheDeck(r.deck, r.rider);

                r.deck.Position = r.deck.Position + new Vector3(1.5f, 0f, 0f);
                float fastest = 0f;
                for (int i = 0; i < 6; i++)
                {
                    r.drive(along, 0f);
                    Step(1);
                    fastest = Math.Max(fastest, Math.Abs(r.rider.Velocity.X));
                }

                Assert.That((PlaceOnTheDeck(r.deck, r.rider) - before).X, Is.LessThan(-1f), "the jump was not taken as the deck's motion: the rider is left where the jump left it behind");
                Assert.That(fastest, Is.LessThan(25f), "and it is not reported flying at the speed of the jump over a step");
            }
        }

        /// <summary>
        /// The place a rider follows on its deck (what the region records a rider at when the ride's crossing begins, brief 63d-c stage C8) is the place on the deck at every step, the steps without a move of the
        /// character too, at 20 m/s; a deck it does not follow, and an avatar that follows none, give none.
        /// </summary>
        [TestCase(2f)]
        [TestCase(20f)]
        public void TheRiderReadsItsPlaceOnTheDeckItFollowsAtEveryStep(float speed)
        {
            using (KeepTheFrameCounter())
            {
                var r = RiderOnADriven(new Vector3(20f, 60f, Ground + 5f), new Vector3(1f, 0f, 0f));
                Vector3 along = new Vector3(speed, 0f, 0f);
                r.drive(along, 0f);
                Seconds(0.5f);
                float most = 0f;
                for (int i = 0; i < 8; i++)
                {
                    r.drive(along, 0f);
                    Step(1);
                    Assert.That(r.rider.TryGetPlaceOnDeck(r.deck, out Vector3 place), Is.True, "step " + i + ": it follows the deck");
                    Vector2 expected = PlaceOnTheDeck(r.deck, r.rider);
                    most = Math.Max(most, Math.Max(Math.Abs(place.X - expected.X), Math.Abs(place.Y - expected.Y)));
                }
                Assert.That(most, Is.LessThan(0.02f), "the place is where the rider is on the deck, in the deck's frame");

                JoltPrim other = AddPhysicalBox(new Vector3(60f, 60f, Ground + 5f), new Vector3(2f, 2f, 0.5f), Material.WOOD);
                Assert.That(r.rider.TryGetPlaceOnDeck(other, out Vector3 _), Is.False, "a deck it does not follow");
                Assert.That(r.rider.TryGetPlaceOnDeck(null, out Vector3 _), Is.False);
            }
        }
    }
}

using System;
using LibreMetaverse;
using Halcyon.Configuration;
using Halcyon.Framework;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// An avatar that arrives from another region keeps its own velocity (ADR 0050 point 9, ADR physics/0008 left the seed to it): the character is made with the command of the controls,
    /// its own velocity (a push, a fall, a jump's rise, a carried run, the speed of the floor it rode) and the floor's share of that, and goes on from there by the model's own rules. With none of the three the character
    /// is made as ever: the whole velocity is the command.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>What the simulator does for an avatar that arrives: the command, its own velocity and the floor's share of it (<c>ScenePresence.AddToPhysicalScene</c>).</summary>
        private JoltCharacter AddArrivingAvatar(Vector3 position, Vector3 command, Vector3 own, Vector3 floor)
        {
            System.Threading.Tasks.Task<JoltCharacter> add = System.Threading.Tasks.Task.Run(
                () => m_scene.AddAvatar("Arriving Avatar", position, Quaternion.Identity, new Vector3(0f, 0f, AvatarHeight), false, command, MiddleBody.mass, MiddleBody.hip, own, floor));
            Assert.That(add.Wait(10000), Is.True, "AddAvatar did not finish");

            JoltCharacter avatar = add.Result;
            avatar.LocalID = (uint)m_nextLocalId++;
            return avatar;
        }

        /// <summary>An avatar that arrives on its ride (ADR 0050 point 6): made at the position, with no velocity of its own, and the ride it stands on given to the character (<c>ScenePresence.AddToPhysicalScene</c>).</summary>
        private JoltCharacter AddArrivingAvatarOn(Vector3 position, JoltPrim ride)
        {
            System.Threading.Tasks.Task<JoltCharacter> add = System.Threading.Tasks.Task.Run(
                () => m_scene.AddAvatar("Arriving Avatar", position, Quaternion.Identity, new Vector3(0f, 0f, AvatarHeight), false, Vector3.Zero, MiddleBody.mass, MiddleBody.hip, Vector3.Zero, Vector3.Zero, ride));
            Assert.That(add.Wait(10000), Is.True, "AddAvatar did not finish");

            JoltCharacter avatar = add.Result;
            avatar.LocalID = (uint)m_nextLocalId++;
            return avatar;
        }

        /// <summary>
        /// The velocity a runner arrives with is its run's: the character goes on at it, and does not double it as it doubles the walk a key gives (<c>ScenePresence.AddToPhysicalScene</c> tells the character that it runs). The controls'
        /// own command, when it comes, is a walk, and is doubled.
        /// </summary>
        [Test]
        public void ARunnerThatArrivesKeepsItsSpeedAndDoesNotDoubleIt()
        {
            const float Walk = 1.58f, Run = 2f * Walk;
            JoltCharacter runner = AddArrivingAvatar(new Vector3(60f, 128f, Ground + StandingCentre + 0.05f), new Vector3(Run, 0f, 0f), Vector3.Zero, Vector3.Zero);
            runner.SetAlwaysRun = true;

            for (int i = 0; i < 20; i++)
            {
                Seconds(0.05f);
                Assert.That(runner.Velocity.X, Is.EqualTo(Run).Within(0.1f), "before the viewer's controls arrive, step " + i);
            }

            runner.Velocity = new Vector3(Walk, 0f, 0f);
            for (int i = 0; i < 20; i++)
            {
                Seconds(0.05f);
                Assert.That(runner.Velocity.X, Is.EqualTo(Run).Within(0.1f), "the key held on, step " + i);
            }
        }

        /// <summary>A flier with Always Run on that arrives where flying is off (<c>ScenePresence.PostProcessMakeRootAgent</c> ends the flight) is not sent on at twice the speed of its flight.</summary>
        [Test]
        public void AFlierWithTheRunOnThatArrivesWhereItMayNotFlyIsNotSentOnAtTwiceItsSpeed()
        {
            const float Flight = 15f;
            JoltCharacter flier = AddArrivingAvatar(new Vector3(60f, 128f, Ground + StandingCentre + 0.05f), new Vector3(Flight, 0f, 0f), Vector3.Zero, Vector3.Zero);
            flier.Flying = true;
            flier.SetAlwaysRun = true;
            flier.Flying = false;

            float fastest = 0f;
            for (int i = 0; i < 20; i++)
            {
                Seconds(0.05f);
                fastest = Math.Max(fastest, flier.Velocity.X);
            }
            Assert.That(fastest, Is.LessThan(Flight + 0.5f));
        }

        /// <summary>A push on the ground: one that was given as an impulse to a standing avatar (a reference for what the model does with it), and one that arrived with it.</summary>
        [TestCase(6f)]
        [TestCase(3f)]
        public void AHorizontalOwnVelocityDecaysByTheModelsOwnRulesAndNotAtTheFirstMove(float speed)
        {
            JoltCharacter pushed = AddAvatar(new Vector3(60f, 128f, Ground + StandingCentre + 0.05f), false, MiddleBody.mass, MiddleBody.hip);
            Seconds(1.5f);
            float pushedStart = Where(pushed).X;
            pushed.AddForce(new Vector3(speed * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);

            JoltCharacter arrived = AddArrivingAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.05f), Vector3.Zero, new Vector3(speed, 0f, 0f), Vector3.Zero);
            float arrivedStart = Where(arrived).X;

            Seconds(0.1f);
            Assert.That(arrived.Velocity.X, Is.GreaterThan(speed * 0.4f), "it did not lose its speed at the first move");

            Seconds(2f);
            Assert.That(Where(arrived).X - arrivedStart, Is.EqualTo(Where(pushed).X - pushedStart).Within(0.8f), "it slows and stops over the distance of a push to that speed, give or take the step it was in the air");
            Assert.That(Where(arrived).X - arrivedStart, Is.LessThan(speed * 0.6f), "and does not go on at its speed as a held key would");
            Assert.That(arrived.Velocity.Length(), Is.LessThan(0.1f), "it has stopped");
        }

        /// <summary>The falling part is the fall: gravity and the air act on it from there, as on one that has been falling.</summary>
        [TestCase(-15f)]
        [TestCase(-40f)]
        public void ADownwardOwnVelocityContinuesAsAFall(float speed)
        {
            Vector3 start = new Vector3(100f, 128f, Ground + 400f);
            JoltCharacter avatar = AddArrivingAvatar(start, Vector3.Zero, new Vector3(0f, 0f, speed), Vector3.Zero);
            Seconds(1f);

            Vector3 ballistic = BallisticPath(start, new Vector3(0f, 0f, speed), MiddleBody.mass, 1f);
            Assert.That(Where(avatar).Z, Is.EqualTo(ballistic.Z).Within(1.0f), "it falls from the speed it had: gravity and the air's drag, and no speed of a held key on top");
            Assert.That(avatar.Velocity.Z, Is.LessThan(speed - 3f), "faster than it was (the air limits it: 40 m/s is near the end speed)");
            Assert.That(avatar.Velocity.Z, Is.GreaterThan(-60f), "and not by a constant command beside the fall");
        }

        /// <summary>It arrives in the air with the run it carried as its own velocity and its viewer's key still held: the key is a key held in the air (the larger of the carried speed and the walk), not a second take-off that adds the walk to it.</summary>
        [Test]
        public void ArrivingInTheAirWithItsOwnRunAndTheKeyStillHeldDoesNotDoubleTheSpeed()
        {
            JoltCharacter avatar = AddArrivingAvatar(new Vector3(100f, 128f, Ground + 100f), Vector3.Zero, new Vector3(3f, 0f, 0f), Vector3.Zero);
            avatar.Velocity = new Vector3(3f, 0f, 0f);   // the viewer's controls arrive before the first move
            Seconds(0.3f);

            Assert.That(avatar.Velocity.X, Is.EqualTo(3f).Within(0.1f), "3 m/s carried and 3 m/s of key is 3 m/s, not the carried speed and the key's walk added (the first move of a character is a take-off, which adds it)");
        }

        /// <summary>
        /// A jump with the key held across the border: the run the key gave at the take-off is the key's (it goes back to it at a landing), and the whole velocity is the command in the region entered, as it always was.
        /// A push beyond the walk in the air is its own, key held or not.
        /// </summary>
        [Test]
        public void InTheAirWithAKeyHeldTheWalkItGaveIsTheKeysAndAPushBeyondItIsTheAvatars()
        {
            JoltCharacter runner = AddArrivingAvatar(new Vector3(100f, 128f, Ground + 100f), new Vector3(3f, 0f, 0f), Vector3.Zero, Vector3.Zero);
            runner.Velocity = new Vector3(3f, 0f, 0f);
            Seconds(0.3f);
            Assert.That(runner.Velocity.X, Is.EqualTo(3f).Within(0.3f), "in the air at the run it took off with");
            Assert.That(runner.CrossingOwnVelocity.WithZ(0f).Length(), Is.LessThan(0.1f), "none of it is its own: the key gave it, and a landing gives it back to the key");

            JoltCharacter pushed = AddArrivingAvatar(new Vector3(140f, 128f, Ground + 100f), Vector3.Zero, new Vector3(8f, 0f, 0f), Vector3.Zero);
            pushed.Velocity = new Vector3(3f, 0f, 0f);
            Seconds(0.3f);
            Assert.That(pushed.CrossingOwnVelocity.X, Is.EqualTo(8f).Within(0.3f), "a push of 8 m/s with a key of 3 m/s held is the avatar's own, all of it");
        }

        /// <summary>The upward part is a rise: it climbs and turns as a jump's does.</summary>
        [Test]
        public void AnUpwardOwnVelocityContinuesAsARise()
        {
            Vector3 start = new Vector3(100f, 128f, Ground + 100f);
            JoltCharacter avatar = AddArrivingAvatar(start, Vector3.Zero, new Vector3(0f, 0f, 8f), Vector3.Zero);

            float peak = start.Z;
            for (int i = 0; i < 90; i++)
            {
                Step(1);
                peak = Math.Max(peak, Where(avatar).Z);
            }

            Assert.That(peak - start.Z, Is.EqualTo(8f * 8f / (2f * Hit79Gravity)).Within(0.6f), "it rises to the height of a throw at 8 m/s: 3.3 m");
            Assert.That(avatar.Velocity.Z, Is.LessThan(0f), "and has turned and is falling by 1.5 s");
        }

        /// <summary>With no own velocity and no floor's share the character is made as it always was: the whole velocity is the command, and it walks on at it.</summary>
        [Test]
        public void WithBothZeroTheSeedIsToday()
        {
            JoltCharacter avatar = AddArrivingAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.05f), new Vector3(2f, 0f, 0f), Vector3.Zero, Vector3.Zero);
            float start = Where(avatar).X;
            Seconds(1f);

            Assert.That(avatar.Velocity.X, Is.EqualTo(2f).Within(0.2f), "the whole velocity is the command: it walks on at it until the controls say otherwise");
            Assert.That(Where(avatar).X - start, Is.EqualTo(2f).Within(0.4f));
        }

        /// <summary>A deck of 6 x 6 x 0.5 m that the test holds against gravity and moves along x at the given speed.</summary>
        private (JoltPrim deck, Action<float> drive) MakeADeck(Vector3 position)
        {
            Material deckMaterial = new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, 1000f / (6f * 6f * 0.5f));
            JoltPrim deck = AddPhysicalBox(position, new Vector3(6f, 6f, 0.5f), deckMaterial);
            return (deck, speed => RunSync(scene =>
            {
                scene.World.Bodies.SetGravityFactor(deck.Body, 0f);
                scene.World.Bodies.SetLinearAndAngularVelocity(deck.Body, new System.Numerics.Vector3(speed, 0f, 0f), System.Numerics.Vector3.Zero);
            }));
        }

        private float DeckX(JoltPrim deck)
        {
            float x = 0f;
            RunSync(scene => x = scene.World.Bodies.GetPosition(deck.Body).X);
            return x;
        }

        /// <summary>It arrives standing on a deck that rides, with the deck's speed as part of its own: the deck gives that part each step, so the avatar's own is seeded less the floor's and it stays on the deck.</summary>
        [TestCase(5f)]
        [TestCase(10f)]
        public void StandingOnARidingFloorTheOwnVelocityIsSeededLessTheFloors(float deckSpeed)
        {
            var d = MakeADeck(new Vector3(128f, 60f, Ground + 5f));
            d.drive(deckSpeed);
            Step(5);

            JoltCharacter avatar = AddArrivingAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 0.05f), Vector3.Zero, new Vector3(deckSpeed, 0f, 0f), new Vector3(deckSpeed, 0f, 0f));
            float avatarStart = Where(avatar).X, deckStart = DeckX(d.deck);

            for (int i = 0; i < 120; i++)
            {
                d.drive(deckSpeed);
                Step(1);
            }

            float ahead = (Where(avatar).X - avatarStart) - (DeckX(d.deck) - deckStart);
            Assert.That(ahead, Is.EqualTo(0f).Within(0.35f), "it stays where it stood on the deck: not left behind, not run ahead at twice the deck's speed");
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + 5.25f + StandingCentre).Within(0.15f), "and on it");
            Assert.That(avatar.CarriedVelocity.WithZ(0f).Length(), Is.LessThan(0.3f), "its own is what is left once the deck's is taken: nothing");
        }

        /// <summary>
        /// In the air with the floor's share of its velocity, which it took from a floor: it is remembered, so that landing on a floor that rides does not count it twice (the deck adds its speed each step).
        /// Without the share, the same avatar lands with the deck's speed in its own and the deck's on top, and runs away from it.
        /// </summary>
        [Test]
        public void InTheAirTheFloorsShareIsRememberedAndLandingOnARidingFloorDoesNotCountItTwice()
        {
            const float deckSpeed = 5f;
            float aheadWithShare = RunAheadAfterLanding(new Vector3(deckSpeed, 0f, 0f));
            DestroyAndCreateTheScene();
            float aheadWithout = RunAheadAfterLanding(Vector3.Zero);

            Assert.That(aheadWithShare, Is.EqualTo(0f).Within(0.5f), "it landed and rides with the deck");
            Assert.That(aheadWithout, Is.GreaterThan(0.3f), "told nothing of the share it runs away from the deck (the deck's speed twice, until the ground slows it: half a metre): the share is what the character is told to remember");
        }

        private void DestroyAndCreateTheScene()
        {
            m_scene.Dispose();
            JoltPrim.DepenetrationRandom = new Random(20261130);
            CreateScene(new ConfigSource());
        }

        private float RunAheadAfterLanding(Vector3 floorShare)
        {
            const float deckSpeed = 5f;
            var d = MakeADeck(new Vector3(128f, 60f, Ground + 5f));
            d.drive(deckSpeed);
            Step(5);

            JoltCharacter avatar = AddArrivingAvatar(new Vector3(128f, 60f, Ground + 5.25f + StandingCentre + 1.2f), Vector3.Zero, new Vector3(deckSpeed, 0f, 0f), floorShare);
            for (int i = 0; i < 40; i++)
            {
                d.drive(deckSpeed);
                Step(1);
            }

            Assert.That(avatar.CollidingGround, Is.True, "it has landed");
            float avatarStart = Where(avatar).X, deckStart = DeckX(d.deck);
            for (int i = 0; i < 90; i++)
            {
                d.drive(deckSpeed);
                Step(1);
            }

            return (Where(avatar).X - avatarStart) - (DeckX(d.deck) - deckStart);
        }
    }
}

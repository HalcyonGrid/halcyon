using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A standing avatar on a platform that a script drives with llMoveToTarget (brief 123 item A5, the crossing harness's rider that stayed where it stood). The platform is the harness's: 2 m by 2 m by 0.4 m, wood,
    /// rotation locked, buoyancy 1, set physical when the script starts (or physical all along), and given a target every 0.1 s (tau 0.3) that moves along x at the platform's speed (2, 10 and 20 m/s). The scene is
    /// stepped with its driven clock; nothing here needs a viewer. They show that the avatar's ride model carries a standing avatar on such a deck from the first move, however the avatar got on it
    /// (put there, or walked on over the 0.4 m step), so that a rider that stays behind in the viewer harness is not the model's doing (docs/crossings.md, "Why the standing rider was left behind").
    /// </summary>
    public partial class JoltPrimTests
    {
        private const float DeckHomeX = 128f, DeckY = 60f, DeckZ = Ground + 5f;

        /// <summary>The harness's deck at its home and an avatar of 70 kg standing on it, settled; the deck is physical (held where it is by its script) from the start, or not (a script that starts later makes it so).</summary>
        private (JoltPrim Deck, JoltCharacter Rider) StandOnAScriptedDeck(bool physicalFromTheStart)
        {
            JoltPrim deck = AddBox(new Vector3(DeckHomeX, DeckY, DeckZ), new Vector3(2f, 2f, 0.4f), physicalFromTheStart ? JoltScene.AddPrimShapeFlags.Physical : JoltScene.AddPrimShapeFlags.None, Material.WOOD);
            deck.Uuid = UUID.Random();
            if (physicalFromTheStart)
            {
                deck.Buoyancy = 1.0f;
                deck.LockAngularMotion(new Vector3(1f, 1f, 1f));
            }

            JoltCharacter rider = AddAvatar(new Vector3(DeckHomeX, DeckY, DeckZ + 0.2f + StandingCentre + 0.05f), false, 70f, 1.006f);
            if (physicalFromTheStart)
            {
                for (int i = 0; i < 20; i++)
                {
                    deck.SetMoveToTarget(new Vector3(DeckHomeX, DeckY, DeckZ), 0.3f);
                    Seconds(0.1f);
                }
            }
            else
            {
                Seconds(2f);
            }

            Assert.That(rider.CollidingGround, Is.True, "the setup: it stands");
            return (deck, rider);
        }

        /// <summary>The script's start, in the order of ride-platform.lsl's Start(): rotation locked, then physical, then buoyancy 1.</summary>
        private void StartTheDeckScript(JoltPrim deck)
        {
            deck.LockAngularMotion(new Vector3(1f, 1f, 1f));
            if (!deck.IsPhysical)
            {
                m_scene.QueueCommand(new Commands.SetPhysicalityCmd(deck, true));
                WaitFor(deck);
                Assert.That(deck.IsPhysical, Is.True, "the setup: the script made it physical");
            }

            deck.Buoyancy = 1.0f;
        }

        /// <summary>Runs the deck along x at the speed for the seconds, a target every 0.1 s as the script does, with the viewer's idle update (no keys) at each; returns how far the deck is ahead of the rider in x.</summary>
        private float DriveTheDeck(JoltPrim deck, JoltCharacter rider, float speed, float seconds)
        {
            float offset = 0f, z = PositionOf(deck).Z;
            int steps = (int)Math.Round(seconds / 0.1f);
            for (int i = 0; i < steps; i++)
            {
                offset += speed * 0.1f;
                deck.SetMoveToTarget(new Vector3(DeckHomeX + offset, DeckY, z), 0.3f);
                rider.Velocity = Vector3.Zero;
                Seconds(0.1f);
            }

            return PositionOf(deck).X - rider.Position.X;
        }

        [TestCase(2f, true)]
        [TestCase(2f, false)]
        [TestCase(10f, false)]
        [TestCase(20f, false)]
        public void AStandingAvatarStaysOnADeckAScriptDrivesWithLlMoveToTarget(float speed, bool physicalFromTheStart)
        {
            (JoltPrim deck, JoltCharacter rider) = StandOnAScriptedDeck(physicalFromTheStart);
            StartTheDeckScript(deck);
            float home = PositionOf(deck).X;

            float gap = DriveTheDeck(deck, rider, speed, 6f);

            TestContext.Out.WriteLine("MEASURE deck at " + speed + " m/s, physical from the start " + physicalFromTheStart + ": the deck went " + (PositionOf(deck).X - home).ToString("F2") + " m, the rider is " + gap.ToString("F2") + " m behind it");
            Assert.That(PositionOf(deck).X - home, Is.GreaterThan(speed * 3f), "the deck went");
            Assert.That(Math.Abs(gap), Is.LessThan(1.0f), "and the rider is still on it (the deck is 2 m wide)");
            Assert.That(rider.RideRootUuid, Is.EqualTo(deck.Uuid), "riding it");
        }

        /// <summary>The harness's way onto the deck before it was changed: the avatar stands on the terrain 5 m west of a deck that sits on it (a 0.4 m step), walks east onto it, stops, waits, and then the script starts the deck.</summary>
        [TestCase(2f)]
        [TestCase(10f)]
        [TestCase(20f)]
        public void AnAvatarThatWalkedOntoTheDeckStaysOnItWhenTheScriptDrivesIt(float speed)
        {
            JoltPrim deck = AddBox(new Vector3(DeckHomeX, DeckY, Ground + 0.2f), new Vector3(2f, 2f, 0.4f), JoltScene.AddPrimShapeFlags.None, Material.WOOD);
            deck.Uuid = UUID.Random();
            JoltCharacter rider = AddAvatar(new Vector3(DeckHomeX - 5f, DeckY, Ground + StandingCentre + 0.05f), false, 70f, 1.006f);
            Seconds(2f);

            for (int i = 0; i < 400 && rider.Position.X < DeckHomeX - 0.1f; i++)
            {
                rider.Velocity = new Vector3(Walk(), 0f, 0f);
                Seconds(0.1f);
            }

            rider.Velocity = Vector3.Zero;
            Seconds(2.5f);
            Assert.That(rider.Position.Z, Is.EqualTo(Ground + 0.4f + StandingCentre).Within(0.1f), "the setup: it is on the deck");

            Seconds(5f);
            StartTheDeckScript(deck);
            float home = PositionOf(deck).X;
            float gap = DriveTheDeck(deck, rider, speed, 6f);

            TestContext.Out.WriteLine("MEASURE walked on, deck at " + speed + " m/s: the deck went " + (PositionOf(deck).X - home).ToString("F2") + " m, the rider is " + gap.ToString("F2") + " m behind it");
            Assert.That(Math.Abs(gap), Is.LessThan(1.0f), "the rider is still on the deck");
            Assert.That(rider.RideRootUuid, Is.EqualTo(deck.Uuid), "riding it");
        }

        /// <summary>
        /// The harness's stack: the platform of an earlier session left at the home (a non-physical prim) and the next session's new platform at the same place. The new one is lifted out of the old when it turns physical
        /// (a few centimetres here), an avatar that was put on the pair stands on the old one, and when the new one drives off the rider is left where it stood (a rider that "stays at its cell" in the viewer harness).
        /// </summary>
        [Test]
        public void AnAvatarStandingOnAnOldDeckIsNotCarriedByANewOneThatLeavesFromAboveIt()
        {
            JoltPrim old = AddBox(new Vector3(DeckHomeX, DeckY, Ground + 0.2f), new Vector3(2f, 2f, 0.4f), JoltScene.AddPrimShapeFlags.None, Material.WOOD);
            old.Uuid = UUID.Random();
            JoltPrim fresh = AddBox(new Vector3(DeckHomeX, DeckY, Ground + 0.2f), new Vector3(2f, 2f, 0.4f), JoltScene.AddPrimShapeFlags.None, Material.WOOD);
            fresh.Uuid = UUID.Random();
            JoltCharacter rider = AddAvatar(new Vector3(DeckHomeX, DeckY, Ground + 0.4f + StandingCentre + 0.5f), false, 70f, 1.006f);
            Seconds(2f);
            Assert.That(rider.Position.Z, Is.EqualTo(Ground + 0.4f + StandingCentre).Within(0.1f), "the setup: it stands on the pair");

            StartTheDeckScript(fresh);
            float home = PositionOf(fresh).X;
            float gap = DriveTheDeck(fresh, rider, 2f, 6f);

            TestContext.Out.WriteLine("MEASURE the new deck went " + (PositionOf(fresh).X - home).ToString("F2") + " m, the rider is " + gap.ToString("F2") + " m behind it");
            Assert.That(gap, Is.GreaterThan(5f), "the rider is left where it stood");
            Assert.That(rider.Position.X, Is.EqualTo(DeckHomeX).Within(0.5f), "on the old deck");
            Assert.That(rider.RideRootUuid, Is.Not.EqualTo(fresh.Uuid), "which is not the one that left");
        }

        /// <summary>
        /// The arrival of a rider (ADR 0050 points 6 and 10, brief 123 item A5): a character made on its ride, in contact with the deck's top as a standing character is (the place it was at is the resting place of a character that
        /// stood on that deck: nothing is added for clearance), with the ride given (<c>rideOn</c>). The deck is held still, as the region entered holds it for the tenth of a second after its object arrives, and then sets off at the
        /// speed at once: a rider made above it, as it was before, was left behind at 10 and 20 m/s. Asserted: it is on the deck within 0.5 m of its place two seconds on, its dip is at most 0.35 m, and it was never on the ground.
        /// </summary>
        [TestCase(2f, 0.0f)]
        [TestCase(10f, 0.0f)]
        [TestCase(20f, 0.0f)]
        [TestCase(20f, 0.1f)]
        public void AnAvatarMadeOnItsDeckThatSetsOffAtOnceIsCarried(float speed, float restSeconds)
        {
            JoltPrim deck = AddBox(new Vector3(DeckHomeX, DeckY, DeckZ), new Vector3(2f, 2f, 0.4f), JoltScene.AddPrimShapeFlags.Physical, Material.WOOD);
            deck.Uuid = UUID.Random();
            deck.Buoyancy = 1.0f;
            deck.LockAngularMotion(new Vector3(1f, 1f, 1f));
            for (int i = 0; i < 5; i++)
            {
                deck.SetMoveToTarget(new Vector3(DeckHomeX, DeckY, DeckZ), 0.3f);
                Seconds(0.1f);
            }

            // Where a character that stands on this deck rests: the place a rider that stood on it is put at
            JoltCharacter reference = AddAvatar(new Vector3(DeckHomeX, DeckY, DeckZ + 0.2f + StandingCentre + 0.05f), false, MiddleBody.mass, MiddleBody.hip);
            for (int i = 0; i < 20; i++)
            {
                deck.SetMoveToTarget(new Vector3(DeckHomeX, DeckY, DeckZ), 0.3f);
                Seconds(0.1f);
            }
            Assert.That(reference.CollidingGround, Is.True, "the setup: it stands");
            Vector3 resting = PositionOf(reference);
            m_scene.RemoveAvatar(reference);
            Seconds(0.1f);

            JoltCharacter rider = AddArrivingAvatarOn(resting, deck);
            Assert.That(PositionOf(rider).Z, Is.EqualTo(resting.Z).Within(0.02f), "made in contact with the deck: not lifted off it");
            for (int i = 0; i < (int)Math.Round(restSeconds / 0.1f); i++)
            {
                deck.SetMoveToTarget(new Vector3(DeckHomeX, DeckY, DeckZ), 0.3f);
                Seconds(0.1f);
            }

            float startX = PositionOf(deck).X, startZ = PositionOf(rider).Z - PositionOf(deck).Z, lowest = startZ;
            float offset = 0f, z = PositionOf(deck).Z;
            bool onTheGroundEver = false;
            for (int i = 0; i < 20; i++)
            {
                offset += speed * 0.1f;
                deck.SetMoveToTarget(new Vector3(startX + offset, DeckY, z), 0.3f);
                rider.Velocity = Vector3.Zero;
                Seconds(0.1f);
                lowest = Math.Min(lowest, PositionOf(rider).Z - PositionOf(deck).Z);
                if (PositionOf(rider).Z < Ground + 1.5f) onTheGroundEver = true;
            }

            float gap = PositionOf(deck).X - PositionOf(rider).X;
            TestContext.Out.WriteLine("MEASURE made on the deck, then " + restSeconds + " s at rest, deck at " + speed + " m/s: the deck went " + (PositionOf(deck).X - startX).ToString("F2") + " m, the rider is " + gap.ToString("F2") + " m behind its middle, lowest " + (startZ - lowest).ToString("F2") + " m under its height");
            Assert.That(onTheGroundEver, Is.False, "it was never on the ground");
            Assert.That(Math.Abs(gap), Is.LessThan(0.5f), "two seconds on it is on the deck, within 0.5 m of its place (the middle)");
            Assert.That(startZ - lowest, Is.LessThan(0.35f), "its dip");
            Assert.That(rider.RideRootUuid, Is.EqualTo(deck.Uuid), "and it rides it");
        }

        /// <summary>A rider made on its ride is carried from its first move, and not from its second (ADR 0050 point 6, stage C4's requirement): the ride is given and the deck moves at about 8 m/s already.</summary>
        [Test]
        public void AnAvatarMadeOnAMovingDeckIsCarriedFromItsFirstStep()
        {
            JoltPrim deck = AddBox(new Vector3(DeckHomeX, DeckY, DeckZ), new Vector3(2f, 2f, 0.4f), JoltScene.AddPrimShapeFlags.Physical, Material.WOOD);
            deck.Uuid = UUID.Random();
            deck.Buoyancy = 1.0f;
            deck.LockAngularMotion(new Vector3(1f, 1f, 1f));
            JoltCharacter reference = AddAvatar(new Vector3(DeckHomeX, DeckY, DeckZ + 0.2f + StandingCentre + 0.05f), false, MiddleBody.mass, MiddleBody.hip);
            for (int i = 0; i < 25; i++)
            {
                deck.SetMoveToTarget(new Vector3(DeckHomeX, DeckY, DeckZ), 0.3f);
                Seconds(0.1f);
            }
            Vector3 resting = PositionOf(reference);
            float placeX = resting.X - PositionOf(deck).X;
            m_scene.RemoveAvatar(reference);
            Seconds(0.1f);

            float z = PositionOf(deck).Z;
            float offset = 0f;
            for (int i = 0; i < 12; i++)
            {
                offset += 1f;
                deck.SetMoveToTarget(new Vector3(DeckHomeX + offset, DeckY, z), 0.3f);
                Seconds(0.1f);
            }
            Assert.That(deck.BodyLinearVelocity.X, Is.GreaterThan(5f), "the setup: the deck moves");

            Vector3 at = new Vector3(PositionOf(deck).X + placeX, resting.Y, PositionOf(deck).Z + (resting.Z - DeckZ));
            JoltCharacter rider = AddArrivingAvatarOn(at, deck);
            float lagBefore = PositionOf(deck).X - PositionOf(rider).X;
            float deckSpeed = deck.BodyLinearVelocity.X;
            Step(2);   // avatars move every second frame: this holds exactly one move, the first
            float lagAfter = PositionOf(deck).X - PositionOf(rider).X;

            // Where in the two frames the move falls depends on the frame the scene is at (the fixture's frame counter runs on from one test to the next), and a character that has made its move is a frame of the deck's travel behind it
            // until its next one (the same as any rider between two moves); a rider that is not carried in its first move is two frames behind, whichever frame that is.
            float oneFrame = deckSpeed * JoltScene.TIMESTEP_IN_SECONDS;
            TestContext.Out.WriteLine("MEASURE first move on a deck at " + deckSpeed.ToString("F2") + " m/s: the rider fell behind by " + (lagAfter - lagBefore).ToString("F3") + " m (a frame of the deck's travel is " + oneFrame.ToString("F3") + " m)");
            Assert.That(lagAfter - lagBefore, Is.LessThan(oneFrame * 1.25f), "it moved with the deck in its first move (a deck at 8 m/s goes 0.24 m in the two frames of one; not carried, the rider is behind by all of it)");
        }

        /// <summary>
        /// An avatar made on its ride rides it from the start (ADR 0050 point 5, brief 123 item A5): the character reports the ride before its first move has found the ground, and through the first moves that start where
        /// the move before found none, until the controller reports the ground. A rider put up to the reach outside the region edge was brought inside by the region when, for a move, it rode nothing with its ground flag held.
        /// </summary>
        [TestCase(0f)]
        [TestCase(10f)]
        [TestCase(20f)]
        public void AnAvatarMadeOnItsDeckReportsItsRideAtEveryStepFromTheStart(float speed)
        {
            JoltPrim deck = AddBox(new Vector3(DeckHomeX, DeckY, DeckZ), new Vector3(2f, 2f, 0.4f), JoltScene.AddPrimShapeFlags.Physical, Material.WOOD);
            deck.Uuid = UUID.Random();
            deck.Buoyancy = 1.0f;
            deck.LockAngularMotion(new Vector3(1f, 1f, 1f));
            JoltCharacter reference = AddAvatar(new Vector3(DeckHomeX, DeckY, DeckZ + 0.2f + StandingCentre + 0.05f), false, MiddleBody.mass, MiddleBody.hip);
            for (int i = 0; i < 25; i++)
            {
                deck.SetMoveToTarget(new Vector3(DeckHomeX, DeckY, DeckZ), 0.3f);
                Seconds(0.1f);
            }
            Vector3 resting = PositionOf(reference);
            float placeX = resting.X - PositionOf(deck).X;
            m_scene.RemoveAvatar(reference);
            Seconds(0.1f);

            float z = PositionOf(deck).Z, startX = PositionOf(deck).X;
            deck.SetVelocity(new Vector3(speed, 0f, 0f), false);
            Seconds(0.1f);

            Vector3 at = new Vector3(PositionOf(deck).X + placeX, resting.Y, PositionOf(deck).Z + (resting.Z - DeckZ));
            JoltCharacter rider = AddArrivingAvatarOn(at, deck);
            Assert.That(rider.RideRootUuid, Is.EqualTo(deck.Uuid), "it rides it before its first move");
            for (int i = 0; i < 16; i++)
            {
                deck.SetVelocity(new Vector3(speed, 0f, 0f), false);
                rider.Velocity = new Vector3(-3f, 0f, 0f);   // walking away from the line on the deck: against its way
                Step(1);
                Assert.That(rider.RideRootUuid, Is.EqualTo(deck.Uuid), "it rides it after step " + i + " (on the ground: " + rider.CollidingGround + ")");
            }
        }
    }
}

using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79b stage 2 (ADR physics/0007 item 9, spike S1): the avatar's push and weight at its real mass. The shove is limited by the foot's grip on the ground, mu_s m g, and
    /// brings a prim to the avatar's speed and no faster; the weight is the real m g through the speed-change guard; the avatar's material is the shoes' row of the pair table; a pushed
    /// avatar slows by the foot's friction on the ground. Riding (check 19 of docs/physics-validation.md) still holds under the real weight.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>A person's mass for the scenes below (the middle sliders give 67.8 kg).</summary>
        private const float RealMass = 70f;

        private const float G = 9.8f;

        [Test]
        public void TheAvatarsMaterialIsTheShoesRowOfThePairTable()
        {
            Assert.That(JoltCharacter.MATERIAL.StaticFriction, Is.EqualTo(0.7f));
            Assert.That(JoltCharacter.MATERIAL.DynamicFriction, Is.EqualTo(0.6f));
            Assert.That(JoltCharacter.MATERIAL.Restitution, Is.EqualTo(0.15f));
        }

        /// <summary>
        /// The shove's force is mu_s m g (0.7 x 70 x 9.8 = 480 N), whatever the speed: a 300 kg box held up against gravity (a scripted buoyancy of 1, so that no friction hides the push) is
        /// given at most F t / M by an avatar walking into it, not the 500 N per m/s of the old rule (1.6 kN at a walk).
        /// </summary>
        [Test]
        public void TheShoveIsLimitedByTheFootsGripWhateverTheSpeed([Values(1.4f, 3.2f, 6.4f)] float speed)
        {
            JoltPrim box = AddPhysicalBox(new Vector3(102f, 128f, Ground + 0.5f), new Vector3(1f, 1f, 1f), OfDensity(300f));
            box.Buoyancy = 1f;
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.5f), mass: RealMass);
            Seconds(1.5f);

            avatar.Velocity = new Vector3(speed, 0f, 0f);
            float contact = -1f, speedAfter = 0f;
            for (int i = 0; i < 400; i++)
            {
                Step(1);
                Vector3 v = Vector3.Zero;
                RunSync(scene => v = box.BodyLinearVelocity);
                float t = i * JoltScene.TIMESTEP_IN_SECONDS;
                if (contact < 0f && v.X > 0.001f) contact = t;
                if (contact >= 0f && t - contact <= 0.5f) speedAfter = v.X;
            }

            float expectedMax = 0.7f * RealMass * G * 0.5f / 300f;
            Assert.That(contact, Is.GreaterThan(0f), "the box was pushed");
            Assert.That(speedAfter, Is.GreaterThan(0.2f * expectedMax), "and it moves");
            Assert.That(speedAfter, Is.LessThanOrEqualTo(expectedMax * 1.15f + 0.03f), "by no more than the foot's grip can give in half a second (" + expectedMax + " m/s)");
        }

        /// <summary>A box heavier than the grip can overcome (mu_s m_avatar / mu_k = 98 kg of wood on the terrain) is held by its own friction against a walking avatar, as S1's candidate held it.</summary>
        [Test]
        public void ABoxTooHeavyForTheGripStaysPut([Values(125f, 300f, 1000f)] float kilograms, [Values(3.2f, 6.4f)] float speed)
        {
            JoltPrim box = AddPhysicalBox(new Vector3(102f, 128f, Ground + 0.5f), new Vector3(1f, 1f, 1f), OfDensity(kilograms));
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.5f), mass: RealMass);
            Seconds(1.5f);
            float x0 = PositionOf(box).X;

            avatar.SetAlwaysRun = speed > 4f;
            avatar.Velocity = new Vector3(speed > 4f ? speed / 2f : speed, 0f, 0f);
            Seconds(2.5f);

            Assert.That(PositionOf(box).X - x0, Is.LessThan(0.12f), "held");
        }

        /// <summary>A light box is brought to the avatar's speed and no faster, at the real mass too (S1's candidate).</summary>
        [Test]
        public void ALightBoxIsBroughtToTheAvatarsSpeedAndNoFaster([Values(1.4f, 3.2f)] float speed, [Values(0, 1, 2, 3)] int phase)
        {
            Step(phase);
            JoltPrim box = AddPhysicalBox(new Vector3(102f, 128f, Ground + 0.5f), new Vector3(1f, 1f, 1f), OfDensity(10f));
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.5f), mass: RealMass);
            Seconds(1.5f);

            avatar.Velocity = new Vector3(speed, 0f, 0f);
            float peak = 0f;
            for (int i = 0; i < 150; i++)
            {
                Step(1);
                Vector3 v = Vector3.Zero;
                RunSync(scene => v = box.BodyLinearVelocity);
                peak = Math.Max(peak, v.Length());
            }

            Assert.That(peak, Is.LessThanOrEqualTo(1.05f * speed), "no faster than the avatar");
            Assert.That(peak, Is.GreaterThan(0.5f * speed), "but moved");
        }

        /// <summary>Balls of a gram to a kilogram are never launched or spun faster than they roll, walking or running (S1: Jolt's own push sent them away at 3 to 357 times the avatar's speed).</summary>
        [Test]
        public void NoBallIsLaunchedByARealAvatar([Values(0.001f, 0.01f, 0.28f, 1f)] float kilograms, [Values(1.4f, 3.2f, 6.4f)] float speed, [Values(0, 2)] int phase)
        {
            Step(phase);
            const float Size = 0.6f;
            float volume = (float)(Math.PI / 6.0 * Size * Size * Size);
            // A scripted buoyancy of 1e-6 keeps the air (a gram is lighter than the air it displaces) from lifting it: this tests the push.
            JoltPrim ball = AddPhysicalSphere(new Vector3(102f, 128f, Ground + Size / 2f), Size, OfDensity(kilograms / volume));
            ball.Buoyancy = 1e-6f;
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.5f), mass: RealMass);
            Seconds(1.5f);

            bool run = speed > 4f;
            avatar.SetAlwaysRun = run;
            avatar.Velocity = new Vector3(run ? speed / 2f : speed, 0f, 0f);
            float peakSpeed = 0f, peakSurface = 0f;
            for (int i = 0; i < 150; i++)
            {
                Step(1);
                Vector3 v = Vector3.Zero, w = Vector3.Zero;
                RunSync(scene => { v = ball.BodyLinearVelocity; w = ball.BodyAngularVelocity; });
                peakSpeed = Math.Max(peakSpeed, v.Length());
                peakSurface = Math.Max(peakSurface, w.Length() * Size / 2f);
            }

            Assert.That(peakSpeed, Is.LessThanOrEqualTo(1.25f * speed), "no faster than the avatar (and a ball the avatar passes by is still behind it)");
            Assert.That(peakSurface, Is.LessThanOrEqualTo(1.25f * speed), "and not spinning faster than it would roll");
        }

        /// <summary>A gram ball stepped on is pinned, not driven into the ground (S1: Jolt's weight sent it down at 500 m/s; the candidate held it to 0.4 m/s).</summary>
        [Test]
        public void ALightBallSteppedOnIsPinnedAndNotDrivenDown([Values(0.001f, 0.01f)] float kilograms, [Values(1.4f, 3.2f)] float speed, [Values(0, 1, 2, 3)] int phase)
        {
            Step(phase);
            const float Size = 0.3f;
            float volume = (float)(Math.PI / 6.0 * Size * Size * Size);
            JoltPrim ball = AddPhysicalSphere(new Vector3(102f, 128f, Ground + Size / 2f), Size, OfDensity(kilograms / volume));
            ball.Buoyancy = 1e-6f;
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + StandingCentre + 0.5f), mass: RealMass);
            Seconds(1.5f);

            avatar.Velocity = new Vector3(speed, 0f, 0f);
            float down = 0f, peak = 0f;
            for (int i = 0; i < 150; i++)
            {
                Step(1);
                Vector3 v = Vector3.Zero;
                RunSync(scene => v = ball.BodyLinearVelocity);
                down = Math.Min(down, v.Z);
                peak = Math.Max(peak, v.Length());
            }

            Assert.That(down, Is.GreaterThanOrEqualTo(-0.45f), "driven down at no more than the guard's metre a second per move, and held by the ground");
            Assert.That(peak, Is.LessThan(speed + 0.5f));
        }

        /// <summary>A free board or platform under a standing and then a walking avatar of 70 kg (S1: the candidate held a 2 kg board to 0.9 mm and 0.06 m/s, the 50 kg platform still).</summary>
        [TestCase(1.4f, 1.4f, 0.02f, 2f, 0.1f)]
        [TestCase(1.4f, 1.4f, 0.02f, 2f, 0.5f)]
        [TestCase(2f, 2f, 0.1f, 50f, 0.1f)]
        [TestCase(2f, 2f, 0.1f, 50f, 0.5f)]
        [TestCase(2f, 2f, 0.1f, 1000f, 0.5f)]
        public void ARealAvatarStandsOnAFreeBoardWithoutMovingIt(float width, float depth, float thickness, float kilograms, float restitution)
        {
            Vector3 size = new Vector3(width, depth, thickness);
            Vector3 at = new Vector3(128f, 128f, Ground + thickness / 2f);
            JoltPrim board = AddPhysicalBox(at, size, new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, restitution, kilograms / (width * depth * thickness)));
            Seconds(1f);
            float rest = PositionOf(board).Z;

            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + thickness + StandingCentre + 0.3f), mass: RealMass);
            float minZ = float.MaxValue, peakV = 0f;
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                Vector3 p = Vector3.Zero, v = Vector3.Zero;
                RunSync(scene => { p = board.Position; v = board.BodyLinearVelocity; });
                if (i > 30) { minZ = Math.Min(minZ, p.Z); peakV = Math.Max(peakV, v.Length()); }
            }

            Vector3 standEnd = PositionOf(board);
            Assert.That(minZ - rest, Is.GreaterThan(-0.005f), "pressed down by no more than 5 mm");
            Assert.That(peakV, Is.LessThan(0.1f), "and still");
            Assert.That(new Vector3(standEnd.X - at.X, standEnd.Y - at.Y, 0f).Length(), Is.LessThan(0.02f), "no drift");
            Assert.That(Where(avatar).Z - standEnd.Z, Is.EqualTo(thickness / 2f + StandingCentre).Within(0.04f), "the avatar stands on it");

            // Walking across it at 1.4 m/s: the board stays under the avatar's feet.
            avatar.Velocity = new Vector3(1.4f, 0f, 0f);
            float lowest = float.MaxValue;
            for (int i = 0; i < 40; i++)
            {
                Step(1);
                Vector3 p = Vector3.Zero;
                RunSync(scene => p = board.Position);
                lowest = Math.Min(lowest, p.Z);
            }

            Assert.That(lowest - rest, Is.GreaterThan(-0.01f), "not driven into the ground while walked on");
            Assert.That(Where(avatar).Z, Is.GreaterThan(Ground + thickness + StandingCentre - 0.05f), "and the avatar did not fall through");
        }

        /// <summary>Check 19, riding: a platform (more than 1.25 m across) that moves carries an avatar of real weight, whatever its own mass (a thousand kilograms, fifty).</summary>
        [Test]
        public void ARealAvatarRidesAPlatformOfAnyMass([Values(1000f, 50f)] float kilograms)
        {
            Vector3 size = new Vector3(6f, 6f, 0.5f);
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 0.25f), size, OfDensity(kilograms / (size.X * size.Y * size.Z)));
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 60f, Ground + 0.5f + StandingCentre + 0.3f), mass: RealMass);

            float platformStartX = 0f;
            float avatarStartX = Where(avatar).X;
            for (int i = 0; i < 400; i++)
            {
                RunSync(scene =>
                {
                    // Moved east at 1 m/s by hand, the way a script's move would; it rests on the ground and the avatar's weight is the ground's to bear.
                    System.Numerics.Vector3 now = scene.World.Bodies.GetLinearVelocity(platform.Body);
                    scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(1f, 0f, now.Z), System.Numerics.Vector3.Zero);
                    if (i == 0) platformStartX = scene.World.Bodies.GetPosition(platform.Body).X;
                });
                Step(1);
            }

            float platformMoved = 0f;
            RunSync(scene => platformMoved = scene.World.Bodies.GetPosition(platform.Body).X - platformStartX);
            float avatarMoved = Where(avatar).X - avatarStartX;

            Assert.That(platformMoved, Is.GreaterThan(5f), "the platform moved about 6 m in 6 s (the ground's friction takes a little of each step)");
            Assert.That(avatarMoved, Is.GreaterThan(platformMoved - 2f), "carried for all but the first second or so");
            Assert.That(avatarMoved, Is.LessThan(platformMoved + 0.25f), "within the settling of its first touch (brief 79d: it rides from the first touch, not after a second)");
            Assert.That(Where(avatar).Z, Is.EqualTo(Ground + 0.5f + StandingCentre).Within(0.05f), "still standing on it");
        }

        /// <summary>A raft of 50 kg floating in the sea carries an avatar of 70 kg: it floats at the draft of both, keeps it, and the avatar does not go through.</summary>
        [Test]
        public void ARealAvatarStandsOnARaftThatFloats()
        {
            MakeASea();
            JoltPrim raft = AddShapedPrim(PrimitiveBaseShape.CreateBox(), new Vector3(128f, 128f, SeaSurfaceHeight + 0.2f), new Vector3(2f, 2f, 0.1f), true, Dense(125f));
            WaitFor(raft);
            Seconds(10f);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, SeaSurfaceHeight + 0.05f + StandingCentre + 0.1f), mass: RealMass);
            Seconds(15f);

            Vector3 r = PositionOf(raft);
            float draft = SeaSurfaceHeight - (r.Z - 0.05f);
            float expected = (50f + RealMass) / (1025f * 4f);
            Assert.That(draft, Is.EqualTo(expected).Within(0.02f), "the draft of the raft and the avatar, " + expected);
            Assert.That(Where(avatar).Z - r.Z, Is.EqualTo(0.05f + StandingCentre).Within(0.06f), "the avatar stands on the raft");
            Assert.That(Math.Abs(Where(avatar).X - 128f), Is.LessThan(1f), "and did not slide off");
        }

        /// <summary>
        /// A pushed avatar (llPushObject, a script's impulse) with no key down brakes on the ground like a person, a steady k mu g = 13.4 m/s^2 on the terrain, and stops: 5 m/s takes 0.37 s and 0.93 m
        /// (brief 111; the foot's sliding friction, mu_k g = 5.9 m/s^2, took 0.85 s and 2.1 m, and the decay before it, 2 a second in proportion to the speed, never stopped).
        /// </summary>
        [Test]
        public void APushedAvatarSlowsOnTheGroundByTheFootsFriction()
        {
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            avatar.Mass = RealMass;
            float x0 = Where(avatar).X;
            avatar.AddForce(new Vector3(RealMass * 5f, 0f, 0f), ForceType.GlobalLinearImpulse);

            Seconds(0.2f);
            float v02 = avatar.Velocity.X;
            Seconds(0.8f);
            float v10 = avatar.Velocity.X;
            Seconds(1f);
            float travelled = Where(avatar).X - x0;

            float decel = BrakingOnTerrain();
            Assert.That(v02, Is.EqualTo(5f - decel * 0.2f).Within(0.6f), "a steady deceleration, not a proportional one");
            Assert.That(v10, Is.EqualTo(0f).Within(0.1f), "stopped within a second");
            Assert.That(travelled, Is.EqualTo(5f * 5f / (2f * decel)).Within(0.25f), "0.93 m by the formula, 0.86 m measured: the friction step runs before the move, so a short slide is a little shorter (the numbers follow BrakingOnTerrain(), k, by design)");
        }
    }
}

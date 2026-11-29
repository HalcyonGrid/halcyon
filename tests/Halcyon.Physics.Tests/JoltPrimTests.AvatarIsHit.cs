using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// A prim that hits an avatar moves it, by both masses (brief 79d stage 1, ADR physics/0008 items 1 and 2). The numbers are the spike D1's: the avatar's change in speed against
    /// (1 + e) m_p v / (m_p + m_a) with e the pair's restitution above 1 m/s, the prim's speed afterwards, a press against the foot's grip, no kick back from an avatar's own move, and a hit that does
    /// not cut a jump short. The prims are frictionless, so that they reach the avatar at the speed they were given and the exchange is the normal one alone.
    /// </summary>
    public partial class JoltPrimTests
    {
        private const float Hit79Gravity = 9.8f;

        /// <summary>The lightest, the middle and the heaviest sliders' body (ADR physics/0007 item 7), as (mass, hip height).</summary>
        private static readonly (float mass, float hip) LightBody = (22.7f, 0.6076f), MiddleBody = (70f, 1.006f), HeavyBody = (166.3f, 1.404f);

        private static Material Frictionless(float density, float restitution = 0.5f)
        {
            return new Material(0f, 0f, restitution, density);
        }

        private JoltCharacter StandAvatar((float mass, float hip) body, float x, float y, float groundZ = Ground)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(x, y, groundZ + StandingCentre + 0.3f), false, body.mass, body.hip);
            Seconds(1.5f);
            return avatar;
        }

        private static float HorizontalSpeed(Vector3 v)
        {
            return (float)Math.Sqrt(v.X * v.X + v.Y * v.Y);
        }

        /// <summary>
        /// Launches a frictionless prim of the given mass at a standing avatar from just behind it along +x, and returns the most speed along x the avatar's own velocity reached and the prim's speed along x
        /// once it had left the avatar.
        /// </summary>
        private (float avatarPeak, float primAfter, float avatarMoved) HitStandingAvatar((float mass, float hip) body, bool ball, float kg, float speed, float seconds = 2f, bool wood = false)
        {
            JoltCharacter avatar = StandAvatar(body, 100f, 128f);

            float size = ball ? 0.22f * (float)Math.Pow(kg, 1.0 / 3.0) : (kg <= 10f ? 0.5f : kg <= 100f ? 0.8f : 1f);
            float volume = ball ? (float)(Math.PI / 6.0 * size * size * size) : size * size * size;
            Material material = wood ? OfDensity(kg / volume) : Frictionless(kg / volume);

            Vector3 start = new Vector3(100f - 0.2f - size / 2f - 0.05f, 128f, Ground + size / 2f);
            JoltPrim prim = ball ? AddPhysicalSphere(start, size, material) : AddPhysicalBox(start, new Vector3(size, size, size), material);
            Seconds(0.1f);

            Vector3 avatarStart = Where(avatar);
            RunSync(scene => scene.World.Bodies.SetLinearAndAngularVelocity(prim.Body, new System.Numerics.Vector3(speed, 0f, 0f), System.Numerics.Vector3.Zero));

            float peak = 0f, primAfter = 0f;
            for (int i = 0; i < (int)(seconds / JoltScene.TIMESTEP_IN_SECONDS); i++)
            {
                Step(1);
                peak = Math.Max(peak, avatar.CarriedVelocity.X);
                if (i == 11) primAfter = prim.BodyLinearVelocity.X;     // 0.18 s after the launch: the hit is over
            }

            return (peak, primAfter, Where(avatar).X - avatarStart.X);
        }

        private static float ExpectedDv(float mp, float ma, float v)
        {
            float e = v >= 1f ? Material.CombineRestitution(Frictionless(1f), Material.AVATAR_SHOES) : 0f;
            return (1f + e) * mp * v / (mp + ma);
        }

        // The ADR's table (spike D1): the expected change in speed of the 70 kg avatar, (1 + e) m_p v / (m_p + m_a) with e the pair's restitution above 1 m/s (0.274) and 0 below (the
        // 1000 kg box reaches the avatar slower than 1 m/s); the 1 kg ball reaches it at about 9.6 m/s, slowed on the ground.
        [TestCase(false, 10f, 5f, 0.796f, 0.06f)]
        [TestCase(false, 100f, 2f, 1.499f, 0.06f)]
        [TestCase(false, 1000f, 1f, 0.935f, 0.08f)]
        [TestCase(true, 1f, 10f, 0.171f, 0.03f)]
        public void APrimThatHitsAnAvatarMovesItByBothMasses(bool ball, float kg, float speed, float expected, float tolerance)
        {
            var r = HitStandingAvatar(MiddleBody, ball, kg, speed);

            Assert.That(r.avatarPeak, Is.EqualTo(expected).Within(tolerance), "the avatar's change in speed is (1 + e) m_p v / (m_p + m_a)");
            if (!ball) Assert.That(r.avatarMoved, Is.GreaterThan(0.005f), "and it staggers on its feet a little (brief 111: the 10 kg box moves it 0.012 m where the sliding block rule gave 0.042; the bound was 0.02, a block's, and is now 0.005)");
        }

        /// <summary>The prim is not thrown back as off a wall: after the hit it moves as off a 70 kg body (a heavy crate hardly slows).</summary>
        [Test]
        public void ThePrimReboundsAsOffABodyAndNotAsOffAWall()
        {
            var light = HitStandingAvatar(MiddleBody, false, 10f, 5f);
            Assert.That(light.primAfter, Is.EqualTo(5f - ExpectedDv(10f, 70f, 5f) * 70f / 10f).Within(0.2f), "a 10 kg box at 5 m/s: (m_p - m_a e) / (m_p + m_a) v, back and slower than off a wall (-1.4)");

            var crate = HitStandingAvatar(MiddleBody, false, 1000f, 1f);
            Assert.That(crate.primAfter, Is.GreaterThan(0.7f), "a 1000 kg crate at 1 m/s hardly slows (it stopped dead against a wall)");
        }

        /// <summary>Lighter avatars are moved more, heavier ones less, by the same hit.</summary>
        [TestCase(22.7f, 0.6076f, 1.948f)]
        [TestCase(166.3f, 1.404f, 0.361f)]
        public void ALighterAvatarIsMovedMoreAndAHeavierOneLess(float mass, float hip, float expected)
        {
            var r = HitStandingAvatar((mass, hip), false, 10f, 5f);
            Assert.That(r.avatarPeak, Is.EqualTo(expected).Within(0.08f));
        }

        /// <summary>A hit within the foot's grip over the step does not move a still avatar (a 1 kg ball at 10 m/s against 166 kg).</summary>
        [Test]
        public void AHitWithinTheGripOfAStillAvatarDoesNotMoveIt()
        {
            var r = HitStandingAvatar(HeavyBody, true, 1f, 10f);
            Assert.That(r.avatarPeak, Is.LessThan(0.01f));
        }

        /// <summary>A key held does not cancel a push on the ground: it adds the walk, and the friction of the foot slows the push, as before.</summary>
        [Test]
        public void AHeldKeyDoesNotCancelAPushOnTheGround()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            avatar.AddForce(new Vector3(3f * MiddleBody.mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            avatar.Velocity = new Vector3(0f, AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f);
            Seconds(0.3f);

            float expected = 3f - Material.AVATAR_SHOES.DynamicFriction * Hit79Gravity * 0.3f;
            Assert.That(avatar.CarriedVelocity.X, Is.EqualTo(expected).Within(0.35f), "the push kept most of its speed with the key down (it was zeroed at the first move)");
            Assert.That(avatar.CarriedVelocity.X, Is.GreaterThan(0.9f));
        }

        /// <summary>
        /// A prim pressed into a still avatar by a script's constant force: below the foot's static grip (0.7 x 70 kg x g = 480 N) the avatar holds, above it the two move together
        /// (spike D1). The frictionless 10 kg box holds at 300 N and pushes at 600 N (it slips round the capsule a little after half a second, so only the first push is asserted); a 50 kg box of wood,
        /// whose own friction on the ground (268 N) the force must overcome first, holds at 600 N and carries the avatar at 1000 N (3.1 m/s^2 against the free (1000 - 219 - 412) / 120).
        /// </summary>
        [TestCase(false, 300f, 0f, 0.05f)]
        // brief 111: the first moves of a press are braked until two impulses come within two moves (the push is then taken to go on): the frictionless 10 kg box at 600 N moves the avatar about 0.15 m
        // where it moved 0.26 m, so the lower bound is 0.08 m (it was 0.15 m); the rule stays "past the grip it is pushed" (0 m at 300 N).
        [TestCase(false, 600f, 0.08f, 99f)]
        [TestCase(true, 600f, 0f, 0.05f)]
        [TestCase(true, 1000f, 2f, 99f)]
        public void APrimPressedByAForceHoldsTheAvatarBelowItsGripAndPushesItAbove(bool wood, float force, float atLeast, float atMost)
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            JoltPrim box = AddPhysicalBox(new Vector3(100f - 0.2f - 0.25f - 0.002f, 128f, Ground + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), wood ? OfDensity(400f) : Frictionless(80f));
            Seconds(0.2f);

            float start = Where(avatar).X;
            box.AddForce(new Vector3(force, 0f, 0f), ForceType.ConstantGlobalLinearForce);
            Seconds(2f);

            float moved = Where(avatar).X - start;
            Assert.That(moved, Is.GreaterThanOrEqualTo(atLeast).And.LessThanOrEqualTo(atMost), "past its grip the avatar is pushed along, within it it holds");
        }

        /// <summary>An avatar that walks into a resting crate takes no kick back from it: the rule of no feedback (the crate is pushed as before).</summary>
        [TestCase(10f)]
        [TestCase(32f)]
        [TestCase(300f)]
        public void WalkingIntoACrateGivesNoKickBack(float kg)
        {
            JoltPrim crate = AddPhysicalBox(new Vector3(102f, 128f, Ground + 0.3f), new Vector3(0.6f, 0.6f, 0.6f), OfDensity(kg / 0.216f));
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            avatar.Velocity = new Vector3(AvatarBody.WalkSpeed(MiddleBody.hip, Hit79Gravity), 0f, 0f);

            float back = 0f;
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                back = Math.Min(back, avatar.CarriedVelocity.X);
            }

            Assert.That(back, Is.GreaterThan(-0.02f), "no backward velocity of its own");
        }

        /// <summary>A hit on a jumping avatar does not zero the avatar's own velocity: the rise stays what the jump gave (0.50 m at the middle sliders; it was cut to 0.44).</summary>
        [Test]
        public void AHitDuringAJumpDoesNotCutTheJumpShort()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            JoltPrim box = AddPhysicalBox(new Vector3(98f, 128f, Ground + 0.4f), new Vector3(0.8f, 0.8f, 0.8f), OfDensity(100f / 0.512f));
            Seconds(0.1f);

            avatar.Jump(AvatarBody.JumpSpeed(MiddleBody.hip, Hit79Gravity));
            Seconds(0.15f);
            Vector3 at = Where(avatar);
            RunSync(scene =>
            {
                scene.World.Bodies.SetPosition(box.Body, PhysUtil.OmvVectorToJolt(new Vector3(at.X - 0.2f - 0.4f - 0.05f, 128f, Ground + 0.4f)), JoltPhysicsSharp.Activation.Activate);
                scene.World.Bodies.SetLinearAndAngularVelocity(box.Body, new System.Numerics.Vector3(2f, 0f, 0f), System.Numerics.Vector3.Zero);
            });

            float peak = 0f;
            for (int i = 0; i < 100; i++)
            {
                Step(1);
                peak = Math.Max(peak, Where(avatar).Z - Ground - StandingCentre);
            }

            Assert.That(peak, Is.EqualTo(0.5f).Within(0.03f), "the rise of the jump");
        }

        /// <summary>A box dropped on the head does not move the avatar sideways or down, and slides off the rounded head.</summary>
        [Test]
        public void ABoxDroppedOnTheHeadDoesNotMoveTheAvatar()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            Vector3 start = Where(avatar);
            JoltPrim box = AddPhysicalBox(new Vector3(100.15f, 128f, Ground + AvatarHeight + 2f + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), OfDensity(400f));

            float lowest = 0f;
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                lowest = Math.Min(lowest, Where(avatar).Z - start.Z);
            }

            Assert.That(HorizontalSpeed(Where(avatar) - start), Is.LessThan(0.05f), "not moved sideways");
            Assert.That(lowest, Is.GreaterThan(-0.05f), "nor down");
            Assert.That(PositionOf(box).X - 100f, Is.GreaterThan(0.8f), "the box slid off the head");
        }

        /// <summary>llGetVel of an avatar after a hit: the reported velocity carries the push (a viewer and a script read it).</summary>
        [Test]
        public void TheReportedVelocityOfAnAvatarShowsAHit()
        {
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f);
            JoltPrim box = AddPhysicalBox(new Vector3(100f - 0.2f - 0.4f - 0.05f, 128f, Ground + 0.4f), new Vector3(0.8f, 0.8f, 0.8f), Frictionless(100f / 0.512f));
            Seconds(0.1f);
            RunSync(scene => scene.World.Bodies.SetLinearAndAngularVelocity(box.Body, new System.Numerics.Vector3(2f, 0f, 0f), System.Numerics.Vector3.Zero));

            float peak = 0f;
            for (int i = 0; i < 40; i++)
            {
                Step(1);
                peak = Math.Max(peak, avatar.Velocity.X);
            }

            Assert.That(peak, Is.GreaterThan(1f), "a 100 kg box at 2 m/s carries a 70 kg avatar along: about 1.5 m/s less the foot's first slowing");
        }

        /// <summary>
        /// A press is reduced by the friction of what the prim rests on, whatever that is (review of brief 79d: it was the terrain alone): a 50 kg box of wood pressed at 600 N is held by its own friction and
        /// the avatar's grip on a floor of prims as it is on the terrain (it moved the avatar 1.4 m in 2 s on a prim floor).
        /// </summary>
        [TestCase("terrain", 0f, 0.05f)]
        [TestCase("static", 0f, 0.05f)]
        [TestCase("heavy", 0f, 0.05f)]
        public void APressIsReducedByTheFrictionOfWhatThePrimRestsOn(string support, float atLeast, float atMost)
        {
            float top = Ground;
            if (support == "static")
            {
                top = Ground + 1.5f;
                AddBox(new Vector3(100f, 128f, Ground + 1.25f), new Vector3(10f, 10f, 0.5f), JoltScene.AddPrimShapeFlags.None, Material.WOOD);
            }
            else if (support == "heavy")
            {
                top = Ground + 0.5f;
                AddPhysicalBox(new Vector3(100f, 128f, Ground + 0.25f), new Vector3(10f, 10f, 0.5f), OfDensity(2000f));
            }

            Seconds(0.5f);
            JoltCharacter avatar = StandAvatar(MiddleBody, 100f, 128f, top);
            JoltPrim box = AddPhysicalBox(new Vector3(100f - 0.2f - 0.25f - 0.002f, 128f, top + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), OfDensity(400f));
            Seconds(0.2f);

            float start = Where(avatar).X;
            box.AddForce(new Vector3(600f, 0f, 0f), ForceType.ConstantGlobalLinearForce);
            Seconds(2f);

            Assert.That(Where(avatar).X - start, Is.GreaterThanOrEqualTo(atLeast).And.LessThanOrEqualTo(atMost));
        }
    }
}

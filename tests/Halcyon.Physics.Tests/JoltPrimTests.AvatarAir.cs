using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79b stage 3 (ADR physics/0007 item 3, decision 12): the avatar in the air model. Its faces are its bounding box (0.45 x 0.6 x height, upright); the drag acts only while it falls (in the
    /// air and not flying, a jump's airborne phase included); its terminal speed comes from the drag (about 58 m/s at 70 kg), the clamp of 55 m/s is gone; the air's velocity is an input that is zero
    /// until the wind brief feeds it.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The upright avatar box's drag area along each axis and the skin friction of the rest, for AvatarHeight, as the model computes them (0.5 rho Cp A v^2 + 0.5 rho Cf A_t v^2).</summary>
        private static float FallingDragCoefficient(float axisArea, float skinArea, float density)
        {
            return 0.5f * density * (1.17f * axisArea + 0.005f * skinArea);
        }

        /// <summary>A 70 kg avatar dropped from 1000 m reaches the terminal speed of its drag, 58 m/s at the ground (spike S4: 58.0), not the old clamp of 55.</summary>
        [Test]
        public void AFallingAvatarReachesTheTerminalSpeedOfItsDrag()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, Ground + 1000f), mass: 70f);
            float peak = 0f;
            for (int i = 0; i < 6000 && Where(avatar).Z > Ground + StandingCentre + 2f; i++)
            {
                Step(1);
                peak = Math.Max(peak, -avatar.Velocity.Z);
            }

            TestContext.Out.WriteLine("terminal speed " + peak);
            Assert.That(peak, Is.EqualTo(58f).Within(2f), "58 m/s (S4); a skydiver's textbook 53 to 56, the clamp was 55");
            Assert.That(peak, Is.GreaterThan(56f), "above the clamp it replaces");
        }

        /// <summary>Falling horizontally at speed v the avatar slows as v / (1 + k v t): the drag of its side, no longer the old 1 a second of the speed.</summary>
        [Test]
        public void AFallingAvatarThatWasPushedSidewaysSlowsByTheDrag()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + 600f), mass: 70f);
            Seconds(0.1f);
            avatar.AddForce(new Vector3(70f * 20f, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(0.05f);
            float v0 = avatar.Velocity.X;
            Seconds(1f);
            float v1 = avatar.Velocity.X;

            float k = FallingDragCoefficient(0.6f * AvatarHeight, 2f * (0.45f * 0.6f) + 0.45f * AvatarHeight * 2f, 1.225f) / 70f;
            float expected = v0 / (1f + k * v0 * 1f);
            Assert.That(v0, Is.EqualTo(20f).Within(1.5f), "pushed to 20 m/s");
            Assert.That(v1, Is.EqualTo(expected).Within(1.5f), "slowed by the drag of its side (" + expected + ")");
            Assert.That(v1, Is.LessThan(v0 - 2f), "and by something");
        }

        /// <summary>Flying (the person's own) is not dragged: a pushed flying avatar with nothing commanded keeps its speed where a falling one loses it.</summary>
        [Test]
        public void AFlyingAvatarFeelsNoDrag()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + 600f), flying: true, mass: 70f);
            Seconds(0.1f);
            avatar.AddForce(new Vector3(70f * 20f, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(0.05f);
            float v0 = avatar.Velocity.X;
            Seconds(1f);

            Assert.That(avatar.Velocity.X, Is.EqualTo(v0).Within(0.3f), "no drag while flying");
        }

        /// <summary>Standing on the ground the drag does not act: the avatar's pushed speed falls by the foot's braking only (a steady k mu g, 13.4 m/s^2 on the terrain, brief 111), which the drag of 20 m/s would add 4 m/s^2 to.</summary>
        [Test]
        public void AnAvatarOnTheGroundFeelsOnlyTheFoot()
        {
            JoltCharacter avatar = AddStandingAvatar(100f, 128f);
            avatar.Mass = 70f;
            avatar.AddForce(new Vector3(70f * 10f, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(0.05f);
            float v0 = avatar.Velocity.X;
            Seconds(0.5f);

            Assert.That(v0 - avatar.Velocity.X, Is.EqualTo(BrakingOnTerrain() * 0.5f).Within(0.5f), "a steady foot friction");
        }

        /// <summary>The wind is an input that is zero until the wind brief: nothing in the avatar's fall moves it sideways today.</summary>
        [Test]
        public void StillAirDoesNotMoveAFallingAvatarSideways()
        {
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + 300f), mass: 70f);
            Seconds(2f);

            Assert.That(Where(avatar).X, Is.EqualTo(100f).Within(0.001f));
            Assert.That(Where(avatar).Y, Is.EqualTo(128f).Within(0.001f));
        }

        /// <summary>
        /// Brief 82 item 2 (review finding F4): an avatar's speed is bounded as Jolt bounds a body, at 500 m/s, wherever a force or an impulse reaches it. An attachment's impulse of 1e9 N s put its
        /// wearer 428 km up after one step; a constant force of 1e9 N did the same. Both are held to 500 m/s, so the avatar is at most 1500 m away after 3 s (a constant force acts along the ground, so the test pushes along x).
        /// </summary>
        [TestCase(ForceType.GlobalLinearImpulse)]
        [TestCase(ForceType.LocalLinearImpulse)]
        [TestCase(ForceType.ConstantGlobalLinearForce)]
        [TestCase(ForceType.ConstantLocalLinearForce)]
        public void AnAvatarIsBoundedAt500MetresASecondWhateverForceReachesIt(ForceType type)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(100f, 128f, Ground + 100f), flying: true, mass: 70f);
            Seconds(0.1f);
            float startX = Where(avatar).X;

            avatar.AddForce(new Vector3(1e9f, 0f, 0f), type);   // along x: a constant force has no vertical part
            float peak = 0f;
            for (int i = 0; i < 200; i++)
            {
                Step(1);
                peak = Math.Max(peak, avatar.Velocity.Length());
            }

            TestContext.Out.WriteLine("peak speed " + peak + ", along x " + (Where(avatar).X - startX));
            Assert.That(peak, Is.LessThanOrEqualTo(500.5f), "never faster than Jolt lets a body go");
            Assert.That(Where(avatar).X - startX, Is.LessThan(500f * 3.5f), "so not hundreds of kilometres away after a few seconds");
        }
    }
}

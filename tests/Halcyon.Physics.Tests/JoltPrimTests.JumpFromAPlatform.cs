using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Review of brief 79d: the velocity of the floor goes with the avatar into a jump (ADR physics/0008 item 3: the whole velocity at take-off), and lands with it on the same platform without being
    /// carried twice.
    /// </summary>
    public partial class JoltPrimTests
    {
        [Test]
        public void AJumpFromAMovingPlatformKeepsThePlatformsSpeedAndLandsOnItAgain()
        {
            Material m = new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, 1000f / (12f * 6f * 0.5f));
            JoltPrim platform = AddPhysicalBox(new Vector3(128f, 60f, Ground + 5f), new Vector3(12f, 6f, 0.5f), m);
            JoltCharacter avatar = AddAvatar(new Vector3(124f, 60f, Ground + 5.25f + StandingCentre + 0.05f), false, 70f, 1.006f);

            float startP = 0f, startA = 0f, airVx = -99f, lagAtLanding = float.NaN, worstLag = 0f;
            bool jumped = false, wasUp = false;
            for (int i = 0; i < 400; i++)
            {
                float v = 3f * Math.Min(1f, Math.Max(0f, (i - 67) / 90f));
                RunSync(scene =>
                {
                    scene.World.Bodies.SetGravityFactor(platform.Body, 0f);
                    scene.World.Bodies.SetLinearAndAngularVelocity(platform.Body, new System.Numerics.Vector3(v, 0f, 0f), System.Numerics.Vector3.Zero);
                    if (i == 200) startP = scene.World.Bodies.GetPosition(platform.Body).X;
                });
                if (i == 200)
                {
                    startA = Where(avatar).X;
                    avatar.Jump(AvatarBody.JumpSpeed(1.006f, 9.8f));
                    jumped = true;
                }

                Step(1);
                if (!jumped) continue;

                float pp = 0f;
                RunSync(scene => pp = scene.World.Bodies.GetPosition(platform.Body).X);
                float lag = (pp - startP) - (Where(avatar).X - startA);
                float rise = Where(avatar).Z - (Ground + 5.25f + StandingCentre);
                if (rise > 0.2f) { wasUp = true; airVx = avatar.Velocity.X; }
                if (wasUp && rise < 0.05f && float.IsNaN(lagAtLanding)) lagAtLanding = lag;
                if (float.IsNaN(lagAtLanding) == false) worstLag = Math.Max(worstLag, Math.Abs(lag));
            }

            Assert.That(airVx, Is.EqualTo(3f).Within(0.3f), "it keeps the platform's speed in the air (it had none: it landed 1.8 m behind)");
            Assert.That(Math.Abs(lagAtLanding), Is.LessThan(0.3f), "and lands on the same spot of the platform");
            Assert.That(worstLag, Is.LessThan(0.5f), "and is not carried twice after landing");
        }
    }
}

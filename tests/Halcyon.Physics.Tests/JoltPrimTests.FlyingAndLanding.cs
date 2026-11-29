using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Flying ends on a landing, not on a touch (brief 79d stage 5, ADR physics/0008 item 8; the spike D6's numbers). Flight is the viewer's fly control alone, which the region applies at each agent
    /// update; the character never ends it itself. Brushing the ground or a prim while moving level, or touching a wall, keeps the avatar flying; a viewer lands by its own rule (the down control held,
    /// its feet within 0.25 m of what is under it, under 4 m/s across) and clears the control.
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>Flies the avatar at the command for the given time and returns how many moves it was found not flying after, which the viewer's control (fly, never cleared here) would have to put right.</summary>
        private int MovesNotFlying(JoltCharacter avatar, Vector3 command, float seconds)
        {
            avatar.Velocity = command;
            int notFlying = 0;
            for (int i = 0; i < (int)(seconds / JoltScene.TIMESTEP_IN_SECONDS); i++)
            {
                Step(1);
                if (!avatar.Flying) notFlying++;
            }

            return notFlying;
        }

        /// <summary>Skimming the terrain level and a little below it: the touch below does not end flight (it ended it on every move, and the viewer's control then launched the avatar up each time).</summary>
        [TestCase(0f)]
        [TestCase(-0.5f)]
        public void SkimmingTheGroundInFlightKeepsTheAvatarFlying(float vz)
        {
            JoltCharacter avatar = AddAvatar(new Vector3(40f, 128f, Ground + StandingCentre + 0.01f), true, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.5f);

            Assert.That(MovesNotFlying(avatar, new Vector3(AvatarBody.FlySpeed, 0f, vz), 3f), Is.EqualTo(0));
            Assert.That(Where(avatar).X, Is.GreaterThan(40f + 30f), "and it went on flying forward");
            Assert.That(avatar.Flying, Is.True);
        }

        /// <summary>Brushing a low prim just above its top (0.5 m), and flying along a wall pressed into it, keep the avatar flying.</summary>
        [Test]
        public void BrushingAPrimOrAWallInFlightKeepsTheAvatarFlying()
        {
            AddBox(new Vector3(80f, 128f, Ground + 0.25f), new Vector3(10f, 4f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter low = AddAvatar(new Vector3(60f, 128f, Ground + 0.5f + StandingCentre + 0.01f), true, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.5f);
            Assert.That(MovesNotFlying(low, new Vector3(AvatarBody.FlySpeed, 0f, -0.3f), 3f), Is.EqualTo(0), "brushing the low prim");

            AddBox(new Vector3(100f, 130.25f, Ground + 10f), new Vector3(100f, 0.5f, 20f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter wall = AddAvatar(new Vector3(60f, 129.7f, Ground + 6f), true, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.5f);
            Assert.That(MovesNotFlying(wall, new Vector3(AvatarBody.FlySpeed, 1f, 0f), 3f), Is.EqualTo(0), "along the wall");
        }

        /// <summary>Coming down onto the terrain and onto a prim with the viewer's landing rule lands: the avatar ends standing and not flying.</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void ComingDownOntoTheGroundOrAPrimLandsByTheViewersRule(bool onPrim)
        {
            float floor = onPrim ? Ground + 5f : Ground;
            if (onPrim) AddBox(new Vector3(128f, 128f, Ground + 2.5f), new Vector3(6f, 6f, 5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltCharacter avatar = AddAvatar(new Vector3(128f, 128f, floor + StandingCentre + 3f), true, MiddleBody.mass, MiddleBody.hip);
            Seconds(0.5f);
            avatar.Velocity = new Vector3(0f, 0f, -AvatarBody.FlySpeed / 4f);

            bool landed = false;
            for (int i = 0; i < 200 && !landed; i++)
            {
                Step(1);
                float feet = Where(avatar).Z - StandingCentre - floor;
                // the viewer's auto-land: the down control held, feet within 0.25 m of what is under it, under 4 m/s across
                if (feet < 0.25f && HorizontalSpeed(avatar.Velocity) < 4f)
                {
                    landed = true;
                    avatar.Flying = false;
                    avatar.Velocity = Vector3.Zero;
                }
            }

            Seconds(1f);
            Assert.That(landed, Is.True);
            Assert.That(avatar.Flying, Is.False);
            Assert.That(avatar.CollidingGround, Is.True);
            Assert.That(Where(avatar).Z - StandingCentre - floor, Is.EqualTo(0f).Within(0.05f), "standing on it");
        }
    }
}

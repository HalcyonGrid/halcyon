using System;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79 part 1: "Halcyon before" readings on today's branch, for ADR physics/0007's comparison table: a roll, a slide, a bounce, a fall,
    /// a walk, a jump and a step-up, with the production scene and presets. (The push is ADR physics/0005's own measurement and tests.)
    /// Prints; asserts nothing.
    /// </summary>
    public partial class JoltPrimTests
    {
        [Test, Explicit, Category("Spike79")]
        public void Spike79_Before_RollSlideBounceFall()
        {
            // Roll: a 0.2 m wood ball sent at 3 m/s along the flat terrain.
            JoltPrim ball = AddPhysicalSphere(new Vector3(30f, 128f, Ground + 0.1f), 0.2f, Material.WOOD);
            Seconds(0.5f);
            ball.AddForce(new Vector3(3f * ball.Mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            WaitFor(ball);
            Step(1);
            float x0 = PositionOf(ball).X;
            Seconds(10f);
            Vector3 v = Vector3.Zero, w = Vector3.Zero;
            RunSync(scene => { v = ball.BodyLinearVelocity; w = ball.BodyAngularVelocity; });
            TestContext.Out.WriteLine(string.Format("roll: 0.2 m wood ball at 3 m/s: after 10 s {0:F2} m, speed {1:F2} m/s, spin {2:F1} rad/s (rolling would need {3:F1}: the 28 cap skids it)", PositionOf(ball).X - x0, v.Length(), w.Length(), 3f / 0.1f));

            // Slide: the angle a 0.5 m box of each preset starts to slide down a static wood ramp, and on the terrain's material.
            foreach ((string name, Material m) in new[] { ("wood", Material.WOOD), ("stone", Material.STONE), ("metal", Material.METAL), ("rubber", Material.RUBBER) })
            {
                int first = -1;
                for (int deg = 10; deg <= 60 && first < 0; deg++)
                {
                    RecreateScene();
                    Quaternion tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)(deg * Math.PI / 180));
                    Vector3 c = new Vector3(128f, 128f, Ground + 6f);
                    AddBox(c, new Vector3(12f, 4f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup, Material.WOOD, tilt);
                    Vector3 start = c + (Vector3.UnitZ * tilt) * 0.5f;
                    JoltPrim box = AddBox(start, new Vector3(0.5f, 0.5f, 0.5f), JoltScene.AddPrimShapeFlags.Physical, m, tilt);
                    Seconds(2f);
                    if (Vector3.Distance(PositionOf(box), start) > 0.02f) first = deg;
                }

                TestContext.Out.WriteLine(string.Format("slide: {0} on wood starts at {1} deg (atan of the averaged dynamic friction {2:F2}: {3:F1})", name, first,
                    Material.CombineDynamicFriction(m, Material.WOOD), Math.Atan(Material.CombineDynamicFriction(m, Material.WOOD)) * 180 / Math.PI));
            }

            // Bounce: a 0.2 m ball of each preset dropped from 2 m onto the terrain; the first rebound's height.
            foreach ((string name, Material m) in new[] { ("wood", Material.WOOD), ("rubber", Material.RUBBER), ("metal", Material.METAL), ("glass", Material.GLASS) })
            {
                RecreateScene();
                JoltPrim b = AddPhysicalSphere(new Vector3(128f, 128f, Ground + 2.1f), 0.2f, m);
                float peak = 0f;
                bool down = true;
                for (int i = 0; i < 200; i++)
                {
                    Step(1);
                    float z = PositionOf(b).Z - Ground - 0.1f;
                    Vector3 bv = Vector3.Zero;
                    RunSync(scene => bv = b.BodyLinearVelocity);
                    if (down && bv.Z > 0.05f) down = false;
                    if (!down) peak = Math.Max(peak, z);
                    if (!down && bv.Z < -0.05f) break;
                }

                float e = Material.CombineRestitution(m, Material.GROUND);
                TestContext.Out.WriteLine(string.Format("bounce: {0} ball from 2 m on the terrain: back up {1:F3} m (restitution {2:F3}: e^2 x 2 = {3:F3})", name, peak, e, e * e * 2f));
            }

            // Fall: a 1 m wood cube from 200 m.
            RecreateScene();
            JoltPrim cube = AddPhysicalBox(new Vector3(128f, 128f, Ground + 200.5f), new Vector3(1f, 1f, 1f));
            int steps = 0;
            while (PositionOf(cube).Z > Ground + 0.6f && steps < 2000) { Step(1); steps++; }
            Vector3 cv = Vector3.Zero;
            TestContext.Out.WriteLine(string.Format("fall: 1 m cube 200 m in {0:F2} s (vacuum {1:F2}); Jolt's linear damping 0.02/s gives a terminal velocity of g / 0.02 = 490 m/s, held at the 500 m/s cap", steps * JoltScene.TIMESTEP_IN_SECONDS, Math.Sqrt(400 / 9.8)));
        }

        [Test, Explicit, Category("Spike79")]
        public void Spike79_Before_WalkJumpStep()
        {
            // Walk: the input the simulator gives (0.03 x 128 = 3.84 m/s; the viewer's walk is 3.2 measured, physics/0005) against what the avatar does.
            JoltCharacter avatar = AddStandingAvatar(60f, 128f);
            avatar.Velocity = new Vector3(3.84f, 0f, 0f);
            Seconds(1f);
            float x0 = Where(avatar).X;
            Seconds(2f);
            TestContext.Out.WriteLine(string.Format("walk: input 3.84 m/s, achieved {0:F2} m/s; running doubles it", (Where(avatar).X - x0) / 2f));

            // Jump: the simulator sends a target velocity whose Z is at least 2.8 x 3 = 8.4 m/s (11.5 for a jump straight up); held for one move and for 0.25 s.
            foreach ((float vz, float hold) in new[] { (8.4f, 0.015f), (8.4f, 0.25f), (11.52f, 0.015f), (11.52f, 0.25f) })
            {
                RecreateScene();
                JoltCharacter a = AddStandingAvatar(128f, 128f);
                float z0 = Where(a).Z, peak = 0f;
                // As the simulator does while the key is held: the target is set again each frame.
                for (int i = 0; i * JoltScene.TIMESTEP_IN_SECONDS < hold; i++)
                {
                    a.Velocity = new Vector3(0f, 0f, vz);
                    Step(1);
                }

                a.Velocity = Vector3.Zero;
                for (int i = 0; i < 300; i++) { Step(1); peak = Math.Max(peak, Where(a).Z - z0); }
                TestContext.Out.WriteLine(string.Format("jump: target {0} m/s held {1} s: peak {2:F2} m (v^2 / 2g = {3:F2})", vz, hold, peak, vz * vz / 19.6f));
            }

            // Step-up: walk at 3.2 m/s into a fixed step of each height.
            foreach (float h in new[] { 0.2f, 0.3f, 0.4f, 0.45f, 0.5f })
            {
                RecreateScene();
                AddBox(new Vector3(105f, 128f, Ground + h / 2f), new Vector3(4f, 4f, h), JoltScene.AddPrimShapeFlags.FromSceneStartup);
                JoltCharacter a = AddStandingAvatar(100f, 128f);
                a.Velocity = new Vector3(3.2f, 0f, 0f);
                Seconds(2.5f);
                TestContext.Out.WriteLine(string.Format("step-up: a {0} m step: {1}", h, Where(a).X > 103.5f && Where(a).Z > Ground + h + StandingCentre - 0.1f ? "climbed" : "held at the foot"));
            }
        }
    }
}

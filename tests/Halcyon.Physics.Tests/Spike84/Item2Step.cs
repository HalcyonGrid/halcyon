using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike84
{
    /// <summary>
    /// Brief 84 item 2: what one link set costs the physics step (<c>JoltScene.Simulate</c>, timed on the simulation thread: the world step, the contact events, the sync of the dynamic prims, the avatars), as
    /// a median, the 95th percentile and the worst of the frames. One size, kind and physicality per process (SPIKE84_N, SPIKE84_KIND box|hollow, SPIKE84_PHYS 0 static | 1 physical | 2 kinematic).
    /// The frame budget is read from the code: the physics step is 15 ms (<c>JoltScene.TIMESTEP</c>), the region's frame is 31 ms (<c>Scene.m_timespanMS</c>).
    /// </summary>
    [TestFixture, Explicit, Category("Spike84")]
    public class Item2Step
    {
        private const int AvatarStandFrames = 100;

        /// <summary>The cost of the scenes' avatar and falling box with no link set at all: what the touch scenarios are measured against.</summary>
        [Test]
        public void Baseline()
        {
            Results.Write("START I2base");
            try
            {
                using Rig rig = new Rig();
                Report("I2base", "empty", rig.StepTimed(200).Skip(20).ToArray(), string.Empty);
                Touch(rig, "I2base", new Vector3(128f, 128f, Rig.Ground), 0.01f);
                Results.Write("END ok I2base");
            }
            catch (Exception e)
            {
                Results.Write("END exception I2base " + e.GetType().Name + ": " + e.Message.Replace('\n', ' '));
                throw;
            }
        }

        [Test]
        public void StepCost()
        {
            int n = Results.EnvInt("SPIKE84_N", 128);
            string kindName = Results.Env("SPIKE84_KIND", "box");
            PartKind kind = kindName == "hollow" ? PartKind.Hollow : PartKind.Box;
            string phys = Results.Env("SPIKE84_PHYS", "0");
            bool physical = phys == "1";
            string tag = $"I2 n={n} kind={kindName} phys={phys}";

            Results.Write("START " + tag);
            try
            {
                if (physical)
                {
                    using (Rig rig = new Rig())
                    {
                        JoltPrim root = rig.RezSet(kind, n, true, 0.3f);
                        string d = Describe(rig, root);
                        Report(tag, "fall-and-land-first-60-frames", rig.StepTimed(60), d);
                        // on to sleep, if it sleeps: 20 s at most
                        bool active = true;
                        for (int i = 0; i < 20 && active; i++)
                        {
                            rig.Step(66);
                            rig.RunSync(s => active = s.World.Bodies.IsActive(root.Body));
                        }

                        Report(tag, active ? "rest-still-active" : "rest-asleep", rig.StepTimed(150), d + " active=" + active);
                        // held awake at rest, as a script that pushes the object every frame (or a vehicle) keeps it
                        Report(tag, "rest-held-awake", rig.StepTimed(150, s => s.World.Bodies.ActivateBody(root.Body)), d);
                        // sliding and spinning on the ground
                        rig.RunSync(s => s.World.Bodies.SetLinearAndAngularVelocity(root.Body, new System.Numerics.Vector3(3f, 0f, 0f), new System.Numerics.Vector3(0f, 0f, 2f)));
                        Report(tag, "slide-and-spin-on-ground-60-frames", rig.StepTimed(60), d);
                    }

                    using (Rig rig = new Rig())
                    {
                        JoltPrim root = rig.RezSet(kind, n, true, 90f);
                        rig.RunSync(s => s.World.Bodies.SetLinearAndAngularVelocity(root.Body, new System.Numerics.Vector3(4f, 0f, 0f), new System.Numerics.Vector3(0f, 0f, 1f)));
                        rig.Step(5);
                        Report(tag, "motion-airborne", rig.StepTimed(150), Describe(rig, root));
                    }
                }
                else
                {
                    using Rig rig = new Rig();
                    JoltPrim root = rig.RezSet(kind, n, false, 0f);
                    string d = Describe(rig, root);
                    rig.Step(10);
                    Report(tag, "idle", rig.StepTimed(200).Skip(20).ToArray(), d);
                    int g = Rig.Side(n);
                    int layers = (n + g * g - 1) / (g * g);
                    Vector3 rootAt = Rig.RootAt(n, 0f);
                    float top = rootAt.Z + (layers - 1) * Rig.Pitch + Rig.Pitch / 2f;
                    Touch(rig, tag, new Vector3(rootAt.X, rootAt.Y, top), 0.01f, d);
                }

                Results.Write("END ok " + tag);
            }
            catch (Exception e)
            {
                Results.Write("END exception " + tag + " " + e.GetType().Name + ": " + e.Message.Replace('\n', ' '));
                throw;
            }
        }

        private static string Describe(Rig rig, JoltPrim root)
        {
            string d = string.Empty;
            rig.RunSync(s => d = $"complexity={root.TotalComplexity} children={root.ChildShapes.Count} unattached={root.ChildShapes.Values.Count(c => !c.Attached)} mass={root.Mass:F0}");
            return d;
        }

        /// <summary>An avatar standing on <paramref name="surface"/> and a box dropped on the next cell, over 200 frames after the avatar has settled.</summary>
        private static void Touch(Rig rig, string tag, Vector3 surface, float gap, string describe = "")
        {
            JoltCharacter avatar = rig.Scene.AddAvatar("Spike Avatar", new Vector3(surface.X, surface.Y, surface.Z + 0.78f + 0.4f), Quaternion.Identity, new Vector3(0f, 0f, 1.56f), false, Vector3.Zero, 0f, 0f);
            rig.Step(AvatarStandFrames);
            JoltPrim box = rig.AddPrim(PartKind.Box, new Vector3(surface.X + Rig.Pitch, surface.Y, surface.Z + 2f), JoltScene.AddPrimShapeFlags.Physical);
            double[] times = rig.StepTimed(200);
            Vector3 at = avatar.Position;
            Report(tag, "touch-avatar-and-falling-box", times, describe + $" avatar_z={at.Z:F2} surface_z={surface.Z:F2}");
        }

        private static void Report(string tag, string scenario, double[] times, string extra)
        {
            Results.Write($"{tag} scenario={scenario} frames={times.Length} median_ms={Results.F(Rig.Median(times))} p95_ms={Results.F(Rig.Percentile(times, 0.95))} worst_ms={Results.F(Rig.Worst(times))} mean_ms={Results.F(times.Average())} {extra}");
        }
    }
}

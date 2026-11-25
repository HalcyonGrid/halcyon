using System;
using System.Collections.Generic;
using JoltPhysicsSharp;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Tests.Spike79;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 79 part 1, spike S5: does Jolt's ApplyBuoyancyImpulse float the region's prims cleanly in a sea of 1025 kg/m^3? The binding has only the
    /// surface-plane form, so reading j (the volume that displaces is the volume that has mass) is fed through its buoyancy ratio:
    /// buoyancy = rho_sea x V_displacing / m, Jolt taking the fluid's density as buoyancy x m / V_shape. Two drags in the water are compared:
    /// (A) Jolt's own terms (linear 0.5, angular 0.01, its documented "approx." values), (B) Jolt's drag off and S4's face model with seawater for
    /// the faces under the surface. Production scene and shapes; the sea's surface 10 m above the 20 m ground. Prints; asserts nothing.
    /// </summary>
    public partial class JoltPrimTests
    {
        private const float SeaDensity = 1025f;
        private const float SeaSurface = Ground + 10f;

        private sealed class Floater
        {
            public JoltPrim Prim;
            public float DisplacingVolume;
            public AirModel.Body Faces;
        }

        private JoltPrim AddShapedPrim(PrimitiveBaseShape pbs, Vector3 position, Material material, Quaternion? rotation = null)
        {
            BulkShapeData data = new BulkShapeData { Pbs = pbs, Position = position, Rotation = rotation ?? Quaternion.Identity, Size = pbs.Scale, Material = material };
            System.Threading.Tasks.Task<JoltPrim> add = System.Threading.Tasks.Task.Run(() => m_scene.AddPrimShape("floater", JoltScene.AddPrimShapeFlags.Physical, data));
            Assert.That(add.Wait(30000), Is.True, "AddPrimShape did not finish");
            return add.Result;
        }

        private Floater AddFloatingBox(Vector3 size, float density, Vector3 at, float hollow = 0f, Quaternion? rotation = null)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox().Sized(size.X, size.Y, size.Z).Hollow(hollow);
            JoltPrim prim = AddShapedPrim(pbs, at, new Material(0.5f, 0.4f, 0.1f, density), rotation);
            Floater f = new Floater { Prim = prim, DisplacingVolume = size.X * size.Y * size.Z * (1f - hollow * hollow) };
            f.Faces = new AirModel.Body { Id = prim.Body, Mass = prim.Mass, Volume = f.DisplacingVolume };
            AirModel.AddBoxFaces(f.Faces.Faces, new System.Numerics.Vector3(size.X, size.Y, size.Z) / 2f, System.Numerics.Vector3.Zero);
            return f;
        }

        /// <summary>One frame: the sea's buoyancy and drag on each floater that has no scripted buoyancy, then the scene's step.</summary>
        private void SeaFrames(int frames, List<Floater> floaters, bool joltDrag, System.Numerics.Vector3 current, Action each = null)
        {
            AirModel water = new AirModel { WaterSurface = SeaSurface, Current = current, Magnus = false, SeaLevel = SeaSurface };
            for (int i = 0; i < frames; i++)
            {
                RunSync(scene =>
                {
                    BodyInterface bodies = scene.World.Bodies;
                    foreach (Floater f in floaters)
                    {
                        if (f.Prim.Buoyancy == 0f)
                        {
                            BodyID id = f.Prim.Body;
                            System.Numerics.Vector3 surface = new System.Numerics.Vector3(0f, 0f, SeaSurface), up = System.Numerics.Vector3.UnitZ;
                            System.Numerics.Vector3 gravity = new System.Numerics.Vector3(0f, 0f, -9.8f);
                            // The BodyInterface entry point returns false and does nothing in this binding (S5BuoyancyCall); the Body's, under a write lock, works.
                            BodyLockInterface locks = scene.World.System.BodyLockInterface;
                            locks.LockWrite(id, out BodyLockWrite bodyLock);
                            try
                            {
                                if (bodyLock.Succeeded)
                                {
                                    bool jolt = joltDrag || s_bothDrags;
                                    bodyLock.Body.ApplyBuoyancyImpulse(surface, up, SeaDensity * f.DisplacingVolume / f.Prim.Mass, jolt ? 0.5f : 0f, jolt ? 0.01f : 0f, current, gravity, JoltScene.TIMESTEP_IN_SECONDS);
                                }
                            }
                            finally
                            {
                                locks.UnlockWrite(bodyLock);
                            }
                        }

                        if (!joltDrag || s_bothDrags) water.Apply(bodies, f.Faces, JoltScene.TIMESTEP_IN_SECONDS, buoyancy: false);
                    }

                    System.Threading.Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                    scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                });
                each?.Invoke();
            }
        }

        /// <summary>When set, both drags act: Jolt's terms and the faces (the "Jolt" lines then read "both").</summary>
        private static bool s_bothDrags;

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S5_BothDrags()
        {
            s_bothDrags = true;
            try
            {
                Spike79_S5_BlocksAndHollowBoxes();
                Spike79_S5_ARaftWithABoxOnIt();
                Spike79_S5_AKeelBoat();
            }
            finally
            {
                s_bothDrags = false;
            }
        }

        private (float submerged, float jitter, float tilt, bool finite) Watch(Floater f, float height, int frames, bool joltDrag, System.Numerics.Vector3 current)
        {
            float minZ = float.MaxValue, maxZ = float.MinValue;
            bool finite = true;
            SeaFrames(frames, new List<Floater> { f }, joltDrag, current, () =>
            {
                Vector3 p = PositionOf(f.Prim);
                finite &= IsFinite(p);
                minZ = Math.Min(minZ, p.Z);
                maxZ = Math.Max(maxZ, p.Z);
            });
            Vector3 end = PositionOf(f.Prim);
            Quaternion rot = Quaternion.Identity;
            RunSync(scene => rot = f.Prim.Rotation);
            Vector3 up = Vector3.UnitZ * rot;
            float tilt = (float)(Math.Acos(Math.Clamp(up.Z, -1f, 1f)) * 180 / Math.PI);
            return ((SeaSurface - (end.Z - height / 2f)) / height, maxZ - minZ, tilt, finite);
        }

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S5_BlocksAndHollowBoxes()
        {
            TestContext.Out.WriteLine("block | mass, Jolt's buoyancy ratio | drag: submerged fraction after 20 s (expected rho / 1025), z range in the last 5 s, tilt, finite");
            foreach ((string name, float density, float hollow) in new[] { ("wood 600", 600f, 0f), ("plastic 1050", 1050f, 0f), ("stone 2500", 2500f, 0f),
                ("wood hollow 0.5", 600f, 0.5f), ("stone hollow 0.5", 2500f, 0.5f), ("stone hollow 0.95", 2500f, 0.95f), ("wood hollow 0.95", 600f, 0.95f) })
            {
                foreach (bool joltDrag in new[] { true, false })
                {
                    RecreateScene();
                    Floater f = AddFloatingBox(new Vector3(0.5f, 0.5f, 0.5f), density, new Vector3(128f, 128f, SeaSurface + 1f), hollow);
                    float ratio = SeaDensity * f.DisplacingVolume / f.Prim.Mass;
                    SeaFrames(1000, new List<Floater> { f }, joltDrag, System.Numerics.Vector3.Zero);
                    var (submerged, jitter, tilt, finite) = Watch(f, 0.5f, 333, joltDrag, System.Numerics.Vector3.Zero);
                    float z = PositionOf(f.Prim).Z;
                    TestContext.Out.WriteLine(string.Format("{0} | {1:F1} kg, {2:F3} | {3}: {4} (expected {5:F3}), {6:F4} m, {7:F1} deg, {8}", name, f.Prim.Mass, ratio, joltDrag ? "Jolt" : "faces",
                        z < Ground + 1f ? "on the sea floor" : submerged.ToString("F3"), density / SeaDensity, jitter, tilt, finite));
                }
            }
        }

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S5_ARaftWithABoxOnIt()
        {
            foreach (bool joltDrag in new[] { true, false })
            {
                RecreateScene();
                Floater raft = AddFloatingBox(new Vector3(2f, 2f, 0.1f), 125f, new Vector3(128f, 128f, SeaSurface + 0.2f));
                Floater box = AddFloatingBox(new Vector3(0.2f, 0.2f, 0.2f), 250f, new Vector3(128.3f, 128f, SeaSurface + 0.36f));
                List<Floater> both = new List<Floater> { raft, box };
                SeaFrames(1000, both, joltDrag, System.Numerics.Vector3.Zero);
                float minZ = float.MaxValue, maxZ = float.MinValue;
                SeaFrames(333, both, joltDrag, System.Numerics.Vector3.Zero, () => { float z = PositionOf(raft.Prim).Z; minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z); });
                Quaternion rot = Quaternion.Identity;
                RunSync(scene => rot = raft.Prim.Rotation);
                float tilt = (float)(Math.Acos(Math.Clamp((Vector3.UnitZ * rot).Z, -1f, 1f)) * 180 / Math.PI);
                Vector3 bp = PositionOf(box.Prim), rp = PositionOf(raft.Prim);
                bool awake = false;
                RunSync(scene => awake = scene.World.Bodies.IsActive(raft.Prim.Body));
                TestContext.Out.WriteLine("raft awake at the end: " + awake);
                // Expected draft: (50 + 2) / (1025 x 4) = 0.0127 m of the raft's 0.1.
                TestContext.Out.WriteLine(string.Format("raft 50 kg with a 2 kg box, {0}: raft draft {1:F4} m (expected 0.0127 with the box), tilt {2:F2} deg, z range last 5 s {3:F4}, box on the raft {4} (box z - raft z {5:F3})",
                    joltDrag ? "Jolt" : "faces", SeaSurface - (rp.Z - 0.05f), tilt, maxZ - minZ, Math.Abs(bp.Z - rp.Z - 0.15f) < 0.02f, bp.Z - rp.Z));
            }
        }

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S5_AKeelBoat()
        {
            // A wooden hull 3 x 1 x 0.8 with a metal keel 2 x 0.05 x 0.6 under it, linked; rolled 30 degrees; a current of 0.5 m/s along +X.
            System.Numerics.Vector3 current = new System.Numerics.Vector3(0.5f, 0f, 0f);
            foreach (bool joltDrag in new[] { true, false })
            {
                foreach (string push in new[] { "none", "sideways", "along" })
                {
                    RecreateScene();
                    Quaternion roll = Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)(30 * Math.PI / 180));
                    Vector3 at = new Vector3(128f, 128f, SeaSurface + 0.2f);
                    JoltPrim hull = AddShapedPrim(PrimitiveBaseShape.CreateBox().Sized(3f, 1f, 0.8f), at, new Material(0.5f, 0.4f, 0.1f, 600f), roll);
                    JoltPrim keel = AddShapedPrim(PrimitiveBaseShape.CreateBox().Sized(2f, 0.05f, 0.6f), at + new Vector3(0f, 0f, -0.7f) * roll, new Material(0.5f, 0.4f, 0.1f, 7850f), roll);
                    keel.LinkToNewParent(hull, new Vector3(0f, 0f, -0.7f), Quaternion.Identity);
                    WaitForLink(hull, keel);
                    Floater boat = new Floater { Prim = hull, DisplacingVolume = 3f * 1f * 0.8f + 2f * 0.05f * 0.6f };
                    boat.Faces = new AirModel.Body { Id = hull.Body, Mass = hull.Mass, Volume = boat.DisplacingVolume };
                    AirModel.AddBoxFaces(boat.Faces.Faces, new System.Numerics.Vector3(1.5f, 0.5f, 0.4f), System.Numerics.Vector3.Zero);
                    AirModel.AddBoxFaces(boat.Faces.Faces, new System.Numerics.Vector3(1f, 0.025f, 0.3f), new System.Numerics.Vector3(0f, 0f, -0.7f));
                    List<Floater> one = new List<Floater> { boat };

                    SeaFrames(1333, one, joltDrag, current);
                    Quaternion rot = Quaternion.Identity;
                    Vector3 v = Vector3.Zero;
                    RunSync(scene => { rot = hull.Rotation; v = hull.BodyLinearVelocity; });
                    float rollLeft = (float)(Math.Acos(Math.Clamp((Vector3.UnitZ * rot).Z, -1f, 1f)) * 180 / Math.PI);
                    string line = string.Format("keel boat {0} kg, {1}: after 20 s roll {2:F1} deg (from 30), velocity {3:F2} {4:F2} (current 0.5 0)", hull.Mass, joltDrag ? "Jolt" : "faces", rollLeft, v.X, v.Y);
                    if (push != "none")
                    {
                        Vector3 dir = push == "sideways" ? Vector3.UnitY : Vector3.UnitX;
                        Vector3 before = v;
                        hull.AddForce(dir * hull.Mass * 1f, ForceType.GlobalLinearImpulse);
                        SeaFrames(133, one, joltDrag, current);
                        RunSync(scene => v = hull.BodyLinearVelocity);
                        line += string.Format("; pushed {0} by 1 m/s: 2 s later {1:F3} m/s of it left", push, Vector3.Dot(v - before, dir));
                    }

                    TestContext.Out.WriteLine(line);
                }
            }
        }

        [Test, Explicit, Category("Spike79")]
        public void Spike79_S5_OnTheBorderAndScripted()
        {
            foreach (float x in new[] { 128f, 255.9f })
            {
                RecreateScene();
                Floater f = AddFloatingBox(new Vector3(0.5f, 0.5f, 0.5f), 600f, new Vector3(x, 128f, SeaSurface + 1f));
                SeaFrames(1000, new List<Floater> { f }, false, System.Numerics.Vector3.Zero);
                var (submerged, jitter, tilt, finite) = Watch(f, 0.5f, 333, false, System.Numerics.Vector3.Zero);
                TestContext.Out.WriteLine(string.Format("wood block at x {0}: submerged {1:F3}, z range {2:F4}, finite {3}", x, submerged, jitter, finite));
            }

            // Reading f: a scripted buoyancy is the whole buoyancy (no sea buoyancy for it); the water's drag still acts.
            foreach (float scripted in new[] { 1f, 0.5f })
            {
                RecreateScene();
                Floater f = AddFloatingBox(new Vector3(0.5f, 0.5f, 0.5f), 2500f, new Vector3(128f, 128f, SeaSurface + 1f));
                f.Prim.Buoyancy = scripted;
                WaitFor(f.Prim);
                List<string> heights = new List<string>();
                int k = 0;
                SeaFrames(400, new List<Floater> { f }, false, System.Numerics.Vector3.Zero, () => { if (++k % 67 == 0) heights.Add((PositionOf(f.Prim).Z - SeaSurface).ToString("F2")); });
                Vector3 v = Vector3.Zero;
                RunSync(scene => v = f.Prim.BodyLinearVelocity);
                TestContext.Out.WriteLine(string.Format("stone block llSetBuoyancy({0}) dropped 1 m above the sea: height above the surface every 1 s {1}; speed {2:F2}", scripted, string.Join(" ", heights), v.Length()));
            }
        }
    }
}

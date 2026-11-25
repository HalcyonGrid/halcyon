using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using JoltPhysicsSharp;
using NUnit.Framework;

namespace Halcyon.Physics.Tests.Spike84
{
    /// <summary>
    /// Brief 84 item 3: where Jolt, and Halcyon's use of it, gives up. Two tests, one size per process:
    /// <list type="bullet">
    /// <item><see cref="SceneCheck"/>: the set as the scene builds it (the rez path), stepped, then every part (or a sample of 2000) is checked by a ray from above: does it hit the object, at the height the part's
    /// column should reach. Release builds of the native library check few assertions, so a limit passed in silence would show here as a wrong hit rather than an exception.</item>
    /// <item><see cref="RawCompound"/>: a bare Jolt <c>MutableCompoundShape</c> of N boxes in a <c>JoltWorld</c> with no scene, run far past the sizes the brief lists, to find the shape's own limit and whether the
    /// sub-shape ids still name the right part. SPIKE84_MODE=settings builds the compound from one settings object, add builds it as the scene does, a part at a time.</item>
    /// </list>
    /// </summary>
    [TestFixture, Explicit, Category("Spike84")]
    public class Item3Limits
    {
        [Test]
        public void SceneCheck()
        {
            int n = Results.EnvInt("SPIKE84_N", 128);
            string kindName = Results.Env("SPIKE84_KIND", "box");
            PartKind kind = kindName == "hollow" ? PartKind.Hollow : PartKind.Box;
            string phys = Results.Env("SPIKE84_PHYS", "0");
            bool physical = phys == "1";
            string tag = $"I3scene n={n} kind={kindName} phys={phys}";

            Results.Write("START " + tag);
            try
            {
                using Rig rig = new Rig();
                int asserts0 = JoltWorld.AssertFailures;
                Stopwatch sw = Stopwatch.StartNew();
                JoltPrim[] prims = rig.RezSetAll(kind, n, physical, physical ? 0.3f : 0f);
                double buildMs = sw.Elapsed.TotalMilliseconds;
                JoltPrim root = prims[0];
                double[] times = rig.StepTimed(150);

                bool[] attached = new bool[n];
                attached[0] = true;
                int attachedCount = 1;
                rig.RunSync(s =>
                {
                    for (int i = 1; i < n; i++)
                    {
                        attached[i] = root.ChildShapes.TryGetValue(prims[i], out RelatedShapes r) && r.Attached;
                        if (attached[i]) attachedCount++;
                    }
                });

                LibreMetaverse.Vector3 rootAt = root.Position;
                int g = Rig.Side(n);
                Dictionary<(int, int), int> topByColumn = new Dictionary<(int, int), int>();
                for (int i = 0; i < n; i++)
                {
                    if (!attached[i]) continue;
                    int ix = i % g, iy = (i / g) % g, iz = i / (g * g);
                    if (!topByColumn.TryGetValue((ix, iy), out int best) || iz > best) topByColumn[(ix, iy)] = iz;
                }

                List<int> sample = Enumerable.Range(0, n).Where(i => attached[i]).ToList();
                if (sample.Count > 2000)
                {
                    Random random = new Random(84);
                    sample = sample.OrderBy(i => random.Next()).Take(2000).ToList();
                }

                int ok = 0, wrongActor = 0, wrongHeight = 0, missed = 0;
                float worstDz = 0f;
                foreach (int i in sample)
                {
                    int ix = i % g, iy = (i / g) % g;
                    int topZ = topByColumn[(ix, iy)];
                    LibreMetaverse.Vector3 cell = Rig.Cell(i, n);
                    float expected = rootAt.Z + topZ * Rig.Pitch + Rig.Pitch / 2f;
                    // a hollow part is open in the middle: the ray goes down its wall, 0.19 m off the centre
                    float wall = kind == PartKind.Hollow ? 0.19f : 0f;
                    var hits = rig.Scene.RayCastWorld(new LibreMetaverse.Vector3(rootAt.X + cell.X + wall, rootAt.Y + cell.Y, expected + 20f), new LibreMetaverse.Vector3(0f, 0f, -1f), 60f, 1);
                    if (hits.Count == 0) { missed++; continue; }
                    if (!ReferenceEquals(hits[0].CollisionActor, root)) { wrongActor++; continue; }
                    float dz = Math.Abs(hits[0].Position.Z - expected);
                    worstDz = Math.Max(worstDz, dz);
                    if (dz > 0.02f) wrongHeight++;
                    else ok++;
                }

                bool finite = float.IsFinite(rootAt.X) && float.IsFinite(rootAt.Y) && float.IsFinite(rootAt.Z);
                Results.Write($"{tag} build_ms={Results.F(buildMs)} step_median_ms={Results.F(Rig.Median(times))} step_worst_ms={Results.F(Rig.Worst(times))} complexity={root.TotalComplexity} attached_parts={attachedCount} " +
                              $"mass={root.Mass:F1} root=({rootAt.X:F2},{rootAt.Y:F2},{rootAt.Z:F3}) finite={finite} rays={sample.Count} ok={ok} wrong_actor={wrongActor} wrong_height={wrongHeight} missed={missed} worst_dz={worstDz:F3} " +
                              $"jolt_asserts={JoltWorld.AssertFailures - asserts0}");
                Results.Write("END ok " + tag);
            }
            catch (Exception e)
            {
                Results.Write("END exception " + tag + " " + e.GetType().Name + ": " + e.Message.Replace('\n', ' '));
                throw;
            }
        }

        [Test]
        public void RawCompound()
        {
            int n = Results.EnvInt("SPIKE84_N", 128);
            string mode = Results.Env("SPIKE84_MODE", "settings");
            string phys = Results.Env("SPIKE84_PHYS", "0");
            bool dynamic = phys == "1";
            // SPIKE84_LAYOUT=flat lays the parts in one sheet instead of a cube, so that as many parts as possible touch the ground at once
            bool flat = Results.Env("SPIKE84_LAYOUT", "cube") == "flat";
            string tag = $"I3raw n={n} mode={mode} phys={phys}" + (flat ? " layout=flat" : string.Empty);

            Results.Write("START " + tag);
            try
            {
                int asserts0 = JoltWorld.AssertFailures;
                using JoltWorld world = new JoltWorld(new JoltWorldLimits());
                float[] heights = new float[256 * 256];
                Array.Fill(heights, Rig.Ground);
                world.SetTerrain(heights, 256);

                int g = flat ? (int)Math.Ceiling(Math.Sqrt(n)) : Rig.Side(n);
                float half = Rig.Pitch / 2f;
                using BoxShape box = new BoxShape(new Vector3(half), 0.005f);

                Stopwatch sw = Stopwatch.StartNew();
                MutableCompoundShape compound;
                if (mode == "settings")
                {
                    using MutableCompoundShapeSettings settings = new MutableCompoundShapeSettings();
                    for (int i = 0; i < n; i++)
                        settings.AddShape(Cell(i, g, flat), Quaternion.Identity, box, (uint)i);
                    compound = new MutableCompoundShape(settings);
                }
                else
                {
                    using (MutableCompoundShapeSettings empty = new MutableCompoundShapeSettings())
                        compound = new MutableCompoundShape(empty);
                    for (int i = 0; i < n; i++)
                        compound.AddShape(Cell(i, g, flat), Quaternion.Identity, box, (uint)i);
                }

                double buildMs = sw.Elapsed.TotalMilliseconds;
                uint count = JoltWorld.GetCompoundSubShapeCount(compound);

                Shape body = new OffsetCenterOfMassShape(Vector3.Zero, compound);
                float side = (g - 1) * Rig.Pitch;
                // body origin at the corner cell; the set centred on the region's middle
                Vector3 at = new Vector3(128f - side / 2f, 128f - side / 2f, Rig.Ground + half + (dynamic ? 0.3f : 0f));
                MotionType motion = dynamic ? MotionType.Dynamic : MotionType.Static;
                BodyID id;
                using (BodyCreationSettings s = new BodyCreationSettings(body, at, Quaternion.Identity, motion, motion == MotionType.Static ? JoltWorld.StaticLayer : JoltWorld.MovingLayer))
                {
                    if (dynamic) s.MotionQuality = MotionQuality.LinearCast;
                    id = world.Bodies.CreateAndAddBody(s, dynamic ? Activation.Activate : Activation.DontActivate);
                }

                double[] times = new double[150];
                for (int i = 0; i < times.Length; i++)
                {
                    Stopwatch step = Stopwatch.StartNew();
                    world.Step(JoltScene.TIMESTEP_IN_SECONDS);
                    times[i] = step.Elapsed.TotalMilliseconds;
                }

                Vector3 rest = world.Bodies.GetPosition(id);

                // a dynamic body held awake at rest on the ground (a script pushing it every frame keeps it so): what a step of it costs
                double[] awake = new double[100];
                for (int i = 0; i < awake.Length; i++)
                {
                    if (dynamic) world.Bodies.ActivateBody(id);
                    Stopwatch step = Stopwatch.StartNew();
                    world.Step(JoltScene.TIMESTEP_IN_SECONDS);
                    awake[i] = step.Elapsed.TotalMilliseconds;
                }

                List<int> sample = Enumerable.Range(0, n).ToList();
                if (sample.Count > 2000)
                {
                    Random random = new Random(84);
                    sample = sample.OrderBy(i => random.Next()).Take(2000).ToList();
                }

                int layers = flat ? 1 : (n + g * g - 1) / (g * g);
                int ok = 0, wrongBody = 0, wrongPart = 0, missed = 0;
                foreach (int i in sample)
                {
                    int ix = i % g, iy = (i / g) % g;
                    int top = flat ? i : ((n - 1 - ix - iy * g) / (g * g)) * g * g + ix + iy * g;   // the highest index in the column
                    Vector3 origin = rest + Cell(i, g, flat) + new Vector3(0f, 0f, layers * Rig.Pitch + 5f);
                    List<RayHit> hits = new List<RayHit>();
                    world.RayCastAll(origin, new Vector3(0f, 0f, -(layers * Rig.Pitch + 10f)), hits);
                    RayHit? first = hits.Cast<RayHit?>().FirstOrDefault(h => h.Value.Body == id);
                    if (hits.Count == 0 || first == null) { missed++; continue; }
                    uint index = JoltWorld.GetCompoundSubShapeIndex(compound, first.Value.SubShape.Value);
                    uint part = JoltWorld.GetCompoundSubShapeUserData(compound, index);
                    if (part != (uint)top) wrongPart++;
                    else ok++;
                }

                Results.Write($"{tag} build_ms={Results.F(buildMs)} subshapes={count} step_median_ms={Results.F(Rig.Median(times))} step_worst_ms={Results.F(Rig.Worst(times))} landing_first40_mean_ms={Results.F(times.Take(40).Average())} landing_first40_max_ms={Results.F(times.Take(40).Max())} held_awake_median_ms={Results.F(Rig.Median(awake))} held_awake_worst_ms={Results.F(Rig.Worst(awake))} rest_z={rest.Z:F3} finite={SpikeFinite(rest)} " +
                              $"rays={sample.Count} ok={ok} wrong_part={wrongPart} wrong_body={wrongBody} missed={missed} jolt_asserts={JoltWorld.AssertFailures - asserts0}");
                Results.Write("END ok " + tag);
            }
            catch (Exception e)
            {
                Results.Write("END exception " + tag + " " + e.GetType().Name + ": " + e.Message.Replace('\n', ' '));
                throw;
            }
        }

        private static bool SpikeFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        private static Vector3 Cell(int i, int g, bool flat = false) => flat ? new Vector3(i % g * Rig.Pitch, i / g * Rig.Pitch, 0f) : new Vector3(i % g * Rig.Pitch, i / g % g * Rig.Pitch, i / (g * g) * Rig.Pitch);
    }
}

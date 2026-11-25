using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using LibreMetaverse;

namespace Halcyon.Physics.Tests.Spike84
{
    /// <summary>The two kinds of part a link set is made of: a box (one hull) and a hollowed box (several hulls when physical, a triangle mesh when not).</summary>
    internal enum PartKind
    {
        Box,
        Hollow,

        /// <summary>A box of its own size for every part (0.30 m to 0.45 m), so that no two parts share a shape.</summary>
        Unique,
    }

    /// <summary>
    /// A real <see cref="JoltScene"/> (its threads running, not simulating by itself) for the brief 84 spike: the same arrangement the scene tests use, so a link set is built by the commands the region sends.
    /// The simulation is stepped by hand on the simulation thread, so a step can be timed.
    /// </summary>
    internal sealed class Rig : IDisposable
    {
        public const int RegionSize = 256;
        public const float Ground = 20f;
        public const float Pitch = 0.5f;

        private static bool s_registered;

        public readonly JoltScene Scene;
        private long _clock = 1000000;
        private uint _frame = 1;

        public Rig()
        {
            if (!s_registered)
            {
                ProviderRegistry.Instance.RegisterInterface<AssetStore>(Halcyon.Testing.SceneHelper.CreateLocalAssetStore());
                s_registered = true;
            }

            Scene = new JoltScene();
            Scene.Initialize(new ConfigSource(), UUID.Random());
            Scene.CharacterClock = () => (ulong)Interlocked.Read(ref _clock);
            Scene.WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(Interlocked.Read(ref _clock));

            float[] heights = new float[RegionSize * RegionSize];
            Array.Fill(heights, Ground);
            Scene.SetStartupTerrain(heights, 1);

            double[,] map = new double[RegionSize, RegionSize];
            for (int x = 0; x < RegionSize; x++)
                for (int y = 0; y < RegionSize; y++)
                    map[x, y] = Ground;
            Scene.TerrainChannel = new Halcyon.Region.Framework.Scenes.TerrainChannel(map);
            Scene.RegionSettings = new RegionSettings { WaterHeight = Ground - 10.0 };
        }

        public void Dispose() => Scene.Dispose();

        /// <summary>Runs code on the simulation thread and waits for it.</summary>
        public void RunSync(Action<JoltScene> action, int timeoutMs = 3600000)
        {
            using ManualResetEventSlim done = new ManualResetEventSlim();
            Exception failure = null;
            Scene.QueueCommand(new Commands.GenericSyncCmd(scene =>
            {
                try
                {
                    action(scene);
                }
                catch (Exception e)
                {
                    failure = e;
                }
                finally
                {
                    done.Set();
                }
            }));

            if (!done.Wait(timeoutMs)) throw new TimeoutException("the simulation thread did not run the command in " + timeoutMs + " ms");
            if (failure != null) throw new InvalidOperationException("on the simulation thread: " + failure, failure);
        }

        /// <summary>Simulates the given number of frames at the nominal step and returns each frame's time in milliseconds.</summary>
        public double[] StepTimed(int frames, Action<JoltScene> beforeEach = null)
        {
            double[] times = new double[frames];
            RunSync(scene =>
            {
                for (int i = 0; i < frames; i++)
                {
                    beforeEach?.Invoke(scene);
                    Interlocked.Add(ref _clock, JoltScene.TIMESTEP);
                    long t0 = Stopwatch.GetTimestamp();
                    scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, _frame++, false);
                    times[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                }
            });
            return times;
        }

        public void Step(int frames) => StepTimed(frames);

        public static PrimitiveBaseShape Shape(PartKind kind, int index = 0)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            float side = kind == PartKind.Unique ? 0.30f + (index % 300) * 0.0005f : Pitch;
            pbs.Scale = new Vector3(side, side, side);
            if (kind == PartKind.Hollow) pbs.ProfileHollow = 25000;
            return pbs;
        }

        /// <summary>A single prim, made through the abstract API, as a rez of one prim is.</summary>
        public JoltPrim AddPrim(PartKind kind, Vector3 position, JoltScene.AddPrimShapeFlags flags, int index = 0)
        {
            PrimitiveBaseShape pbs = Shape(kind, index);
            BulkShapeData data = new BulkShapeData
            {
                Pbs = pbs,
                Position = position,
                Rotation = Quaternion.Identity,
                Size = pbs.Scale,
                Material = Material.WOOD,
            };
            JoltPrim prim = Scene.AddPrimShape("part", flags, data);
            if (prim == null) throw new InvalidOperationException("AddPrimShape gave no prim");
            return prim;
        }

        /// <summary>The cell of part <paramref name="i"/> of <paramref name="n"/> in a cube of cubes, as an offset from the cell of part 0 (the root): the set is compact, parts touch, nothing overlaps.</summary>
        public static Vector3 Cell(int i, int n)
        {
            int g = Side(n);
            int ix = i % g, iy = (i / g) % g, iz = i / (g * g);
            return new Vector3(ix * Pitch, iy * Pitch, iz * Pitch);
        }

        public static int Side(int n) => (int)Math.Ceiling(Math.Pow(n, 1.0 / 3.0) - 1e-9);

        /// <summary>Where the root stands so that the set's lowest layer is <paramref name="clearance"/> above the ground and the set is centred on the middle of the region.</summary>
        public static Vector3 RootAt(int n, float clearance)
        {
            int g = Side(n);
            float half = (g - 1) * Pitch / 2f;
            return new Vector3(128f - half, 128f - half, Ground + Pitch / 2f + clearance);
        }

        /// <summary>SPIKE84_PHYS=2 builds the non-physical set as kinematic prims (what a rez leaves for the first minute, until the scene makes them static) instead of static ones.</summary>
        public static readonly bool Kinematic = Results.Env("SPIKE84_PHYS", "0") == "2";

        public static JoltScene.AddPrimShapeFlags Flags(bool physical) => physical ? JoltScene.AddPrimShapeFlags.Physical : Kinematic ? JoltScene.AddPrimShapeFlags.None : JoltScene.AddPrimShapeFlags.FromSceneStartup;

        /// <summary>The rez of a stored object: one <c>BulkCreateObjectCmd</c> for the root and its N-1 children (children's positions are offsets from the root).</summary>
        public JoltPrim RezSet(PartKind kind, int n, bool physical, float clearance, JoltScene.AddPrimShapeFlags? flagsOverride = null)
        {
            return RezSetAll(kind, n, physical, clearance, flagsOverride)[0];
        }

        /// <summary>The same, giving every part's prim, the root first.</summary>
        public JoltPrim[] RezSetAll(PartKind kind, int n, bool physical, float clearance, JoltScene.AddPrimShapeFlags? flagsOverride = null)
        {
            List<BulkShapeData> shapes = new List<BulkShapeData>(n);
            Vector3 rootAt = RootAt(n, clearance);
            for (int i = 0; i < n; i++)
            {
                PrimitiveBaseShape pbs = Shape(kind, i);
                shapes.Add(new BulkShapeData
                {
                    Pbs = pbs,
                    Position = i == 0 ? rootAt : Cell(i, n),
                    Rotation = Quaternion.Identity,
                    Size = pbs.Scale,
                    Material = Material.WOOD,
                    PartName = "part",
                });
            }

            Scene.BulkAddPrimShapes(shapes, flagsOverride ?? Flags(physical));
            JoltPrim[] prims = new JoltPrim[n];
            for (int i = 0; i < n; i++) prims[i] = shapes[i].OutActor;
            return prims;
        }

        /// <summary>
        /// The prims of a set as the viewer's link starts from them: N separate prims in their cells, not yet linked. Returns root first.
        /// </summary>
        public JoltPrim[] SeparatePrims(PartKind kind, int n, bool physical, float clearance)
        {
            JoltPrim[] prims = new JoltPrim[n];
            Vector3 rootAt = RootAt(n, clearance);
            for (int i = 0; i < n; i++)
                prims[i] = AddPrim(kind, rootAt + Cell(i, n), Flags(physical), i);
            return prims;
        }

        /// <summary>Waits until the commands queued so far for these prims, including any delayed behind meshing (a link, a change of physicality), have run.</summary>
        public void WaitFor(params JoltPrim[] prims)
        {
            foreach (JoltPrim prim in prims)
            {
                using ManualResetEventSlim done = new ManualResetEventSlim();
                Scene.QueueCommand(new Commands.GenericSyncCmd(prim, scene => done.Set()));
                if (!done.Wait(600000)) throw new TimeoutException("the commands for a prim did not finish");
            }
        }

        /// <summary>Waits until the root has this many children recorded (attached or not).</summary>
        public void WaitForChildren(JoltPrim root, int children, int timeoutMs = 3600000)
        {
            Stopwatch clock = Stopwatch.StartNew();
            int sleep = 1;
            while (true)
            {
                int have = 0;
                RunSync(scene => have = root.ChildShapes.Count);
                if (have >= children) return;
                if (clock.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("only " + have + " of " + children + " children linked");
                Thread.Sleep(sleep);
                if (sleep < 50) sleep *= 2;
            }
        }

        public static double Median(IList<double> values)
        {
            double[] sorted = new double[values.Count];
            values.CopyTo(sorted, 0);
            Array.Sort(sorted);
            return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2;
        }

        public static double Worst(IList<double> values)
        {
            double worst = double.MinValue;
            foreach (double v in values) worst = Math.Max(worst, v);
            return worst;
        }

        public static double Percentile(IList<double> values, double p)
        {
            double[] sorted = new double[values.Count];
            values.CopyTo(sorted, 0);
            Array.Sort(sorted);
            return sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
        }
    }

    /// <summary>Where a run writes its result lines: appended and flushed, so a run killed by a native crash leaves everything up to the crash.</summary>
    internal static class Results
    {
        private static readonly object s_lock = new object();

        public static string Path => Environment.GetEnvironmentVariable("SPIKE84_OUT") ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "spike84.txt");

        public static void Write(string line)
        {
            lock (s_lock)
            {
                File.AppendAllText(Path, line + Environment.NewLine);
            }

            NUnit.Framework.TestContext.Out.WriteLine(line);
        }

        public static string Env(string name, string fallback) => Environment.GetEnvironmentVariable(name) ?? fallback;

        public static int EnvInt(string name, int fallback) => int.TryParse(Environment.GetEnvironmentVariable(name), out int v) ? v : fallback;

        public static string F(double v) => v.ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
    }
}

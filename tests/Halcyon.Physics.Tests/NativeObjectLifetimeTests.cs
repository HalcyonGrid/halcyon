using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading;
using JoltPhysicsSharp;
using NUnit.Framework;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The objects of the binding own native memory, which their finalisers free, and the binding keeps none of them alive over the native call it passes their handles to. What the engine makes it
    /// disposes itself, after the last call that uses it (see <see cref="JoltWorld"/>): nothing is left to a collection that may come in the middle of a call.
    /// </summary>
    /// <remarks>
    /// Two kinds of test. The ones that count what is left behind need no luck and no optimised build. The ones that run a job in a process of their own (<see cref="NativeObjectLifetimeJobs"/>), with a
    /// thread that collects garbage all the time, end that process where an object is freed too early; an unoptimised build keeps every local variable to the end of its method and hides most of that.
    /// </remarks>
    [TestFixture]
    public class NativeObjectLifetimeTests
    {
        private const int RegionSize = 256;

        [OneTimeSetUp]
        public void RegisterAssets()
        {
            ProviderRegistry.Instance.RegisterInterface<AssetStore>(Halcyon.Testing.SceneHelper.CreateLocalAssetStore());
        }

        /// <summary>
        /// The live objects of the binding that own native memory, by type: those it registers (it keeps a weak reference to each by its handle) that have not been disposed. One that has been left to
        /// the garbage collector counts until it is collected.
        /// </summary>
        private static Dictionary<string, int> Owned()
        {
            Type registry = typeof(NativeObject).Assembly.GetType("JoltPhysicsSharp.HandleDictionary", true);
            FieldInfo field = registry.GetField("s_instances", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "the binding keeps its objects somewhere else: read its HandleDictionary again");

            Dictionary<string, int> owned = new Dictionary<string, int>();
            foreach (WeakReference reference in ((IDictionary)field.GetValue(null)).Values)
            {
                if (reference.Target is NativeObject item && item.OwnsHandle && !item.IsDisposed)
                    owned[item.GetType().Name] = owned.GetValueOrDefault(item.GetType().Name) + 1;
            }

            return owned;
        }

        /// <summary>What there is more of now than there was, as "2 CapsuleShape, 1 BodyCreationSettings"; empty when nothing was left behind.</summary>
        private static string LeftSince(Dictionary<string, int> before)
        {
            return string.Join(", ", Owned().Select(now => (now.Key, More: now.Value - before.GetValueOrDefault(now.Key))).Where(now => now.More > 0).OrderBy(now => now.Key)
                .Select(now => now.More + " " + now.Key));
        }

        /// <summary>Runs with no collection in between, so that what is left behind is still there to be counted.</summary>
        private static string LeftBy(Action action)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Assert.That(GC.TryStartNoGCRegion(64 * 1024 * 1024), Is.True);
            try
            {
                Dictionary<string, int> before = Owned();
                action();
                return LeftSince(before);
            }
            finally
            {
                if (System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
            }
        }

        [Test, NonParallelizable]
        public void SettingTheTerrainLeavesNoNativeObjectToTheGarbageCollector()
        {
            using JoltWorld world = new JoltWorld(Halcyon.Testing.SceneHelper.SmallJoltLimits());
            float[] heights = new float[RegionSize * RegionSize];

            Assert.That(LeftBy(() => { for (int i = 0; i < 3; i++) world.SetTerrain(heights, RegionSize); }), Is.Empty);
        }

        [Test, NonParallelizable]
        public void AnUprightCapsuleIsOneObjectAndItsCallersToDispose()
        {
            Assert.That(LeftBy(() => JoltWorld.CreateUprightCapsule(0.5f, 0.2f).Dispose()), Is.Empty);
        }

        [Test, NonParallelizable]
        public void AnAvatarThatHasComeClimbedAndGoneLeavesNoNativeObjectToTheGarbageCollector()
        {
            using NativeObjectLifetimeJobs.Region region = new NativeObjectLifetimeJobs.Region();
            region.AddLedge();
            region.AvatarComesClimbsAndGoes();   // whatever the first avatar sets up for the scene is set up

            Assert.That(LeftBy(region.AvatarComesClimbsAndGoes), Is.Empty);
        }

        [Test, NonParallelizable]
        public void PrimsThatHaveComeAndGoneLeaveOnlyTheirShapes()
        {
            using NativeObjectLifetimeJobs.Region region = new NativeObjectLifetimeJobs.Region();
            region.PrimComesAndGoes();

            // Their bodies, their compounds and all the settings are gone. A prim's own shape is not the body's to end: hulls and a mesh stay in the cache of shapes, and a box, which is not cached, is
            // held by the prims that have it and by nothing else, so it goes with them.
            Assert.That(LeftBy(region.PrimComesAndGoes), Is.EqualTo("1 BoxShape, 1 MeshShape, 1 StaticCompoundShape"));
        }

        /// <summary>Each job in a process of its own while a thread collects garbage all the time: the process ends in the middle of a job where a native object is freed while a call uses it.</summary>
        [TestCase("terrain")]
        [TestCase("capsule")]
        [TestCase("avatar")]
        [TestCase("prim")]
        public void AGarbageCollectionDuringTheWorkDoesNotEndTheProcess(string job)
        {
            Run(job, "collect");
        }

        /// <summary>The memory of a process that does a job again and again, as the operating system counts it, stops growing: what the job makes natively is freed.</summary>
        [TestCase("terrain")]
        [TestCase("avatar", Explicit = true, Reason = "takes half a minute")]
        [TestCase("prim", Explicit = true, Reason = "takes a minute")]
        public void RepeatedWorkDoesNotGrowTheNativeMemory(string job)
        {
            Run(job, "memory");
        }

        private static void Run(string job, string mode)
        {
            ProcessStartInfo start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(typeof(NativeObjectLifetimeJobs).Assembly.Location);
            start.ArgumentList.Add(job);
            start.ArgumentList.Add(mode);
            using Process process = Process.Start(start);
            System.Threading.Tasks.Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
            bool ended = process.WaitForExit(120000);
            if (!ended) process.Kill(true);

            TestContext.Out.WriteLine(output.Result);
            Assert.That(ended, Is.True, "the process did not end: " + output.Result + error.Result);
            Assert.That(process.ExitCode, Is.Zero, "the process ended in the middle: " + output.Result + error.Result);
            Assert.That(output.Result, Does.Contain("done"));
        }
    }

    /// <summary>
    /// The jobs of <see cref="NativeObjectLifetimeTests"/>, run by starting this assembly as a program: <c>terrain|capsule|avatar|prim collect|memory</c>. Prints "done" and exits 0.
    /// </summary>
    internal static class NativeObjectLifetimeJobs
    {
        private const int RegionSize = 256;
        private const float Ground = 20f;

        internal static int Main(string[] args)
        {
            if (args.Length != 2)
            {
                Console.Error.WriteLine("terrain|capsule|avatar|prim collect|memory");
                return 2;
            }

            ProviderRegistry.Instance.RegisterInterface<AssetStore>(Halcyon.Testing.SceneHelper.CreateLocalAssetStore());
            return args[1] == "collect" ? WhileCollecting(args[0]) : MeasureMemory(args[0]);
        }

        private static int WhileCollecting(string job)
        {
            using Region region = new Region();
            Action work = region.Job(job);
            bool stop = false;
            Thread collector = new Thread(() =>
            {
                while (!Volatile.Read(ref stop))
                {
                    GC.Collect(0);
                    GC.WaitForPendingFinalizers();
                }
            });
            collector.Start();

            Stopwatch clock = Stopwatch.StartNew();
            int times = 0;
            while (clock.Elapsed.TotalSeconds < 2)
            {
                work();
                times++;
            }

            Volatile.Write(ref stop, true);
            collector.Join();
            Console.WriteLine(job + " " + times + " times: done");
            return 0;
        }

        private static int MeasureMemory(string job)
        {
            using Region region = new Region();
            Action work = region.Job(job);
            int times = job == "terrain" ? 150 : 1500;

            long[] megabytes = new long[6];
            for (int round = 0; round < megabytes.Length; round++)
            {
                for (int i = 0; i < times; i++) work();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                using Process self = Process.GetCurrentProcess();
                megabytes[round] = self.PrivateMemorySize64 / (1024 * 1024);
            }

            Console.WriteLine(job + ": private memory after each " + times + ": " + string.Join(", ", megabytes) + " MB");
            // A leak grows every round alike. The allocators grow too, by a step in one round or another and not again, so the middle one of the growths is what tells.
            long[] growths = new long[megabytes.Length - 1];
            for (int i = 0; i < growths.Length; i++) growths[i] = megabytes[i + 1] - megabytes[i];
            Array.Sort(growths);
            long grown = growths[growths.Length / 2];
            Console.WriteLine(grown <= 2 ? "done" : "grown by " + grown + " MB a round");
            return grown <= 2 ? 0 : 1;
        }

        /// <summary>A physics scene stepped by its caller, and the work the jobs repeat in it.</summary>
        internal sealed class Region : IDisposable
        {
            private readonly JoltScene _scene = new JoltScene();
            private readonly float[] _heights = new float[RegionSize * RegionSize];
            private uint _frame = 1;

            public Region()
            {
                _scene.Initialize(Halcyon.Testing.SceneHelper.SmallJoltLimits(new ConfigSource()), LibreMetaverse.UUID.Random());
                double[,] map = new double[RegionSize, RegionSize];
                for (int i = 0; i < _heights.Length; i++)
                {
                    _heights[i] = Ground;
                    map[i % RegionSize, i / RegionSize] = Ground;
                }

                _scene.SetStartupTerrain(_heights, 1);
                _scene.TerrainChannel = new Halcyon.Region.Framework.Scenes.TerrainChannel(map);
                _scene.RegionSettings = new RegionSettings { WaterHeight = Ground - 10.0 };
            }

            public Action Job(string name)
            {
                switch (name)
                {
                    case "terrain": return () => RunSync(scene => scene.World.SetTerrain(_heights, RegionSize));
                    case "capsule": return () => RunSync(MeasureWithACapsule);
                    case "avatar":
                        AddLedge();
                        return AvatarComesClimbsAndGoes;
                    case "prim": return PrimComesAndGoes;
                    default: throw new ArgumentException(name);
                }
            }

            private static void MeasureWithACapsule(JoltScene scene)
            {
                List<CollideShapeResult> hits = new List<CollideShapeResult>();
                for (int i = 0; i < 100; i++)
                {
                    using Shape capsule = JoltWorld.CreateUprightCapsule(0.5f, 0.2f);
                    scene.World.Overlap(capsule, new Vector3(100f, 100f, Ground), Quaternion.Identity, hits);
                }
            }

            public void AddLedge()
            {
                AddBox(new LibreMetaverse.Vector3(101.25f, 128f, Ground + 0.4f), new LibreMetaverse.Vector3(2f, 2f, 0.8f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            }

            /// <summary>An avatar rezzes in front of the ledge, looks for a climb, changes its size, teleports and leaves.</summary>
            public void AvatarComesClimbsAndGoes()
            {
                JoltCharacter avatar = _scene.AddAvatar("Test Avatar", new LibreMetaverse.Vector3(100f, 128f, Ground + 1f), LibreMetaverse.Quaternion.Identity,
                    new LibreMetaverse.Vector3(0f, 0f, 1.9f), false, LibreMetaverse.Vector3.Zero, 70f, 1f);
                Step(4);
                RunSync(scene => avatar.ProbeClimb(LibreMetaverse.Vector3.UnitX));
                avatar.Size = new LibreMetaverse.Vector3(0f, 0f, 1.7f);
                Step(1);
                RunSync(scene => avatar.ProbeClimb(LibreMetaverse.Vector3.UnitX));
                avatar.Position = new LibreMetaverse.Vector3(110f, 128f, Ground + 0.5f);
                Step(1);
                _scene.RemoveAvatar(avatar);
                Step(1);
            }

            /// <summary>A box, a hollow box (a set of hulls) and a mesh rez and go.</summary>
            public void PrimComesAndGoes()
            {
                _hollow = (ushort)(5000 + (_hollow + 7) % 40000);   // a shape the cache of shapes does not have
                JoltPrim box = AddBox(new LibreMetaverse.Vector3(60f, 60f, Ground + 1f), new LibreMetaverse.Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.Physical);
                JoltPrim hulls = AddBox(new LibreMetaverse.Vector3(70f, 60f, Ground + 1f), new LibreMetaverse.Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.Physical, _hollow);
                JoltPrim mesh = AddBox(new LibreMetaverse.Vector3(80f, 60f, Ground + 1f), new LibreMetaverse.Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.None, _hollow);
                Step(2);
                _scene.RemovePrim(box);
                _scene.RemovePrim(hulls);
                _scene.RemovePrim(mesh);
                Step(1);
            }

            private ushort _hollow;

            private JoltPrim AddBox(LibreMetaverse.Vector3 position, LibreMetaverse.Vector3 size, JoltScene.AddPrimShapeFlags flags, ushort hollow = 0)
            {
                PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
                pbs.Scale = size;
                pbs.ProfileHollow = hollow;
                return _scene.AddPrimShape("box", flags, new BulkShapeData
                {
                    Pbs = pbs, Position = position, Rotation = LibreMetaverse.Quaternion.Identity, Size = size, Material = Material.WOOD,
                });
            }

            private void Step(int frames)
            {
                RunSync(scene =>
                {
                    for (int i = 0; i < frames; i++)
                        scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, _frame++, false);
                });
            }

            private void RunSync(Action<JoltScene> action)
            {
                using ManualResetEventSlim done = new ManualResetEventSlim();
                Exception failure = null;
                _scene.QueueCommand(new Commands.GenericSyncCmd(scene =>
                {
                    try { action(scene); }
                    catch (Exception e) { failure = e; }
                    finally { done.Set(); }
                }));
                if (!done.Wait(30000)) throw new TimeoutException("the simulation thread did not run the command");
                if (failure != null) throw new InvalidOperationException("on the simulation thread", failure);
            }

            public void Dispose()
            {
                _scene.Dispose();
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using JoltPhysicsSharp;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// What a world owns and gives back: its own temporary allocator and job system, made with it and disposed with it, so that the regions of one process
    /// each step on their own and a region taken offline leaves nothing behind.
    /// </summary>
    [TestFixture]
    public class JoltWorldLifetimeTests
    {
        private const int RegionSize = 256;
        private const float Dt = 1f / 60f;

        private static JoltWorld CreateWorld()
        {
            JoltWorld world = new JoltWorld(Halcyon.Testing.SceneHelper.SmallJoltLimits());
            float[] heights = new float[RegionSize * RegionSize];
            Array.Fill(heights, 20f);
            world.SetTerrain(heights, RegionSize);
            return world;
        }

        /// <summary>
        /// A pile of 60 boxes dropped onto the terrain and a walking character, stepped 240 times; the boxes' final positions and the character's. The character's moves are
        /// <see cref="CharacterVirtual.ExtendedUpdate"/> on the world's allocator, one in every step after the world's own.
        /// </summary>
        private static float[] Run(JoltWorld world, int seed)
        {
            Random random = new Random(seed);
            List<BodyID> boxes = new List<BodyID>();
            for (int i = 0; i < 60; i++)
            {
                Vector3 at = new Vector3(100f + (float)random.NextDouble() * 2f, 100f + (float)random.NextDouble() * 2f, 21f + 0.7f * i);
                using BoxShape box = new BoxShape(new Vector3(0.25f));
                using BodyCreationSettings settings = new BodyCreationSettings(box, at, Quaternion.Identity, MotionType.Dynamic, JoltWorld.MovingLayer);
                boxes.Add(world.Bodies.CreateAndAddBody(settings, Activation.Activate));
            }

            using Shape capsule = JoltWorld.CreateUprightCapsule(0.5f, 0.2f);
            CharacterVirtualSettings character = new CharacterVirtualSettings
            {
                Up = Vector3.UnitZ,
                Shape = capsule,
                MaxSlopeAngle = 1.1f,
                CharacterPadding = 0.02f,
            };
            using CharacterVirtual walker = new CharacterVirtual(character, new Vector3(120f, 120f, 21.5f), Quaternion.Identity, 0, world.System);

            for (int i = 0; i < 240; i++)
            {
                world.Step(Dt);
                walker.LinearVelocity = new Vector3(3f, 1f, 0f) + (walker.GroundState == GroundState.OnGround ? Vector3.Zero : new Vector3(0f, 0f, -9.8f));
                walker.ExtendedUpdate(Dt, new ExtendedUpdateSettings(), JoltWorld.MovingLayer, world.System, world.TempAllocator);
            }

            List<float> result = new List<float>();
            foreach (BodyID box in boxes)
            {
                Vector3 p = world.Bodies.GetPosition(box);
                result.Add(p.X); result.Add(p.Y); result.Add(p.Z);
            }

            result.Add(walker.Position.X); result.Add(walker.Position.Y); result.Add(walker.Position.Z);
            return result.ToArray();
        }

        /// <summary>
        /// Several regions in one process step at the same time, each from its own thread: every world gets exactly what it would have got alone. A temporary allocator is a stack, so one
        /// shared by worlds stepping together (the binding's own, before JoltPhysicsSharp 2.24, was one for the process) would be freed out of order and corrupt a step.
        /// </summary>
        [Test]
        public void WorldsSteppingAtTheSameTimeEachGetTheResultTheyWouldGetAlone()
        {
            const int worlds = 8;
            float[][] alone = new float[worlds][];
            for (int i = 0; i < worlds; i++)
            {
                using JoltWorld world = CreateWorld();
                alone[i] = Run(world, i);
            }

            for (int round = 0; round < 3; round++)
            {
                JoltWorld[] together = Enumerable.Range(0, worlds).Select(i => CreateWorld()).ToArray();
                float[][] results = new float[worlds][];
                Exception[] failures = new Exception[worlds];
                using Barrier start = new Barrier(worlds);
                Thread[] threads = Enumerable.Range(0, worlds).Select(i => new Thread(() =>
                {
                    try
                    {
                        start.SignalAndWait();
                        results[i] = Run(together[i], i);
                    }
                    catch (Exception e)
                    {
                        failures[i] = e;
                    }
                })).ToArray();
                foreach (Thread t in threads) t.Start();
                foreach (Thread t in threads) Assert.That(t.Join(120000), Is.True, "a world's thread did not finish");

                for (int i = 0; i < worlds; i++)
                {
                    Assert.That(failures[i], Is.Null, "world " + i + ": " + failures[i]);
                    Assert.That(results[i], Is.EqualTo(alone[i]), "world " + i + " stepped with others differs from the same world alone, round " + round);
                    together[i].Dispose();
                }
            }
        }

        /// <summary>The result of a world does not depend on how many threads its job system has (Jolt's simulation is deterministic): the thread count is a cost, never a value.</summary>
        [Test]
        public void TheResultDoesNotDependOnTheNumberOfJobThreads()
        {
            float[] reference;
            using (JoltWorld world = CreateWorld())
                reference = Run(world, 7);

            // The same world stepped on a pool of a different size, which the world does not offer: made here with the same calls.
            foreach (int threads in new[] { 1, 3, 8, 31 })
            {
                using JoltWorld world = CreateWorld();
                using JobSystemThreadPool jobs = new JobSystemThreadPool(new JobSystemThreadPoolConfig { numThreads = threads });
                Assert.That(RunWith(world, jobs, 7), Is.EqualTo(reference), threads + " job threads");
            }
        }

        private static float[] RunWith(JoltWorld world, JobSystemThreadPool jobs, int seed)
        {
            Random random = new Random(seed);
            List<BodyID> boxes = new List<BodyID>();
            for (int i = 0; i < 60; i++)
            {
                Vector3 at = new Vector3(100f + (float)random.NextDouble() * 2f, 100f + (float)random.NextDouble() * 2f, 21f + 0.7f * i);
                using BoxShape box = new BoxShape(new Vector3(0.25f));
                using BodyCreationSettings settings = new BodyCreationSettings(box, at, Quaternion.Identity, MotionType.Dynamic, JoltWorld.MovingLayer);
                boxes.Add(world.Bodies.CreateAndAddBody(settings, Activation.Activate));
            }

            using Shape capsule = JoltWorld.CreateUprightCapsule(0.5f, 0.2f);
            CharacterVirtualSettings character = new CharacterVirtualSettings
            {
                Up = Vector3.UnitZ,
                Shape = capsule,
                MaxSlopeAngle = 1.1f,
                CharacterPadding = 0.02f,
            };
            using CharacterVirtual walker = new CharacterVirtual(character, new Vector3(120f, 120f, 21.5f), Quaternion.Identity, 0, world.System);

            for (int i = 0; i < 240; i++)
            {
                world.System.Update(Dt, 1, world.TempAllocator, jobs);
                walker.LinearVelocity = new Vector3(3f, 1f, 0f) + (walker.GroundState == GroundState.OnGround ? Vector3.Zero : new Vector3(0f, 0f, -9.8f));
                walker.ExtendedUpdate(Dt, new ExtendedUpdateSettings(), JoltWorld.MovingLayer, world.System, world.TempAllocator);
            }

            List<float> result = new List<float>();
            foreach (BodyID box in boxes)
            {
                Vector3 p = world.Bodies.GetPosition(box);
                result.Add(p.X); result.Add(p.Y); result.Add(p.Z);
            }

            result.Add(walker.Position.X); result.Add(walker.Position.Y); result.Add(walker.Position.Z);
            return result.ToArray();
        }

        /// <summary>
        /// A region taken offline and brought online again in a running process leaves no threads behind: in JoltPhysicsSharp 2.23 a disposed job system kept its workers (31 a time on a 32-core host), so
        /// the world used one for the process and never disposed it.
        /// </summary>
        [Test]
        public void ADisposedWorldTakesItsJobThreadsWithIt()
        {
            using (JoltWorld warm = CreateWorld()) warm.Step(Dt);   // anything the first world starts for the process is started

            int before = Process.GetCurrentProcess().Threads.Count;
            for (int i = 0; i < 10; i++)
            {
                using JoltWorld world = CreateWorld();
                world.Step(Dt);
                Assert.That(Process.GetCurrentProcess().Threads.Count, Is.GreaterThanOrEqualTo(before + JoltWorld.JobThreads), "the world's workers are running");
            }

            int after = Process.GetCurrentProcess().Threads.Count;
            for (int i = 0; i < 50 && after > before + 2; i++)
            {
                Thread.Sleep(100);
                after = Process.GetCurrentProcess().Threads.Count;
            }

            TestContext.Out.WriteLine("threads before " + before + ", after ten worlds " + after + " (each world has " + JoltWorld.JobThreads + " job threads)");
            Assert.That(after, Is.LessThanOrEqualTo(before + 2), "ten disposed worlds left " + (after - before) + " threads behind");
        }

        /// <summary>A wall-clock measurement, run by hand on a quiet machine: the cost of a step of a world of 200, 1000 and 4000 active boxes with 1, 2, 3, 4, 8 and 31 job threads.</summary>
        [Test, Explicit("a wall-clock measurement: prints the cost of a step against the number of job threads")]
        public void TheCostOfAStepAgainstTheJobThreads()
        {
            foreach (int boxes in new[] { 200, 1000, 4000 })
            {
                foreach (int threads in new[] { 1, 2, 3, 4, 8, 31 })
                {
                    using JoltWorld world = CreateWorld();
                    using JobSystemThreadPool jobs = new JobSystemThreadPool(new JobSystemThreadPoolConfig { numThreads = threads });
                    Random random = new Random(1);
                    for (int i = 0; i < boxes; i++)
                    {
                        Vector3 at = new Vector3(60f + 8f * (i % 20) + (float)random.NextDouble(), 60f + 8f * ((i / 20) % 20) + (float)random.NextDouble(), 20.3f + 0.55f * (i / 400) + 1f * (i % 3));
                        using BoxShape box = new BoxShape(new Vector3(0.25f));
                        using BodyCreationSettings settings = new BodyCreationSettings(box, at, Quaternion.Identity, MotionType.Dynamic, JoltWorld.MovingLayer);
                        world.Bodies.CreateAndAddBody(settings, Activation.Activate);
                    }

                    for (int i = 0; i < 60; i++) world.System.Update(Dt, 1, world.TempAllocator, jobs);   // settle the first moments
                    List<double> costs = new List<double>();
                    for (int i = 0; i < 90; i++)
                    {
                        long t = Stopwatch.GetTimestamp();
                        world.System.Update(Dt, 1, world.TempAllocator, jobs);
                        costs.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                    }

                    costs.Sort();
                    TestContext.Out.WriteLine(boxes + " boxes, " + threads + " job threads: median " + costs[costs.Count / 2].ToString("F2") + " ms, 90th percentile " + costs[costs.Count * 9 / 10].ToString("F2") + " ms");
                }
            }
        }

        /// <summary>
        /// A wall-clock measurement, run by hand on a quiet machine, for the open question of ADR physics/0010 (how many job threads a world should have when a process hosts many busy regions): 13 worlds
        /// of 200 bodies that never sleep (so each step has work), each stepped by a thread of its own, all in the same frame (a barrier before every step), with 8, 2 and 1 job threads a world; prints the
        /// median and 90th percentile of a step, per world and over all of them, with the number of cores. Nothing is asserted and nothing is decided from it here.
        /// </summary>
        [Test, Explicit("a wall-clock measurement: prints the cost of a step of many worlds stepping at the same moment against the number of job threads each")]
        public void TheCostOfAStepWhenManyWorldsStepAtTheSameTime()
        {
            const int worlds = 13;
            const int bodies = 200;
            const int settleSteps = 60;
            const int measuredSteps = 120;
            TestContext.Out.WriteLine(worlds + " worlds of " + bodies + " bodies that never sleep, " + Environment.ProcessorCount + " cores");

            foreach (int threads in new[] { 8, 2, 1 })
            {
                double[][] costs = new double[worlds][];
                using Barrier frame = new Barrier(worlds);
                Thread[] steppers = new Thread[worlds];
                for (int w = 0; w < worlds; w++)
                {
                    int index = w;
                    steppers[w] = new Thread(() =>
                    {
                        using JoltWorld world = CreateWorld();
                        using JobSystemThreadPool jobs = new JobSystemThreadPool(new JobSystemThreadPoolConfig { numThreads = threads });
                        Random random = new Random(index);
                        for (int i = 0; i < bodies; i++)
                        {
                            Vector3 at = new Vector3(60f + 8f * (i % 10) + (float)random.NextDouble(), 60f + 8f * (i / 10) + (float)random.NextDouble(), 20.3f + 1.1f * (i % 3));
                            using BoxShape box = new BoxShape(new Vector3(0.25f));
                            using BodyCreationSettings settings = new BodyCreationSettings(box, at, Quaternion.Identity, MotionType.Dynamic, JoltWorld.MovingLayer) { AllowSleeping = false };
                            world.Bodies.CreateAndAddBody(settings, Activation.Activate);
                        }

                        double[] mine = new double[measuredSteps];
                        for (int i = 0; i < settleSteps + measuredSteps; i++)
                        {
                            frame.SignalAndWait();
                            long t = Stopwatch.GetTimestamp();
                            world.System.Update(Dt, 1, world.TempAllocator, jobs);
                            if (i >= settleSteps) mine[i - settleSteps] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                        }

                        costs[index] = mine;
                    });
                    steppers[w].Start();
                }

                foreach (Thread stepper in steppers) stepper.Join();

                double[] medians = costs.Select(c => c.OrderBy(x => x).ElementAt(c.Length / 2)).OrderBy(x => x).ToArray();
                double[] all = costs.SelectMany(c => c).OrderBy(x => x).ToArray();
                TestContext.Out.WriteLine(threads + " job threads a world (" + worlds * threads + " in all): a world's median step " + medians[worlds / 2].ToString("F2") + " ms (slowest world's median " + medians[worlds - 1].ToString("F2")
                    + " ms), 90th percentile of all steps " + all[all.Length * 9 / 10].ToString("F2") + " ms, worst " + all[all.Length - 1].ToString("F2") + " ms");
            }
        }
    }
}

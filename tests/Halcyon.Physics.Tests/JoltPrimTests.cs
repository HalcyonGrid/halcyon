/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Threading;
using LibreMetaverse;
using Halcyon.Configuration;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Prims through the abstract API the simulator uses (brief 01, phase 4). The scene's own
    /// threads run, but it is not set simulating: each test steps it on the simulation thread
    /// with <see cref="Step"/>, so the results do not depend on the machine's speed.
    /// </summary>
    [TestFixture]
    public partial class JoltPrimTests
    {
        private const int RegionSize = 256;
        private const float Ground = 20f;

        private JoltScene m_scene;
        private uint m_frame = 1;

        /// <summary>
        /// The avatars' and vehicles' clock, in milliseconds: simulated time, advanced by
        /// <see cref="Step"/>, so that their movement does not depend on the machine's speed either.
        /// </summary>
        private long m_clock = 1000000;

        [OneTimeSetUp]
        public void RegisterAssets()
        {
            ProviderRegistry.Instance.RegisterInterface<AssetStore>(Halcyon.Testing.SceneHelper.CreateLocalAssetStore());
        }

        private void CreateScene(IConfigSource config)
        {
            m_scene = new JoltScene();
            m_scene.Initialize(Halcyon.Testing.SceneHelper.SmallJoltLimits(config), UUID.Random());
            m_scene.CharacterClock = () => (ulong)Interlocked.Read(ref m_clock);
            m_scene.WallClock = () => new DateTime(2026, 1, 1).AddMilliseconds(Interlocked.Read(ref m_clock));

            float[] heights = new float[RegionSize * RegionSize];
            Array.Fill(heights, Ground);
            m_scene.SetStartupTerrain(heights, 1);

            // The simulator gives the scene its terrain channel; the prims read heights from it.
            double[,] map = new double[RegionSize, RegionSize];
            for (int x = 0; x < RegionSize; x++)
                for (int y = 0; y < RegionSize; y++)
                    map[x, y] = Ground;
            m_scene.TerrainChannel = new Halcyon.Region.Framework.Scenes.TerrainChannel(map);

            // And its region settings (water height, for hovering and the sea). The water stands 10 m under the ground: a body resting on land that is exactly at the water's height is in the sea (it
            // touches the surface), and the tests of land physics are not about that.
            m_scene.RegionSettings = new RegionSettings { WaterHeight = Ground - 10.0 };
        }

        [SetUp]
        public void CreateScene()
        {
            JoltPrim.DepenetrationRandom = new Random(20261130);   // the random kick of a prim stuck in a pile is the same in every run of a test, in any order
            CreateScene(new ConfigSource());
        }

        /// <summary>A scene without gravity, for tests of forces.</summary>
        private void RecreateWeightless()
        {
            m_scene.Dispose();

            ConfigSource config = new ConfigSource();
            config.AddConfig("Jolt").Set("gravity", "0");
            CreateScene(config);
        }

        [TearDown]
        public void DestroyScene()
        {
            m_scene.Dispose();
        }

        /// <summary>Runs code on the simulation thread and waits for it.</summary>
        private void RunSync(Action<JoltScene> action)
        {
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                Exception failure = null;
                m_scene.QueueCommand(new Commands.GenericSyncCmd(scene =>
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

                Assert.That(done.Wait(10000), Is.True, "the simulation thread did not run the command");
                if (failure != null) throw new AssertionException("on the simulation thread: " + failure);
            }
        }

        /// <summary>Simulates the given number of frames at the nominal step.</summary>
        private void Step(int frames)
        {
            RunSync(scene =>
            {
                for (int i = 0; i < frames; i++)
                {
                    Interlocked.Add(ref m_clock, JoltScene.TIMESTEP);
                    scene.Simulate(JoltScene.TIMESTEP_IN_SECONDS, JoltScene.TIMESTEP, m_frame++, false);
                }
            });
        }

        private void Seconds(float seconds)
        {
            Step((int)Math.Ceiling(seconds / JoltScene.TIMESTEP_IN_SECONDS));
        }

        private JoltPrim AddBox(Vector3 position, Vector3 size, JoltScene.AddPrimShapeFlags flags, Material material = null, Quaternion? rotation = null)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.Scale = size;

            BulkShapeData data = new BulkShapeData
            {
                Pbs = pbs,
                Position = position,
                Rotation = rotation ?? Quaternion.Identity,
                Size = size,
                Material = material ?? Material.WOOD,
            };

            // AddPrimShape waits for the simulation thread; fail rather than hang if it never answers.
            System.Threading.Tasks.Task<JoltPrim> add = System.Threading.Tasks.Task.Run(() => m_scene.AddPrimShape("box", flags, data));
            Assert.That(add.Wait(10000), Is.True, "AddPrimShape did not finish");
            JoltPrim actor = add.Result;
            Assert.That(actor, Is.InstanceOf<JoltPrim>());
            return (JoltPrim)actor;
        }

        private JoltPrim AddPhysicalBox(Vector3 position, Vector3 size, Material material = null)
        {
            return AddBox(position, size, JoltScene.AddPrimShapeFlags.Physical, material);
        }

        /// <summary>
        /// Waits until the commands queued for these prims so far, including any delayed behind
        /// meshing (linking, a change of shape or physicality), have run.
        /// </summary>
        private void WaitFor(params JoltPrim[] prims)
        {
            foreach (JoltPrim prim in prims)
            {
                using (ManualResetEventSlim done = new ManualResetEventSlim())
                {
                    m_scene.QueueCommand(new Commands.GenericSyncCmd(prim, scene => done.Set()));
                    Assert.That(done.Wait(10000), Is.True, "the commands for a prim did not finish");
                }
            }
        }

        /// <summary>
        /// Waits for a child to be linked. The link command delays only the child's commands,
        /// and those are dropped once it is a child, so there is nothing to wait on but the result.
        /// </summary>
        private void WaitForLink(JoltPrim root, JoltPrim child)
        {
            for (int i = 0; i < 200; i++)
            {
                bool linked = false;
                RunSync(scene => linked = child.IsChild && root.ChildShapes.ContainsKey(child));
                if (linked) return;

                Thread.Sleep(10);
            }

            Assert.Fail("the child was not linked");
        }

        /// <summary>The position the scene reports, read after the commands queued so far.</summary>
        private Vector3 PositionOf(PhysicsActor actor)
        {
            Vector3 position = Vector3.Zero;
            RunSync(scene => position = actor.Position);
            return position;
        }

        private List<ContactResult> RayDown(float x, float y)
        {
            return m_scene.RayCastWorld(new Vector3(x, y, 100f), new Vector3(0f, 0f, -1f), 200f, 10);
        }

        [TestCase(0.5f)]
        [TestCase(0.01f)]
        public void APhysicalPrimFallsAndRests(float size)
        {
            JoltPrim box = AddPhysicalBox(new Vector3(128f, 128f, Ground + 0.5f), new Vector3(size, size, size));

            Assert.That(box.IsPhysical, Is.True);
            Assert.That(box.Mass, Is.EqualTo(600f * size * size * size).Within(1).Percent, "wood is 600 kg/m^3");

            Seconds(3f);

            Vector3 rest = PositionOf(box);
            Assert.That(rest.X, Is.EqualTo(128f).Within(0.01f));
            Assert.That(rest.Y, Is.EqualTo(128f).Within(0.01f));
            Assert.That(rest.Z, Is.EqualTo(Ground + size / 2).Within(0.003f), "rests on the ground, not in it or through it");
            Assert.That(box.Velocity.Length(), Is.LessThan(0.01f));
        }

        [TestCase(JoltScene.AddPrimShapeFlags.FromSceneStartup, TestName = "ANonPhysicalPrimBlocksOne_Static")]
        [TestCase(JoltScene.AddPrimShapeFlags.None, TestName = "ANonPhysicalPrimBlocksOne_Kinematic")]
        public void ANonPhysicalPrimStaysAndBlocksAPhysicalOne(JoltScene.AddPrimShapeFlags flags)
        {
            // Loaded at start-up, a non-physical prim is static; rezzed later, it is kinematic
            // until KinematicManager makes it static. Both must hold things up.
            JoltPrim table = AddBox(new Vector3(100f, 100f, Ground + 5f), new Vector3(4f, 4f, 0.5f), flags);
            JoltPrim box = AddPhysicalBox(new Vector3(100f, 100f, Ground + 7f), new Vector3(0.5f, 0.5f, 0.5f));

            Assert.That(table.IsPhysical, Is.False);

            Seconds(3f);

            Assert.That(PositionOf(table), Is.EqualTo(new Vector3(100f, 100f, Ground + 5f)));
            Assert.That(PositionOf(box).Z, Is.EqualTo(Ground + 5f + 0.25f + 0.25f).Within(0.005f));
        }

        [Test]
        public void MovingANonPhysicalPrim()
        {
            JoltPrim block = AddBox(new Vector3(60f, 60f, Ground + 2f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

            // Static to kinematic, as PhysX did, then moved.
            block.Position = new Vector3(70f, 60f, Ground + 2f);
            Step(2);

            Assert.That(PositionOf(block), Is.EqualTo(new Vector3(70f, 60f, Ground + 2f)));

            List<ContactResult> hits = RayDown(70f, 60f);
            Assert.That(hits[0].CollisionActor, Is.SameAs(block));
            Assert.That(hits[0].Position.Z, Is.EqualTo(Ground + 2.5f).Within(0.01f));
            Assert.That(RayDown(60f, 60f)[0].CollisionActor, Is.Null, "nothing left where it was");
        }

        [Test]
        public void LinkAndUnlink()
        {
            JoltPrim root = AddBox(new Vector3(50f, 50f, Ground + 3f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim child = AddBox(new Vector3(53f, 50f, Ground + 3f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);

            child.LinkToNewParent(root, new Vector3(3f, 0f, 0f), Quaternion.Identity);
            WaitForLink(root, child);

            Assert.That(child.IsChild, Is.True);
            Assert.That(root.TotalComplexity, Is.EqualTo(2));
            Assert.That(RayDown(53f, 50f)[0].CollisionActor, Is.SameAs(root), "a ray hit on a child reports the root, as PhysX did");
            Assert.That(RayDown(50f, 50f)[0].CollisionActor, Is.SameAs(root));

            // The child moves with its root.
            root.Position = new Vector3(50f, 60f, Ground + 3f);
            Step(2);
            Assert.That(RayDown(53f, 60f)[0].CollisionActor, Is.SameAs(root));
            Assert.That(RayDown(53f, 50f)[0].CollisionActor, Is.Null);

            child.DelinkFromParent(new Vector3(53f, 60f, Ground + 3f), Quaternion.Identity);
            WaitFor(root, child);

            Assert.That(child.IsChild, Is.False);
            Assert.That(root.TotalComplexity, Is.EqualTo(1));
            Assert.That(RayDown(53f, 60f)[0].CollisionActor, Is.SameAs(child));
            Assert.That(RayDown(50f, 60f)[0].CollisionActor, Is.SameAs(root));
        }

        [Test]
        public void ALinksetsMassIsWeightedByEachPartsDensity()
        {
            RecreateWeightless();

            JoltPrim root = AddPhysicalBox(new Vector3(50f, 50f, Ground + 10f), new Vector3(1f, 1f, 1f), Material.WOOD);
            JoltPrim child = AddPhysicalBox(new Vector3(51f, 50f, Ground + 10f), new Vector3(1f, 1f, 1f), Material.STONE);

            child.LinkToNewParent(root, new Vector3(1f, 0f, 0f), Quaternion.Identity);
            WaitForLink(root, child);

            float wood = Material.WOOD.Density, stone = Material.STONE.Density;
            Assert.That(root.Mass, Is.EqualTo(wood + stone).Within(1).Percent);
            Assert.That(root.CenterOfMass.X, Is.EqualTo(stone / (wood + stone)).Within(0.01f), "nearer the stone");
            Assert.That(root.CenterOfMass.Y, Is.EqualTo(0f).Within(0.01f));
            Assert.That(root.CenterOfMass.Z, Is.EqualTo(0f).Within(0.01f));

            // An impulse through the centre of mass moves the linkset without turning it.
            root.AddForce(new Vector3(0f, wood + stone, 0f), ForceType.GlobalLinearImpulse);
            Seconds(1f);

            Assert.That(root.AngularVelocity.Length(), Is.LessThan(0.01f));
        }

        [Test]
        public void AVolumeDetectPrimDoesNotBlock()
        {
            JoltPrim sensor = AddBox(new Vector3(80f, 80f, Ground + 3f), new Vector3(4f, 4f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            sensor.SetVolumeDetect(true);
            WaitFor(sensor);

            JoltPrim box = AddPhysicalBox(new Vector3(80f, 80f, Ground + 5f), new Vector3(0.5f, 0.5f, 0.5f));

            Seconds(3f);

            Assert.That(sensor.IsVolumeDetect, Is.True);
            Assert.That(PositionOf(box).Z, Is.EqualTo(Ground + 0.25f).Within(0.005f), "fell through the volume to the ground");
        }

        [Test]
        public void AnImpulseMovesAPrimTheExpectedDistance()
        {
            RecreateWeightless();

            JoltPrim box = AddPhysicalBox(new Vector3(30f, 30f, Ground + 10f), new Vector3(1f, 1f, 1f));
            float mass = box.Mass;

            // 2 m/s along X.
            box.AddForce(new Vector3(2f * mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(2f);

            Vector3 moved = PositionOf(box) - new Vector3(30f, 30f, Ground + 10f);

            // Only the air slows it (Jolt's damping is off under the air model): the drag of its face to the flow, 1/2 rho Cp A v^2 / m = k v^2, so v(t) = v0 / (1 + k v0 t) and the distance ln(1 + k v0 t) / k.
            double k = 0.5 * Atmosphere.AirDensity(10f) * JoltPrim.AIR_CP * 1.0 / mass;
            double speed = 2.0 / (1.0 + k * 2.0 * 2.0);
            double distance = Math.Log(1.0 + k * 2.0 * 2.0) / k;
            Assert.That(moved.X, Is.EqualTo(distance).Within(0.5).Percent);
            Assert.That(Math.Abs(moved.Y), Is.LessThan(0.001f));
            Assert.That(Math.Abs(moved.Z), Is.LessThan(0.001f));
            Assert.That(box.Velocity.X, Is.EqualTo(speed).Within(0.5).Percent);
        }

        [Test]
        public void LockedAxesHold()
        {
            RecreateWeightless();

            JoltPrim box = AddPhysicalBox(new Vector3(40f, 40f, Ground + 10f), new Vector3(1f, 1f, 1f));
            box.LockAngularMotion(new Vector3(1f, 0f, 1f));

            box.SetAngularVelocity(new Vector3(1f, 1f, 1f), false);
            Seconds(1f);

            // The lock holds from the first step (see JoltPrimTests.AxisLock); only Y turns.
            Quaternion first = Quaternion.Identity;
            RunSync(scene => first = box.Rotation);
            Seconds(1f);

            Vector3 spin = Vector3.Zero;
            Quaternion second = Quaternion.Identity;
            RunSync(scene =>
            {
                second = box.Rotation;

                // The axes are the box's own.
                spin = PhysUtil.JoltVectorToOmv(scene.World.Bodies.GetAngularVelocity(box.Body)) * Quaternion.Inverse(second);
            });

            Assert.That(Math.Abs(spin.X), Is.LessThan(1e-3f), "locked");
            Assert.That(Math.Abs(spin.Z), Is.LessThan(1e-3f), "locked");
            Assert.That(spin.Y, Is.GreaterThan(0.9f), "free");

            // In the second, the turn was about Y alone: around the box's Y axis.
            Quaternion turn = Quaternion.Inverse(first) * second;
            Assert.That(Math.Abs(turn.X), Is.LessThan(1e-3f));
            Assert.That(Math.Abs(turn.Z), Is.LessThan(1e-3f));
            Assert.That(Math.Abs(turn.Y), Is.GreaterThan(0.3f));
        }

        [Test]
        public void RemovingAPrim()
        {
            JoltPrim block = AddBox(new Vector3(20f, 20f, Ground + 2f), new Vector3(1f, 1f, 1f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            Assert.That(RayDown(20f, 20f)[0].CollisionActor, Is.SameAs(block));

            m_scene.RemovePrimSync(block);
            Step(1);

            Assert.That(block.Disposed, Is.True);
            Assert.That(RayDown(20f, 20f)[0].CollisionActor, Is.Null);
        }
    }
}

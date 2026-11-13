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
using System.Linq;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Region.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Contacts and collision events through the abstract API (brief 01, phase 5).
    /// </summary>
    public partial class JoltPrimTests
    {
        /// <summary>The collision events an actor sends, and the threads they arrive on.</summary>
        private sealed class CollisionLog
        {
            private readonly List<CollisionEventUpdate> m_events = new List<CollisionEventUpdate>();
            private readonly HashSet<int> m_threads = new HashSet<int>();

            public CollisionLog(PhysicsActor actor)
            {
                actor.OnCollisionUpdate += e =>
                {
                    lock (m_events)
                    {
                        m_events.Add((CollisionEventUpdate)e);
                        m_threads.Add(Environment.CurrentManagedThreadId);
                    }
                };
            }

            public int Count(CollisionEventUpdateType type, uint other = 0)
            {
                lock (m_events)
                {
                    return m_events.Count(e => e.Type == type && (other == 0 || e.OtherColliderLocalId == other));
                }
            }

            public int ContinuingWith(uint other)
            {
                lock (m_events)
                {
                    return m_events.Count(e => e.Type == CollisionEventUpdateType.BulkCollisionsContinue && e.BulkCollisionData.Contains(other));
                }
            }

            public IEnumerable<int> Threads
            {
                get
                {
                    lock (m_events)
                    {
                        return m_threads.ToList();
                    }
                }
            }

            public string Describe()
            {
                lock (m_events)
                {
                    return string.Join(", ", m_events.Select(e => e.Type + "(" + e.OtherColliderLocalId + ")"));
                }
            }
        }

        private int m_nextLocalId = 100;

        /// <summary>
        /// Wood with no bounce. A box dropped onto wood bounces clear of it (by more than Jolt's
        /// 2 cm contact distance) and a bounce is a real end and start of a touch, so tests that
        /// count events use this for everything they drop and what they drop it on.
        /// </summary>
        private static readonly Material Dead = new Material(Material.WOOD.StaticFriction, Material.WOOD.DynamicFriction, 0f, Material.WOOD.Density);

        private JoltPrim AddDeadBox(Vector3 position, Vector3 size, PhysicsScene.AddPrimShapeFlags flags)
        {
            return Named(AddBox(position, size, flags, Dead));
        }

        private JoltPrim Named(JoltPrim prim)
        {
            prim.LocalID = (uint)m_nextLocalId++;
            return prim;
        }

        private void Subscribe(params JoltPrim[] prims)
        {
            foreach (JoltPrim prim in prims)
            {
                prim.SubscribeCollisionEvents(0);
            }

            WaitFor(prims);
        }

        private int SimulationThread()
        {
            int id = 0;
            RunSync(scene => id = Environment.CurrentManagedThreadId);
            return id;
        }

        [Test]
        public void CollisionStartContinueAndEndReachSubscribersOnceEachOnTheSimulationThread()
        {
            // A box lands on a table near its edge, slides off it and lands on the ground.
            JoltPrim table = AddDeadBox(new Vector3(100f, 100f, Ground + 0.5f), new Vector3(4f, 4f, 0.5f), PhysicsScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim box = AddDeadBox(new Vector3(101f, 100f, Ground + 1.01f), new Vector3(0.5f, 0.5f, 0.5f), PhysicsScene.AddPrimShapeFlags.Physical);

            CollisionLog boxLog = new CollisionLog(box);
            CollisionLog tableLog = new CollisionLog(table);
            Subscribe(box, table);

            Seconds(1f);

            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionBegan, table.LocalID), Is.EqualTo(1), boxLog.Describe());
            Assert.That(tableLog.Count(CollisionEventUpdateType.CollisionBegan, box.LocalID), Is.EqualTo(1), tableLog.Describe());
            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionEnded), Is.EqualTo(0), "resting, and asleep, is still touching: " + boxLog.Describe());

            // Sliding: the touch continues and is repeated while the box moves.
            box.AddForce(new Vector3(4f * box.Mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(0.2f);

            Assert.That(boxLog.ContinuingWith(table.LocalID), Is.GreaterThan(0), boxLog.Describe());
            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionEnded), Is.EqualTo(0), boxLog.Describe());

            // Off the edge and onto the ground.
            Seconds(3f);

            Assert.That(PositionOf(box).Z, Is.EqualTo(Ground + 0.25f).Within(0.01f), "on the ground");
            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionBegan, table.LocalID), Is.EqualTo(1), boxLog.Describe());
            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionEnded, table.LocalID), Is.EqualTo(1), boxLog.Describe());
            Assert.That(tableLog.Count(CollisionEventUpdateType.CollisionEnded, box.LocalID), Is.EqualTo(1), tableLog.Describe());
            Assert.That(boxLog.Count(CollisionEventUpdateType.LandCollisionBegan), Is.EqualTo(1), boxLog.Describe());
            Assert.That(boxLog.Count(CollisionEventUpdateType.LandCollisionEnded), Is.EqualTo(0), "asleep on the ground is still on it: " + boxLog.Describe());

            int simulationThread = SimulationThread();
            Assert.That(boxLog.Threads, Is.EqualTo(new[] { simulationThread }));
            Assert.That(tableLog.Threads, Is.EqualTo(new[] { simulationThread }));
        }

        [Test]
        public void AVolumeDetectPrimReportsWhatPassesThroughAndDoesNotBlock()
        {
            JoltPrim volume = Named(AddBox(new Vector3(80f, 80f, Ground + 3f), new Vector3(4f, 4f, 0.5f), PhysicsScene.AddPrimShapeFlags.FromSceneStartup));
            volume.SetVolumeDetect(true);
            WaitFor(volume);

            CollisionLog volumeLog = new CollisionLog(volume);
            Subscribe(volume);

            JoltPrim box = AddDeadBox(new Vector3(80f, 80f, Ground + 5f), new Vector3(0.5f, 0.5f, 0.5f), PhysicsScene.AddPrimShapeFlags.Physical);
            CollisionLog boxLog = new CollisionLog(box);
            Subscribe(box);

            Seconds(3f);

            Assert.That(PositionOf(box).Z, Is.EqualTo(Ground + 0.25f).Within(0.005f), "fell through the volume to the ground");
            Assert.That(volumeLog.Count(CollisionEventUpdateType.CollisionBegan, box.LocalID), Is.EqualTo(1), volumeLog.Describe());
            Assert.That(volumeLog.Count(CollisionEventUpdateType.CollisionEnded, box.LocalID), Is.EqualTo(1), volumeLog.Describe());

            // As under PhysX, only the volume is told of a trigger pair.
            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionBegan), Is.EqualTo(0), boxLog.Describe());
            Assert.That(boxLog.Count(CollisionEventUpdateType.LandCollisionBegan), Is.EqualTo(1), boxLog.Describe());
        }

        [Test]
        public void AVolumeDetectPrimIgnoresNonPhysicalPrimsMovedThroughIt()
        {
            // PhysX never paired two bodies when neither was dynamic; Jolt pairs a sensor with
            // kinematic bodies unless told otherwise.
            JoltPrim volume = Named(AddBox(new Vector3(60f, 60f, Ground + 3f), new Vector3(4f, 4f, 4f), PhysicsScene.AddPrimShapeFlags.FromSceneStartup));
            volume.SetVolumeDetect(true);
            WaitFor(volume);

            CollisionLog volumeLog = new CollisionLog(volume);
            Subscribe(volume);

            JoltPrim block = Named(AddBox(new Vector3(60f, 55f, Ground + 3f), new Vector3(1f, 1f, 1f), PhysicsScene.AddPrimShapeFlags.None));
            for (int i = 1; i <= 20; i++)
            {
                block.Position = new Vector3(60f, 55f + i * 0.5f, Ground + 3f);
                Step(2);
            }

            Assert.That(volumeLog.Count(CollisionEventUpdateType.CollisionBegan), Is.EqualTo(0), volumeLog.Describe());
        }

        [Test]
        public void APhantomPrimPassesThroughPrimsWithoutEventsButLandsOnTheGround()
        {
            JoltPrim table = AddDeadBox(new Vector3(40f, 40f, Ground + 2f), new Vector3(4f, 4f, 0.5f), PhysicsScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim phantom = AddDeadBox(new Vector3(40f, 40f, Ground + 4f), new Vector3(0.5f, 0.5f, 0.5f), PhysicsScene.AddPrimShapeFlags.Physical);
            phantom.SetPhantom(true);
            WaitFor(phantom);

            CollisionLog tableLog = new CollisionLog(table);
            CollisionLog phantomLog = new CollisionLog(phantom);
            Subscribe(table, phantom);

            Seconds(3f);

            Assert.That(PositionOf(phantom).Z, Is.EqualTo(Ground + 0.25f).Within(0.005f), "through the table, onto the ground");
            Assert.That(tableLog.Count(CollisionEventUpdateType.CollisionBegan), Is.EqualTo(0), tableLog.Describe());
            Assert.That(phantomLog.Count(CollisionEventUpdateType.CollisionBegan), Is.EqualTo(0), phantomLog.Describe());
            Assert.That(phantomLog.Count(CollisionEventUpdateType.LandCollisionBegan), Is.EqualTo(1), phantomLog.Describe());
        }

        [Test]
        public void ALinksetReportsItsRootAsTheOtherColliderAndItsChildHearsItsOwnTouches()
        {
            JoltPrim root = AddDeadBox(new Vector3(70f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), PhysicsScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim child = AddDeadBox(new Vector3(74f, 120f, Ground + 2f), new Vector3(1f, 1f, 0.5f), PhysicsScene.AddPrimShapeFlags.FromSceneStartup);
            child.LinkToNewParent(root, new Vector3(4f, 0f, 0f), Quaternion.Identity);
            WaitForLink(root, child);

            CollisionLog childLog = new CollisionLog(child);
            Subscribe(child);

            JoltPrim box = AddDeadBox(new Vector3(74f, 120f, Ground + 2.51f), new Vector3(0.5f, 0.5f, 0.5f), PhysicsScene.AddPrimShapeFlags.Physical);
            CollisionLog boxLog = new CollisionLog(box);
            Subscribe(box);

            Seconds(2f);

            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionBegan, root.LocalID), Is.EqualTo(1), "the root, as PhysX reported: " + boxLog.Describe());
            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionBegan, child.LocalID), Is.EqualTo(0), boxLog.Describe());
            Assert.That(childLog.Count(CollisionEventUpdateType.CollisionBegan, box.LocalID), Is.EqualTo(1), childLog.Describe());
        }

        [Test]
        public void SubscribingWhileTouchingReportsTheTouchOnce()
        {
            JoltPrim table = AddDeadBox(new Vector3(140f, 140f, Ground + 2f), new Vector3(4f, 4f, 0.5f), PhysicsScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim box = AddDeadBox(new Vector3(140f, 140f, Ground + 2.51f), new Vector3(0.5f, 0.5f, 0.5f), PhysicsScene.AddPrimShapeFlags.Physical);
            CollisionLog boxLog = new CollisionLog(box);

            Seconds(2f);
            Subscribe(box);
            Step(1);

            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionBegan, table.LocalID), Is.EqualTo(1), boxLog.Describe());

            // Again, after unsubscribing: one more start, and an end when it is lifted off.
            box.UnSubscribeEvents();
            WaitFor(box);
            Subscribe(box);
            Step(1);

            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionBegan, table.LocalID), Is.EqualTo(2), boxLog.Describe());

            box.AddForce(new Vector3(0f, 0f, 6f * box.Mass), ForceType.GlobalLinearImpulse);
            Seconds(0.3f);

            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionEnded, table.LocalID), Is.EqualTo(1), boxLog.Describe());
        }

        [Test]
        public void RemovingWhatASleepingPrimRestsOnWakesItAndEndsTheTouch()
        {
            JoltPrim table = AddDeadBox(new Vector3(160f, 60f, Ground + 0.5f), new Vector3(4f, 4f, 0.5f), PhysicsScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim box = AddDeadBox(new Vector3(160f, 60f, Ground + 1.01f), new Vector3(0.5f, 0.5f, 0.5f), PhysicsScene.AddPrimShapeFlags.Physical);
            CollisionLog boxLog = new CollisionLog(box);
            Subscribe(box);

            Seconds(3f);
            bool asleep = false;
            RunSync(scene => asleep = !scene.World.Bodies.IsActive(box.Body));
            Assert.That(asleep, Is.True, "the box should have gone to sleep on the table");

            m_scene.RemovePrim(table);
            Seconds(2f);

            Assert.That(PositionOf(box).Z, Is.EqualTo(Ground + 0.25f).Within(0.01f), "fell to the ground");
            Assert.That(boxLog.Count(CollisionEventUpdateType.CollisionEnded, table.LocalID), Is.EqualTo(1), boxLog.Describe());
            Assert.That(boxLog.Count(CollisionEventUpdateType.LandCollisionBegan), Is.EqualTo(1), boxLog.Describe());
        }

        [Test]
        public void AMovedSleepingPrimEndsItsTouch()
        {
            // Picked up while asleep (selected, which makes it kinematic, and moved), a prim's
            // contact with the ground is not found again when it wakes.
            JoltPrim box = AddDeadBox(new Vector3(30f, 160f, Ground + 0.26f), new Vector3(0.5f, 0.5f, 0.5f), PhysicsScene.AddPrimShapeFlags.Physical);
            CollisionLog boxLog = new CollisionLog(box);
            Subscribe(box);

            Seconds(3f);
            Assert.That(boxLog.Count(CollisionEventUpdateType.LandCollisionBegan), Is.EqualTo(1), boxLog.Describe());
            bool asleep = false;
            RunSync(scene => asleep = !scene.World.Bodies.IsActive(box.Body));
            Assert.That(asleep, Is.True, "the box should have gone to sleep on the ground");

            box.Selected = true;
            WaitFor(box);
            box.Position = new Vector3(30f, 160f, Ground + 3f);
            Step(4);

            Assert.That(boxLog.Count(CollisionEventUpdateType.LandCollisionEnded), Is.EqualTo(1), boxLog.Describe());

            box.Selected = false;

            Assert.That(boxLog.Count(CollisionEventUpdateType.LandCollisionEnded), Is.EqualTo(1), boxLog.Describe());

            Seconds(3f);
            Assert.That(boxLog.Count(CollisionEventUpdateType.LandCollisionBegan), Is.EqualTo(2), boxLog.Describe());
        }

        [TestCase(true, TestName = "FrictionIsTheAverageOfTheTwoMaterials_MetalOnRubber")]
        [TestCase(false, TestName = "FrictionIsTheAverageOfTheTwoMaterials_MetalOnGround")]
        public void FrictionIsTheAverageOfTheTwoMaterials(bool onRubber)
        {
            // A box pushed along a surface stops after v^2 / (2 mu g), mu the average of the
            // two dynamic frictions as PhysX combined them (Jolt's own default is their geometric
            // mean, which for metal on rubber would slide 20% further).
            float surfaceZ = Ground;
            Material surface = Material.GROUND;
            if (onRubber)
            {
                AddBox(new Vector3(120f, 30f, Ground + 1f), new Vector3(20f, 4f, 0.5f), PhysicsScene.AddPrimShapeFlags.FromSceneStartup, Material.RUBBER);
                surfaceZ = Ground + 1.25f;
                surface = Material.RUBBER;
            }

            JoltPrim box = AddPhysicalBox(new Vector3(115f, 30f, surfaceZ + 0.25f), new Vector3(0.5f, 0.5f, 0.5f), Material.METAL);
            Seconds(1f);

            Vector3 start = PositionOf(box);
            const float speed = 3f;
            box.AddForce(new Vector3(speed * box.Mass, 0f, 0f), ForceType.GlobalLinearImpulse);
            Seconds(3f);

            float mu = (Material.METAL.DynamicFriction + surface.DynamicFriction) / 2f;
            float expected = speed * speed / (2f * mu * 9.8f);

            Assert.That(PositionOf(box).X - start.X, Is.EqualTo(expected).Within(10).Percent);
        }
    }
}

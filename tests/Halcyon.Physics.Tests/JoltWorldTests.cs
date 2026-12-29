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
using System.Numerics;
using System.Threading;
using JoltPhysicsSharp;
using NUnit.Framework;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Pins the conventions of <see cref="JoltWorld"/> and proves the engine capabilities the
    /// Halcyon physics plugin depends on, with the real native library, headless.
    /// </summary>
    [TestFixture]
    public class JoltWorldTests
    {
        private const int RegionSize = 256;
        private const float Dt = 1f / 60f;

        private JoltWorld m_world;

        /// <summary>A tilted plane, different slopes east and north, so any axis mix-up shows.</summary>
        private static float Height(float x, float y)
        {
            return 20f + 0.02f * x + 0.05f * y;
        }

        [SetUp]
        public void CreateWorld()
        {
            m_world = new JoltWorld(Halcyon.Testing.SceneHelper.SmallJoltLimits());

            float[] heights = new float[RegionSize * RegionSize];
            for (int y = 0; y < RegionSize; y++)
                for (int x = 0; x < RegionSize; x++)
                    heights[y * RegionSize + x] = Height(x, y);

            m_world.SetTerrain(heights, RegionSize);
        }

        [TearDown]
        public void DestroyWorld()
        {
            m_world.Dispose();
        }

        private void Step(int steps)
        {
            for (int i = 0; i < steps; i++)
                m_world.Step(Dt);
        }

        private BodyID AddBox(Vector3 position, float halfExtent, MotionType motion = MotionType.Dynamic)
        {
            using BoxShape shape = new BoxShape(new Vector3(halfExtent));
            using BodyCreationSettings settings = new BodyCreationSettings(
                shape, position, Quaternion.Identity, motion,
                motion == MotionType.Static ? JoltWorld.StaticLayer : JoltWorld.MovingLayer);

            return m_world.Bodies.CreateAndAddBody(settings, Activation.Activate);
        }

        [TestCase(10.5f, 10.5f)]
        [TestCase(64f, 200f)]
        [TestCase(200.25f, 31.75f)]
        [TestCase(250f, 250f)]
        public void TerrainIsWhereTheHeightsSayItIs(float x, float y)
        {
            BodyID body;
            Vector3 point;

            Assert.That(m_world.RayCast(new Vector3(x, y, 200f), new Vector3(0f, 0f, -400f), out body, out point), Is.True);
            Assert.That(m_world.IsTerrain(body), Is.True);
            Assert.That(point.Z, Is.EqualTo(Height(x, y)).Within(0.01f));
        }

        [TestCase(255.5f, 100f, 255f, 100f)]
        [TestCase(256.9f, 100f, 255f, 100f)]
        [TestCase(-1.5f, 30f, 0f, 30f)]
        [TestCase(40f, 256.5f, 40f, 255f)]
        [TestCase(-1f, -1f, 0f, 0f)]
        public void TerrainRunsPastTheRegionEdge(float x, float y, float edgeX, float edgeY)
        {
            // As the PhysX terrain mesh did, 2 m past each edge at the edge's height, so that
            // nothing at the border (where crossings happen) falls through. The last sample is
            // at 255 m; a region is 256 m wide.
            BodyID body;
            Vector3 point;

            Assert.That(m_world.RayCast(new Vector3(x, y, 200f), new Vector3(0f, 0f, -400f), out body, out point), Is.True);
            Assert.That(m_world.IsTerrain(body), Is.True);
            Assert.That(point.Z, Is.EqualTo(Height(edgeX, edgeY)).Within(0.01f));
        }

        [Test]
        public void ARayThroughATerrainVertexHitsItOnce()
        {
            List<RayHit> hits = new List<RayHit>();
            m_world.RayCastAll(new Vector3(128f, 128f, 200f), new Vector3(0f, 0f, -400f), hits);

            Assert.That(hits, Has.Count.EqualTo(1), "Jolt reports each triangle meeting at the vertex; PhysX reported the shape once");
        }

        [Test]
        public void TerrainEndsAfterTheApron()
        {
            BodyID body;
            Vector3 point;

            Assert.That(m_world.RayCast(new Vector3(259f, 100f, 200f), new Vector3(0f, 0f, -400f), out body, out point), Is.False);
            Assert.That(m_world.RayCast(new Vector3(100f, -3f, 200f), new Vector3(0f, 0f, -400f), out body, out point), Is.False);
        }

        [Test]
        public void RayCastAllFindsEverythingNearestFirst()
        {
            Vector3 top = new Vector3(80f, 80f, Height(80f, 80f) + 10f);
            BodyID upper = AddBox(top, 0.5f, MotionType.Static);
            BodyID lower = AddBox(top - new Vector3(0f, 0f, 5f), 0.5f, MotionType.Static);

            List<RayHit> hits = new List<RayHit>();
            m_world.RayCastAll(top + new Vector3(0f, 0f, 20f), new Vector3(0f, 0f, -100f), hits);

            Assert.That(hits, Has.Count.EqualTo(3));
            Assert.That(hits[0].Body, Is.EqualTo(upper));
            Assert.That(hits[1].Body, Is.EqualTo(lower));
            Assert.That(m_world.IsTerrain(hits[2].Body), Is.True);
            Assert.That(hits[0].Point.Z, Is.EqualTo(top.Z + 0.5f).Within(0.01f));
            Assert.That(hits[0].Normal.Z, Is.EqualTo(1f).Within(1e-3f), "the top face of a box faces up");
        }

        /// <summary>The ground where a ray straight down from over (<paramref name="x"/>, <paramref name="y"/>) meets the terrain.</summary>
        private float TerrainAt(float x, float y)
        {
            Assert.That(m_world.RayCast(new Vector3(x, y, 200f), new Vector3(0f, 0f, -400f), out BodyID body, out Vector3 point), Is.True);
            Assert.That(m_world.IsTerrain(body), Is.True);
            return point.Z;
        }

        /// <summary>
        /// Each 1 m cell is two flat triangles split along its diagonal from the south-west corner (x, y) to the north-east one (x + 1, y + 1), as the region's terrain channel and the viewer
        /// split it. A cell whose south-west and north-east corners are 10 m and the other two 0 m is a ridge along that diagonal: 10 m at the centre, 5 m halfway to either low corner.
        /// </summary>
        [TestCase(140.5f, 140.5f, 10f)]
        [TestCase(140.2f, 140.2f, 10f)]
        [TestCase(140.25f, 140.75f, 5f)]
        [TestCase(140.75f, 140.25f, 5f)]
        [TestCase(140.1f, 140.9f, 2f)]
        public void ACellIsSplitAlongItsDiagonalFromSouthWestToNorthEast(float x, float y, float expected)
        {
            float[] heights = new float[RegionSize * RegionSize];
            heights[140 * RegionSize + 140] = 10f;
            heights[141 * RegionSize + 141] = 10f;
            m_world.SetTerrain(heights, RegionSize);

            Assert.That(TerrainAt(x, y), Is.EqualTo(expected).Within(0.05f));
        }

        /// <summary>On rough land the physics ground is the region's ground: the terrain channel's height wherever a ray comes down, inside a cell or on its edges.</summary>
        [Test]
        public void ThePhysicsGroundIsTheTerrainChannelsGroundOnRoughLand()
        {
            Random random = new Random(20261222);
            float[] heights = new float[RegionSize * RegionSize];
            double[,] map = new double[RegionSize, RegionSize];
            for (int y = 0; y < RegionSize; y++)
                for (int x = 0; x < RegionSize; x++)
                {
                    float h = 20f + (float)random.NextDouble() * 4f;
                    heights[y * RegionSize + x] = h;
                    map[x, y] = h;
                }

            m_world.SetTerrain(heights, RegionSize);
            Halcyon.Region.Framework.Scenes.TerrainChannel channel = new Halcyon.Region.Framework.Scenes.TerrainChannel(map);

            for (int i = 0; i < 500; i++)
            {
                float x = 1f + (float)random.NextDouble() * 253f;
                float y = 1f + (float)random.NextDouble() * 253f;
                Assert.That(TerrainAt(x, y), Is.EqualTo(channel.CalculateHeightAt(x, y)).Within(0.03f), $"at ({x}, {y})");
            }
        }

        [Test]
        public void ReplacingTerrainLeavesOneTerrain()
        {
            float[] flat = new float[RegionSize * RegionSize];
            Array.Fill(flat, 50f);
            m_world.SetTerrain(flat, RegionSize);

            BodyID body;
            Vector3 point;
            Assert.That(m_world.RayCast(new Vector3(100f, 100f, 200f), new Vector3(0f, 0f, -400f), out body, out point), Is.True);
            Assert.That(point.Z, Is.EqualTo(50f).Within(0.01f));
        }

        [Test]
        public void DynamicBoxFallsRestsOnTerrainAndSleeps()
        {
            BodyID box = AddBox(new Vector3(100f, 100f, Height(100f, 100f) + 5f), 0.5f);

            Step(600);

            Vector3 position = m_world.Bodies.GetPosition(box);
            Assert.That(position.Z, Is.EqualTo(Height(position.X, position.Y) + 0.5f).Within(0.15f));
            Assert.That(m_world.Bodies.IsActive(box), Is.False, "a body at rest should have gone to sleep");
        }

        [Test]
        public void GravityPullsAlongNegativeZOnly()
        {
            BodyID box = AddBox(new Vector3(50f, 60f, 150f), 0.5f);

            Step(30);

            Vector3 position = m_world.Bodies.GetPosition(box);
            Assert.That(position.X, Is.EqualTo(50f).Within(0.001f));
            Assert.That(position.Y, Is.EqualTo(60f).Within(0.001f));
            Assert.That(position.Z, Is.LessThan(149f));
        }

        [Test]
        public void ContactCallbacksReachManagedCodeAndCanSetMaterial()
        {
            int added = 0, persisted = 0;

            m_world.System.OnContactAdded += (PhysicsSystem system, in Body a, in Body b, in ContactManifold manifold, ref ContactSettings settings) =>
            {
                Interlocked.Increment(ref added);
                settings.CombinedFriction = 0.9f;
                settings.CombinedRestitution = 0f;
            };
            m_world.System.OnContactPersisted += (PhysicsSystem system, in Body a, in Body b, in ContactManifold manifold, ref ContactSettings settings) =>
            {
                Interlocked.Increment(ref persisted);
            };

            AddBox(new Vector3(100f, 100f, Height(100f, 100f) + 2f), 0.5f);
            Step(240);

            Assert.That(added, Is.GreaterThan(0));
            Assert.That(persisted, Is.GreaterThan(0));
        }

        /// <summary>
        /// JoltScene.Contacts relies on this: Jolt removes the contacts of a body that falls
        /// asleep (PhysX kept them) and adds them again, with the same sub-shape ids, when it
        /// wakes.
        /// </summary>
        [Test]
        public void ABodyFallingAsleepLosesItsContactsAndWakingFindsThemAgain()
        {
            var added = new List<(uint Body1, uint SubShape1, uint Body2, uint SubShape2)>();
            var removed = new List<(uint Body1, uint SubShape1, uint Body2, uint SubShape2)>();
            m_world.System.OnContactAdded += (PhysicsSystem system, in Body a, in Body b, in ContactManifold manifold, ref ContactSettings settings) =>
            {
                lock (added) added.Add((a.ID.ID, manifold.SubShapeID1.Value, b.ID.ID, manifold.SubShapeID2.Value));
            };
            m_world.System.OnContactRemoved += (PhysicsSystem system, ref SubShapeIDPair pair) =>
            {
                lock (removed) removed.Add((pair.Body1ID.ID, pair.SubShapeID1, pair.Body2ID.ID, pair.SubShapeID2));
            };

            BodyID box = AddBox(new Vector3(100f, 100f, Height(100f, 100f) + 0.51f), 0.5f);
            Step(300);

            Assert.That(m_world.Bodies.IsActive(box), Is.False, "the box should be asleep");
            Assert.That(added, Is.Not.Empty);
            Assert.That(removed, Is.EquivalentTo(added), "every contact removed as the box slept");

            int before = added.Count;
            m_world.Bodies.ActivateBody(box);
            Step(1);

            Assert.That(added.Count, Is.GreaterThan(before), "found again on waking");
            Assert.That(removed, Does.Contain(added[before]), "under the same bodies and sub-shapes");
        }

        /// <summary>
        /// JoltScene.Contacts relies on this too: an awake body's contacts are removed in the
        /// step after it is destroyed, under its old id.
        /// </summary>
        [Test]
        public void DestroyingAnAwakeBodyRemovesItsContactsOnTheNextStep()
        {
            // Jolt names the one contact of a box on several triangles after one of them, and may name it after another in a later step: the new one is added and the old one removed in the same step. So the
            // contacts that live are counted, by the two sub-shapes that name them.
            HashSet<(uint, uint, uint, uint)> live = new HashSet<(uint, uint, uint, uint)>();
            m_world.System.OnContactAdded += (PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, ref ContactSettings settings) =>
            {
                lock (live) live.Add((body1.ID.ID, manifold.SubShapeID1.Value, body2.ID.ID, manifold.SubShapeID2.Value));
            };
            m_world.System.OnContactRemoved += (PhysicsSystem system, ref SubShapeIDPair pair) =>
            {
                lock (live) live.Remove((pair.Body1ID.ID, pair.SubShapeID1, pair.Body2ID.ID, pair.SubShapeID2));
            };

            BodyID box = AddBox(new Vector3(120f, 120f, Height(120f, 120f) + 0.51f), 0.5f);
            for (int i = 0; i < 5; i++)
            {
                Step(1);
                Assert.That(live, Is.Not.Empty, "in contact with the ground after every step");
            }

            Assert.That(m_world.Bodies.IsActive(box), Is.True);

            m_world.Bodies.RemoveAndDestroyBody(box);
            Step(1);

            Assert.That(live, Is.Empty, "every contact of the destroyed body is removed");
        }

        [Test]
        public void CompoundBodyWithTwoPartsRests()
        {
            using StaticCompoundShapeSettings compound = new StaticCompoundShapeSettings();
            using BoxShape boxPart = new BoxShape(new Vector3(0.5f, 0.5f, 0.25f));
            using SphereShape spherePart = new SphereShape(0.25f);
            compound.AddShape(Vector3.Zero, Quaternion.Identity, boxPart, 1);
            compound.AddShape(new Vector3(1f, 0f, 0f), Quaternion.Identity, spherePart, 2);

            using BodyCreationSettings settings = new BodyCreationSettings(
                compound, new Vector3(150f, 60f, Height(150f, 60f) + 5f), Quaternion.Identity, MotionType.Dynamic, JoltWorld.MovingLayer);
            BodyID linkset = m_world.Bodies.CreateAndAddBody(settings, Activation.Activate);

            Step(600);

            Vector3 position = m_world.Bodies.GetPosition(linkset);
            Assert.That(position.Z - Height(position.X, position.Y), Is.InRange(0f, 0.6f));
        }

        [Test]
        public void SensorReportsContactButDoesNotBlock()
        {
            Vector3 centre = new Vector3(100f, 100f, Height(100f, 100f) + 3f);

            using BoxShape volume = new BoxShape(new Vector3(2f));
            using BodyCreationSettings sensor = new BodyCreationSettings(
                volume, centre, Quaternion.Identity, MotionType.Static, JoltWorld.StaticLayer);
            sensor.IsSensor = true;
            BodyID sensorId = m_world.Bodies.CreateAndAddBody(sensor, Activation.DontActivate);

            int sensorContacts = 0;
            m_world.System.OnContactAdded += (PhysicsSystem system, in Body a, in Body b, in ContactManifold manifold, ref ContactSettings settings) =>
            {
                if (a.ID == sensorId || b.ID == sensorId)
                    Interlocked.Increment(ref sensorContacts);
            };

            BodyID box = AddBox(centre + new Vector3(0f, 0f, 6f), 0.5f);
            Step(600);

            Vector3 position = m_world.Bodies.GetPosition(box);
            Assert.That(sensorContacts, Is.GreaterThan(0), "the falling box passed through the sensor volume");
            Assert.That(position.Z, Is.EqualTo(Height(position.X, position.Y) + 0.5f).Within(0.15f), "the sensor must not hold the box up");
        }

        [Test]
        public void CharacterStandsWalksAndReportsContacts()
        {
            const float halfHeight = 0.6f, radius = 0.3f;

            using Shape capsule = JoltWorld.CreateUprightCapsule(halfHeight, radius);
            CharacterVirtualSettings settings = new CharacterVirtualSettings
            {
                Up = Vector3.UnitZ,
                Shape = capsule,
                MaxSlopeAngle = MathF.PI / 4f,
                Mass = 80f,
                MaxStrength = 500f,
            };

            CharacterVirtual character = new CharacterVirtual(
                settings, new Vector3(128f, 128f, Height(128f, 128f) + 3f), Quaternion.Identity, 0, m_world.System);

            int contacts = 0;
            character.OnContactAdded += (CharacterVirtual c, in CharacterContact contact, ref CharacterContactSettings s) => contacts++;

            // The binding's defaults step up along +Y and stick to the floor along -Y; Z is up here.
            ExtendedUpdateSettings update = new ExtendedUpdateSettings
            {
                StickToFloorStepDown = new Vector3(0f, 0f, -0.5f),
                WalkStairsStepUp = new Vector3(0f, 0f, 0.4f),
            };
            Vector3 walk = Vector3.Zero;

            for (int step = 0; step < 600; step++)
            {
                if (step == 240) walk = new Vector3(2f, 0f, 0f);     // after settling, 2 m/s east for 3 s
                if (step == 420) walk = Vector3.Zero;

                float fall = character.GroundState == GroundState.OnGround ? 0f : character.LinearVelocity.Z - 9.8f * Dt;
                character.LinearVelocity = new Vector3(walk.X, walk.Y, fall);
                character.ExtendedUpdate(Dt, update, JoltWorld.MovingLayer, m_world.System, m_world.TempAllocator);

                m_world.Step(Dt);
            }

            Vector3 position = character.Position;
            Assert.That(character.GroundState, Is.EqualTo(GroundState.OnGround));
            Assert.That(position.Z, Is.EqualTo(Height(position.X, position.Y) + halfHeight + radius).Within(0.15f));
            Assert.That(position.X, Is.EqualTo(134f).Within(0.6f), "walked about six metres east");
            Assert.That(position.Y, Is.EqualTo(128f).Within(0.1f), "and did not drift north or south on the slope");
            Assert.That(contacts, Is.GreaterThan(0));
        }

        [Test]
        public void OverlapFindsWhatIsThere()
        {
            // Guards the matrix workaround in JoltWorld.Overlap: if the binding's behaviour
            // changes, this finds nothing (or the wrong thing) and fails.
            Vector3 where = new Vector3(40f, 200f, Height(40f, 200f) + 30f);
            BodyID box = AddBox(where, 0.5f, MotionType.Static);

            List<CollideShapeResult> near = new List<CollideShapeResult>();
            using SphereShape probe = new SphereShape(1f);
            m_world.Overlap(probe, where, Quaternion.Identity, near);

            List<CollideShapeResult> far = new List<CollideShapeResult>();
            m_world.Overlap(probe, where + new Vector3(10f, 0f, 0f), Quaternion.Identity, far);

            Assert.That(near, Has.Count.GreaterThan(0));
            Assert.That(near.TrueForAll(hit => hit.BodyID2 == box), Is.True, "only the box is within a metre of that point");
            Assert.That(far, Is.Empty);
        }

        [Test]
        public void CastShapeFindsWhatIsInTheWayAtTheRightFraction()
        {
            // Guards JoltWorld.CastShape the way OverlapFindsWhatIsThere guards Overlap (ADR physics/0009 section 3): a capsule swept along +X at a box a known distance away
            // finds the box at the fraction of that distance, one swept past it (at another height, in the other direction, or too short to reach) finds nothing.
            Vector3 centre = new Vector3(40f, 200f, Height(40f, 200f) + 30f);
            using Shape capsule = JoltWorld.CreateUprightCapsule(0.5f, 0.2f);
            BodyID box = AddBox(centre + new Vector3(3f, 0f, 0f), 0.5f, MotionType.Static);     // its near face is 2.5 m from the capsule's axis

            List<ShapeCastResult> hits = new List<ShapeCastResult>();
            Assert.That(m_world.CastShape(capsule, centre, Quaternion.Identity, new Vector3(4f, 0f, 0f), hits), Is.True);
            Assert.That(hits, Has.Count.GreaterThan(0));
            Assert.That(hits[0].BodyID2, Is.EqualTo(box), "the box and nothing else is in the way");
            Assert.That(hits[0].Fraction * 4f, Is.EqualTo(2.5f - 0.2f).Within(0.02f), "the capsule's surface meets the box's face after 2.3 m of the 4 m");

            hits.Clear();
            Assert.That(m_world.CastShape(capsule, centre + new Vector3(0f, 0f, 5f), Quaternion.Identity, new Vector3(4f, 0f, 0f), hits), Is.False, "swept over the box");
            Assert.That(hits, Is.Empty);

            hits.Clear();
            Assert.That(m_world.CastShape(capsule, centre, Quaternion.Identity, new Vector3(-4f, 0f, 0f), hits), Is.False, "swept the other way");
            Assert.That(hits, Is.Empty);

            hits.Clear();
            Assert.That(m_world.CastShape(capsule, centre, Quaternion.Identity, new Vector3(2f, 0f, 0f), hits), Is.False, "swept 2 m: short of it");
            Assert.That(hits, Is.Empty);

            // Any direction: up from 4 m below the box's line, the capsule's top (0.7 m over its axis) meets the box's underside (0.5 m under its centre) after 4 - 0.7 - 0.5 = 2.8 m of 8
            hits.Clear();
            Assert.That(m_world.CastShape(capsule, centre + new Vector3(3f, 0f, -4f), Quaternion.Identity, new Vector3(0f, 0f, 8f), hits), Is.True);
            Assert.That(hits[0].BodyID2, Is.EqualTo(box));
            Assert.That(hits[0].Fraction * 8f, Is.EqualTo(2.8f).Within(0.02f));
        }

        /// <summary>A static bar 6 m long (along X) and 0.4 m thick, high over the terrain, and a 4 m long thin probe beside its +X end, raised 1.2 m north of its axis.</summary>
        private BodyID AddBarAndProbe(out Vector3 barCentre, out Shape probe, out Vector3 probeCentre)
        {
            barCentre = new Vector3(100f, 100f, Height(100f, 100f) + 30f);
            using BoxShape shape = new BoxShape(new Vector3(3f, 0.2f, 0.2f));
            using BodyCreationSettings settings = new BodyCreationSettings(shape, barCentre, Quaternion.Identity, MotionType.Static, JoltWorld.StaticLayer);
            BodyID bar = m_world.Bodies.CreateAndAddBody(settings, Activation.DontActivate);
            probe = new BoxShape(new Vector3(2f, 0.05f, 0.05f));
            probeCentre = barCentre + new Vector3(2.8f, 1.2f, 0f);
            return bar;
        }

        [Test]
        public void OverlapTakesTheRotationOfTheShapeTheWayItIsGiven()
        {
            // Every other test of Overlap passes Quaternion.Identity, which a transposed matrix leaves unchanged. JoltPrim (and its stability probe) pass the body's own rotation, and the
            // binding's matrix convention changed in 2.25 (ADR physics/0010), so a rotation that turns out transposed is turned the other way: +45 degrees would be -45.
            // The probe's axis runs from (1.4, -0.2) to (4.2, 2.6) over the bar's centre when turned +45 degrees about Z (it crosses the bar's axis at x = +1.6, inside the bar's 3 m half length),
            // and from (1.4, 2.6) to (4.2, -0.2) when turned -45 (it crosses at x = +4.0, past the bar's end); unturned it lies 1.2 m north of the bar and meets nothing.
            BodyID bar = AddBarAndProbe(out Vector3 _, out Shape probe, out Vector3 at);

            List<CollideShapeResult> plus = new List<CollideShapeResult>();
            List<CollideShapeResult> minus = new List<CollideShapeResult>();
            List<CollideShapeResult> none = new List<CollideShapeResult>();
            m_world.Overlap(probe, at, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4f), plus);
            m_world.Overlap(probe, at, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 4f), minus);
            m_world.Overlap(probe, at, Quaternion.Identity, none);

            Assert.That(plus.Exists(hit => hit.BodyID2 == bar), Is.True, "turned +45 degrees about Z the probe crosses the bar");
            Assert.That(minus, Is.Empty, "turned -45 degrees it crosses the bar's line past the bar's end");
            Assert.That(none, Is.Empty, "unturned it lies beside the bar");
        }

        [Test]
        public void CastShapeTakesTheRotationOfTheShapeTheWayItIsGiven()
        {
            // As OverlapTakesTheRotationOfTheShapeTheWayItIsGiven, for the swept test: the probe starts 2 m over the bar's height and is swept 4 m down. Turned +45 degrees about Z it meets the bar's
            // top face after 2 - 0.2 - 0.05 = 1.75 m (the bar's half height and the probe's); turned -45 degrees, or unturned, it passes the bar by.
            BodyID bar = AddBarAndProbe(out Vector3 _, out Shape probe, out Vector3 at);
            Vector3 from = at + new Vector3(0f, 0f, 2f);
            Vector3 down = new Vector3(0f, 0f, -4f);

            List<ShapeCastResult> plus = new List<ShapeCastResult>();
            List<ShapeCastResult> minus = new List<ShapeCastResult>();
            List<ShapeCastResult> none = new List<ShapeCastResult>();
            bool hitPlus = m_world.CastShape(probe, from, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4f), down, plus);
            bool hitMinus = m_world.CastShape(probe, from, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 4f), down, minus);
            bool hitNone = m_world.CastShape(probe, from, Quaternion.Identity, down, none);

            Assert.That(hitPlus, Is.True, "turned +45 degrees about Z the probe comes down on the bar");
            Assert.That(plus[0].BodyID2, Is.EqualTo(bar));
            Assert.That(plus[0].Fraction * 4f, Is.EqualTo(2f - 0.2f - 0.05f).Within(0.02f), "and meets its top face after 1.75 m");
            Assert.That(hitMinus, Is.False, "turned -45 degrees it comes down beside the bar's end");
            Assert.That(hitNone, Is.False, "unturned it comes down 1.2 m north of the bar");
        }

        [Test]
        public void OverlapFindsTheTerrainAShapeIsBuriedIn()
        {
            // Jolt treats the terrain's triangles as back faces of a shape whose centre is under
            // them; depenetration (of avatars and of prims) depends on finding them anyway.
            foreach (float depth in new[] { -0.3f, 0f, 0.3f, 3f })
            {
                Vector3 where = new Vector3(150f, 70f, Height(150f, 70f) - depth);

                List<CollideShapeResult> hits = new List<CollideShapeResult>();
                using SphereShape sphere = new SphereShape(0.5f);
                m_world.Overlap(sphere, where, Quaternion.Identity, hits);

                bool touchesTerrain = depth > -0.5f && depth < 0.5f;
                Assert.That(hits.Exists(hit => m_world.IsTerrain(hit.BodyID2)), Is.EqualTo(touchesTerrain),
                    "a 0.5 m sphere whose centre is " + depth + " m below the surface");
            }
        }

        [Test]
        public void BodyUserDataRoundTrips()
        {
            using BoxShape shape = new BoxShape(new Vector3(0.5f));
            using BodyCreationSettings settings = new BodyCreationSettings(
                shape, new Vector3(10f, 10f, 100f), Quaternion.Identity, MotionType.Dynamic, JoltWorld.MovingLayer);
            settings.UserData = 0xC0FFEE;

            BodyID body = m_world.Bodies.CreateAndAddBody(settings, Activation.Activate);

            Assert.That(m_world.Bodies.GetUserData(body), Is.EqualTo((ulong)0xC0FFEE));
        }

        [Test]
        public void CompoundShapeQueriesMatchTheCompound()
        {
            // Guards the P/Invokes in JoltWorld that the binding lacks: sub-shape count, user
            // data, and which sub-shape a ray hit's sub-shape id is in.
            using MutableCompoundShapeSettings settings = new MutableCompoundShapeSettings();
            using MutableCompoundShape compound = new MutableCompoundShape(settings);
            using BoxShape large = new BoxShape(new Vector3(0.5f));
            using SphereShape sphere = new SphereShape(0.5f);
            using BoxShape small = new BoxShape(new Vector3(0.25f));

            compound.AddShape(new Vector3(-2f, 0f, 0f), Quaternion.Identity, large, 111u);
            compound.AddShape(new Vector3(2f, 0f, 0f), Quaternion.Identity, sphere, 222u);
            compound.AddShape(new Vector3(0f, 0f, 2f), Quaternion.Identity, small, 333u);

            Assert.That(JoltWorld.GetCompoundSubShapeCount(compound), Is.EqualTo(3u));
            Assert.That(JoltWorld.GetCompoundSubShapeUserData(compound, 0), Is.EqualTo(111u));
            Assert.That(JoltWorld.GetCompoundSubShapeUserData(compound, 1), Is.EqualTo(222u));
            Assert.That(JoltWorld.GetCompoundSubShapeUserData(compound, 2), Is.EqualTo(333u));

            compound.RemoveShape(0);
            Assert.That(JoltWorld.GetCompoundSubShapeCount(compound), Is.EqualTo(2u));
            Assert.That(JoltWorld.GetCompoundSubShapeUserData(compound, 0), Is.EqualTo(222u), "indexes shift down after a removal");

            Vector3 origin = new Vector3(60f, 60f, Height(60f, 60f) + 40f);
            using BodyCreationSettings creation = new BodyCreationSettings(compound, origin, Quaternion.Identity, MotionType.Static, JoltWorld.StaticLayer);
            BodyID body = m_world.Bodies.CreateAndAddBody(creation, Activation.DontActivate);

            // Down onto the sphere (now index 0), then onto the small box (index 1).
            List<RayHit> hits = new List<RayHit>();
            m_world.RayCastAll(origin + new Vector3(2f, 0f, 10f), new Vector3(0f, 0f, -20f), hits);
            Assert.That(hits[0].Body, Is.EqualTo(body));
            Assert.That(JoltWorld.GetCompoundSubShapeIndex(compound, hits[0].SubShape.Value), Is.EqualTo(0u));

            hits.Clear();
            m_world.RayCastAll(origin + new Vector3(0f, 0f, 10f), new Vector3(0f, 0f, -20f), hits);
            Assert.That(hits[0].Body, Is.EqualTo(body));
            Assert.That(JoltWorld.GetCompoundSubShapeIndex(compound, hits[0].SubShape.Value), Is.EqualTo(1u));
        }
    }
}

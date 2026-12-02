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
using Halcyon.Physics.Meshing;
using JoltPhysicsSharp;
using NUnit.Framework;
using Halcyon.Framework;
using ShapeType = Halcyon.Physics.Manager.ShapeType;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Prim shape descriptions in, Jolt shapes out: through the meshing thread and the real
    /// mesher, and the shapes behave in a world as their prims should.
    /// </summary>
    [TestFixture]
    public partial class ShapeAndMeshingTests
    {
        private const int RegionSize = 256;
        private const float Ground = 20f;
        private const float Dt = 1f / 60f;

        private JoltWorld m_world;
        private MeshingStage m_meshing;

        [OneTimeSetUp]
        public void RegisterAssets()
        {
            // The mesher fetches sculpt and mesh assets through the registry; these tests use
            // neither, but it looks the store up when it is built.
            ProviderRegistry.Instance.RegisterInterface<AssetStore>(Halcyon.Testing.SceneHelper.CreateLocalAssetStore());
        }

        [SetUp]
        public void SetUp()
        {
            m_world = new JoltWorld(Halcyon.Testing.SceneHelper.SmallJoltLimits());
            float[] heights = new float[RegionSize * RegionSize];
            Array.Fill(heights, Ground);
            m_world.SetTerrain(heights, RegionSize);

            m_meshing = new MeshingStage(new Meshmerizer());
        }

        [TearDown]
        public void TearDown()
        {
            m_meshing.Stop();
            m_meshing.Dispose();
            m_world.Dispose();
        }

        private PhysicsShape Mesh(PrimitiveBaseShape pbs, bool isDynamic, byte[] serialized = null)
        {
            PhysicsShape result = null;
            using (ManualResetEventSlim done = new ManualResetEventSlim())
            {
                m_meshing.QueueForMeshing("test prim", pbs, pbs.Scale, MeshingStage.SCULPT_MESH_LOD, isDynamic, serialized, false,
                    shape => { result = shape; done.Set(); });

                Assert.That(done.Wait(TimeSpan.FromSeconds(30)), Is.True, "the meshing thread answered");
            }

            return result;
        }

        private BodyID Drop(Shape shape, Vector3 where)
        {
            BodyCreationSettings settings = new BodyCreationSettings(shape, where, Quaternion.Identity, MotionType.Dynamic, JoltWorld.MovingLayer);
            // As physical prims will have it (use_ccd); without it a 1 cm box falls through the
            // ground, moving more than its own size in a step.
            settings.MotionQuality = MotionQuality.LinearCast;
            return m_world.Bodies.CreateAndAddBody(settings, Activation.Activate);
        }

        private BodyID Place(Shape shape, Vector3 where)
        {
            BodyCreationSettings settings = new BodyCreationSettings(shape, where, Quaternion.Identity, MotionType.Static, JoltWorld.StaticLayer);
            return m_world.Bodies.CreateAndAddBody(settings, Activation.DontActivate);
        }

        private void Step(int steps)
        {
            for (int i = 0; i < steps; i++)
                m_world.Step(Dt);
        }

        private static PrimitiveBaseShape HollowBox(float side)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.SetScale(side);
            pbs.ProfileHollow = 25000; // 50%
            return pbs;
        }

        private static Vector3[] PointCloud(int count, float radius, int seed)
        {
            Random random = new Random(seed);
            Vector3[] points = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                Vector3 direction = Vector3.Normalize(new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f));
                points[i] = direction * radius * (float)Math.Sqrt(random.NextDouble());
            }

            // the extremes, so the hull's extent is known
            points[0] = new Vector3(0f, 0f, -radius);
            points[1] = new Vector3(0f, 0f, radius);
            return points;
        }

        [Test]
        public void BoxPrimBecomesABox()
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.Scale = new LibreMetaverse.Vector3(1f, 2f, 3f);

            PhysicsShape shape = Mesh(pbs, true);

            Assert.That(shape.Type, Is.EqualTo(ShapeType.PrimitiveBox));
            BoxShape box = (BoxShape)shape.JoltShape;
            Assert.That(box.HalfExtent, Is.EqualTo(new Vector3(0.5f, 1f, 1.5f)));
            Assert.That(box.ConvexRadius, Is.EqualTo(0.05f));
        }

        [Test]
        public void SpherePrimBecomesASphere()
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateSphere();
            pbs.SetScale(2f);

            PhysicsShape shape = Mesh(pbs, true);

            Assert.That(shape.Type, Is.EqualTo(ShapeType.PrimitiveSphere));
            Assert.That(((SphereShape)shape.JoltShape).Radius, Is.EqualTo(1f));
        }

        [Test]
        public void ANullPhysicsShapeTypeGivesTheNullShape()
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.PreferredPhysicsShape = LibreMetaverse.PhysicsShapeType.None;

            Assert.That(Mesh(pbs, true), Is.SameAs(PhysicsShape.Null));
        }

        [Test]
        public void PhysicalHollowBoxBecomesSeveralHullsAndIsCached()
        {
            PhysicsShape shape = Mesh(HollowBox(2f), true);

            Assert.That(shape.Type, Is.EqualTo(ShapeType.DecomposedConvexHulls));
            Assert.That(shape.Complexity, Is.GreaterThan(1), "a hollow box is concave");

            BoundingBox bounds = shape.JoltShape.LocalBounds;
            Assert.That(bounds.Max.X - bounds.Min.X, Is.EqualTo(2f).Within(0.1f));
            Assert.That(bounds.Max.Z - bounds.Min.Z, Is.EqualTo(2f).Within(0.1f));

            Assert.That(Mesh(HollowBox(2f), true), Is.SameAs(shape), "the same prim shape comes from the cache");
        }

        [Test]
        public void StaticHollowBoxBecomesAMeshWithAHoleInIt()
        {
            PhysicsShape shape = Mesh(HollowBox(2f), false);
            Assert.That(shape.Type, Is.EqualTo(ShapeType.TriMesh));

            Vector3 centre = new Vector3(100f, 100f, Ground + 5f);
            BodyID prim = Place(shape.JoltShape, centre);

            BodyID hit;
            Vector3 point;

            // Straight down the hollow: through the prim to the ground.
            Assert.That(m_world.RayCast(centre + new Vector3(0f, 0f, 10f), new Vector3(0f, 0f, -20f), out hit, out point), Is.True);
            Assert.That(m_world.IsTerrain(hit), Is.True);

            // Down the wall, which runs from half the hollow to the outside (0.5 to 1 m out).
            Assert.That(m_world.RayCast(centre + new Vector3(0.75f, 0f, 10f), new Vector3(0f, 0f, -20f), out hit, out point), Is.True);
            Assert.That(hit, Is.EqualTo(prim));
            Assert.That(point.Z, Is.EqualTo(centre.Z + 1f).Within(0.01f));
        }

        [Test]
        public void APointCloudBecomesAHullThatRestsOnItsLowestPoint()
        {
            Vector3[] cloud = PointCloud(200, 0.5f, 1);
            PhysicsShape shape = PhysicsShape.CreateSingleConvex(cloud, 1);
            Assert.That(shape.Type, Is.EqualTo(ShapeType.SingleConvex));

            BodyID body = Drop(shape.JoltShape, new Vector3(50f, 50f, Ground + 3f));
            Step(600);

            Vector3 position = m_world.Bodies.GetPosition(body);
            Quaternion rotation = m_world.Bodies.GetRotation(body);
            float lowest = float.MaxValue;
            foreach (Vector3 p in cloud)
                lowest = Math.Min(lowest, (position + Vector3.Transform(p, rotation)).Z);

            Assert.That(lowest, Is.EqualTo(Ground).Within(0.02f), "resting on the terrain, not in it or above it");
        }

        [Test]
        public void ATinyBoxRestsOnTheGroundNotAboveOrInIt()
        {
            // 1 cm prims exist. With Jolt's default 5 cm convex radius it would be a ball.
            PhysicsShape shape = PhysicsShape.CreateBox(new Vector3(0.01f), 1);
            Assert.That(((BoxShape)shape.JoltShape).ConvexRadius, Is.LessThanOrEqualTo(0.0005f));

            BodyID body = Drop(shape.JoltShape, new Vector3(60f, 60f, Ground + 0.5f));
            Step(600);

            Vector3 position = m_world.Bodies.GetPosition(body);
            Assert.That(position.Z, Is.EqualTo(Ground + 0.005f).Within(0.003f));
            Assert.That(m_world.Bodies.IsActive(body), Is.False, "and it has gone to sleep rather than rolling");
        }

        [Test]
        public void ACompoundOfHullsRestsAndOutlivesItsPartWrappers()
        {
            Vector3[] left = Cube(new Vector3(-0.75f, 0f, 0f), 0.25f);
            Vector3[] right = Cube(new Vector3(0.75f, 0f, 0f), 0.25f);
            PhysicsShape shape = PhysicsShape.CreateConvexSet(new List<Vector3[]> { left, right }, 1);

            // The managed wrappers of the parts were disposed when the compound was built; the
            // compound holds its own references. Make sure nothing else is keeping them alive.
            GC.Collect();
            GC.WaitForPendingFinalizers();

            Assert.That(shape.Type, Is.EqualTo(ShapeType.DecomposedConvexHulls));
            Assert.That(shape.Complexity, Is.EqualTo(2));

            BodyID body = Drop(shape.JoltShape, new Vector3(70f, 70f, Ground + 3f));
            Step(600);

            Vector3 position = m_world.Bodies.GetPosition(body);
            Assert.That(position.Z, Is.EqualTo(Ground + 0.25f).Within(0.005f), "both cubes on the ground: the dumbbell lies flat");

            // A ray between the two cubes finds the ground, not the compound: there are two parts.
            BodyID hit;
            Vector3 point;
            Assert.That(m_world.RayCast(new Vector3(position.X, position.Y, Ground + 5f), new Vector3(0f, 0f, -10f), out hit, out point), Is.True);
            Assert.That(m_world.IsTerrain(hit), Is.True);
        }

        private static Vector3[] Cube(Vector3 centre, float half)
        {
            List<Vector3> points = new List<Vector3>();
            for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                    for (int z = -1; z <= 1; z += 2)
                        points.Add(centre + new Vector3(x, y, z) * half);
            return points.ToArray();
        }

        [Test]
        public void TooFewPointsAreNotAHull()
        {
            Vector3[] flat = { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(1, 1, 0), new Vector3(0.5f, 0.5f, 0) };

            Assert.Throws<JoltSdkException>(() => PhysicsShape.CreateSingleConvex(new Vector3[2], 1));

            // PHYSX DIFFERENCE: PhysX refused to cook coplanar points and the prim fell back to
            // a box. Jolt builds a flat hull of them. The mesher never produces such a cloud for
            // a prim (the thinnest prim is 1 cm), so this only pins down what happens.
            Assert.That(PhysicsShape.CreateSingleConvex(flat, 1).JoltShape.LocalBounds.Max.Z, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void HullsAndMeshesSurviveSerialization()
        {
            PhysicsShape hulls = PhysicsShape.CreateConvexSet(new List<Vector3[]> { Cube(Vector3.Zero, 0.5f), Cube(Vector3.UnitX, 0.5f) }, 7);

            PhysicsShape back;
            Assert.That(PhysicsShape.TryDeserialize(hulls.Serialize(), ShapeType.DecomposedConvexHulls, 7, out back), Is.True);
            Assert.That(back.Complexity, Is.EqualTo(2));
            Assert.That(back.Hash, Is.EqualTo(7UL));
            Assert.That(back.JoltShape.LocalBounds.Max.X, Is.EqualTo(hulls.JoltShape.LocalBounds.Max.X).Within(1e-4f));

            PhysicsShape mesh = PhysicsShape.CreateTriMesh(
                new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, 0, 1) },
                new[] { 0, 2, 1, 0, 1, 3, 0, 3, 2, 1, 2, 3 }, 8);
            Assert.That(PhysicsShape.TryDeserialize(mesh.Serialize(), ShapeType.TriMesh, 8, out back), Is.True);
            Assert.That(back.Type, Is.EqualTo(ShapeType.TriMesh));

            Assert.That(PhysicsShape.CreateBox(Vector3.One, 9).Serialize(), Is.Null, "boxes are rebuilt, not shipped");
        }

        [Test]
        public void SerializedShapesOfTheWrongKindOrFromPhysXAreRefused()
        {
            PhysicsShape hull = PhysicsShape.CreateSingleConvex(Cube(Vector3.Zero, 0.5f), 1);
            PhysicsShape back;

            Assert.That(PhysicsShape.TryDeserialize(hull.Serialize(), ShapeType.TriMesh, 1, out back), Is.False, "a static prim must not take a dynamic prim's hull");

            byte[] truncated = hull.Serialize();
            Array.Resize(ref truncated, truncated.Length - 5);
            Assert.That(PhysicsShape.TryDeserialize(truncated, ShapeType.SingleConvex, 1, out back), Is.False);

            // What a PhysX collection looks like from the outside: not our format.
            byte[] physx = new byte[64];
            new Random(3).NextBytes(physx);
            Assert.That(PhysicsShape.TryDeserialize(physx, ShapeType.SingleConvex, 1, out back), Is.False);
        }

        [Test]
        public void SerializedShapesSkipMeshing()
        {
            PhysicsShape original = Mesh(HollowBox(1.5f), true);
            byte[] serialized = original.Serialize();

            // A fresh meshing stage, as in the region an object crosses into.
            m_meshing.Stop();
            m_meshing.Dispose();
            m_meshing = new MeshingStage(new Meshmerizer());

            PhysicsShape received = Mesh(HollowBox(1.5f), true, serialized);

            Assert.That(received, Is.Not.SameAs(original));
            Assert.That(received.Type, Is.EqualTo(ShapeType.DecomposedConvexHulls));
            Assert.That(received.Complexity, Is.EqualTo(original.Complexity));
        }

        // ---- The volume that has mass (ADR physics/0007, reading j; brief 79a stage 2) ----

        /// <summary>
        /// A hollow prim's hulls enclose its hollow (a box or cylinder hollowed to 0.94 or more is one solid hull, ADR physics/0006): its shape carries the volume it really has, its hollowed volume,
        /// which its mass is computed from. A box of side 1 hollowed to h has 1 - h^2 of a cubic metre (the hole's area is h squared of the profile's).
        /// </summary>
        [TestCase(0.5f, 0.75f)]
        [TestCase(0.9f, 0.19f)]
        [TestCase(0.95f, 0.0975f)]
        public void AHollowBoxCarriesItsHollowedVolume(float hollow, float expectedVolume)
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.SetScale(1f);
            pbs.Hollow(hollow);

            PhysicsShape shape = Mesh(pbs, true);

            Assert.That(shape.Type, Is.EqualTo(ShapeType.SingleConvex).Or.EqualTo(ShapeType.DecomposedConvexHulls));
            Assert.That(shape.MassVolume, Is.EqualTo(expectedVolume).Within(expectedVolume * 0.03f), "hollow " + hollow);
        }

        [Test]
        public void AHollowCylinderCarriesItsHollowedVolume()
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.ProfileShape = ProfileShape.Circle;
            pbs.SetScale(1f);
            pbs.Hollow(0.5f);

            PhysicsShape shape = Mesh(pbs, true);

            // pi/4 of a cubic metre for the solid (a 24-gon: 1.1% under), three quarters of it
            float expected = 0.75f * (float)Math.PI / 4f;
            Assert.That(shape.MassVolume, Is.EqualTo(expected).Within(expected * 0.03f));
        }

        [Test]
        public void ASolidPrimsShapeHasNoVolumeOfItsOwn()
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.SetScale(1f);
            pbs.PathTwist = 20;

            Assert.That(Mesh(pbs, true).MassVolume, Is.EqualTo(0f), "its hulls are its volume");
        }

        /// <summary>A shape that arrives from a crossing (its hulls serialized) has the volume too: the mass does not change at the border.</summary>
        [Test]
        public void ASerializedHollowShapeStillCarriesItsHollowedVolume()
        {
            PrimitiveBaseShape pbs = PrimitiveBaseShape.CreateBox();
            pbs.SetScale(1f);
            pbs.Hollow(0.95f);
            PhysicsShape original = Mesh(pbs, true);
            byte[] serialized = original.Serialize();

            m_meshing.Stop();
            m_meshing.Dispose();
            m_meshing = new MeshingStage(new Meshmerizer());

            PhysicsShape received = Mesh(pbs, true, serialized);

            Assert.That(received, Is.Not.SameAs(original));
            Assert.That(received.MassVolume, Is.EqualTo(original.MassVolume).Within(1e-5f));
            Assert.That(received.MassVolume, Is.GreaterThan(0.05f));
        }

        [Test]
        public void ConvexRadiusIsScaledToTheShape()
        {
            Assert.That(PhysicsShape.ConvexRadiusFor(new Vector3(1f)), Is.EqualTo(0.05f));
            Assert.That(PhysicsShape.ConvexRadiusFor(new Vector3(1f, 1f, 0.1f)), Is.EqualTo(0.01f).Within(1e-6f));
            Assert.That(PhysicsShape.ConvexRadiusFor(new Vector3(0f)), Is.EqualTo(0f));
        }
    }
}

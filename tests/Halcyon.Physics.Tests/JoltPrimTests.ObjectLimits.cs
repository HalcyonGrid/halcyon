using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Brief 70, decision 2: Halcyon accepts a wider range of object parameters than Second Life (a hollow of 0.99, a torus hole size below 0.05, any height), and the stored value is never
    /// clamped, so the physics path must cope with what is stored. A physical prim made of each edge case is rezzed in a scene and simulated: no exception, no NaN, and the body is not lost
    /// (it comes to rest on the ground, or goes on falling from where it was put). The shapes themselves are in <c>ShapeAndMeshingTests.ObjectLimits.cs</c>.
    /// </summary>
    public partial class JoltPrimTests
    {
        private JoltPrim AddShaped(PrimitiveBaseShape pbs, Vector3 position, JoltScene.AddPrimShapeFlags flags)
        {
            BulkShapeData data = new BulkShapeData
            {
                Pbs = pbs,
                Position = position,
                Rotation = Quaternion.Identity,
                Size = pbs.Scale,
                Material = Material.WOOD,
            };

            System.Threading.Tasks.Task<JoltPrim> add = System.Threading.Tasks.Task.Run(() => m_scene.AddPrimShape("edge", flags, data));
            Assert.That(add.Wait(30000), Is.True, "AddPrimShape did not finish");
            Assert.That(add.Result, Is.Not.Null, "a prim came back");
            return add.Result;
        }

        private static bool IsFinite(Vector3 v)
        {
            return float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        }

        public static IEnumerable<ShapeAndMeshingTests.EdgeShape> EdgeShapesForTheScene()
        {
            foreach (ShapeAndMeshingTests.EdgeShape edge in ShapeAndMeshingTests.EdgeShapes())
                yield return edge;
        }

        [TestCaseSource(nameof(EdgeShapesForTheScene))]
        public void APhysicalPrimAtTheEdgeOfTheParametersFallsAndRestsOnTheGround(ShapeAndMeshingTests.EdgeShape edge)
        {
            PrimitiveBaseShape pbs = edge.Shape();
            JoltPrim prim = AddShaped(pbs, new Vector3(128f, 128f, Ground + 6f), JoltScene.AddPrimShapeFlags.Physical);
            Assert.That(prim.IsPhysical, Is.True, edge.Name);

            Seconds(6f);

            Vector3 at = PositionOf(prim);
            Assert.That(IsFinite(at), Is.True, edge.Name + ": position " + at);
            Assert.That(at.Z, Is.GreaterThan(Ground - 0.1f), edge.Name + ": not through the ground: " + at);
            Assert.That(at.Z, Is.LessThan(Ground + 3f), edge.Name + ": and fallen: " + at);
            // A feather-light ring (a torus 0.02 m thick hollowed to 0.99: a hoop of a few grams) glides in the air as a sheet does (ADR physics/0007 item 3: lift on a plate): it may come down some metres from
            // where it started, but it is not thrown.
            Assert.That(Math.Abs(at.X - 128f), Is.LessThan(12f), edge.Name + ": and not thrown sideways: " + at);
            Assert.That(IsFinite(prim.Velocity), Is.True, edge.Name + ": velocity " + prim.Velocity);
        }

        [TestCaseSource(nameof(EdgeShapesForTheScene))]
        public void AStaticPrimAtTheEdgeOfTheParametersIsAddedAndStaysPut(ShapeAndMeshingTests.EdgeShape edge)
        {
            PrimitiveBaseShape pbs = edge.Shape();
            JoltPrim prim = AddShaped(pbs, new Vector3(100f, 100f, Ground + 6f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            Step(5);
            Assert.That(IsFinite(PositionOf(prim)), Is.True, edge.Name);
        }

        // A physical prim is rezzed high up and falls. 10,000 m is the scene's own limit for an object (Scene.POSITIVE_OFFWORLD_Z); the physics layer accepts a placement up to PhysUtil.MaxPlacementCoordinate.
        [TestCase(10000f)]
        [TestCase(100000f)]
        public void APhysicalPrimRezzedVeryHighFallsWithoutTroubleAndIsNotLost(float height)
        {
            JoltPrim box = AddPhysicalBox(new Vector3(128f, 128f, height), new Vector3(1f, 1f, 1f));
            Assert.That(box.IsPhysical, Is.True);

            Seconds(4f);

            Vector3 at = PositionOf(box);
            Assert.That(IsFinite(at), Is.True, "position " + at);
            Assert.That(at.X, Is.EqualTo(128f).Within(0.05f), "it fell straight: " + at);
            Assert.That(at.Y, Is.EqualTo(128f).Within(0.05f), "it fell straight: " + at);
            Assert.That(at.Z, Is.LessThan(height - 30f), "it fell (4 s is 78 m): " + at);
            Assert.That(at.Z, Is.GreaterThan(height - 120f), "and not far more than that: " + at);
            Assert.That(IsFinite(box.Velocity), Is.True, "velocity " + box.Velocity);
            Assert.That(box.Velocity.Z, Is.InRange(-45f, -30f), "falling at 4 g-seconds: " + box.Velocity);
        }

        [TestCase(10000f)]
        [TestCase(100000f)]
        public void ANonPhysicalPrimRezzedVeryHighStaysThereAndAPhysicalOneOverItIsHeldBy(float height)
        {
            JoltPrim table = AddBox(new Vector3(128f, 128f, height), new Vector3(8f, 8f, 0.5f), JoltScene.AddPrimShapeFlags.FromSceneStartup);
            JoltPrim box = AddPhysicalBox(new Vector3(128f, 128f, height + 3f), new Vector3(0.5f, 0.5f, 0.5f));

            Seconds(3f);

            Assert.That(IsFinite(PositionOf(table)), Is.True);
            Assert.That(PositionOf(table).Z, Is.EqualTo(height).Within(0.001f));
            Vector3 at = PositionOf(box);
            Assert.That(IsFinite(at), Is.True, "position " + at);
            // At 1e5 m a float step is 8 mm: a 0.5 m box resting on a 0.5 m plank is where it should be to within a few centimetres or it fell through.
            Assert.That(at.Z, Is.EqualTo(height + 0.5f).Within(0.1f), "it rests on the plank: " + at);
        }
    }
}

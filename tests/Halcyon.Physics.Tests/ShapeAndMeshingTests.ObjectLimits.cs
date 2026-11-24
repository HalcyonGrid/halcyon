using System;
using System.Collections.Generic;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Shapes at the edges of what the viewer's build tool and a script's <c>llSetPrimitiveParams</c> can ask for or, for Halcyon, a little beyond (brief 70, decision 2): Halcyon keeps a hollow of up to 0.99
    /// and a torus hole size below 0.05 on the script path where Second Life reads 0.95 and 0.05 back, so the physics path must make a usable shape of each, whatever is stored. No crash, no NaN,
    /// no degenerate (empty or flat) hull, in the mesher; the scene tests are in <c>JoltPrimTests.ObjectLimits.cs</c>.
    /// </summary>
    public partial class ShapeAndMeshingTests
    {
        public sealed class EdgeShape
        {
            public string Name;
            public Func<PrimitiveBaseShape> Shape;
            public override string ToString() { return Name; }
        }

        private static EdgeShape Edge(string name, Func<PrimitiveBaseShape> shape)
        {
            return new EdgeShape { Name = name, Shape = shape };
        }

        /// <summary>Hollow as the packed value a script's 0.99 and a viewer's or a hand-made 1.0 give, and the torus hole sizes at and beyond the viewer's limits.</summary>
        public static IEnumerable<EdgeShape> EdgeShapes()
        {
            foreach (float hollow in new[] { 0.95f, 0.96f, 0.99f, 1.0f })
            {
                yield return Edge("hollow " + hollow + " box", () => PrimShapes.Box().Hollow(hollow).Sized(2f, 2f, 2f));
                yield return Edge("hollow " + hollow + " cylinder", () => PrimShapes.Cylinder().Hollow(hollow).Sized(2f, 2f, 2f));
                yield return Edge("hollow " + hollow + " torus", () => PrimShapes.Torus().Hollow(hollow).Sized(2f, 2f, 2f));
                yield return Edge("hollow " + hollow + " prism", () => PrimShapes.Prism().Hollow(hollow).Sized(2f, 2f, 2f));
                yield return Edge("hollow " + hollow + " sphere", () => PrimShapes.Sphere().Hollow(hollow).Sized(2f, 2f, 2f));
            }

            foreach (float x in new[] { 0.01f, 0.04f, 0.05f, 1f })
                foreach (float y in new[] { 0.01f, 0.05f, 0.5f, 1f })
                    yield return Edge("torus hole " + x + ", " + y, () => Torus(x, y));

            yield return Edge("torus hole 0.01, 0.01 hollow 0.99", () => Torus(0.01f, 0.01f).Hollow(0.99f));
            yield return Edge("tube hole 0.01, 0.01", () => Ring(PrimShapes.Tube(), 0.01f, 0.01f));
        }

        private static PrimitiveBaseShape Torus(float holeX, float holeY)
        {
            return Ring(PrimShapes.Torus(), holeX, holeY);
        }

        private static PrimitiveBaseShape Ring(PrimitiveBaseShape shape, float holeX, float holeY)
        {
            shape.PathScaleX = Primitive.PackPathScale(holeX);
            shape.PathScaleY = Primitive.PackPathScale(holeY);
            return shape.Sized(2f, 2f, 2f);
        }

        private static void AssertUsable(PhysicsShape shape, string what)
        {
            Assert.That(shape, Is.Not.Null, what + ": a shape came back");
            Assert.That(shape, Is.Not.SameAs(PhysicsShape.Null), what + ": and it is not the null shape");
            Assert.That(shape.JoltShape, Is.Not.Null, what);

            JoltPhysicsSharp.BoundingBox bounds = shape.JoltShape.LocalBounds;
            foreach (float v in new[] { bounds.Min.X, bounds.Min.Y, bounds.Min.Z, bounds.Max.X, bounds.Max.Y, bounds.Max.Z })
                Assert.That(float.IsFinite(v), Is.True, what + ": bounds are finite: " + bounds.Min + " " + bounds.Max);

            // A 2 m prim: no shape is larger than the prim, the longest side is most of it, and none is flat as a sheet of paper (a torus whose hole size in x is 0.01 is a ring 0.02 m thick: that is
            // what it is, and a body of it must still exist).
            float[] sides = { bounds.Max.X - bounds.Min.X, bounds.Max.Y - bounds.Min.Y, bounds.Max.Z - bounds.Min.Z };
            Assert.That(sides, Has.All.LessThan(2.1f), what + ": no larger than the prim: " + bounds.Min + " " + bounds.Max);
            Assert.That(sides, Has.Some.GreaterThan(1.5f), what + ": and most of its length is there: " + bounds.Min + " " + bounds.Max);
            Assert.That(sides, Has.All.GreaterThan(0.005f), what + ": nothing is flat: " + bounds.Min + " " + bounds.Max);
        }

        [TestCaseSource(nameof(EdgeShapes))]
        public void APhysicalPrimAtTheEdgeOfTheParametersMakesUsableHulls(EdgeShape edge)
        {
            AssertUsable(Mesh(edge.Shape(), true), edge.Name + ", physical");
        }

        [TestCaseSource(nameof(EdgeShapes))]
        public void AStaticPrimAtTheEdgeOfTheParametersMakesAUsableMesh(EdgeShape edge)
        {
            AssertUsable(Mesh(edge.Shape(), false), edge.Name + ", static");
        }

        // Second Life's torus hole sizes are 0.05 to 1 in x and 0.05 to 0.5 in y. Halcyon stores whatever it is given and the visible and static shape follow it, but the decomposition of
        // a physical ring is held to that range: below it (or with y at 1.0 and x at 0.01) the hulls collapse to a sheet a few millimetres thick, a quarter or less of the prim's own wall.

        private static float Thickness(PhysicsShape shape)
        {
            JoltPhysicsSharp.BoundingBox bounds = shape.JoltShape.LocalBounds;
            return bounds.Max.X - bounds.Min.X;
        }

        [TestCase(0.01f, 0.05f)]
        [TestCase(0.01f, 0.5f)]
        [TestCase(0.01f, 1f)]
        [TestCase(0.04f, 0.01f)]
        [TestCase(0.01f, 0.01f)]
        public void APhysicalTorusWithAHoleSizeBelowSecondLifesMinimumHasTheMinimumThickness(float x, float y)
        {
            PrimitiveBaseShape pbs = Torus(x, y);
            byte scaleX = pbs.PathScaleX, scaleY = pbs.PathScaleY;

            PhysicsShape physical = Mesh(pbs, true);

            Assert.That(Thickness(physical), Is.InRange(0.09f, 0.11f), "the wall of a ring of hole size 0.05: " + physical.JoltShape.LocalBounds.Min + " " + physical.JoltShape.LocalBounds.Max);
            Assert.That(pbs.PathScaleX, Is.EqualTo(scaleX), "the prim's own value is not changed");
            Assert.That(pbs.PathScaleY, Is.EqualTo(scaleY), "neither of them");
            Assert.That(Thickness(Mesh(Torus(x, y), false)), Is.EqualTo(2f * x).Within(0.002f), "and the static shape of the same prim still follows what is stored");
        }

        [TestCase(0.05f, 0.05f)]
        [TestCase(0.05f, 0.5f)]
        [TestCase(0.3f, 0.25f)]
        [TestCase(1f, 0.5f)]
        public void APhysicalTorusInsideSecondLifesRangeIsAsItWas(float x, float y)
        {
            PrimitiveBaseShape pbs = Torus(x, y);

            Assert.That(Thickness(Mesh(pbs, true)), Is.EqualTo(Thickness(Mesh(Torus(x, y), false))).Within(0.01f));
        }

        [Test]
        public void ASphereAndALineAreNotHeldToTheRingRange()
        {
            // A sphere's packed path scale is 100 by 100, which for a ring would be a hole size of 1.0 in y; a box's is a taper.
            PrimitiveBaseShape sphere = PrimShapes.Sphere().ProfileCut(0f, 0.5f).Sized(2f, 2f, 2f);
            Assert.That(Halcyon.Physics.Meshing.MeshingStage.HoleSizesInSecondLifesRange(sphere), Is.SameAs(sphere), "a dimpled sphere is untouched");

            PrimitiveBaseShape box = PrimShapes.Box().Taper(0.5f).Sized(2f, 2f, 2f);
            Assert.That(Halcyon.Physics.Meshing.MeshingStage.HoleSizesInSecondLifesRange(box), Is.SameAs(box), "a tapered box is untouched");

            PrimitiveBaseShape ring = PrimShapes.Torus().Sized(2f, 2f, 2f);
            Assert.That(Halcyon.Physics.Meshing.MeshingStage.HoleSizesInSecondLifesRange(ring), Is.SameAs(ring), "a torus in range is untouched");
        }
    }
}

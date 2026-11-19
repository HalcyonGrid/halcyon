using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using JoltPhysicsSharp;
using NUnit.Framework;
using ShapeType = Halcyon.Physics.Manager.ShapeType;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// Which collision shape each prim family gets, and how well a convex shape fills the prim's
    /// own volume and no more: the visual mesh is the oracle, and the points of a grid across its
    /// bounds are asked whether they are inside the prim and whether they are inside the shape.
    /// </summary>
    public partial class ShapeAndMeshingTests
    {
        private sealed class Coverage
        {
            public int Inside, InsideAndSolid, Outside, OutsideButSolid;

            /// <summary>The part of the prim's volume the shape holds.</summary>
            public double Filled { get { return Inside == 0 ? 1.0 : (double)InsideAndSolid / Inside; } }

            /// <summary>The part of the empty space in the prim's bounds the shape wrongly holds.</summary>
            public double Surplus { get { return Outside == 0 ? 0.0 : (double)OutsideButSolid / Outside; } }
        }

        /// <summary>
        /// A convex shape or a compound of them, probed with a tiny sphere at each point (a triangle
        /// mesh has no inside to probe, so this is for hulls).
        /// </summary>
        private Coverage Probe(PrimitiveBaseShape pbs, PhysicsShape shape)
        {
            PrimOracle oracle = PrimOracle.Of(pbs);
            Vector3 at = new Vector3(100f, 100f, Ground + 50f);
            BodyID body = Place(shape.JoltShape, at);

            Coverage coverage = new Coverage();
            using (SphereShape probe = new SphereShape(0.005f))
            {
                List<CollideShapeResult> hits = new List<CollideShapeResult>();
                Vector3 min = oracle.Min, max = oracle.Max;
                const float step = 0.1f;
                for (float x = min.X + step / 2; x < max.X; x += step)
                    for (float y = min.Y + step / 2; y < max.Y; y += step)
                        for (float z = min.Z + step / 2; z < max.Z; z += step)
                        {
                            Vector3 local = new Vector3(x, y, z);
                            bool inPrim = oracle.Contains(local);

                            hits.Clear();
                            m_world.Overlap(probe, at + local, Quaternion.Identity, hits);
                            bool inShape = hits.Any(h => h.BodyID2 == body);

                            if (inPrim) { coverage.Inside++; if (inShape) coverage.InsideAndSolid++; }
                            else { coverage.Outside++; if (inShape) coverage.OutsideButSolid++; }
                        }
            }

            return coverage;
        }

        private static PrimitiveBaseShape Family(string family)
        {
            switch (family)
            {
                case "box": return PrimShapes.Box();
                case "sphere": return PrimShapes.Sphere();
                case "cube twisted": return PrimShapes.Box().Twist(0.5f);
                case "cube hollow": return PrimShapes.Box().Hollow(0.5f);
                case "cube tapered": return PrimShapes.Box().Taper(0.5f);
                case "cube path cut": return PrimShapes.Box().Cut(0.25f, 0.75f);
                case "cylinder": return PrimShapes.Cylinder();
                case "prism": return PrimShapes.Prism();
                case "torus": return PrimShapes.Torus();
                case "sphere dimpled": return PrimShapes.Sphere().ProfileCut(0f, 0.5f);
                default: throw new ArgumentException(family);
            }
        }

        /// <summary>
        /// The shape type for each prim family, static and physical, as the physics layer decides
        /// today: a static prim is a triangle mesh (solid from both sides, concave where the prim is)
        /// unless it is a plain box or sphere; a physical one is a plain box or sphere, or a set of
        /// convex hulls from the Ratcliff decomposer.
        /// </summary>
        [TestCase("box", ShapeType.PrimitiveBox, ShapeType.PrimitiveBox)]
        [TestCase("sphere", ShapeType.PrimitiveSphere, ShapeType.PrimitiveSphere)]
        [TestCase("cube twisted", ShapeType.TriMesh, ShapeType.DecomposedConvexHulls)]
        [TestCase("cube hollow", ShapeType.TriMesh, ShapeType.DecomposedConvexHulls)]
        [TestCase("cube tapered", ShapeType.TriMesh, ShapeType.DecomposedConvexHulls)]
        [TestCase("cube path cut", ShapeType.TriMesh, ShapeType.DecomposedConvexHulls)]
        [TestCase("cylinder", ShapeType.TriMesh, ShapeType.DecomposedConvexHulls)]
        [TestCase("prism", ShapeType.TriMesh, ShapeType.DecomposedConvexHulls)]
        [TestCase("torus", ShapeType.TriMesh, ShapeType.DecomposedConvexHulls)]
        [TestCase("sphere dimpled", ShapeType.TriMesh, ShapeType.DecomposedConvexHulls)]
        public void EachPrimFamilyGetsItsShapeType(string family, ShapeType whenStatic, ShapeType whenPhysical)
        {
            Assert.That(Mesh(Family(family).Sized(2f, 2f, 2f), false).Type, Is.EqualTo(whenStatic), "static");
            Assert.That(Mesh(Family(family).Sized(2f, 2f, 2f), true).Type, Is.EqualTo(whenPhysical), "physical");
        }

        [Test]
        public void ADecomposedPhysicalHollowCubeKeepsItsHoleMostlyOpen()
        {
            // The decomposer approximates the hollow with hulls; one hull would fill the hole entirely.
            PrimitiveBaseShape pbs = PrimShapes.Box().Hollow(0.8f).Sized(2f, 2f, 2f);
            Coverage decomposed = Probe(pbs, Mesh(pbs, true));
            Coverage singleHull = Probe(pbs, PhysicsShape.CreateSingleConvex(PrimOracle.Of(pbs).Verts, 1UL));

            Assert.That(singleHull.Surplus, Is.EqualTo(1.0).Within(0.01), "one hull fills the hole entirely");
            Assert.That(decomposed.Surplus, Is.LessThan(0.5), "the decomposition leaves most of the hole open");
            Assert.That(decomposed.Filled, Is.GreaterThan(0.9), "and holds the wall");
        }
    }
}

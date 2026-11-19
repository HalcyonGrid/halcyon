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
    /// How well a prim's collision shape fills the prim's own volume and no more: the visual mesh
    /// is the oracle, and points of a grid across its bounds are asked whether they are inside the
    /// prim and whether they are inside the shape.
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
        /// A convex shape or a compound of them at the origin's far side from the ground, probed with a
        /// small sphere (a triangle mesh has no inside to probe, so this is for hulls).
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

        [Test]
        public void TwcScratchCoverage()
        {
            (string, PrimitiveBaseShape)[] shapes =
            {
                ("hollow box .5", PrimShapes.Box().Hollow(0.5f).Sized(2f, 2f, 2f)),
                ("hollow box .8", PrimShapes.Box().Hollow(0.8f).Sized(2f, 2f, 2f)),
                ("box twist .5", PrimShapes.Box().Twist(0.5f).Sized(2f, 2f, 2f)),
                ("box twist 1", PrimShapes.Box().Twist(1f).Sized(2f, 2f, 2f)),
                ("box path cut", PrimShapes.Box().Cut(0.25f, 0.75f).Sized(2f, 2f, 2f)),
                ("cyl profile cut", PrimShapes.Cylinder().ProfileCut(0.25f, 0.75f).Sized(2f, 2f, 2f)),
                ("cyl hollow .5", PrimShapes.Cylinder().Hollow(0.5f).Sized(2f, 2f, 2f)),
                ("torus", PrimShapes.Torus().Sized(2f, 2f, 2f)),
                ("torus twist", PrimShapes.Torus().Twist(0.5f).Sized(2f, 2f, 2f)),
                ("sphere dimple", PrimShapes.Sphere().ProfileCut(0f, 0.5f).Sized(2f, 2f, 2f)),
                ("tube hollow cut", PrimShapes.Tube().Hollow(0.3f).Cut(0f, 0.75f).Sized(2f, 2f, 2f)),
                ("prism hollow", PrimShapes.Prism().Hollow(0.4f).Sized(2f, 2f, 2f)),
                ("box tapered", PrimShapes.Box().Taper(0.5f).Sized(2f, 2f, 2f)),
            };

            foreach ((string name, PrimitiveBaseShape pbs) in shapes)
            {
                foreach (bool dynamic in new[] { true })
                {
                    PhysicsShape shape = Mesh(pbs, dynamic);
                    Coverage c = Probe(pbs, shape);
                    TestContext.Out.WriteLine("{0,-18} dynamic {1,-5} {2,-22} hulls {3,3} filled {4,5:P0} surplus {5,5:P0}", name, dynamic, shape.Type, shape.Complexity, c.Filled, c.Surplus);
                }
            }
        }
    }
}

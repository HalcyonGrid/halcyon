using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using Halcyon.Physics.Meshing;
using LibreMetaverse;
using LmVector3 = LibreMetaverse.Vector3;
using Vector3 = System.Numerics.Vector3;

namespace Halcyon.Physics.Tests
{
    /// <summary>
    /// The visual mesh of a prim, the oracle the solidity tests compare the physics shape with: the
    /// same prim mesher the physics layer uses, at the highest detail, scaled by the prim's size.
    /// </summary>
    internal sealed class PrimOracle
    {
        public Vector3[] Verts;
        public int[] Indexes;

        public int TriangleCount { get { return Indexes.Length / 3; } }

        /// <summary>
        /// The mesher's mesh for a prim shape. Every shape built here is made by hand with the
        /// parameters the viewer's build floater (and the seed world) set, so no asset is read.
        /// </summary>
        public static PrimOracle Of(PrimitiveBaseShape pbs)
        {
            MeshingResult result = new Meshmerizer().CreateMeshFromPrimMesher("oracle", pbs, pbs.Scale, MeshingStage.SCULPT_MESH_LOD, ShapeType.TriMesh, true);
            IMesh mesh = result.TriMesh;
            LmVector3[] verts = mesh.getVertexListAsArray();
            return new PrimOracle
            {
                Verts = verts.Select(v => new Vector3(v.X, v.Y, v.Z)).ToArray(),
                Indexes = mesh.getIndexListAsInt(),
            };
        }

        public Vector3 Min { get { return Verts.Aggregate(Vector3.Min); } }

        public Vector3 Max { get { return Verts.Aggregate(Vector3.Max); } }

        /// <summary>Positive when the triangles wind counter-clockwise seen from outside, which is what Jolt takes as the front.</summary>
        public double SignedVolume()
        {
            double volume = 0;
            for (int i = 0; i < Indexes.Length; i += 3)
                volume += Vector3.Dot(Verts[Indexes[i]], Vector3.Cross(Verts[Indexes[i + 1]], Verts[Indexes[i + 2]])) / 6.0;
            return volume;
        }

        /// <summary>
        /// The number of edges with no partner running the other way: zero for a closed surface wound
        /// the same way throughout.
        /// </summary>
        public int OpenEdges()
        {
            HashSet<(int, int)> edges = new HashSet<(int, int)>();
            for (int i = 0; i < Indexes.Length; i += 3)
                for (int k = 0; k < 3; k++)
                    edges.Add((Indexes[i + k], Indexes[i + (k + 1) % 3]));

            return edges.Count(e => !edges.Contains((e.Item2, e.Item1)));
        }

        /// <summary>Whether a point is inside the surface: a ray's crossings, odd when inside. Three rays vote, so a ray along an edge cannot decide it.</summary>
        public bool Contains(Vector3 point)
        {
            Vector3[] directions =
            {
                Vector3.Normalize(new Vector3(0.3719f, 0.5233f, 0.7676f)),
                Vector3.Normalize(new Vector3(-0.6143f, 0.2917f, -0.7351f)),
                Vector3.Normalize(new Vector3(0.1127f, -0.8321f, 0.5417f)),
            };

            int inside = directions.Count(d => Crossings(point, d) % 2 == 1);
            return inside >= 2;
        }

        private int Crossings(Vector3 origin, Vector3 direction)
        {
            int count = 0;
            for (int i = 0; i < Indexes.Length; i += 3)
            {
                Vector3 a = Verts[Indexes[i]], b = Verts[Indexes[i + 1]], c = Verts[Indexes[i + 2]];

                // Moller-Trumbore
                Vector3 e1 = b - a, e2 = c - a;
                Vector3 p = Vector3.Cross(direction, e2);
                float det = Vector3.Dot(e1, p);
                if (Math.Abs(det) < 1e-9f) continue;

                float inv = 1f / det;
                Vector3 t = origin - a;
                float u = Vector3.Dot(t, p) * inv;
                if (u < 0f || u > 1f) continue;

                Vector3 q = Vector3.Cross(t, e1);
                float v = Vector3.Dot(direction, q) * inv;
                if (v < 0f || u + v > 1f) continue;

                if (Vector3.Dot(e2, q) * inv > 0f) count++;
            }

            return count;
        }
    }
}

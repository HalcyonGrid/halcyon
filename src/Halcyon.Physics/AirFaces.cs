using System;
using System.Collections.Generic;
using System.Numerics;

namespace Halcyon.Physics
{
    /// <summary>
    /// One face of a body for the air model (ADR physics/0007 item 3): a flat plate of an area, an outward normal and a centre, in the body's frame.
    /// </summary>
    internal struct AirFace
    {
        public Vector3 Centre;
        public Vector3 Normal;
        public float Area;
    }

    /// <summary>
    /// The faces the air model sees: those of a body's convex hulls, with nearly coplanar triangles merged into one face and, past a budget, the neighbours whose normals are closest merged until the
    /// budget is met. The cost of the model is about 0.17 us a face a step (spike S4), so a body has at most <see cref="MaxFacesPerBody"/>.
    /// </summary>
    internal static class AirFaceBuilder
    {
        /// <summary>The most faces a body has: the coarse sphere hull of spike S4 had 48 and landed 4.6% from the handbook's drag of a sphere.</summary>
        public const int MaxFacesPerBody = 48;

        /// <summary>Triangles whose normals differ by less than this (cos 2 degrees) are one flat face.</summary>
        private const float CoplanarCosine = 0.99939f;

        /// <summary>Faces are never merged past this angle (cos 70 degrees): the average of two opposed normals is no normal.</summary>
        private const float MergeLimitCosine = 0.342f;

        public static List<AirFace> BoxFaces(Vector3 halfExtents)
        {
            List<AirFace> faces = new List<AirFace>(6);
            Vector3[] axes = { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
            float[] h = { halfExtents.X, halfExtents.Y, halfExtents.Z };
            for (int i = 0; i < 3; i++)
            {
                float area = 4f * h[(i + 1) % 3] * h[(i + 2) % 3];
                faces.Add(new AirFace { Centre = axes[i] * h[i], Normal = axes[i], Area = area });
                faces.Add(new AirFace { Centre = -axes[i] * h[i], Normal = -axes[i], Area = area });
            }

            return faces;
        }

        /// <summary>The points of a sphere as the mesher draws one (24 slices, 12 stacks): its hull is what a sphere's faces are made from.</summary>
        public static Vector3[] SpherePoints(float radius, int slices = 24, int stacks = 12)
        {
            List<Vector3> points = new List<Vector3>();
            points.Add(new Vector3(0f, 0f, radius));
            points.Add(new Vector3(0f, 0f, -radius));
            for (int j = 1; j < stacks; j++)
            {
                double theta = Math.PI * j / stacks;
                for (int i = 0; i < slices; i++)
                {
                    double phi = 2 * Math.PI * i / slices;
                    points.Add(new Vector3((float)(radius * Math.Sin(theta) * Math.Cos(phi)), (float)(radius * Math.Sin(theta) * Math.Sin(phi)), (float)(radius * Math.Cos(theta))));
                }
            }

            return points.ToArray();
        }

        /// <summary>
        /// The faces of the convex hull of the points: flat faces (coplanar triangles merged), and past <paramref name="budget"/> the nearest-normalled neighbours merged until it is met.
        /// Null when the points make no hull (fewer than four, or all in a plane).
        /// </summary>
        public static List<AirFace> FromHull(Vector3[] points, int budget)
        {
            return FromHulls(new List<Vector3[]> { points }, budget);
        }

        /// <summary>The faces of several hulls together under one budget (a decomposed shape). Null when none of them makes a hull.</summary>
        public static List<AirFace> FromHulls(List<Vector3[]> hulls, int budget)
        {
            List<Vector3> allVertices = new List<Vector3>();
            List<int[]> allTriangles = new List<int[]>();
            foreach (Vector3[] points in hulls)
            {
                List<Vector3> vertices;
                List<int[]> triangles;
                if (!Hull(points, out vertices, out triangles)) continue;

                int offset = allVertices.Count;
                allVertices.AddRange(vertices);
                foreach (int[] t in triangles) allTriangles.Add(new[] { t[0] + offset, t[1] + offset, t[2] + offset });
            }

            return allTriangles.Count == 0 ? null : Merge(allVertices, allTriangles, budget);
        }

        private sealed class HullTriangle
        {
            public int A, B, C;
            public Vector3 Normal;
            public float Offset;
            public bool Dead;
        }

        private static HullTriangle MakeTriangle(List<Vector3> v, int a, int b, int c)
        {
            Vector3 n = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
            float length = n.Length();
            n = length > 0f ? n / length : Vector3.UnitZ;
            return new HullTriangle { A = a, B = b, C = c, Normal = n, Offset = Vector3.Dot(n, v[a]) };
        }

        /// <summary>The incremental convex hull: a tetrahedron of extreme points, then every point outside it replaces the faces it sees by a cone to the horizon.</summary>
        private static bool Hull(Vector3[] input, out List<Vector3> vertices, out List<int[]> triangles)
        {
            vertices = null;
            triangles = null;
            if (input == null || input.Length < 4) return false;

            Vector3 min = input[0], max = input[0];
            foreach (Vector3 p in input)
            {
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }

            float scale = Math.Max(Math.Max(max.X - min.X, max.Y - min.Y), max.Z - min.Z);
            if (!(scale > 0f)) return false;
            float eps = scale * 1e-5f;

            // the distinct points
            List<Vector3> v = new List<Vector3>(input.Length);
            HashSet<(long, long, long)> seen = new HashSet<(long, long, long)>();
            foreach (Vector3 p in input)
            {
                var key = ((long)Math.Round(p.X / eps), (long)Math.Round(p.Y / eps), (long)Math.Round(p.Z / eps));
                if (seen.Add(key)) v.Add(p);
            }

            if (v.Count < 4) return false;

            // the first tetrahedron: the two extremes in x, the point farthest from their line, the point farthest from that plane
            int i0 = 0, i1 = 0;
            for (int i = 1; i < v.Count; i++)
            {
                if (v[i].X < v[i0].X) i0 = i;
                if (v[i].X > v[i1].X) i1 = i;
            }

            if (i0 == i1) i1 = (i0 + 1) % v.Count;
            Vector3 axis = v[i1] - v[i0];
            int i2 = -1;
            float best = eps;
            for (int i = 0; i < v.Count; i++)
            {
                float d = Vector3.Cross(v[i] - v[i0], axis).Length() / Math.Max(axis.Length(), 1e-12f);
                if (d > best) { best = d; i2 = i; }
            }

            if (i2 < 0) return false;

            Vector3 planeNormal = Vector3.Normalize(Vector3.Cross(v[i1] - v[i0], v[i2] - v[i0]));
            int i3 = -1;
            best = eps;
            for (int i = 0; i < v.Count; i++)
            {
                float d = Math.Abs(Vector3.Dot(planeNormal, v[i] - v[i0]));
                if (d > best) { best = d; i3 = i; }
            }

            if (i3 < 0) return false;

            Vector3 centre = (v[i0] + v[i1] + v[i2] + v[i3]) * 0.25f;
            List<HullTriangle> faces = new List<HullTriangle>();
            int[][] seeds = { new[] { i0, i1, i2 }, new[] { i0, i1, i3 }, new[] { i0, i2, i3 }, new[] { i1, i2, i3 } };
            foreach (int[] s in seeds)
            {
                HullTriangle t = MakeTriangle(v, s[0], s[1], s[2]);
                if (Vector3.Dot(t.Normal, centre) - t.Offset > 0f)
                    t = MakeTriangle(v, s[0], s[2], s[1]);
                faces.Add(t);
            }

            for (int p = 0; p < v.Count; p++)
            {
                if (p == i0 || p == i1 || p == i2 || p == i3) continue;

                List<HullTriangle> visible = new List<HullTriangle>();
                foreach (HullTriangle f in faces)
                    if (Vector3.Dot(f.Normal, v[p]) - f.Offset > eps) visible.Add(f);

                if (visible.Count == 0) continue;

                HashSet<(int, int)> edges = new HashSet<(int, int)>();
                foreach (HullTriangle f in visible)
                {
                    edges.Add((f.A, f.B));
                    edges.Add((f.B, f.C));
                    edges.Add((f.C, f.A));
                    f.Dead = true;
                }

                faces.RemoveAll(f => f.Dead);
                foreach ((int a, int b) in edges)
                {
                    if (edges.Contains((b, a))) continue;   // an inner edge of the visible patch
                    faces.Add(MakeTriangle(v, a, b, p));
                }
            }

            vertices = v;
            triangles = new List<int[]>(faces.Count);
            foreach (HullTriangle f in faces) triangles.Add(new[] { f.A, f.B, f.C });
            return triangles.Count >= 4;
        }

        private sealed class Group
        {
            public float Area;
            public Vector3 NormalSum;
            public Vector3 CentreSum;
            public HashSet<int> Neighbours = new HashSet<int>();
            public bool Dead;

            public Vector3 Normal
            {
                get { float l = NormalSum.Length(); return l > 0f ? NormalSum / l : Vector3.UnitZ; }
            }
        }

        private static List<AirFace> Merge(List<Vector3> v, List<int[]> triangles, int budget)
        {
            List<Group> groups = new List<Group>(triangles.Count);
            Dictionary<(int, int), int> edgeOwner = new Dictionary<(int, int), int>();
            for (int t = 0; t < triangles.Count; t++)
            {
                int[] tri = triangles[t];
                Vector3 cross = Vector3.Cross(v[tri[1]] - v[tri[0]], v[tri[2]] - v[tri[0]]);
                float area = 0.5f * cross.Length();
                Vector3 n = area > 0f ? cross / (2f * area) : Vector3.UnitZ;
                groups.Add(new Group { Area = area, NormalSum = n * area, CentreSum = (v[tri[0]] + v[tri[1]] + v[tri[2]]) / 3f * area });
                for (int e = 0; e < 3; e++)
                    edgeOwner[(tri[e], tri[(e + 1) % 3])] = t;
            }

            foreach (KeyValuePair<(int, int), int> edge in edgeOwner)
            {
                int other;
                if (edgeOwner.TryGetValue((edge.Key.Item2, edge.Key.Item1), out other) && other != edge.Value)
                    groups[edge.Value].Neighbours.Add(other);
            }

            int count = groups.Count;

            void Join(int keep, int drop)
            {
                Group a = groups[keep], b = groups[drop];
                a.Area += b.Area;
                a.NormalSum += b.NormalSum;
                a.CentreSum += b.CentreSum;
                foreach (int n in b.Neighbours)
                {
                    if (n == keep) continue;
                    a.Neighbours.Add(n);
                    groups[n].Neighbours.Remove(drop);
                    groups[n].Neighbours.Add(keep);
                }

                a.Neighbours.Remove(drop);
                b.Dead = true;
                b.Neighbours.Clear();
                count--;
            }

            // flat faces: neighbours whose normals agree to two degrees
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int i = 0; i < groups.Count; i++)
                {
                    if (groups[i].Dead) continue;
                    foreach (int j in new List<int>(groups[i].Neighbours))
                    {
                        if (groups[j].Dead || j == i) continue;
                        if (Vector3.Dot(groups[i].Normal, groups[j].Normal) > CoplanarCosine)
                        {
                            Join(i, j);
                            merged = true;
                        }
                    }
                }
            }

            // past the budget: the neighbours whose normals are nearest, as far as the limit allows
            while (count > budget)
            {
                int bestA = -1, bestB = -1;
                float bestDot = MergeLimitCosine;
                for (int i = 0; i < groups.Count; i++)
                {
                    if (groups[i].Dead) continue;
                    foreach (int j in groups[i].Neighbours)
                    {
                        if (j <= i) continue;
                        float dot = Vector3.Dot(groups[i].Normal, groups[j].Normal);
                        if (dot > bestDot) { bestDot = dot; bestA = i; bestB = j; }
                    }
                }

                if (bestA < 0) break;
                Join(bestA, bestB);
            }

            List<AirFace> faces = new List<AirFace>(count);
            foreach (Group g in groups)
            {
                if (g.Dead || !(g.Area > 0f)) continue;
                faces.Add(new AirFace { Area = g.Area, Normal = g.Normal, Centre = g.CentreSum / g.Area });
            }

            if (faces.Count > budget)
            {
                faces.Sort((a, b) => b.Area.CompareTo(a.Area));
                faces.RemoveRange(budget, faces.Count - budget);
            }

            return faces;
        }
    }
}

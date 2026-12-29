/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using JoltPhysicsSharp;
using Halcyon.Physics.Manager;
using ShapeType = Halcyon.Physics.Manager.ShapeType;
using Shape = JoltPhysicsSharp.Shape;

namespace Halcyon.Physics
{
    /// <summary>
    /// Represents a shape that can be applied to a prim. Shapes can be broken down as a set
    /// of convex hulls, a single triangle mesh, or a single primitive (box or sphere).
    /// </summary>
    /// <remarks>
    /// Under PhysX a shape was a list of engine geometries that the prim attached to its actor
    /// one by one, each with its own material. With Jolt it is one engine <see cref="Shape"/>
    /// per prim (a box, a sphere, a convex hull, a mesh, or a static compound of hulls), centred
    /// on the prim and in the prim's own frame. A linkset puts each prim's shape into its body's
    /// compound as one sub-shape, and the part's material is looked up from that sub-shape in the
    /// contact callback. Jolt shapes are immutable and reference counted, so one instance is
    /// shared by every prim with the same mesh, as the PhysX geometries were.
    ///
    /// The geometry the shape was built from (hull points, triangle lists) is kept so that it can
    /// be serialized for crossings. Nothing engine-specific is cached or serialized.
    /// </remarks>
    internal class PhysicsShape : IDisposable
    {
        /// <summary>
        /// Jolt rounds convex shapes by this much by default, which would make a 1 cm prim float
        /// and roll. Each shape gets the smaller of this and a tenth of its smallest half extent.
        /// </summary>
        public const float MAX_CONVEX_RADIUS = 0.05f;

        /// <summary>The density Jolt gives a convex shape unless told otherwise (kg/m^3)</summary>
        public const float JOLT_DEFAULT_DENSITY = 1000.0f;

        private static readonly byte[] SERIALIZATION_MAGIC = { (byte)'J', (byte)'L', (byte)'S', (byte)'1' };

        private Shape _joltShape;

        private List<Vector3[]> _hullPoints;
        private Vector3[] _triVerts;
        private int[] _triIndexes;

        private ShapeType _shapeType;

        private ulong _shapeHash;

        private int _refCount;

        public ulong Hash
        {
            get { return _shapeHash; }
        }

        public ShapeType Type
        {
            get
            {
                return _shapeType;
            }
        }

        /// <summary>
        /// The engine shape, in the prim's frame. Null for <see cref="ShapeType.Null"/>.
        /// </summary>
        public Shape JoltShape
        {
            get { return _joltShape; }
        }

        public bool HasRefs
        {
            get
            {
                return _refCount > 0;
            }
        }

        /// <summary>
        /// The physics complexity of this shape in convex hull count
        /// </summary>
        public int Complexity { get; set; }

        /// <summary>
        /// The volume that has mass, in m^3 at the shape's size, for a hollow prim whose hulls enclose its hollow: the prim's hollowed volume (ADR physics/0007, reading j). 0 when the hulls are
        /// the volume (a solid prim, or a shape that was not asked). Set once, on the meshing thread, before the shape is handed out; not serialized: a shape that crossed a border gets it again
        /// from the prim's own parameters.
        /// </summary>
        public float MassVolume { get; internal set; }

        private Vector3[] _innerPoints;

        /// <summary>A point inside each solid piece of the shape, in the shape's frame (m): the middle of a box or a sphere, the mean of the corners of each hull. Computed once.</summary>
        internal Vector3[] InnerPoints
        {
            get
            {
                if (_innerPoints != null) return _innerPoints;
                if (_hullPoints == null || _hullPoints.Count == 0) return _innerPoints = new[] { Vector3.Zero };

                Vector3[] points = new Vector3[_hullPoints.Count];
                for (int i = 0; i < points.Length; i++)
                {
                    Vector3 sum = Vector3.Zero;
                    foreach (Vector3 corner in _hullPoints[i]) sum += corner;
                    points[i] = sum / _hullPoints[i].Length;
                }

                return _innerPoints = points;
            }
        }

        private bool? _isRound;
        private float _roundRadius;
        private readonly Dictionary<int, AirFace[]> _airFaces = new Dictionary<int, AirFace[]>();

        /// <summary>The mean distance of a round shape's points from the middle of its box (m); 0 for a shape that is not round.</summary>
        public float RoundRadius
        {
            get
            {
                bool round = IsRound;
                return round ? _roundRadius : 0f;
            }
        }

        /// <summary>
        /// The faces of this shape for the air model, in the shape's frame, within <paramref name="budget"/>: a box's six, a sphere's from its hull, the hulls' otherwise (coplanar triangles merged, then the
        /// nearest neighbours up to the budget). Empty for a mesh or no shape (those are static). Cached by budget.
        /// </summary>
        public AirFace[] AirFaces(int budget)
        {
            lock (_airFaces)
            {
                AirFace[] cached;
                if (_airFaces.TryGetValue(budget, out cached)) return cached;

                List<AirFace> faces = null;
                if (_joltShape != null)
                {
                    switch (_shapeType)
                    {
                        case ShapeType.PrimitiveBox:
                            BoxShape box = _joltShape as BoxShape;
                            if (box != null) faces = AirFaceBuilder.BoxFaces(box.HalfExtent);
                            break;

                        case ShapeType.PrimitiveSphere:
                            SphereShape sphere = _joltShape as SphereShape;
                            if (sphere != null) faces = AirFaceBuilder.FromHull(AirFaceBuilder.SpherePoints(sphere.Radius), budget);
                            break;

                        case ShapeType.SingleConvex:
                        case ShapeType.DecomposedConvexHulls:
                            if (_hullPoints != null) faces = AirFaceBuilder.FromHulls(_hullPoints, budget);
                            break;
                    }
                }

                AirFace[] result = faces == null ? new AirFace[0] : faces.ToArray();
                _airFaces[budget] = result;
                return result;
            }
        }

        /// <summary>
        /// Whether the shape is nearly round (a ball): a sphere, or hulls whose every point lies within 10% of one radius from the middle of their box (a hollowed or cut sphere, a coarse ball). Only a round
        /// body has rolling resistance and a Magnus force (ADR physics/0007 items 3 and 5); a cube, whose box has equal sides, is not round. Computed once.
        /// </summary>
        public bool IsRound
        {
            get
            {
                if (_isRound.HasValue) return _isRound.Value;

                bool round = false;
                if (_shapeType == ShapeType.PrimitiveSphere)
                {
                    round = true;
                    SphereShape sphere = _joltShape as SphereShape;
                    _roundRadius = sphere != null ? sphere.Radius : 0f;
                }
                else if (_hullPoints != null && _hullPoints.Count > 0)
                {
                    Vector3 min = new Vector3(float.MaxValue), max = new Vector3(float.MinValue);
                    foreach (Vector3[] hull in _hullPoints)
                        foreach (Vector3 p in hull)
                        {
                            min = Vector3.Min(min, p);
                            max = Vector3.Max(max, p);
                        }

                    Vector3 middle = (min + max) * 0.5f;
                    float smallest = float.MaxValue, largest = 0f;
                    foreach (Vector3[] hull in _hullPoints)
                        foreach (Vector3 p in hull)
                        {
                            float radius = (p - middle).Length();
                            smallest = Math.Min(smallest, radius);
                            largest = Math.Max(largest, radius);
                        }

                    round = largest > 0f && (largest - smallest) <= 0.1f * (largest + smallest);
                    _roundRadius = 0.5f * (largest + smallest);
                }

                _isRound = round;
                return round;
            }
        }

        /// <summary>The centre of the volume of <see cref="MassVolume"/>, in the shape's frame (m). Only meaningful when <see cref="MassVolume"/> is above 0.</summary>
        public Vector3 MassCentre { get; internal set; }

        /// <summary>The inertia tensor of that volume about <see cref="MassCentre"/> at a density of 1 kg/m^3, in the shape's frame (kg m^2 per kg/m^3: row, column). Null when <see cref="MassVolume"/> is 0.</summary>
        public double[,] MassInertia { get; internal set; }

        /// <summary>
        /// Measures a closed triangle mesh as a solid: its volume, the centre of that volume and its inertia tensor about the centre at unit density (signed tetrahedra with the origin: the volume of
        /// each, the sums of x_i x_j over each, which are V/20 times the sum of the corners' outer products plus the outer product of their sum). A hollow prim's mesh has its hollow as an inward-facing
        /// surface, so the cavity subtracts itself.
        /// </summary>
        internal static bool MeasureMesh(Vector3[] verts, int[] indexes, out float volume, out Vector3 centre, out double[,] inertia)
        {
            volume = 0f;
            centre = Vector3.Zero;
            inertia = null;

            double v = 0, mx = 0, my = 0, mz = 0;
            double[,] c = new double[3, 3];
            for (int t = 0; t + 2 < indexes.Length; t += 3)
            {
                Vector3 a = verts[indexes[t]], b = verts[indexes[t + 1]], d = verts[indexes[t + 2]];
                double tv = Vector3.Dot(a, Vector3.Cross(b, d)) / 6.0;
                v += tv;
                mx += tv * (a.X + b.X + d.X) / 4.0;
                my += tv * (a.Y + b.Y + d.Y) / 4.0;
                mz += tv * (a.Z + b.Z + d.Z) / 4.0;

                double[][] p = { new double[] { a.X, a.Y, a.Z }, new double[] { b.X, b.Y, b.Z }, new double[] { d.X, d.Y, d.Z } };
                double[] sum = { p[0][0] + p[1][0] + p[2][0], p[0][1] + p[1][1] + p[2][1], p[0][2] + p[1][2] + p[2][2] };
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        c[i, j] += tv / 20.0 * (p[0][i] * p[0][j] + p[1][i] * p[1][j] + p[2][i] * p[2][j] + sum[i] * sum[j]);
            }

            // a mesh wound inside out has a negative volume: take it the right way
            if (v < 0)
            {
                v = -v; mx = -mx; my = -my; mz = -mz;
                for (int i = 0; i < 3; i++)
                    for (int j = 0; j < 3; j++)
                        c[i, j] = -c[i, j];
            }

            if (!(v > 1e-9) || double.IsNaN(v)) return false;

            double[] cm = { mx / v, my / v, mz / v };
            double[,] about = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    about[i, j] = c[i, j] - v * cm[i] * cm[j];

            double trace = about[0, 0] + about[1, 1] + about[2, 2];
            inertia = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    inertia[i, j] = (i == j ? trace : 0.0) - about[i, j];

            volume = (float)v;
            centre = new Vector3((float)cm[0], (float)cm[1], (float)cm[2]);
            return true;
        }

        public static readonly PhysicsShape Null = new PhysicsShape();

        public PhysicsShape()
        {
            _shapeType = ShapeType.Null;
        }

        private PhysicsShape(Shape shape, ShapeType shapeType, ulong meshHash, int complexity)
        {
            _joltShape = shape;
            _shapeType = shapeType;
            _shapeHash = meshHash;
            Complexity = complexity;
        }

        /// <summary>
        /// A box, given its full size (a prim's scale).
        /// </summary>
        public static PhysicsShape CreateBox(Vector3 size, ulong meshHash)
        {
            Vector3 halfExtents = size * 0.5f;
            return new PhysicsShape(new BoxShape(halfExtents, ConvexRadiusFor(halfExtents)), ShapeType.PrimitiveBox, meshHash, 1);
        }

        /// <summary>
        /// A sphere, given its diameter.
        /// </summary>
        public static PhysicsShape CreateSphere(float diameter, ulong meshHash)
        {
            return new PhysicsShape(new SphereShape(diameter * 0.5f), ShapeType.PrimitiveSphere, meshHash, 1);
        }

        /// <summary>
        /// One convex hull of a point cloud (the points need not be a hull already).
        /// </summary>
        /// <exception cref="JoltSdkException">The points do not make a hull (fewer than four, or all in one plane).</exception>
        public static PhysicsShape CreateSingleConvex(Vector3[] points, ulong meshHash)
        {
            PhysicsShape shape = new PhysicsShape(CreateHull(points), ShapeType.SingleConvex, meshHash, 1);
            shape._hullPoints = new List<Vector3[]> { points };
            return shape;
        }

        /// <summary>
        /// A set of convex hulls approximating a concave shape, for physical objects.
        /// </summary>
        /// <exception cref="JoltSdkException">One of the hulls could not be built.</exception>
        public static PhysicsShape CreateConvexSet(List<Vector3[]> hulls, ulong meshHash)
        {
            if (hulls.Count == 0)
                throw new JoltSdkException("A convex set needs at least one hull");

            Shape shape;
            if (hulls.Count == 1)
            {
                shape = CreateHull(hulls[0]);
            }
            else
            {
                StaticCompoundShapeSettings compound = new StaticCompoundShapeSettings();
                List<Shape> parts = new List<Shape>(hulls.Count);

                try
                {
                    foreach (Vector3[] hull in hulls)
                    {
                        Shape part = CreateHull(hull);
                        parts.Add(part);
                        compound.AddShape(Vector3.Zero, Quaternion.Identity, part);
                    }

                    shape = new StaticCompoundShape(compound);
                }
                finally
                {
                    // The compound holds its own references to its parts.
                    foreach (Shape part in parts)
                        part.Dispose();
                    compound.Dispose();
                }
            }

            PhysicsShape physicsShape = new PhysicsShape(shape, ShapeType.DecomposedConvexHulls, meshHash, hulls.Count);
            physicsShape._hullPoints = hulls;
            return physicsShape;
        }

        /// <summary>
        /// A triangle mesh. Only for static and kinematic objects: Jolt, like PhysX, does not
        /// simulate a dynamic body with a mesh shape.
        /// </summary>
        /// <exception cref="JoltSdkException">The mesh is empty or its index list is not whole triangles.</exception>
        public static PhysicsShape CreateTriMesh(Vector3[] verts, int[] indexes, ulong meshHash)
        {
            if (verts.Length == 0 || indexes.Length == 0 || indexes.Length % 3 != 0)
                throw new JoltSdkException("Invalid triangle mesh description");

            // Every triangle goes in twice, once wound each way. Jolt's bodies ignore the back of a
            // mesh triangle (a body whose centre is behind it is taken to have come out of the surface),
            // so with one winding a physical prim thrown at a one-sided sheet from behind, or let go
            // inside a closed mesh, passes through; PhysX's meshes were solid from both sides. The
            // mesh is as heavy as it was only in memory: it is static and never simulated.
            int count = indexes.Length / 3;
            JoltPhysicsSharp.IndexedTriangle[] triangles = new JoltPhysicsSharp.IndexedTriangle[count * 2];
            for (int i = 0; i < count; i++)
            {
                int a = indexes[i * 3], b = indexes[i * 3 + 1], c = indexes[i * 3 + 2];
                if (a < 0 || b < 0 || c < 0 || a >= verts.Length || b >= verts.Length || c >= verts.Length)
                    throw new JoltSdkException("Triangle mesh index out of range");

                triangles[i] = new JoltPhysicsSharp.IndexedTriangle(a, b, c);
                triangles[count + i] = new JoltPhysicsSharp.IndexedTriangle(a, c, b);
            }

            Shape shape;
            using (MeshShapeSettings settings = new MeshShapeSettings(verts.AsSpan(), triangles.AsSpan()))
            {
                shape = settings.Create();
            }

            if (shape == null || shape.Handle == IntPtr.Zero)
                throw new JoltSdkException("Jolt could not build the triangle mesh");

            PhysicsShape physicsShape = new PhysicsShape(shape, ShapeType.TriMesh, meshHash, 1);
            physicsShape._triVerts = verts;
            physicsShape._triIndexes = indexes;
            return physicsShape;
        }

        /// <summary>
        /// The volume a triangle mesh encloses (m^3), by the signed volumes of the tetrahedra its triangles make with the origin. A prim's mesh is a closed surface, so the origin does not
        /// matter; for any other shape, and for a mesh that does not close, the answer is what the sum gives (0 for a shape that is not a mesh).
        /// </summary>
        internal float TriMeshVolume()
        {
            if (_triVerts == null || _triIndexes == null) return 0f;

            double sixTimesVolume = 0;
            for (int i = 0; i + 2 < _triIndexes.Length; i += 3)
            {
                Vector3 a = _triVerts[_triIndexes[i]], b = _triVerts[_triIndexes[i + 1]], c = _triVerts[_triIndexes[i + 2]];
                sixTimesVolume += Vector3.Dot(a, Vector3.Cross(b, c));
            }

            return (float)Math.Abs(sixTimesVolume / 6.0);
        }

        /// <summary>
        /// The convex radius for a shape whose smallest half extent is given: small enough that
        /// rounding does not change how a tiny prim rests.
        /// </summary>
        public static float ConvexRadiusFor(Vector3 halfExtents)
        {
            float smallest = Math.Min(halfExtents.X, Math.Min(halfExtents.Y, halfExtents.Z));
            return Math.Max(0.0f, Math.Min(MAX_CONVEX_RADIUS, smallest * 0.1f));
        }

        private static Shape CreateHull(Vector3[] points)
        {
            if (points == null || points.Length < 4)
                throw new JoltSdkException("A convex hull needs at least four points");

            Vector3 min = points[0], max = points[0];
            foreach (Vector3 p in points)
            {
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }

            Shape shape;
            try
            {
                using (ConvexHullShapeSettings settings = new ConvexHullShapeSettings(points, ConvexRadiusFor((max - min) * 0.5f)))
                {
                    shape = settings.Create();
                }
            }
            catch (Exception e)
            {
                throw new JoltSdkException("Jolt could not build a convex hull", e);
            }

            if (shape == null || shape.Handle == IntPtr.Zero)
                throw new JoltSdkException("Jolt could not build a convex hull");

            return shape;
        }

        /// <summary>
        /// The geometry of a hull or mesh shape, for a crossing; the receiving region rebuilds
        /// the engine shape from it rather than meshing the prim again. Null for boxes and
        /// spheres, which are cheap to rebuild.
        /// </summary>
        public byte[] Serialize()
        {
            if (_hullPoints == null && _triVerts == null)
                return null;

            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(ms))
            {
                writer.Write(SERIALIZATION_MAGIC);
                writer.Write((byte)_shapeType);

                if (_hullPoints != null)
                {
                    writer.Write(_hullPoints.Count);
                    foreach (Vector3[] hull in _hullPoints)
                        WriteVectors(writer, hull);
                }
                else
                {
                    WriteVectors(writer, _triVerts);
                    writer.Write(_triIndexes.Length);
                    foreach (int index in _triIndexes)
                        writer.Write(index);
                }

                writer.Flush();
                return ms.ToArray();
            }
        }

        /// <summary>
        /// Rebuilds a shape from <see cref="Serialize"/>'s output.
        /// </summary>
        /// <returns>
        /// False if the data is not in this format (shapes serialized by the PhysX engine, which
        /// can still arrive from stored objects, are not) or does not describe the expected type.
        /// </returns>
        public static bool TryDeserialize(byte[] data, ShapeType expectedType, ulong meshHash, out PhysicsShape shape)
        {
            shape = null;

            if (data == null || data.Length < SERIALIZATION_MAGIC.Length + 1)
                return false;

            for (int i = 0; i < SERIALIZATION_MAGIC.Length; i++)
            {
                if (data[i] != SERIALIZATION_MAGIC[i])
                    return false;
            }

            try
            {
                using (BinaryReader reader = new BinaryReader(new MemoryStream(data, SERIALIZATION_MAGIC.Length, data.Length - SERIALIZATION_MAGIC.Length)))
                {
                    ShapeType type = (ShapeType)reader.ReadByte();
                    if (type != expectedType)
                        return false;

                    switch (type)
                    {
                        case ShapeType.SingleConvex:
                        case ShapeType.DecomposedConvexHulls:
                            int hullCount = reader.ReadInt32();
                            if (hullCount <= 0 || hullCount > 4096)
                                return false;

                            List<Vector3[]> hulls = new List<Vector3[]>(hullCount);
                            for (int i = 0; i < hullCount; i++)
                                hulls.Add(ReadVectors(reader));

                            shape = type == ShapeType.SingleConvex ? CreateSingleConvex(hulls[0], meshHash) : CreateConvexSet(hulls, meshHash);
                            return true;

                        case ShapeType.TriMesh:
                            Vector3[] verts = ReadVectors(reader);
                            int indexCount = reader.ReadInt32();
                            if (indexCount < 0 || indexCount > reader.BaseStream.Length / sizeof(int))
                                return false;

                            int[] indexes = new int[indexCount];
                            for (int i = 0; i < indexCount; i++)
                                indexes[i] = reader.ReadInt32();

                            shape = CreateTriMesh(verts, indexes, meshHash);
                            return true;

                        default:
                            return false;
                    }
                }
            }
            catch (EndOfStreamException)
            {
                return false;
            }
            catch (JoltSdkException)
            {
                return false;
            }
        }

        private static void WriteVectors(BinaryWriter writer, Vector3[] vectors)
        {
            writer.Write(vectors.Length);
            foreach (Vector3 v in vectors)
            {
                writer.Write(v.X);
                writer.Write(v.Y);
                writer.Write(v.Z);
            }
        }

        private static Vector3[] ReadVectors(BinaryReader reader)
        {
            int count = reader.ReadInt32();
            if (count < 0 || count > reader.BaseStream.Length / (3 * sizeof(float)))
                throw new EndOfStreamException();

            Vector3[] vectors = new Vector3[count];
            for (int i = 0; i < count; i++)
                vectors[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

            return vectors;
        }

        /// <summary>
        /// Not thread safe, must be called from the meshing thread
        /// </summary>
        public int DecRef()
        {
            return --_refCount;
        }

        /// <summary>
        /// Not thread safe, must be called from the meshing thread
        /// </summary>
        public void AddRef()
        {
            ++_refCount;
        }

        /// <summary>
        /// Releases this object's reference to the engine shape. Bodies that still use it keep
        /// their own references, so this is safe while a prim is being rebuilt.
        /// </summary>
        public void Dispose()
        {
            if (_joltShape != null)
            {
                _joltShape.Dispose();
                _joltShape = null;
            }
        }
    }
}

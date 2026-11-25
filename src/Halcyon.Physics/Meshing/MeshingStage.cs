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
using Halcyon.Framework;
using Halcyon.Physics.Manager;
using System.Threading;
using log4net;
using System.Reflection;
using Halcyon.Physics.ConvexDecompositionDotNet;

namespace Halcyon.Physics.Meshing
{
    /// <summary>
    /// Manages the meshing of physics objects. Actual meshing is done in a separate
    /// thread to not stop/hinder the main loop or the physical simulation
    /// </summary>
    /// <remarks>
    /// Under PhysX this thread also "cooked" meshes into engine blobs. Jolt builds its shapes
    /// directly from points and triangles, and building them touches nothing shared, so this
    /// thread builds the finished engine shapes. Terrain is no longer meshed here: it is a
    /// height field (JoltWorld.SetTerrain), built on the simulation thread.
    /// </remarks>
    internal partial class MeshingStage : IDisposable
    {
        private static readonly ILog m_log
            = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        public delegate void ShapeNeedsFreeingDelegate(PhysicsShape shape);

        /// <summary>
        /// This event should be hooked to enable the proper freeing of engine shapes in 
        /// the simulation thread to prevent threading problems
        /// </summary>
        public event ShapeNeedsFreeingDelegate OnShapeNeedsFreeing;

        /// <summary>
        /// Ripped from ODE. Don't know why "32" is the magic number here
        /// </summary>
        public const float SCULPT_MESH_LOD = (float)LevelOfDetail.High;

        public delegate void MeshingCompleteDelegate(PhysicsShape shape);

        internal interface IMeshingQueueItem
        {
            void Execute(MeshingStage meshingStage);
        }

        private Halcyon.Physics.Meshing.Meshmerizer _mesher;

        private Queue<IMeshingQueueItem> _meshWaitingQueue = new Queue<IMeshingQueueItem>();

        private Thread _runThread;

        private ShapeCache _singleConvexHullCache = new ShapeCache();
        private ShapeCache _acdHullCache = new ShapeCache();
        private ShapeCache _trimeshCache = new ShapeCache();

        private volatile bool _stop = false;

        private static readonly Lazy<HullCache> s_hullCache = new Lazy<HullCache>(() => new HullCache());

        /// <summary>
        /// The on-disk cache of convex decompositions, opened when it is first needed.
        /// </summary>
        public static HullCache HullCache
        {
            get { return s_hullCache.Value; }
        }

        public MeshingStage(Halcyon.Physics.Meshing.Meshmerizer mesher)
        {
            _mesher = mesher;

            _singleConvexHullCache.OnShapeNeedsFreeing += new ShapeCache.ShapeNeedsFreeingDelegate(_shapeCache_OnShapeNeedsFreeing);
            _acdHullCache.OnShapeNeedsFreeing += new ShapeCache.ShapeNeedsFreeingDelegate(_shapeCache_OnShapeNeedsFreeing);
            _trimeshCache.OnShapeNeedsFreeing += new ShapeCache.ShapeNeedsFreeingDelegate(_shapeCache_OnShapeNeedsFreeing);

            _runThread = new Thread(new ThreadStart(this.QueueProcessorLoop));
            _runThread.Name = "MeshingStage";
            _runThread.IsBackground = true;
            _runThread.Start();
        }

        void _shapeCache_OnShapeNeedsFreeing(PhysicsShape shape)
        {
            if (OnShapeNeedsFreeing != null)
            {
                OnShapeNeedsFreeing(shape);
            }
        }

        private void QueueProcessorLoop()
        {
            while (!_stop)
            {
                ProcessNextQueueItem();
            }
        }

        internal void QueueForMeshing(string primName, Halcyon.Framework.PrimitiveBaseShape pbs, LibreMetaverse.Vector3 size, float lod,
            bool isDynamic, byte[] serializedShapes, bool fromCrossing, MeshingCompleteDelegate completedDelegate)
        {
            lock (_meshWaitingQueue)
            {
                _meshWaitingQueue.Enqueue(
                    new MeshingQueueItem
                    {
                        PrimName = primName,
                        Shape = pbs,
                        Size = size,
                        LOD = lod,
                        IsDynamic = isDynamic,
                        SerializedShapes = serializedShapes,
                        CompletedDelegate = completedDelegate,
                        FromCrossing = fromCrossing
                    });

                Monitor.Pulse(_meshWaitingQueue);
            }
        }

        internal void UnrefShape(PhysicsShape shape, bool dynamic)
        {
            lock (_meshWaitingQueue)
            {
                _meshWaitingQueue.Enqueue(new UnrefShapeItem
                {
                    Shape = shape,
                    Dynamic = dynamic
                });

                Monitor.Pulse(_meshWaitingQueue);
            }
        }

        private void ProcessNextQueueItem()
        {
            IMeshingQueueItem item;

            lock (_meshWaitingQueue)
            {
                while (!_stop && _meshWaitingQueue.Count == 0)
                {
                    Monitor.Wait(_meshWaitingQueue);
                }

                if (_stop) return;

                if (_meshWaitingQueue.Count > 0)
                {
                    item = _meshWaitingQueue.Dequeue();
                }
                else
                {
                    return;
                }
            }

            try
            {
                item.Execute(this);
            }
            catch (Exception e)
            {
                // Under PhysX an exception here ended the thread and so the process. Shape
                // building reports its failures by returning null, so nothing should arrive here;
                // if something does, it costs one prim its shape (it is logged) rather than the
                // region.
                m_log.ErrorFormat("[Halcyon.Physics] Meshing failed: {0}", e);
            }
        }

        /// <summary>
        /// Gives the hull shape of a hollow prim the volume it really has (<see cref="PhysicsShape.MassVolume"/>), its centre and its inertia: those of the prim's own mesh, whose hollow is a hollow. A box or cylinder
        /// hollowed to 0.94 or more is one solid hull, and any decomposition's hulls only approximate the walls; the mass of the prim is its hollowed volume at its density, whatever its collision
        /// shape. A solid prim, a sculpt or mesh, a primitive or a static mesh needs nothing (their volume is the shape's own).
        /// </summary>
        internal void SetMassVolume(PhysicsShape shape, string primName, PrimitiveBaseShape pbs, LibreMetaverse.Vector3 size)
        {
            if (shape == null || shape.MassVolume > 0f) return;
            if (shape.Type != ShapeType.SingleConvex && shape.Type != ShapeType.DecomposedConvexHulls) return;
            if (pbs.SculptEntry || pbs.ProfileHollow == 0) return;

            try
            {
                MeshingResult result = _mesher.CreateMesh(primName, pbs, size, SCULPT_MESH_LOD, ShapeType.TriMesh, true);
                IMesh mesh = result == null ? null : result.TriMesh;
                if (mesh == null) return;

                float volume;
                System.Numerics.Vector3 centre;
                double[,] inertia;
                if (!PhysicsShape.MeasureMesh(PhysUtil.OmvVectorArrayToJolt(mesh.getVertexListAsArray()), mesh.getIndexListAsInt(), out volume, out centre, out inertia)) return;

                shape.MassCentre = centre;
                shape.MassInertia = inertia;
                shape.MassVolume = volume;
            }
            catch (Exception e)
            {
                // the hulls' mass stands
                m_log.WarnFormat("[Halcyon.Physics] The hollowed volume of {0} could not be measured: {1}", primName, e.Message);
            }
        }

        private PhysicsShape GenerateBasicShape(PrimitiveBaseShape primitiveBaseShape, ulong meshHash)
        {
            if (primitiveBaseShape.ProfileShape == ProfileShape.HalfCircle)
            {
                //this is a sphere
                return PhysicsShape.CreateSphere(primitiveBaseShape.Scale.X, meshHash);
            }
            else
            {
                //this is a box
                return this.GenerateBoxShape(primitiveBaseShape, meshHash);
            }
        }

        private PhysicsShape GenerateBoxShape(PrimitiveBaseShape primitiveBaseShape, ulong meshHash)
        {
            return PhysicsShape.CreateBox(PhysUtil.OmvVectorToJolt(primitiveBaseShape.Scale), meshHash);
        }

        private PhysicsShape GenerateTrimeshShape(string primName, PrimitiveBaseShape shape, LibreMetaverse.Vector3 size, float LOD, bool isDynamic, ulong meshHash)
        {
            MeshingResult result = _mesher.CreateMesh(primName, shape, size, LOD, ShapeType.TriMesh, true);
            if (result == null) return null;

            IMesh mesh = result.TriMesh;
            if (mesh == null) return null;

            int[] indexes = mesh.getIndexListAsInt();
            System.Numerics.Vector3[] verts = PhysUtil.OmvVectorArrayToJolt(mesh.getVertexListAsArray());

            mesh.ReleaseSourceMeshData();

            try
            {
                return PhysicsShape.CreateTriMesh(verts, indexes, meshHash);
            }
            catch (JoltSdkException e)
            {
                m_log.WarnFormat("[Halcyon.Physics] Unable to create trimesh for shape {0}: {1}", primName, e.Message);
                return null;
            }
        }

        /// <summary>
        /// The hole size of a ring (torus, tube, ring prism) is 0.05 to 1 in x and 0.05 to 0.5 in y in Second Life, which clamps what a script or the viewer asks for. Halcyon stores what it is
        /// given (a hole size of 0.01 is a ring 0.02 m thick, and the static shape follows it), but the decomposition into hulls of a ring outside that range collapses to a sheet a few
        /// millimetres thick (a hole of 0.01 by 1.0 or 0.04 by 0.01 comes out 0.0024 m thick, the others at 0.01 by 0.5 half as thick as they are drawn). So a physical ring is decomposed as if
        /// it were in the range. The prim's own shape is not changed: a copy is made when a value is out of range, and the same range holds for the cache key of the hulls. Brief 70, decision 2;
        /// ADR physics/0006.
        /// </summary>
        internal static PrimitiveBaseShape HoleSizesInSecondLifesRange(PrimitiveBaseShape shape)
        {
            // A ring is a circular path with a profile that is not the half circle (a sphere's path scale is its own, 1.0 by 1.0).
            if (shape.SculptEntry || shape.PathCurve != (byte)Extrusion.Curve1 || shape.ProfileShape == ProfileShape.HalfCircle)
                return shape;

            // The packed value is 200 minus 100 times the hole size: 1.0 is 100, 0.5 is 150, 0.05 is 195.
            byte x = (byte)Math.Clamp((int)shape.PathScaleX, 100, 195);
            byte y = (byte)Math.Clamp((int)shape.PathScaleY, 150, 195);
            if (x == shape.PathScaleX && y == shape.PathScaleY)
                return shape;

            PrimitiveBaseShape ranged = shape.Copy();
            ranged.PathScaleX = x;
            ranged.PathScaleY = y;
            return ranged;
        }

        private PhysicsShape GenerateComplexShape(ulong meshHash, string primName, PrimitiveBaseShape shape, LibreMetaverse.Vector3 size, 
            float LOD, bool isDynamic)
        {
            shape = HoleSizesInSecondLifesRange(shape);

            //create the mesh and do not prescale it. the ACD algorithm can then cache the output hulls and
            //scale as appropriate
            MeshingResult result = _mesher.CreateMesh(primName, shape, size, LOD, ShapeType.DecomposedConvexHulls, false);
            if (result == null) return null;

            ConvexHull[] hulls = null;

            if (result.ResultType == ShapeType.TriMesh)
            {
                IMesh mesh = result.TriMesh;
                if (mesh == null) return null;

                //Debugging.VrmlGenerator.SaveToVrmlFile("lastMesh.wrl", mesh.getVertexListAsArray(), mesh.getTriangleList());

                // PHYSX DIFFERENCE: the PhysX engine sent most shapes to HACD (native,
                // Windows-only) and only spheres and tori to Ratcliff's decomposer. HACD is gone,
                // so every shape is decomposed by Ratcliff's. The hulls differ, so some physical
                // prims and meshes collide slightly differently (ADR physics/0002).
                hulls = DecomposeWithRatcliff(shape, LOD, mesh);

                if (hulls == null)
                {
                    return null;
                }
            }
            else if (result.ResultType == ShapeType.DecomposedConvexHulls)
            {
                hulls = new ConvexHull[result.ConvexVerts.Count];

                for (int i = 0; i < result.ConvexVerts.Count; i++)
                {
                    hulls[i] = new ConvexHull { Vertices = new System.Numerics.Vector3[result.ConvexVerts[i].Count] };
                    for (int j = 0; j < result.ConvexVerts[i].Count; j++)
                    {
                        var vert = result.ConvexVerts[i][j];
                        hulls[i].Vertices[j] = new System.Numerics.Vector3(vert.X, vert.Y, vert.Z);
                    }
                }
            }
            else
            {
                return null;
            }

            ConvexHull.Scale(size, hulls);

            List<System.Numerics.Vector3[]> points = new List<System.Numerics.Vector3[]>(hulls.Length);
            foreach (ConvexHull hull in hulls)
            {
                points.Add(hull.Vertices);
            }

            try
            {
                return PhysicsShape.CreateConvexSet(points, meshHash);
            }
            catch (JoltSdkException e)
            {
                m_log.WarnFormat("[Halcyon.Physics] Unable to create convex hullset for shape {0}: {1}", primName, e.Message);

                result = _mesher.CreateMesh(primName, shape, size, LOD, ShapeType.SingleConvex, true);
                if (result == null)
                {
                    m_log.WarnFormat("[Halcyon.Physics] Fallback hull generation failed, giving up");
                    return null;
                }

                //direct convex available?
                if (result.ResultType == ShapeType.SingleConvex)
                {
                    return TryGenerateFallbackHull(PhysUtil.OmvVectorArrayToJolt(result.SingleConvex.ToArray()), meshHash);
                }
                else if (result.ResultType == ShapeType.TriMesh)
                {
                    IMesh mesh = result.TriMesh;
                    if (mesh == null)
                    {
                        m_log.WarnFormat("[Halcyon.Physics] Fallback hull generation failed, giving up");
                        return null;
                    }

                    return TryGenerateFallbackHull(PhysUtil.FloatArrayToVectorArray(mesh.getVertexListAsFloat()), meshHash);
                }

                return null;
            }
        }

        /// <summary>
        /// The single convex hull used when a decomposition could not be turned into hulls.
        /// It stands in for the whole set, so it is cached as a convex set.
        /// </summary>
        private PhysicsShape TryGenerateFallbackHull(System.Numerics.Vector3[] verts, ulong meshHash)
        {
            try
            {
                return PhysicsShape.CreateConvexSet(new List<System.Numerics.Vector3[]> { verts }, meshHash);
            }
            catch (JoltSdkException e)
            {
                m_log.WarnFormat("[Halcyon.Physics] Fallback hull generation failed, giving up: {0}", e.Message);
                return null;
            }
        }

        private ConvexHull[] DecomposeWithRatcliff(PrimitiveBaseShape shape, float LOD, IMesh mesh)
        {
            List<int> indexes = mesh.getIndexListAsIntList();
            List<float3> verts = mesh.getVertexListAsFloat3();

            RatcliffACD rcAcd = new RatcliffACD();
            ConvexHull[] hulls = rcAcd.DecomposeToConvexHulls(shape.GetMeshKey(LibreMetaverse.Vector3.One, LOD), true, verts, indexes);

            return hulls;
        }

        private PhysicsShape GenerateBasicConvexHull(string primName, PrimitiveBaseShape shape, LibreMetaverse.Vector3 size, float LOD, bool isDynamic, ulong meshHash)
        {
            MeshingResult result = _mesher.CreateMesh(primName, shape, size, LOD, ShapeType.SingleConvex, true);
            if (result == null) return null;

            IMesh mesh = result.TriMesh;
            if (mesh == null) return null;
            
            float[] verts = mesh.getVertexListAsFloat();

            if (verts.Length == 0)
            {
                return null;
            }

            try
            {
                return PhysicsShape.CreateSingleConvex(PhysUtil.FloatArrayToVectorArray(verts), meshHash);
            }
            catch (JoltSdkException e)
            {
                m_log.WarnFormat("[Halcyon.Physics] Unable to fallback to convex hull for shape {0}: {1}", primName, e.Message);
            }

            return null;
        }

        internal void Stop()
        {
            _stop = true;
            lock (_meshWaitingQueue)
            {
                Monitor.Pulse(_meshWaitingQueue);
            }

            _runThread.Join();
        }

        public void Dispose()
        {
            _singleConvexHullCache.Dispose();
            _acdHullCache.Dispose();
            _trimeshCache.Dispose();
        }

        internal void InformCachesToPerformDirectDeletes()
        {
            _singleConvexHullCache.BeginPerformingDirectDeletes();
            _acdHullCache.BeginPerformingDirectDeletes();
            _trimeshCache.BeginPerformingDirectDeletes();
        }

        private ShapeCache FindCorrespondingCache(ShapeType shapeType)
        {
            switch (shapeType)
            {
                case ShapeType.SingleConvex:
                    return _singleConvexHullCache;

                case ShapeType.DecomposedConvexHulls:
                    return _acdHullCache;

                case ShapeType.TriMesh:
                    return _trimeshCache;
            }

            return null;
        }

        internal bool TryGetCachedShape(ulong meshHash, Halcyon.Framework.PrimitiveBaseShape shape, bool isDynamic, out PhysicsShape phyShape)
        {
            ShapeCache cache = FindCorrespondingCache(ShapeDeterminer.FindBestShape(shape, isDynamic));
            if (cache != null)
            {
                return cache.TryGetShape(meshHash, out phyShape);
            }

            phyShape = null;
            return false;
        }

        internal void CacheShape(ulong meshHash, PhysicsShape phyShape, ShapeType bestFitShape)
        {
            ShapeCache cache = FindCorrespondingCache(bestFitShape);
            cache.AddShape(meshHash, phyShape);
        }

        internal void UncacheShape(ulong meshHash, PhysicsShape shape, ShapeType shapeType)
        {
            ShapeCache cache = FindCorrespondingCache(shapeType);
            cache.RemoveShape(meshHash, shape);
        }
    }
}

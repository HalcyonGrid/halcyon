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

namespace Halcyon.Physics
{
    /// <summary>
    /// One Jolt simulation: the world of a single region.
    /// </summary>
    /// <remarks>
    /// This class fixes the conventions everything else in the engine relies on, and is the one
    /// place that knows the binding's quirks:
    ///
    /// - Z is up and units are metres, as in the viewer protocol. Jolt has no preferred axis
    ///   except in two shapes, the height field and the capsule, which are built along Y and are
    ///   rotated here (<see cref="YUpToZUp"/> and <see cref="HeightFieldToWorld"/>).
    /// - Vectors and quaternions crossing this boundary are System.Numerics, which is what the
    ///   binding uses. Converting to and from LibreMetaverse types is the caller's job.
    /// - Two object layers. Static holds terrain and everything that never moves on its own;
    ///   Moving holds dynamic and kinematic bodies and characters. Static does not collide with
    ///   Static. Finer rules (collision groups, phantom objects) belong in the contact
    ///   callbacks, where the old native filter shader's logic goes.
    /// - Not thread-safe by itself. The simulation thread owns it; other threads queue commands
    ///   for that thread, as the engine has always worked.
    /// - An object of the binding (a shape, the settings of a shape or a body, a character) owns
    ///   native memory that its finaliser frees, and the binding passes its handle to a native call
    ///   without keeping the object alive: a garbage collection during the call may free what the
    ///   call is using. So the code that makes one ends it, with a using that spans the calls it is
    ///   passed to, or keeps it in a field and disposes it there; a method here that is lent one
    ///   keeps it alive to the end of the call with GC.KeepAlive. Disposing gives up our reference
    ///   only: Jolt counts references to a shape, and a body, a compound, a decorated shape and a
    ///   character each hold their own.
    /// </remarks>
    public sealed class JoltWorld : IDisposable
    {
        public static readonly ObjectLayer StaticLayer = 0;
        public static readonly ObjectLayer MovingLayer = 1;

        private static readonly BroadPhaseLayer StaticBroadPhase = 0;
        private static readonly BroadPhaseLayer MovingBroadPhase = 1;

        /// <summary>
        /// Rotation that turns a shape built with Y as its height axis so that its height is Z.
        /// It maps Jolt's local +Z to world -Y.
        /// </summary>
        public static readonly Quaternion YUpToZUp = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);

        /// <summary>
        /// The height field's rotation: local X to world Y (north), local Y (height) to world Z, local Z to world X (east). Jolt splits each cell of a height field along the diagonal from its
        /// local (x, z) to (x + 1, z + 1), which this turns into the diagonal from world (x, y) to (x + 1, y + 1), the split of the region's terrain channel and of the viewer.
        /// </summary>
        public static readonly Quaternion HeightFieldToWorld = new Quaternion(0.5f, 0.5f, 0.5f, 0.5f);

        private static readonly object s_foundationLock = new object();
        private static int s_foundationUsers;

        /// <summary>
        /// Jolt's worker threads in the job system of one world: half the cores the process may use (a container's CPU limit counts), at least 1 and at most 8. <see cref="Step"/> runs on the
        /// scene's own thread, which also runs jobs while it waits for the step's barrier. Measured (4000 active boxes, one step): 9.9 ms with 1 worker, 6.9 with 2, 3.0 with 8, 1.6 with 31, and a
        /// step of a few hundred bodies costs a tenth of a millisecond whatever the count, so the workers pay only in a crowded region. Half the cores, and not all of them, because the process has
        /// a job system for each of its regions: one worker for each core (the process-wide pool had that, 31 on a 32-core host) would be regions x cores threads, and a region that is busy still
        /// finds half the host's cores free, and two busy ones the whole of it. An idle worker costs its stack and nothing more. A world's pool is its own, so a slow step in one region holds up no
        /// other's jobs and the pool's tables (8 barriers, a step takes one; 2048 jobs) are never shared by regions stepping at the same moment. Jolt's simulation gives the same result whatever the
        /// thread count (<c>TheResultDoesNotDependOnTheNumberOfJobThreads</c>), so this is a cost and never a value.
        /// </summary>
        internal static readonly int JobThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);

        /// <summary>
        /// The bytes of the temporary allocator of one world: a stack that a step and the avatars' moves take from, always freed in the reverse order, and one that falls back to the heap past this
        /// size. The same 8 MiB the binding's own allocator had before JoltPhysicsSharp 2.24; the memory is not touched until a step needs it.
        /// </summary>
        internal const uint TempAllocatorBytes = 8 * 1024 * 1024;
        private readonly TempAllocator m_tempAllocator;
        private readonly JobSystemThreadPool m_jobs;
        private readonly ObjectLayerPairFilterTable m_pairFilter;
        private readonly BroadPhaseLayerInterfaceTable m_broadPhaseInterface;
        private readonly ObjectVsBroadPhaseLayerFilterTable m_objectVsBroadPhase;
        private readonly OnlyTheTerrain m_onlyTheTerrain;
        private readonly List<CollideShapeResult> m_terrainHits = new List<CollideShapeResult>();
        private float[] m_samples;   // kept from one terrain to the next, and what Ground reads: the simulation thread's
        private BodyID m_terrain;
        private bool m_hasTerrain;
        private bool m_disposed;

        private static readonly log4net.ILog s_log = log4net.LogManager.GetLogger(typeof(JoltWorld));

        private static int s_assertFailures;

        /// <summary>
        /// The number of assertion failures Jolt has reported since start-up. Release builds of
        /// the native library check few assertions, so this is normally zero.
        /// </summary>
        public static int AssertFailures
        {
            get { return Volatile.Read(ref s_assertFailures); }
        }

        private static void OnTrace(string message)
        {
            // An exception escaping into native code takes the process down.
            try
            {
                s_log.WarnFormat("[Halcyon.Physics] Jolt: {0}", message);
            }
            catch
            {
            }
        }

        private static bool OnAssertFailed(string expression, string message, string file, uint line)
        {
            Interlocked.Increment(ref s_assertFailures);

            try
            {
                s_log.ErrorFormat("[Halcyon.Physics] Jolt assertion failed: {0} {1} ({2}:{3})", expression, message, file, line);
            }
            catch
            {
            }

            // false: carry on rather than break into a debugger.
            return false;
        }

        /// <summary>The Jolt system itself, for code inside this project.</summary>
        public PhysicsSystem System { get; }

        public BodyInterface Bodies
        {
            get { return System.BodyInterface; }
        }

        /// <summary>
        /// The world's temporary allocator, for the calls that take one (<see cref="CharacterVirtual.ExtendedUpdate"/>). It is a stack and not thread-safe: only the simulation thread, which also
        /// calls <see cref="Step"/>, may use it, and never while a step runs.
        /// </summary>
        public TempAllocator TempAllocator
        {
            get { return m_tempAllocator; }
        }

        /// <param name="limits">
        /// Jolt allocates its tables up front. A region that outgrows them loses contacts rather
        /// than slowing down, so size these generously.
        /// </param>
        public JoltWorld(JoltWorldLimits limits)
        {
            lock (s_foundationLock)
            {
                if (s_foundationUsers == 0)
                {
                    if (!Foundation.Init(false))
                        throw new InvalidOperationException("Jolt Physics could not be initialised. Is the native library (joltc) present for this platform?");

                    // What PhysX reported through its error callback. Both run on whichever
                    // thread hit the problem, possibly a Jolt worker: log, nothing else.
                    Foundation.SetTraceHandler(OnTrace);
                    Foundation.SetAssertFailureHandler(OnAssertFailed);
                }

                s_foundationUsers++;
            }

            m_pairFilter = new ObjectLayerPairFilterTable(2);
            m_pairFilter.EnableCollision(StaticLayer, MovingLayer);
            m_pairFilter.EnableCollision(MovingLayer, MovingLayer);

            m_broadPhaseInterface = new BroadPhaseLayerInterfaceTable(2, 2);
            m_broadPhaseInterface.MapObjectToBroadPhaseLayer(StaticLayer, StaticBroadPhase);
            m_broadPhaseInterface.MapObjectToBroadPhaseLayer(MovingLayer, MovingBroadPhase);

            m_objectVsBroadPhase = new ObjectVsBroadPhaseLayerFilterTable(m_broadPhaseInterface, 2, m_pairFilter, 2);

            System = new PhysicsSystem(new PhysicsSystemSettings
            {
                MaxBodies = limits.MaxBodies,
                MaxBodyPairs = limits.MaxBodyPairs,
                MaxContactConstraints = limits.MaxContactConstraints,
                ObjectLayerPairFilter = m_pairFilter,
                BroadPhaseLayerInterface = m_broadPhaseInterface,
                ObjectVsBroadPhaseLayerFilter = m_objectVsBroadPhase,
            });

            System.Gravity = new Vector3(0f, 0f, limits.Gravity);

            PhysicsSettings physicsSettings = System.Settings;
            physicsSettings.PenetrationSlop = limits.PenetrationSlop;
            System.Settings = physicsSettings;

            m_onlyTheTerrain = new OnlyTheTerrain(this);
            m_tempAllocator = TempAllocator.CreateImplWithMallocFallback(TempAllocatorBytes);
            m_jobs = new JobSystemThreadPool(new JobSystemThreadPoolConfig { numThreads = JobThreads });
        }

        /// <summary>
        /// Advances the simulation. Contact callbacks run during this call, on Jolt's worker
        /// threads: they must not block, allocate heavily, or touch the scene.
        /// </summary>
        public void Step(float deltaTime)
        {
            PhysicsUpdateError error = System.Update(deltaTime, 1, m_tempAllocator, m_jobs);

            if (error != PhysicsUpdateError.None)
                throw new InvalidOperationException("Jolt reported " + error + ": a table sized by JoltWorldLimits is full");
        }

        /// <summary>
        /// How far, in metres, the terrain extends past each edge of the region, repeating the
        /// edge heights outward. The PhysX engine's terrain mesh did the same (2 m), so that
        /// objects and avatars at the very edge, where crossings happen, have ground under them.
        /// Without it a height field of 256 samples ends at 255 m.
        /// </summary>
        public const int TerrainApron = 2;

        /// <summary>
        /// Replaces the region's terrain.
        /// </summary>
        /// <param name="heights">
        /// size * size heights in metres, indexed [y * size + x] with x east and y north, one
        /// sample per metre, the layout the simulator's terrain channel uses.
        /// </param>
        /// <param name="size">Samples per side. Must be even; a region is 256.</param>
        public void SetTerrain(float[] heights, int size)
        {
            if (heights == null || heights.Length != size * size)
                throw new ArgumentException("Expected " + (size * size) + " height samples", "heights");

            if (size % 2 != 0)
                throw new ArgumentException("The terrain must have an even number of samples per side", "size");

            // The field covers -TerrainApron to size - 1 + TerrainApron on both axes, the
            // apron repeating the nearest edge sample.
            int padded = size + 2 * TerrainApron;

            // A Jolt height field has Y as its height and lies in its local X/Z plane, a row per
            // local Z. Turned by HeightFieldToWorld, a row runs along world Y at one world x, and
            // a column is one world y.
            if (m_samples == null || m_samples.Length != padded * padded) m_samples = new float[padded * padded];
            float[] samples = m_samples;
            for (int row = 0; row < padded; row++)
            {
                int x = Math.Clamp(row - TerrainApron, 0, size - 1);

                for (int column = 0; column < padded; column++)
                {
                    int y = Math.Clamp(column - TerrainApron, 0, size - 1);
                    samples[row * padded + column] = heights[y * size + x];
                }
            }

            using HeightFieldShapeSettings settings = new HeightFieldShapeSettings(samples.AsSpan(), Vector3.Zero, Vector3.One, (uint)padded);
            using HeightFieldShape shape = new HeightFieldShape(settings);

            Vector3 origin = new Vector3(-TerrainApron, -TerrainApron, 0f);
            using BodyCreationSettings body = new BodyCreationSettings(shape, origin, HeightFieldToWorld, MotionType.Static, StaticLayer);

            // Where two triangles meet in one plane there is no edge. Without this a ball on one of them also touches the edge of the next, which pushes it aside, and up against its spin.
            body.EnhancedInternalEdgeRemoval = true;

            BodyID replacement = Bodies.CreateAndAddBody(body, Activation.DontActivate);

            if (m_hasTerrain)
                Bodies.RemoveAndDestroyBody(m_terrain);

            m_terrain = replacement;
            m_hasTerrain = true;

            for (int row = 0; row < padded; row++)
                for (int column = 0; column < padded; column++)
                    samples[row * padded + column] = shape.GetPosition((uint)column, (uint)row).Y;   // as the field stored it
            Ground = new TerrainSurface(samples, padded, -TerrainApron);
        }

        /// <summary>The surface of the terrain, as the height field has it. Null while there is none.</summary>
        internal TerrainSurface Ground { get; private set; }

        public bool IsTerrain(BodyID body)
        {
            return m_hasTerrain && body == m_terrain;
        }

        /// <summary>
        /// A capsule standing upright in this Z-up world, for avatars. The caller disposes it.
        /// </summary>
        public static Shape CreateUprightCapsule(float halfHeightOfCylinder, float radius)
        {
            using CapsuleShape capsule = new CapsuleShape(halfHeightOfCylinder, radius);
            return new RotatedTranslatedShape(Vector3.Zero, YUpToZUp, capsule);
        }

        /// <summary>
        /// The nearest thing a ray hits, if any.
        /// </summary>
        /// <param name="direction">Direction and length: the ray ends at origin + direction.</param>
        public bool RayCast(Vector3 origin, Vector3 direction, out BodyID body, out Vector3 point)
        {
            Ray ray = new Ray(origin, direction);
            RayCastResult result;

            if (System.NarrowPhaseQuery.CastRay(ray, out result))
            {
                body = result.BodyID;
                point = ray.GetPointOnRay(result.Fraction);
                return true;
            }

            body = default(BodyID);
            point = default(Vector3);
            return false;
        }

        /// <summary>
        /// Everything a ray hits, nearest first, with the surface normal at each hit: one hit
        /// per body, the nearest.
        /// </summary>
        /// <remarks>
        /// Jolt reports a hit per leaf shape, so a ray through a vertex of the terrain or of a
        /// mesh comes back once for each triangle meeting there. PhysX reported one hit per shape.
        /// </remarks>
        /// <param name="direction">Direction and length: the ray ends at origin + direction.</param>
        public void RayCastAll(Vector3 origin, Vector3 direction, List<RayHit> hits)
        {
            RayCastAll(origin, direction, hits, new RayCastSettings());
        }

        /// <summary>
        /// <see cref="RayCastAll(Vector3, Vector3, List{RayHit})"/> with the ray's own settings: whether a ray that starts inside a convex body hits it (at fraction 0) and whether it
        /// hits the back of a triangle. The climb's probe asks for both (a wall taller than its reach is a ray that starts inside it).
        /// </summary>
        public void RayCastAll(Vector3 origin, Vector3 direction, List<RayHit> hits, RayCastSettings settings)
        {
            Ray ray = new Ray(origin, direction);
            List<RayCastResult> results = new List<RayCastResult>();

            System.NarrowPhaseQuery.CastRay(ray, settings, CollisionCollectorType.AllHitSorted, results);

            BodyLockInterface locks = System.BodyLockInterface;
            HashSet<BodyID> seen = new HashSet<BodyID>();

            foreach (RayCastResult result in results)
            {
                if (!seen.Add(result.BodyID))
                    continue;

                Vector3 point = ray.GetPointOnRay(result.Fraction);
                Vector3 normal = Vector3.Zero;

                BodyLockRead bodyLock;
                locks.LockRead(result.BodyID, out bodyLock);
                try
                {
                    if (bodyLock.Succeeded)
                        normal = bodyLock.Body.GetWorldSpaceSurfaceNormal(new SubShapeID(result.subShapeID2), point);
                }
                finally
                {
                    locks.UnlockRead(bodyLock);
                }

                hits.Add(new RayHit
                {
                    Body = result.BodyID,
                    SubShape = new SubShapeID(result.subShapeID2),
                    Fraction = result.Fraction,
                    Point = point,
                    Normal = normal,
                });
            }
        }

        /// <summary>
        /// Everything overlapping a shape placed at a position and rotation. A body appears once
        /// per overlapping sub-shape.
        /// </summary>
        /// <remarks>
        /// Back faces count. Jolt takes a triangle (of the terrain or a mesh) to face away from a
        /// shape whose centre is behind it, so ignoring back faces would miss the terrain under
        /// anything buried more than halfway in it, which is what depenetration looks for.
        /// PhysX's overlap test was geometric only.
        /// </remarks>
        public void Overlap(Shape shape, Vector3 position, Quaternion rotation, ICollection<CollideShapeResult> results)
        {
            Overlap(shape, position, rotation, results, null);
        }

        private void Overlap(Shape shape, Vector3 position, Quaternion rotation, ICollection<CollideShapeResult> results, BodyFilter only)
        {
            CollideShapeSettings settings = new CollideShapeSettings
            {
                ActiveEdgeMode = ActiveEdgeMode.CollideWithAll,
                CollectFacesMode = CollectFacesMode.NoFaces,
                CollisionTolerance = Foundation.DefaultCollisionTolerance,
                PenetrationTolerance = Foundation.DefaultPenetrationTolerance,
                BackFaceMode = BackFaceMode.CollideWithBackFaces,
            };

            Matrix4x4 transform = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);

            // An ordinary System.Numerics transform, as JoltPhysicsSharp 2.25 and later take it. JoltPhysicsSharp 2.23 transposed the matrix on this call path (a pure translation ended up at
            // the origin), so a transpose was handed to it; OverlapFindsWhatIsThere fails if the binding changes this again.
            System.NarrowPhaseQuery.CollideShape(shape, Vector3.One, transform, settings, Vector3.Zero, CollisionCollectorType.AllHit, results, bodyFilter: only);
            GC.KeepAlive(shape);
            GC.KeepAlive(only);
        }

        /// <summary>
        /// Whether a shape placed at a position and rotation (of its centre of mass) meets the terrain's surface. One that is wholly under it does not. Simulation thread only.
        /// </summary>
        public bool MeetsTerrain(Shape shape, Vector3 position, Quaternion rotation)
        {
            if (!m_hasTerrain) return false;

            m_terrainHits.Clear();
            Overlap(shape, position, rotation, m_terrainHits, m_onlyTheTerrain);
            return m_terrainHits.Count > 0;
        }

        /// <summary>Lets a query meet the terrain's body and no other.</summary>
        private sealed class OnlyTheTerrain : BodyFilter
        {
            private readonly JoltWorld m_world;

            public OnlyTheTerrain(JoltWorld world)
            {
                m_world = world;
            }

            protected override bool ShouldCollide(BodyID bodyID)
            {
                return m_world.IsTerrain(bodyID);
            }

            protected override bool ShouldCollideLocked(Body body)
            {
                return m_world.IsTerrain(body.ID);
            }
        }

        /// <summary>
        /// Everything a shape meets when moved from a position and rotation along a displacement (a swept test, so a wall of any thickness is met), nearest first: a hit's
        /// <see cref="ShapeCastResult.Fraction"/> is how far along the displacement the shape first touches (0 for a body it already overlaps, such as the avatar's own inner body, which
        /// the caller leaves out). A body appears once per sub-shape hit. Back faces count, as in <see cref="Overlap"/>.
        /// </summary>
        public bool CastShape(Shape shape, Vector3 position, Quaternion rotation, Vector3 displacement, ICollection<ShapeCastResult> results)
        {
            ShapeCastSettings settings = new ShapeCastSettings
            {
                ActiveEdgeMode = ActiveEdgeMode.CollideWithAll,
                CollectFacesMode = CollectFacesMode.NoFaces,
                CollisionTolerance = Foundation.DefaultCollisionTolerance,
                PenetrationTolerance = Foundation.DefaultPenetrationTolerance,
                BackFaceModeTriangles = BackFaceMode.CollideWithBackFaces,
                BackFaceModeConvex = BackFaceMode.CollideWithBackFaces,
                UseShrunkenShapeAndConvexRadius = false,
                ReturnDeepestPoint = false,
            };

            Matrix4x4 transform = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
            // An ordinary System.Numerics transform, as on CollideShape (see Overlap): JoltPhysicsSharp 2.23 transposed it here too. The test
            // CastShapeFindsWhatIsInTheWayAtTheRightFraction fails if the binding changes this again.
            Vector3 offset = Vector3.Zero;

            bool hit = System.NarrowPhaseQuery.CastShape(shape, ref transform, ref displacement, settings, ref offset, CollisionCollectorType.AllHitSorted, results);
            GC.KeepAlive(shape);
            return hit;
        }

        // CompoundShape queries that JoltPhysicsSharp 2.23 does not wrap; libjoltc exports them.
        // CompoundShapeQueriesMatchTheCompound in the tests guards the signatures.

        [System.Runtime.InteropServices.DllImport("joltc", ExactSpelling = true)]
        private static extern uint JPH_CompoundShape_GetNumSubShapes(IntPtr shape);

        [System.Runtime.InteropServices.DllImport("joltc", ExactSpelling = true)]
        private static extern unsafe void JPH_CompoundShape_GetSubShape(IntPtr shape, uint index, IntPtr* subShape, Vector3* positionCOM, Quaternion* rotation, uint* userData);

        [System.Runtime.InteropServices.DllImport("joltc", ExactSpelling = true)]
        private static extern unsafe uint JPH_CompoundShape_GetSubShapeIndexFromID(IntPtr shape, uint subShapeID, uint* remainder);

        public static uint GetCompoundSubShapeCount(CompoundShape compound)
        {
            uint count = JPH_CompoundShape_GetNumSubShapes(compound.Handle);
            GC.KeepAlive(compound);
            return count;
        }

        /// <summary>The user data a sub-shape was added with.</summary>
        public static unsafe uint GetCompoundSubShapeUserData(CompoundShape compound, uint index)
        {
            IntPtr subShape;
            Vector3 position;
            Quaternion rotation;
            uint userData;
            JPH_CompoundShape_GetSubShape(compound.Handle, index, &subShape, &position, &rotation, &userData);
            GC.KeepAlive(compound);
            return userData;
        }

        /// <summary>
        /// Which sub-shape of a compound a sub-shape id (from a contact or a ray hit) is in.
        /// </summary>
        public static unsafe uint GetCompoundSubShapeIndex(CompoundShape compound, uint subShapeID)
        {
            uint remainder;
            uint index = JPH_CompoundShape_GetSubShapeIndexFromID(compound.Handle, subShapeID, &remainder);
            GC.KeepAlive(compound);
            return index;
        }

        public void Dispose()
        {
            if (m_disposed)
                return;

            m_disposed = true;

            // The system first: it holds the filters, and the job system and the allocator are not in use once it is gone. Disposing a job system stops its threads.
            System.Dispose();
            m_jobs.Dispose();
            m_tempAllocator.Dispose();
            m_onlyTheTerrain.Dispose();
            m_objectVsBroadPhase.Dispose();
            m_broadPhaseInterface.Dispose();
            m_pairFilter.Dispose();

            lock (s_foundationLock)
            {
                if (--s_foundationUsers == 0)
                    Foundation.Shutdown();
            }
        }
    }

    /// <summary>
    /// One hit of <see cref="JoltWorld.RayCastAll"/>.
    /// </summary>
    public struct RayHit
    {
        public BodyID Body;
        public SubShapeID SubShape;

        /// <summary>How far along the ray, from 0 (its origin) to 1 (its end).</summary>
        public float Fraction;

        public Vector3 Point;
        public Vector3 Normal;
    }

    /// <summary>
    /// Fixed capacities and constants of a <see cref="JoltWorld"/>.
    /// </summary>
    public sealed class JoltWorldLimits
    {
        /// <summary>Every prim that is not phantom is a body, physical or not. Regions hold tens of thousands.</summary>
        public int MaxBodies = 131072;

        /// <summary>Pairs of bodies whose bounding boxes overlap in one step.</summary>
        public int MaxBodyPairs = 131072;

        /// <summary>Contacts being solved in one step.</summary>
        public int MaxContactConstraints = 65536;

        /// <summary>Acceleration along Z, in m/s^2. Negative is down.</summary>
        public float Gravity = -9.8f;

        /// <summary>
        /// How far, in metres, resting bodies may sink into each other before the solver pushes
        /// them apart. Jolt's default is 2 cm, which would bury a 1 cm prim and visibly sink
        /// everything else; PhysX kept prims 0.5 mm apart (a rest offset). Smaller values cost
        /// some jitter.
        /// </summary>
        public float PenetrationSlop = 0.002f;
    }
}

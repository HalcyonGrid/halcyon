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
    ///   rotated here (<see cref="YUpToZUp"/>).
    /// - Vectors and quaternions crossing this boundary are System.Numerics, which is what the
    ///   binding uses. Converting to and from LibreMetaverse types is the caller's job.
    /// - Two object layers. Static holds terrain and everything that never moves on its own;
    ///   Moving holds dynamic and kinematic bodies and characters. Static does not collide with
    ///   Static. Finer rules (collision groups, phantom objects) belong in the contact
    ///   callbacks, where the old native filter shader's logic goes.
    /// - Not thread-safe by itself. The simulation thread owns it; other threads queue commands
    ///   for that thread, as the engine has always worked.
    /// </remarks>
    public sealed class JoltWorld : IDisposable
    {
        public static readonly ObjectLayer StaticLayer = 0;
        public static readonly ObjectLayer MovingLayer = 1;

        private static readonly BroadPhaseLayer StaticBroadPhase = 0;
        private static readonly BroadPhaseLayer MovingBroadPhase = 1;

        /// <summary>
        /// Rotation that turns a shape built with Y as its height axis so that its height is Z.
        /// It maps Jolt's local +Z to world -Y, which <see cref="SetTerrain"/> compensates for.
        /// </summary>
        public static readonly Quaternion YUpToZUp = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);

        private static readonly object s_foundationLock = new object();
        private static int s_foundationUsers;

        private readonly JobSystemThreadPool m_jobs;
        private readonly ObjectLayerPairFilterTable m_pairFilter;
        private readonly BroadPhaseLayerInterfaceTable m_broadPhaseInterface;
        private readonly ObjectVsBroadPhaseLayerFilterTable m_objectVsBroadPhase;
        private BodyID m_terrain;
        private bool m_hasTerrain;
        private bool m_disposed;

        /// <summary>The Jolt system itself, for code inside this project.</summary>
        public PhysicsSystem System { get; }

        public BodyInterface Bodies
        {
            get { return System.BodyInterface; }
        }

        /// <param name="limits">
        /// Jolt allocates its tables up front. A region that outgrows them loses contacts rather
        /// than slowing down, so size these generously.
        /// </param>
        public JoltWorld(JoltWorldLimits limits)
        {
            lock (s_foundationLock)
            {
                if (s_foundationUsers == 0 && !Foundation.Init(false))
                    throw new InvalidOperationException("Jolt Physics could not be initialised. Is the native library (joltc) present for this platform?");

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

            m_jobs = new JobSystemThreadPool();
        }

        /// <summary>
        /// Advances the simulation. Contact callbacks run during this call, on Jolt's worker
        /// threads: they must not block, allocate heavily, or touch the scene.
        /// </summary>
        public void Step(float deltaTime)
        {
            PhysicsUpdateError error = System.Update(deltaTime, 1, m_jobs);

            if (error != PhysicsUpdateError.None)
                throw new InvalidOperationException("Jolt reported " + error + ": a table sized by JoltWorldLimits is full");
        }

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

            // A Jolt height field has Y as its height and lies in its local X/Z plane. Rotated so
            // that height is world Z, its local Z runs along world -Y, so rows are written in
            // reverse and the body is placed at the far edge.
            float[] samples = new float[size * size];
            for (int row = 0; row < size; row++)
                Array.Copy(heights, ((size - 1) - row) * size, samples, row * size, size);

            HeightFieldShapeSettings settings = new HeightFieldShapeSettings(samples.AsSpan(), Vector3.Zero, Vector3.One, (uint)size);
            HeightFieldShape shape = new HeightFieldShape(settings);

            BodyCreationSettings body = new BodyCreationSettings(shape, new Vector3(0f, size - 1, 0f), YUpToZUp, MotionType.Static, StaticLayer);

            BodyID replacement = Bodies.CreateAndAddBody(body, Activation.DontActivate);

            if (m_hasTerrain)
                Bodies.RemoveAndDestroyBody(m_terrain);

            m_terrain = replacement;
            m_hasTerrain = true;
        }

        public bool IsTerrain(BodyID body)
        {
            return m_hasTerrain && body == m_terrain;
        }

        /// <summary>
        /// A capsule standing upright in this Z-up world, for avatars.
        /// </summary>
        public static Shape CreateUprightCapsule(float halfHeightOfCylinder, float radius)
        {
            return new RotatedTranslatedShape(Vector3.Zero, YUpToZUp, new CapsuleShape(halfHeightOfCylinder, radius));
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
        /// Everything overlapping a shape placed at a position and rotation. A body appears once
        /// per overlapping sub-shape.
        /// </summary>
        public void Overlap(Shape shape, Vector3 position, Quaternion rotation, ICollection<CollideShapeResult> results)
        {
            CollideShapeSettings settings = new CollideShapeSettings
            {
                ActiveEdgeMode = ActiveEdgeMode.CollideWithAll,
                CollectFacesMode = CollectFacesMode.NoFaces,
                CollisionTolerance = Foundation.DefaultCollisionTolerance,
                PenetrationTolerance = Foundation.DefaultPenetrationTolerance,
                BackFaceMode = BackFaceMode.IgnoreBackFaces,
            };

            Matrix4x4 transform = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);

            // JoltPhysicsSharp 2.23 transposes the matrix on this call path, which sends an
            // ordinary System.Numerics transform to the wrong place (a pure translation ends up
            // at the origin). Handing it the transpose cancels that out. OverlapFindsWhatIsThere
            // in the tests will fail if a later version of the binding changes this.
            System.NarrowPhaseQuery.CollideShape(shape, Vector3.One, Matrix4x4.Transpose(transform), settings, Vector3.Zero, CollisionCollectorType.AllHit, results);
        }

        public void Dispose()
        {
            if (m_disposed)
                return;

            m_disposed = true;

            System.Dispose();
            m_jobs.Dispose();

            lock (s_foundationLock)
            {
                if (--s_foundationUsers == 0)
                    Foundation.Shutdown();
            }
        }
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

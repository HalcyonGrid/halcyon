using System;
using System.Numerics;
using JoltPhysicsSharp;

namespace Halcyon.Physics.Tests.Spike79
{
    /// <summary>
    /// A bare <see cref="JoltWorld"/> for the air-model spikes that need body settings the scene does not let a test change (the spin
    /// limit, the collision steps, the damping, forces of their own each step). Flat terrain at <see cref="Ground"/>; Halcyon's step of 15 ms.
    /// </summary>
    internal sealed class SpikeWorld : IDisposable
    {
        public const float Ground = 20f;
        public const float Dt = 0.015f;
        private static JobSystemThreadPool s_jobs;

        public readonly JoltWorld World;
        public int CollisionSteps = 1;

        public SpikeWorld(float gravity = -9.8f)
        {
            World = new JoltWorld(new JoltWorldLimits { Gravity = gravity });
            float[] heights = new float[256 * 256];
            Array.Fill(heights, Ground);
            World.SetTerrain(heights, 256);
            s_jobs ??= new JobSystemThreadPool();
        }

        public BodyInterface Bodies => World.Bodies;

        public void Step(int steps = 1)
        {
            for (int i = 0; i < steps; i++)
            {
                PhysicsUpdateError error = World.System.Update(Dt, CollisionSteps, World.TempAllocator, s_jobs);
                if (error != PhysicsUpdateError.None) throw new InvalidOperationException(error.ToString());
            }
        }

        /// <summary>Adds a body of the given mass (Jolt's own inertia for the shape, scaled to the mass).</summary>
        public BodyID Add(Shape shape, Vector3 position, Quaternion rotation, float mass, float maxSpin = 28f, float friction = 1f, float restitution = 0f,
            float linearDamping = 0f, float angularDamping = 0f, MotionType motion = MotionType.Dynamic)
        {
            BodyID id;
            using (BodyCreationSettings s = new BodyCreationSettings(shape, position, rotation, motion, motion == MotionType.Static ? JoltWorld.StaticLayer : JoltWorld.MovingLayer))
            {
                s.Friction = friction;
                s.Restitution = restitution;
                if (motion == MotionType.Dynamic)
                {
                    s.LinearDamping = linearDamping;
                    s.AngularDamping = angularDamping;
                    s.MaxAngularVelocity = maxSpin;
                    s.MotionQuality = MotionQuality.LinearCast;
                }

                id = Bodies.CreateAndAddBody(s, motion == MotionType.Dynamic ? Activation.Activate : Activation.DontActivate);
            }

            GC.KeepAlive(shape);

            if (motion == MotionType.Dynamic)
            {
                BodyLockInterface locks = World.System.BodyLockInterface;
                locks.LockWrite(id, out BodyLockWrite bodyLock);
                try
                {
                    bodyLock.Body.MotionProperties.ScaleToMass(mass);
                }
                finally
                {
                    locks.UnlockWrite(bodyLock);
                }
            }

            return id;
        }

        public static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

        public void Dispose() => World.Dispose();
    }
}

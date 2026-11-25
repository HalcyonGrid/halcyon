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
using JoltPhysicsSharp;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics
{
    /// <summary>
    /// A body to be made for a prim: what the PhysX factory returned as an actor not yet in the
    /// scene. <see cref="JoltPrim"/> creates the body when it takes the actor, because the body's
    /// shape is the prim's compound, which the prim owns.
    /// </summary>
    internal sealed class JoltActor
    {
        public MotionType MotionType;

        /// <summary>Whether the prim is physical (dynamic when not held kinematic by a selection)</summary>
        public bool Physical;

        public PhysicsShape Shape;
        public LibreMetaverse.Vector3 Position;
        public LibreMetaverse.Quaternion Rotation;
        public Material Material;

        public bool IsDynamic
        {
            get { return MotionType != MotionType.Static; }
        }
    }

    internal class JoltActorFactory
    {
        private const float DEFAULT_ANGULAR_DAMPING = 0.05f;
        private const float DEFAULT_LINEAR_DAMPING = 0.02f;

        /// <summary>
        /// The fastest a body may spin, rad/s: 100 (ADR physics/0007 item 5), where PhysX's was 28 and Second Life's 62.8. A ball rolls without slip to v / r = 100 (a 0.1 m ball to 10 m/s). Spike S2: stable
        /// for rolling and stacks at one collision step; the residual risk is a long thin body spinning at the limit tunnelling a thin wall (1 of 8 starts for a 1 m rod at 0.1 m, as at Second Life's limit).
        /// 200 rad/s would need two collision steps and is the owner's option, not the default.
        /// </summary>
        internal const float MAX_ANGULAR_VELOCITY = 100.0f;

        /// <summary>
        /// A body that can be moved or simulated: PhysX's RigidDynamic, kinematic or not
        /// </summary>
        public static JoltActor CreateRigidDynamic(JoltScene scene, PhysicsShape shape, LibreMetaverse.Vector3 position, LibreMetaverse.Quaternion rotation,
            bool physical, bool kinematic, Material material)
        {
            return new JoltActor
            {
                MotionType = (kinematic || !physical) ? MotionType.Kinematic : MotionType.Dynamic,
                Physical = physical,
                Shape = shape,
                Position = position,
                Rotation = rotation,
                Material = material,
            };
        }

        /// <summary>
        /// A body that never moves on its own: PhysX's RigidStatic
        /// </summary>
        public static JoltActor CreateRigidStatic(JoltScene scene, PhysicsShape shape, LibreMetaverse.Vector3 position, LibreMetaverse.Quaternion rotation,
            Material material)
        {
            return new JoltActor
            {
                MotionType = MotionType.Static,
                Physical = false,
                Shape = shape,
                Position = position,
                Rotation = rotation,
                Material = material,
            };
        }

        /// <summary>
        /// Creates and adds the body for an actor, with our defaults. Its mass and inertia are
        /// Jolt's until the prim sets the density-weighted ones.
        /// </summary>
        public static BodyID CreateBody(JoltScene scene, JoltActor actor, Shape bodyShape, ulong userData)
        {
            bool isStatic = actor.MotionType == MotionType.Static;

            using (BodyCreationSettings settings = new BodyCreationSettings(bodyShape,
                PhysUtil.OmvVectorToJolt(actor.Position), PhysUtil.OmvRotationToJolt(actor.Rotation),
                actor.MotionType, isStatic ? JoltWorld.StaticLayer : JoltWorld.MovingLayer))
            {
                settings.UserData = userData;

                // Until phase 5's contact callback combines per-part materials, the body has
                // the root prim's.
                settings.Friction = actor.Material.DynamicFriction;
                settings.Restitution = actor.Material.Restitution;

                if (actor.Physical)
                {
                    settings.AngularDamping = DEFAULT_ANGULAR_DAMPING;
                    settings.LinearDamping = DEFAULT_LINEAR_DAMPING;
                    settings.MaxAngularVelocity = MAX_ANGULAR_VELOCITY;

                    // PhysX gave physical prims swept collision (CCD) when use_ccd was on.
                    // Without it a small prim falling fast passes through the terrain.
                    settings.MotionQuality = Settings.Instance.UseCCD ? MotionQuality.LinearCast : MotionQuality.Discrete;
                }

                // PHYSX DIFFERENCE: PhysX let each actor have its own sleep threshold (the PhysX
                // engine used 0.01, mass-normalised kinetic energy). Jolt has one, for the whole
                // world (PhysicsSettings.PointVelocitySleepThreshold, 3 cm/s), so bodies come to
                // rest at a slightly different moment.
                return scene.World.Bodies.CreateAndAddBody(settings,
                    actor.MotionType == MotionType.Dynamic ? Activation.Activate : Activation.DontActivate);
            }
        }

        public static JoltActor CreateProperInitialActor(PhysicsShape meshedShape, JoltScene scene, LibreMetaverse.Vector3 pos, 
            LibreMetaverse.Quaternion rotation, JoltScene.AddPrimShapeFlags flags, out bool kinematicStatic,
            Material material)
        {
            bool isPhysical = (flags & JoltScene.AddPrimShapeFlags.Physical) != 0;
            kinematicStatic = false;

            JoltActor actor;
            if (isPhysical)
            {
                actor = JoltActorFactory.CreateRigidDynamic(scene, meshedShape, pos, rotation, isPhysical, kinematicStatic, material);
            }
            else
            {
                if ((flags & JoltScene.AddPrimShapeFlags.FromSceneStartup) != 0)
                {
                    actor = JoltActorFactory.CreateRigidStatic(scene, meshedShape, pos, rotation, material);
                }
                else
                {
                    kinematicStatic = true;
                    actor = JoltActorFactory.CreateRigidDynamic(scene, meshedShape, pos, rotation, isPhysical, kinematicStatic, material);
                }
            }

            return actor;
        }
    }
}

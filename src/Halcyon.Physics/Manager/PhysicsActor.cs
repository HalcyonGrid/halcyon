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
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Physics.Manager
{
    public delegate void PositionUpdate();

    public enum CollisionEventUpdateType
    {
        /// <summary>
        /// A collision with an object or avatar started
        /// </summary>
        CollisionBegan,
        /// <summary>
        /// A collision with an object or avatar ended
        /// </summary>
        CollisionEnded,
        /// <summary>
        /// A collision with an object or avatar continues
        /// </summary>
        CollisionContinues,


        /// <summary>
        /// A list of object collisions that are continuing
        /// </summary>
        BulkCollisionsContinue,

        /// <summary>
        /// A list of avatar collisions that are continuing
        /// </summary>
        BulkAvatarCollisionsContinue,


        /// <summary>
        /// Object began colliding with land
        /// </summary>
        LandCollisionBegan,
        /// <summary>
        /// Object stopped colliding with land
        /// </summary>
        LandCollisionEnded,
        /// <summary>
        /// The object continues to collide with land
        /// </summary>
        LandCollisionContinues,


        /// <summary>
        /// A collision with a character (avatar) has begun
        /// </summary>
        CharacterCollisionBegan,
        /// <summary>
        /// A collision with a character (avatar) has ended
        /// </summary>
        CharacterCollisionEnded,
        /// <summary>
        /// Object continues colliding with a character (avatar)
        /// </summary>
        CharacterCollisionContinues,

        /// <summary>
        /// A general notification from the physical character to its controller 
        /// about objects it has collided with due to its own movement
        /// </summary>
        CharacterCollisionsChanged
    }

    public class CollisionEventUpdate : EventArgs
    {
        public CollisionEventUpdateType Type;
        public uint OtherColliderLocalId;
        public UUID OtherColliderUUID;

        public IEnumerable<uint> BulkCollisionData;
        public Vector3 CollisionLocation;
    }

    public struct CameraData
    {
        public Quaternion CameraRotation;
        public Vector3 CameraPosition;
        public bool MouseLook;
        public bool Valid;
        public Quaternion HeadRotation;
        public Quaternion BodyRotation;
    }

    /// <summary>
    /// What a prim (<see cref="Halcyon.Physics.JoltPrim"/>) and an avatar
    /// (<see cref="Halcyon.Physics.JoltCharacter"/>) have in common, for the code that deals with either:
    /// ray-cast hits (<see cref="ContactResult"/>), the engine's table of body owners and its force commands.
    /// Everything that only one kind has is on that class (ADR physics/0004).
    /// </summary>
    public abstract class PhysicsActor
    {
        public delegate void RequestTerseUpdate();
        public delegate void CollisionUpdate(EventArgs e);
        public delegate void AfterResumeCallback();

        public event PositionUpdate OnPositionUpdate;
        public event RequestTerseUpdate OnRequestTerseUpdate;
        public event CollisionUpdate OnCollisionUpdate;

        public abstract uint LocalID { get; set; }

        public abstract UUID Uuid { get; set; }

        public abstract ActorType PhysicsActorType { get; }

        public abstract bool IsPhysical { get; }

        public abstract bool Disposed { get; }

        public abstract LibreMetaverse.Vector3 Position { get; set; }

        public abstract Quaternion Rotation { get; set; }

        public abstract LibreMetaverse.Vector3 Velocity { get; set; }

        /// <summary>
        /// Applies a force on the simulation thread (queued by <c>AddForceCmd</c>).
        /// </summary>
        public abstract void AddForceSync(Vector3 Force, Vector3 forceOffset, ForceType type);

        /// <summary>Called as a terse update is requested, before the event is raised: a body that wants to know what it asked to have sent (the state a viewer will extrapolate from) overrides it.</summary>
        protected virtual void NoteTerseUpdateRequested()
        {
        }

        public void RequestPhysicsTerseUpdate()
        {
            NoteTerseUpdateRequested();

            // Make a temporary copy of the event to avoid possibility of
            // a race condition if the last subscriber unsubscribes
            // immediately after the null check and before the event is raised.
            RequestTerseUpdate handler = OnRequestTerseUpdate;
            if (handler != null)
            {
                handler();
            }
        }

        public void RequestPhysicsPositionUpdate()
        {
            PositionUpdate handler = OnPositionUpdate;
            if (handler != null)
            {
                handler();
            }
        }

        public void SendCollisionUpdate(EventArgs e)
        {
            CollisionUpdate handler = OnCollisionUpdate;
            if (handler != null)
            {
                handler(e);
            }
        }
    }
}

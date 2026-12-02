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
using System.Collections.Concurrent;
using System.Collections.Generic;
using JoltPhysicsSharp;
using Halcyon.Physics.Manager;

namespace Halcyon.Physics
{
    /// <summary>
    /// A prim that hits an avatar moves it (ADR physics/0008 items 1 and 2).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The avatar's inner body is kinematic and placed, so to the solver it has infinite mass and a prim bounces off it as off a wall. The contact callbacks note each touch of a dynamic prim with an
    /// avatar's inner body (<see cref="NoteAvatarHit"/>, on Jolt's threads, from the prim's own state: never <see cref="ActorForBody"/>, which asks Jolt's locking interface and deadlocks the
    /// step when called from a callback). After the step <see cref="ApplyAvatarHits"/> makes one exchange per avatar and prim, by the rule of <see cref="JoltCharacter"/>'s
    /// <c>ReceivePrimHit</c>: the two-body impulse goes to the avatar through <see cref="JoltCharacter.AddForceSync"/> (so the 500 m/s bound applies) and the prim's velocity is put right to the
    /// finite-mass result, additively, so that the friction the solver gave it on its other contacts is kept.
    /// </para>
    /// </remarks>
    public partial class JoltScene
    {
        /// <summary>What the callbacks saw of one prim touching one avatar's inner body in one step.</summary>
        private struct AvatarHit
        {
            public JoltCharacter Avatar;
            public JoltPrim Prim;

            /// <summary>The contact normal, from the prim into the avatar.</summary>
            public System.Numerics.Vector3 Normal;

            /// <summary>The prim's speed along the normal before the step: its velocity at the touching point less the step's gravity.</summary>
            public float PrimSpeed;

            /// <summary>The avatar's own speed along the normal (<see cref="JoltCharacter.VelocityForHits"/>, its own velocity and the floor it rides: never its reported velocity, which carries what a prim pressed into the controller was pushed out by).</summary>
            public float AvatarSpeed;
        }

        private readonly ConcurrentQueue<AvatarHit> _avatarHits = new ConcurrentQueue<AvatarHit>();

        /// <summary>The strongest hit of each avatar and prim in the step, kept between steps so that a contact that lasts allocates nothing (simulation thread only).</summary>
        private readonly Dictionary<(JoltCharacter, JoltPrim), AvatarHit> _strongestAvatarHits = new Dictionary<(JoltCharacter, JoltPrim), AvatarHit>();

        /// <summary>Whether a prim's hit moves an avatar at all; a test may turn it off to see what the exchange changes.</summary>
        internal bool PrimsMoveAvatars = true;

        /// <summary>
        /// Called from the contact callbacks (Jolt's threads, during the step) for each contact once its sides are known. Notes a dynamic prim touching an avatar's inner body; everything else is
        /// left alone. A contact the settings made a sensor (a phantom, a volume detect) has no response, so no exchange.
        /// </summary>
        private void NoteAvatarHit(PhysicsSystem system, in Body body1, in Body body2, in ContactManifold manifold, in ContactSide side1, in ContactSide side2, in ContactSettings settings)
        {
            if (!PrimsMoveAvatars || settings.IsSensor || manifold.PointCount == 0) return;

            bool avatarIs2;
            if (side2.Character != null && side1.Root != null) avatarIs2 = true;
            else if (side1.Character != null && side2.Root != null) avatarIs2 = false;
            else return;

            JoltCharacter avatar = avatarIs2 ? side2.Character : side1.Character;
            JoltPrim prim = avatarIs2 ? side1.Root : side2.Root;
            Body primBody = avatarIs2 ? body1 : body2;
            if (primBody.MotionType != MotionType.Dynamic) return;

            // Jolt's normal points from body 1 into body 2: from the prim into the avatar when the avatar is body 2.
            System.Numerics.Vector3 n = avatarIs2 ? manifold.WorldSpaceNormal : -manifold.WorldSpaceNormal;

            System.Numerics.Vector3 p = System.Numerics.Vector3.Zero;
            for (uint i = 0; i < manifold.PointCount; i++)
            {
                p += avatarIs2 ? manifold.GetWorldSpaceContactPointOn1(i) : manifold.GetWorldSpaceContactPointOn2(i);
            }
            p /= manifold.PointCount;

            // The callback runs after Jolt has added the step's gravity (ADR physics/0007 S3's trap): it is taken out.
            System.Numerics.Vector3 vp = primBody.GetPointVelocity(p) - system.Gravity * _stepSeconds * prim.GravityFactor;

            System.Numerics.Vector3 va = PhysUtil.OmvVectorToJolt(avatar.OwnVelocity) + avatar.FloorVelocity(system);

            _avatarHits.Enqueue(new AvatarHit
            {
                Avatar = avatar,
                Prim = prim,
                Normal = n,
                PrimSpeed = System.Numerics.Vector3.Dot(vp, n),
                AvatarSpeed = System.Numerics.Vector3.Dot(va, n),
            });
        }

        /// <summary>
        /// After the step and the avatars' moves, on the simulation thread: one exchange per avatar and prim, the strongest touch of the step (the greatest closing speed).
        /// </summary>
        private void ApplyAvatarHits()
        {
            if (_avatarHits.IsEmpty) return;

            Dictionary<(JoltCharacter, JoltPrim), AvatarHit> strongest = _strongestAvatarHits;
            strongest.Clear();
            while (_avatarHits.TryDequeue(out AvatarHit hit))
            {
                (JoltCharacter, JoltPrim) key = (hit.Avatar, hit.Prim);
                if (!strongest.TryGetValue(key, out AvatarHit best) || hit.PrimSpeed - hit.AvatarSpeed > best.PrimSpeed - best.AvatarSpeed)
                {
                    strongest[key] = hit;
                }
            }

            foreach (AvatarHit hit in strongest.Values)
            {
                if (hit.Avatar.Disposed || hit.Prim.Disposed) continue;

                hit.Avatar.ReceivePrimHit(this, hit.Prim, hit.Normal, hit.PrimSpeed, hit.AvatarSpeed);
            }
        }
    }
}

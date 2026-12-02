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

using System.Collections.Generic;
using System.Numerics;
using JoltPhysicsSharp;

namespace Halcyon.Physics
{
    /// <summary>
    /// Impulses and velocity changes held until the next step, as PhysX held them.
    /// </summary>
    /// <remarks>
    /// PhysX applied every force, impulse and velocity change given to an actor at the next
    /// simulate, so reading the actor's velocity in between returned the velocity of the last
    /// step. Jolt's <see cref="BodyInterface.AddImpulse(in BodyID, in Vector3)"/> and
    /// <see cref="BodyInterface.AddLinearVelocity"/> change the velocity at once. The engine's
    /// code reads velocities after applying impulses within a frame (the vehicle motor after the
    /// hover, for one) and computes its corrections from what it reads, so applied at once they
    /// cancel each other. Jolt's forces and torques already wait for the step and are not held
    /// here. Simulation thread only; the methods are the <see cref="BodyInterface"/> ones they
    /// stand for.
    /// </remarks>
    internal sealed class PendingImpulses
    {
        private struct Pending
        {
            public BodyID Body;
            public Vector3 LinearVelocity;
            public Vector3 AngularVelocity;
            public Vector3 Impulse;
            public Vector3 AngularImpulse;
            public List<KeyValuePair<Vector3, Vector3>> ImpulsesAtPoints;
        }

        private readonly Dictionary<uint, Pending> _pending = new Dictionary<uint, Pending>();

        private Pending For(BodyID body)
        {
            Pending pending;
            if (!_pending.TryGetValue(body.ID, out pending))
            {
                pending = new Pending { Body = body };
            }

            return pending;
        }

        public void AddImpulse(BodyID body, Vector3 impulse)
        {
            Pending pending = For(body);
            pending.Impulse += impulse;
            _pending[body.ID] = pending;
        }

        public void AddImpulse(BodyID body, Vector3 impulse, Vector3 point)
        {
            Pending pending = For(body);
            if (pending.ImpulsesAtPoints == null) pending.ImpulsesAtPoints = new List<KeyValuePair<Vector3, Vector3>>();
            pending.ImpulsesAtPoints.Add(new KeyValuePair<Vector3, Vector3>(impulse, point));
            _pending[body.ID] = pending;
        }

        public void AddAngularImpulse(BodyID body, Vector3 angularImpulse)
        {
            Pending pending = For(body);
            pending.AngularImpulse += angularImpulse;
            _pending[body.ID] = pending;
        }

        public void AddLinearVelocity(BodyID body, Vector3 linearVelocity)
        {
            Pending pending = For(body);
            pending.LinearVelocity += linearVelocity;
            _pending[body.ID] = pending;
        }

        public void AddLinearAndAngularVelocity(BodyID body, Vector3 linearVelocity, Vector3 angularVelocity)
        {
            Pending pending = For(body);
            pending.LinearVelocity += linearVelocity;
            pending.AngularVelocity += angularVelocity;
            _pending[body.ID] = pending;
        }

        /// <summary>
        /// Applies everything held, just before the step. A body destroyed since (a prim rebuilt
        /// or removed) loses what was held for it, as a released PhysX actor did.
        /// </summary>
        public void Apply(BodyInterface bodies)
        {
            if (_pending.Count == 0) return;

            foreach (Pending pending in _pending.Values)
            {
                BodyID body = pending.Body;
                if (!bodies.IsAdded(body)) continue;

                if (pending.LinearVelocity != Vector3.Zero || pending.AngularVelocity != Vector3.Zero)
                    bodies.AddLinearAndAngularVelocity(body, pending.LinearVelocity, pending.AngularVelocity);

                if (pending.Impulse != Vector3.Zero)
                    bodies.AddImpulse(body, pending.Impulse);

                if (pending.AngularImpulse != Vector3.Zero)
                    bodies.AddAngularImpulse(body, pending.AngularImpulse);

                if (pending.ImpulsesAtPoints != null)
                {
                    foreach (KeyValuePair<Vector3, Vector3> impulse in pending.ImpulsesAtPoints)
                    {
                        bodies.AddImpulse(body, impulse.Key, impulse.Value);
                    }
                }
            }

            _pending.Clear();
        }
    }
}

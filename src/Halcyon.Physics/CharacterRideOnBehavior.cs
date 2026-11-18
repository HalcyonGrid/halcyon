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
using System.Linq;
using System.Text;
using JoltPhysicsSharp;

namespace Halcyon.Physics
{
    /// <summary>
    /// Decides whether an avatar is carried by the physical prim it stands on: only once it has
    /// stood on that prim for a second. Under PhysX this was the controller's behaviour callback
    /// (ride on the touched object, or not); <see cref="JoltCharacter"/> asks
    /// <see cref="IsRideOnBody"/> before each move and adds the ground's velocity when it says so.
    /// </summary>
    class CharacterRideOnBehavior
    {
        /// <summary>
        /// The amount of time that a user must stay standing on top of an object before
        /// </summary>
        private const uint MIN_TIME_TO_STICK_TO_OBJECT = 1000;

        private readonly JoltScene _scene;
        private ulong _timeBeganStandingOnPrim;
        private JoltPrim _standingOnPrim;

        public CharacterRideOnBehavior(JoltScene scene)
        {
            _scene = scene;
        }

        public void AvatarStandingOn(JoltPrim prim)
        {
            if (_standingOnPrim != prim)
            {
                _timeBeganStandingOnPrim = _scene.CharacterTicks();
                _standingOnPrim = prim;
            }
        }

        public void AvatarNotStandingOnPrim()
        {
            _standingOnPrim = null;
            _timeBeganStandingOnPrim = 0;
        }

        internal void AvatarKicked(JoltPrim physxPrim)
        {
            if (_standingOnPrim == physxPrim)
            {
                AvatarNotStandingOnPrim();
            }
        }

        /// <summary>
        /// PhysX's GetBehaviorFlags for the shape the controller touched: whether to ride on it.
        /// </summary>
        public bool IsRideOnBody(BodyID body)
        {
            if (_standingOnPrim == null)
            {
                return false;
            }

            JoltPrim shapePrim = _scene.ActorForBody(body) as JoltPrim;

            return IsRideOnPrim(shapePrim);
        }

        public bool IsRideOnPrim(JoltPrim shapePrim)
        {
            if (shapePrim == _standingOnPrim && _scene.CharacterTicks() - _timeBeganStandingOnPrim > MIN_TIME_TO_STICK_TO_OBJECT)
            {
                return true;
            }

            return false;
        }
    }
}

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

namespace Halcyon.Physics.Commands
{
    struct SetKinematicCmd : ICommand
    {
        private JoltPrim _actor;
        private bool _kinematic;

        public SetKinematicCmd(JoltPrim actor, bool kinematic)
        {
            _actor = actor;
            _kinematic = kinematic;
        }

        #region ICommand Members

        public void Execute(JoltScene scene)
        {
            if (_actor.Disposed) return;

            DoKinematic(scene);
        }

        private void DoKinematic(JoltScene scene)
        {
            /**
             * Reference Mantis #0001860
             * 
             * The bug was that SetKinematic(false) was coming in after the object 
             * was made non-physical by a call to SetStatus(PHYSICS, FALSE). That would 
             * then try to set the kinematic to a dynamic with a trimesh shape. 
             * 
             * This necessitates the below check for _actor.IsPhysical == true
             */
            if (_actor.HasDynActor && _actor.IsPhysical)
            {
                bool wasKinematic = _actor.IsKinematic;

                if (wasKinematic != _kinematic)
                {
                    //SetKinematicFlag stops the body when it becomes kinematic, as this
                    //command cleared the force and velocities
                    _actor.SetKinematicFlag(_kinematic);
                    _actor.SyncWithPhysics(0.0f, 0, 0);

                    if (_kinematic)
                    {
                        _actor.InvalidateCollisionData();
                        scene.PrimMadeStaticKinematic(_actor);
                    }
                    else
                    {
                        _actor.InvalidateCollisionData();
                        scene.PrimMadeDynamic(_actor);
                        //also wake the actor up
                        _actor.WakeUp();
                    }
                }
            }
        }


        public bool AffectsMultiplePrims()
        {
            return false;
        }

        public JoltPrim GetTargetPrim()
        {
            return _actor;
        }

        public bool RemoveWaitAndCheckReady()
        {
            return true;
        }
        #endregion


        public bool IsCullable
        {
            get { return true; }
        }
    }
}

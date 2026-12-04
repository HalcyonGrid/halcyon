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
using Halcyon.Framework;

namespace Halcyon.Physics.Commands
{
    internal class PrepChildPrimAndLinkCmd : IMultiPrimCommand
    {
        private JoltPrim _parent;
        private JoltPrim _child;
        private JoltPrim.LinkRequest _request;
        private LibreMetaverse.Vector3 _localPos;
        private LibreMetaverse.Quaternion _localRot;

        private PhysicsShape _newShape;

        private List<JoltPrim> _affectedPrims;
        private int _delayCount = 0;

        public PrepChildPrimAndLinkCmd(JoltPrim parent, JoltPrim child, LibreMetaverse.Vector3 localPos,
            LibreMetaverse.Quaternion localRot, JoltPrim.LinkRequest request)
        {
            Util.ThrowIfNull(parent, "parent");
            Util.ThrowIfNull(child, "child");

            _parent = parent;
            _child = child;
            _request = request;
            _localPos = localPos;
            _localRot = localRot;
            _newShape = null;
            _affectedPrims = null; // see GetTargetPrims
        }

        public void Execute(JoltScene scene)
        {
            if (_newShape == null)
            {
                if (_parent.Disposed || _child.Disposed)
                {
                    //a prim was deleted: nothing to link, and the request is over
                    _child.EndLinkRequest(_request);
                    _parent.ReleaseLinkHold();
                    return;
                }

                _child.Parent = _parent;

                //we need to remesh the prim and then free the old shapes
                _child.BeginDelayCommands(this);
                scene.MeshingStageImpl.QueueForMeshing(_child.SOPName, _child.Shape, _child.Size, 
                    Meshing.MeshingStage.SCULPT_MESH_LOD, _parent.IsPhysical, null, false,
                        delegate(PhysicsShape meshedShape)
                        {
                            _newShape = meshedShape;
                            scene.QueueCommand(this);
                        }
                    );
            }
            else
            {
                // Whatever happens, the request ends and the child's commands are let go.
                try
                {
                    if (_parent.Disposed || _child.Disposed)
                    {
                        //a prim was deleted while the child was being meshed: the mesh is not used, and a child
                        //that is still there is not left the child of a prim that is gone
                        _newShape.DecRef();
                        if (!_child.Disposed) _child.Parent = null;
                    }
                    else
                    {
                        // The root's mass is worked out when the last request toward it is done, not after each child (ReleaseLinkHold).
                        _parent.LinkPrimAsChildSync(_newShape, _child, _localPos, _localRot, true);
                    }
                }
                finally
                {
                    try
                    {
                        _parent.ReleaseLinkHold();
                    }
                    finally
                    {
                        _child.EndLinkRequest(_request);
                        _child.EndDelayCommands();
                    }
                }
            }
        }

        public void AddDelay()
        {
            _delayCount++;
        }

        public IEnumerable<JoltPrim> GetTargetPrims()
        {
            // The child's own children are copied here, on the physics thread that dequeues the command and is the only one that changes them, and not in the constructor, which
            // runs on the caller's thread: copying a Dictionary's keys while the physics thread adds to it throws ("Destination array is not long enough"), as it did in CI.
            if (_affectedPrims == null)
            {
                _affectedPrims = new List<JoltPrim> { _parent, _child };
                _affectedPrims.AddRange(_child.ChildShapes.Keys);
            }
            return _affectedPrims;
        }

        public bool AffectsMultiplePrims()
        {
            return true;
        }

        public JoltPrim GetTargetPrim()
        {
            throw new NotImplementedException();
        }

        public bool RemoveWaitAndCheckReady()
        {
            if (--_delayCount <= 0) return true;

            return false;
        }


        public bool IsCullable
        {
            get { return false; }
        }
    }
}

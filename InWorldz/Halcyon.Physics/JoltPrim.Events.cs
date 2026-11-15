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
using OpenSim.Region.Physics.Manager;

namespace Halcyon.Physics
{
    /// <summary>
    /// The prim's events and the helpers that raise them. They were on PhysicsActor until it was
    /// reduced to what prims and avatars share (ADR physics/0004); only prims raise these.
    /// </summary>
    public partial class JoltPrim
    {
        public delegate void RequestPersistence();
        public delegate void ComplexityError(string errorMessage);
        public delegate CameraData GetCameraData();
        public delegate OpenSim.Framework.Geom.Box RequestOBB();

#pragma warning disable 67 // OnNeedsPersistence is subscribed to but never raised; see RequestPhysicsNeedsPersistence
        public event RequestPersistence OnNeedsPersistence;
#pragma warning restore 67
        public event ComplexityError OnComplexityError;
        public event GetCameraData OnPhysicsRequestingCameraData;
        public event RequestOBB OnPhysicsRequestingOBB;

        public string SOPName;
        public string SOPDescription;

        public CameraData TryGetCameraData()
        {
            GetCameraData handler = OnPhysicsRequestingCameraData;
            if (handler != null)
            {
                return handler();
            }

            return new CameraData { Valid = false };
        }

        public void TriggerComplexityError(string errorMessage)
        {
            ComplexityError handler = OnComplexityError;
            if (handler != null)
            {
                handler(errorMessage);
            }
        }

        public void RequestPhysicsNeedsPersistence()
        {
            // Kept as it was: this raises the terse update, not OnNeedsPersistence, so nothing has
            // ever raised OnNeedsPersistence (InWorldz-era code, unchanged by the Jolt port).
            RequestPhysicsTerseUpdate();
        }

        public OpenSim.Framework.Geom.Box DoRequestOBB()
        {
            RequestOBB handler = OnPhysicsRequestingOBB;
            if (handler != null)
            {
                return handler();
            }

            return null;
        }

        public void SetMaterial(IMaterial materialDesc, bool applyToEntireObject)
        {
            SetMaterial(materialDesc, applyToEntireObject, MaterialChanges.All);
        }
    }
}

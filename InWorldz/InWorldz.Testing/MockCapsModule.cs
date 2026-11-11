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
using System.Threading.Tasks;
using OpenSim.Region.Framework.Interfaces;

namespace InWorldz.Testing
{
    public class MockCapsModule : ICapabilitiesModule
    {
        public ICapsControl CreateCaps(LibreMetaverse.UUID agentId, string path)
        {
            return new MockCapsControl();
        }

        public void RemoveCaps(LibreMetaverse.UUID agentId)
        {
        }

        public OpenSim.Framework.Communications.Capabilities.Caps GetCapsForUser(LibreMetaverse.UUID agentId)
        {
            return null;
        }

        public void SetAgentCapsSeeds(OpenSim.Framework.AgentCircuitData agent)
        {
        }

        public Dictionary<ulong, string> GetChildrenSeeds(LibreMetaverse.UUID agentID)
        {
            return null;
        }

        public string GetChildSeed(LibreMetaverse.UUID agentID, ulong handle)
        {
            return null;
        }

        public void SetChildrenSeed(LibreMetaverse.UUID agentID, Dictionary<ulong, string> seeds)
        {
        }

        public void DropChildSeed(LibreMetaverse.UUID agentID, ulong handle)
        {
        }

        public string GetCapsPath(LibreMetaverse.UUID agentId)
        {
            return agentId.ToString();
        }
    }
}

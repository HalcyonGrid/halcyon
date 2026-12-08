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
using ProtoBuf;

namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>
    /// The message that corresponds to a POST on /object2/
    /// </summary>
    [ProtoContract]
    public class ObjectPostMessage
    {
        /// <summary>
        /// Protobuf serialized scene object group
        /// </summary>
        [ProtoMember(1)]
        public byte[] Sog;

        /// <summary>
        /// The position this object should be on when it hits this region
        /// </summary>
        [ProtoMember(2)]
        public LibreMetaverse.Vector3? Pos;

        /// <summary>
        /// Number of avatars to expect that are coming in riding on this prim
        /// </summary>
        [ProtoMember(3)]
        public int NumAvatars;

        /// <summary>
        /// Number of avatars to expect that are coming in riding on this prim
        /// </summary>
        [ProtoMember(4)]
        public Guid[] Avatars;

        /// <summary>
        /// Optional: the milliseconds between the sender suspending the object's physics (the start of its crossing) and writing this message. A duration and not a timestamp, so that no clock has to agree between
        /// the regions. A region that does not send it (an older release) leaves it null. Handoff brief 63c-0; ADR 0045 point 5.
        /// </summary>
        [ProtoMember(5)]
        public double? SuspendedMilliseconds;

        /// <summary>
        /// Optional (ADR 0048 point 3; AGENTS.md rule 5: an optional field, added at the end): the held riders of the vehicle, each an avatar whose viewer is late that crosses on with the vehicle. A held rider is not in
        /// <see cref="Avatars"/>, so that a region of the previous minor, which ignores this field, does not wait for a rider who will never come there. The region entered says which entries it took in the
        /// <see cref="HeldRiderWire.ConfirmationHeader"/> of its answer.
        /// </summary>
        [ProtoMember(6)]
        public List<HeldRiderMessage> HeldRiders;

        static ObjectPostMessage()
        {
            ProtoBuf.Serializer.PrepareSerializer<ObjectPostMessage>();
        }
    }
}

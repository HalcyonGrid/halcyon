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

using System.Net;
using LibreMetaverse;
using LibreMetaverse.Interfaces;
using LibreMetaverse.Packets;

namespace OpenSim.Region.ClientStack.LindenUDP
{
    /// <summary>
    /// A serialized packet on its way to a client: the data, who it is for, its throttle
    /// category, and the bookkeeping needed to resend it and to return its buffer to the pool.
    /// </summary>
    /// <remarks>
    /// This class used to live in the LibreMetaverse 1.x library, which carried it on Halcyon's
    /// behalf. LibreMetaverse 3 keeps only its own client-side variant, so the server-side one
    /// lives here, next to its only users.
    /// </remarks>
    public sealed class OutgoingPacket
    {
        /// <summary>The <see cref="LLUDPClient"/> to send the packet to, or null for a raw send.</summary>
        public readonly LLUDPClient Client;
        /// <summary>Packet data to send. If the flags or sequence number need to be
        /// updated, they are written directly into this buffer.</summary>
        public readonly UDPPacketBuffer Buffer;
        /// <summary>Sequence number of the wrapped packet</summary>
        public uint SequenceNumber;
        /// <summary>Number of times this packet has been resent</summary>
        public int ResendCount;
        /// <summary>Environment.TickCount when this packet was last sent over the wire</summary>
        public int TickCount;
        /// <summary>Packet type</summary>
        public PacketType Type;
        /// <summary>Size of the data in the buffer</summary>
        public int DataSize;
        /// <summary>
        /// The size that was added to the unacknowledged-bytes counters when this packet first went out, and so the size an
        /// acknowledgement takes off: <see cref="DataSize"/> changes after that (a resend appends acknowledgements), this does not.
        /// 0 for a packet that was not counted (unreliable). See <see cref="UnackedAccounting"/>.
        /// </summary>
        public int UnackedCounted;
        /// <summary>Throttling category this packet belongs to</summary>
        public int Category;
        /// <summary>Was the buffer acquired from a pool, to which it must be returned</summary>
        public readonly bool BufferFromPool;

        /// <summary>Reference count used to know when it is safe to return the buffer to the pool</summary>
        private int _refCount;
        private readonly object _refCountLock = new object();

        /// <summary>The endpoint this data is headed for</summary>
        public IPEndPoint Destination
        {
            get { return Buffer.RemoteEndPoint as IPEndPoint; }
        }

        public OutgoingPacket(LLUDPClient client, byte[] buffer, int category, int dataSize, IPEndPoint destination,
            bool fromBufferPool, PacketType type)
        {
            SequenceNumber = 0;
            ResendCount = 0;
            TickCount = 0;

            Client = client;
            Category = category;
            BufferFromPool = fromBufferPool;
            Type = type;
            DataSize = dataSize;
            Buffer = new UDPPacketBuffer(buffer, dataSize, destination, category);
        }

        public void AddRef()
        {
            if (BufferFromPool)
            {
                lock (_refCountLock)
                {
                    ++_refCount;
                }
            }
        }

        public void DecRef(IByteBufferPool returnPool)
        {
            if (!BufferFromPool)
                return;

            bool returnToBuffer = false;
            lock (_refCountLock)
            {
                if (--_refCount <= 0)
                    returnToBuffer = true;
            }

            if (returnToBuffer)
                returnPool.ReturnBytes(Buffer.Data);
        }
    }
}

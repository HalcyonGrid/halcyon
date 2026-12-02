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

using System.Runtime.CompilerServices;
using LibreMetaverse;
using ProtoBuf;
using ProtoBuf.Meta;

namespace Halcyon.Framework
{
    // LibreMetaverse 1.x, as built for Halcyon, declared protobuf contracts on Vector3 and
    // Quaternion themselves ([ProtoContract], members 1 to 3 or 1 to 4). LibreMetaverse 3 does
    // not, and its structs are read-only, so protobuf-net can neither describe nor populate
    // them. Thoosa's stored scene objects and the messages regions exchange contain both types.
    //
    // The surrogates below have exactly the old shape, so the bytes on disk and on the wire
    // are unchanged. They are registered by a module initializer: any code that can reach a
    // protobuf contract in this code base has loaded this assembly first.

    [ProtoContract]
    internal struct ProtoVector3
    {
        [ProtoMember(1)] public float X;
        [ProtoMember(2)] public float Y;
        [ProtoMember(3)] public float Z;

        public static implicit operator ProtoVector3(Vector3 v)
        {
            return new ProtoVector3 { X = v.X, Y = v.Y, Z = v.Z };
        }

        public static implicit operator Vector3(ProtoVector3 v)
        {
            return new Vector3(v.X, v.Y, v.Z);
        }
    }

    [ProtoContract]
    internal struct ProtoQuaternion
    {
        [ProtoMember(1)] public float X;
        [ProtoMember(2)] public float Y;
        [ProtoMember(3)] public float Z;
        [ProtoMember(4)] public float W;

        public static implicit operator ProtoQuaternion(Quaternion q)
        {
            return new ProtoQuaternion { X = q.X, Y = q.Y, Z = q.Z, W = q.W };
        }

        public static implicit operator Quaternion(ProtoQuaternion q)
        {
            return new Quaternion(q.X, q.Y, q.Z, q.W);
        }
    }

    public static class ProtobufSurrogates
    {
        private static readonly object s_lock = new object();
        private static bool s_registered;

        /// <summary>
        /// Teaches protobuf-net to serialize the LibreMetaverse math structs. Runs automatically
        /// when this assembly loads; calling it again is harmless.
        /// </summary>
        // Deliberate: this assembly is the application's own serialization setup, and every process that
        // loads it needs the surrogates before the first Serializer call.
#pragma warning disable CA2255
        [ModuleInitializer]
#pragma warning restore CA2255
        public static void Register()
        {
            lock (s_lock)
            {
                if (s_registered)
                    return;

                RuntimeTypeModel.Default.Add(typeof(Vector3), false).SetSurrogate(typeof(ProtoVector3));
                RuntimeTypeModel.Default.Add(typeof(Quaternion), false).SetSurrogate(typeof(ProtoQuaternion));
                s_registered = true;
            }
        }
    }
}

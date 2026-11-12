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

using System.IO;
using LibreMetaverse;
using NUnit.Framework;
using ProtoBuf;

namespace OpenSim.Framework.Tests
{
    /// <summary>
    /// Stored scene objects (Thoosa) and inter-region messages are protobuf and contain vectors
    /// and rotations. These tests pin their wire format to what LibreMetaverse 1.x produced.
    /// </summary>
    [TestFixture]
    public class ProtobufSurrogateTests
    {
        [ProtoContract]
        public class Sample
        {
            [ProtoMember(1)] public Vector3 Position;
            [ProtoMember(2)] public Quaternion Rotation;
            [ProtoMember(3)] public Vector3? Optional;
            [ProtoMember(4)] public Vector3[] Path;
            [ProtoMember(5)] public Quaternion[] Turns;
        }

        [ProtoContract]
        public class VectorOnly
        {
            [ProtoMember(1)] public Vector3 Position;
        }

        [Test]
        public void VectorsAndRotationsRoundTrip()
        {
            Sample original = new Sample
            {
                Position = new Vector3(1.5f, -2.5f, 3.25f),
                Rotation = new Quaternion(0.1f, 0.2f, 0.3f, 0.9f),
                Optional = new Vector3(7f, 8f, 9f),
                Path = new[] { new Vector3(1f, 0f, 0f), new Vector3(0f, 1f, 0f) },
                Turns = new[] { Quaternion.Identity },
            };

            Sample copy = RoundTrip(original);

            Assert.AreEqual(original.Position, copy.Position);
            Assert.AreEqual(original.Rotation, copy.Rotation);
            Assert.AreEqual(original.Optional, copy.Optional);
            CollectionAssert.AreEqual(original.Path, copy.Path);
            CollectionAssert.AreEqual(original.Turns, copy.Turns);
        }

        [Test]
        public void AbsentOptionalVectorStaysAbsent()
        {
            Sample copy = RoundTrip(new Sample { Position = new Vector3(1f, 2f, 3f) });

            Assert.IsNull(copy.Optional);
        }

        [Test]
        public void VectorWireFormatMatchesStoredData()
        {
            // Field 1, length 15: X (field 1) = 1.0f, Y (field 2) = 2.0f, Z (field 3) = 3.0f,
            // each a fixed32. This is what a LibreMetaverse 1.x Vector3 member looked like.
            byte[] stored =
            {
                0x0A, 0x0F,
                0x0D, 0x00, 0x00, 0x80, 0x3F,
                0x15, 0x00, 0x00, 0x00, 0x40,
                0x1D, 0x00, 0x00, 0x40, 0x40,
            };

            Sample read;
            using (MemoryStream stream = new MemoryStream(stored))
                read = Serializer.Deserialize<Sample>(stream);

            Assert.AreEqual(new Vector3(1f, 2f, 3f), read.Position);

            // Written from a class with no other struct members: a non-nullable struct member
            // is always emitted, even when it holds its default value.
            using (MemoryStream stream = new MemoryStream())
            {
                Serializer.Serialize(stream, new VectorOnly { Position = new Vector3(1f, 2f, 3f) });
                CollectionAssert.AreEqual(stored, stream.ToArray());
            }
        }

        [Test]
        public void QuaternionWireFormatMatchesStoredData()
        {
            // Field 2, length 20: X, Y, Z, W as fields 1 to 4, each a fixed32.
            byte[] stored =
            {
                0x12, 0x14,
                0x0D, 0x00, 0x00, 0x80, 0x3F,
                0x15, 0x00, 0x00, 0x00, 0x40,
                0x1D, 0x00, 0x00, 0x40, 0x40,
                0x25, 0x00, 0x00, 0x80, 0x40,
            };

            Sample read;
            using (MemoryStream stream = new MemoryStream(stored))
                read = Serializer.Deserialize<Sample>(stream);

            Assert.AreEqual(new Quaternion(1f, 2f, 3f, 4f), read.Rotation);
        }

        private static Sample RoundTrip(Sample value)
        {
            using (MemoryStream stream = new MemoryStream())
            {
                Serializer.Serialize(stream, value);
                stream.Position = 0;
                return Serializer.Deserialize<Sample>(stream);
            }
        }
    }
}

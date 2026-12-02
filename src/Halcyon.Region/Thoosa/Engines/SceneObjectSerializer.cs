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
using Halcyon.Region.Framework.Scenes.Serialization;
using System.IO;

namespace Halcyon.Region.Data.Thoosa.Engines
{
    public class SceneObjectSerializer : ISceneObjectSerializer
    {
        #region ISceneObjectSerializer Members

        public byte[] SerializePartToBytes(Halcyon.Region.Framework.Scenes.SceneObjectPart part, SerializationFlags flags)
        {
            Serialization.SceneObjectPartSnapshot snap = Serialization.SceneObjectPartSnapshot.FromSceneObjectPart(part, flags);

            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize<Serialization.SceneObjectPartSnapshot>(ms, snap);
                return ms.ToArray();
            }
        }

        public byte[] SerializeGroupToBytes(Halcyon.Region.Framework.Scenes.SceneObjectGroup group, SerializationFlags flags)
        {
            Serialization.SceneObjectGroupSnapshot snap = Serialization.SceneObjectGroupSnapshot.FromSceneObjectGroup(group, flags);

            using (MemoryStream ms = new MemoryStream())
            {
                ProtoBuf.Serializer.Serialize<Serialization.SceneObjectGroupSnapshot>(ms, snap);
                return ms.ToArray();
            }
        }

        public Halcyon.Region.Framework.Scenes.SceneObjectPart DeserializePartFromBytes(byte[] serializedPart)
        {
            using (MemoryStream ms = new MemoryStream(serializedPart))
            {
                var snap = ProtoBuf.Serializer.Deserialize<Serialization.SceneObjectPartSnapshot>(ms);
                return snap.ToSceneObjectPart();
            }
        }

        public Halcyon.Region.Framework.Scenes.SceneObjectGroup DeserializeGroupFromBytes(byte[] serializedGroup)
        {
            using (MemoryStream ms = new MemoryStream(serializedGroup))
            {
                var snap = ProtoBuf.Serializer.Deserialize<Serialization.SceneObjectGroupSnapshot>(ms);
                return snap.ToSceneObjectGroup();
            }
        }

        public Halcyon.Region.Framework.Scenes.SceneObjectGroup DeserializeGroupFromBytes(byte[] serializedGroup, int maxParts)
        {
            // The parts are counted in a pass over the wire format that builds nothing (and stops as soon as the bound is passed): deserialising first and counting after would build one
            // part snapshot for every entry of a body of empty entries, two bytes each.
            int parts = CountParts(serializedGroup, maxParts);
            if (parts == 0 || parts > maxParts)
                throw new InvalidDataException("A scene object of " + (parts > maxParts ? "more than " + maxParts : parts.ToString()) + " parts is outside the accepted range (1 to " + maxParts + ").");

            using (MemoryStream ms = new MemoryStream(serializedGroup))
            {
                var snap = ProtoBuf.Serializer.Deserialize<Serialization.SceneObjectGroupSnapshot>(ms);
                return snap.ToSceneObjectGroup();
            }
        }

        #endregion

        /// <summary>The fields of <see cref="Serialization.SceneObjectGroupSnapshot"/> that hold parts (its root part and its repeated child parts).</summary>
        private const int RootPartField = 1;
        private const int ChildPartsField = 2;

        /// <summary>
        /// The number of parts a serialised group holds, counted from the wire format without building any: one for a root part (however many times it is repeated, they merge into one) and one
        /// for each child entry. Stops counting once the total passes <paramref name="stopAfter"/> (the result is then <paramref name="stopAfter"/> + 1), so the work is bounded by the bound and
        /// not by the size of the body.
        /// </summary>
        private static int CountParts(byte[] serializedGroup, int stopAfter)
        {
            bool root = false;
            int children = 0;
            ProtoBuf.ProtoReader.State state = ProtoBuf.ProtoReader.State.Create(serializedGroup, null);
            try
            {
                int field;
                while ((field = state.ReadFieldHeader()) > 0)
                {
                    if (field == RootPartField)
                        root = true;
                    else if (field == ChildPartsField && ++children + (root ? 1 : 0) > stopAfter)
                        return stopAfter + 1;
                    state.SkipField();
                }
            }
            finally
            {
                state.Dispose();
            }
            return children + (root ? 1 : 0);
        }
    }
}

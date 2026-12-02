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
using System.IO;
using System.Linq;
using System.Text;
using Halcyon.Region.Framework.Scenes;
using ProtoBuf;
using Halcyon.Region.Framework.Scenes.Serialization;

namespace Halcyon.Region.Data.Thoosa.Serialization
{
    /// <summary>
    /// A snapshot in time of the current state of a SceneObjectGroup that is 
    /// also protobuf serializable
    /// </summary>
    [ProtoContract]
    public class SceneObjectGroupSnapshot
    {
        [ProtoMember(1)]
        public SceneObjectPartSnapshot RootPart;

        [ProtoMember(2)]
        public SceneObjectPartSnapshot[] ChildParts;

        /// <summary>
        /// Whether or not this attachment needs to be stored. Serialized so that we
        /// can send it around between regions. That way we remember to save the
        /// attachment when the user finally logs out from a region they didnt make
        /// the edits from
        /// </summary>
        [ProtoMember(3)]
        public bool TaintedAttachment;

        /// <summary>
        /// Whether or not this is a temporary attachment that should not be saved
        /// back to inventory
        /// </summary>
        [ProtoMember(4)]
        public bool TempAttachment;

        /// <summary>
        /// The group's linkset data store (handoff brief 105 batch S2-1, ADR scripting/0003): Halcyon's one byte layout, version 1, unchanged. Omitted when the store is empty, so an object
        /// without one is the same bytes as before. A reader checks it and drops it whole if it fails; an older reader skips the member.
        /// </summary>
        [ProtoMember(5)]
        public byte[] LinksetData;

        /// <summary>
        /// The key of the object or avatar that rezzed the group (handoff brief 105 batch S1-4). Omitted when there is none, so an object that was not rezzed with one is the same bytes as before;
        /// an older reader skips the member.
        /// </summary>
        [ProtoMember(6)]
        public Guid? RezzerId;

        /// <summary>
        /// The group's start string as UTF-8 bytes, at most 1024 (<c>REZ_PARAM_STRING</c>). Omitted when empty. A reader drops a value over the limit or that is not UTF-8 and loads the object without it.
        /// </summary>
        [ProtoMember(7)]
        public byte[] StartString;


        static SceneObjectGroupSnapshot()
        {
            ProtoBuf.Serializer.PrepareSerializer<SceneObjectGroupSnapshot>();
        }

        /// <summary>
        /// Creates a new snapshot from the given group
        /// </summary>
        /// <param name="sog"></param>
        /// <returns></returns>
        public static SceneObjectGroupSnapshot FromSceneObjectGroup(SceneObjectGroup sog, SerializationFlags flags)
        {
            SceneObjectGroupSnapshot snapshot = new SceneObjectGroupSnapshot
            {
                RootPart = SceneObjectPartSnapshot.FromSceneObjectPart(sog.RootPart, flags)
            };

            var parts = sog.GetParts();
            SceneObjectPartSnapshot[] partsSnap;

            //do we have more than just the root?
            if (parts.Count > 1)
            {
                List<SceneObjectPartSnapshot> partsCollect = new List<SceneObjectPartSnapshot>();

                foreach (SceneObjectPart part in parts)
                {
                    if (!part.IsRootPart())
                    {
                        partsCollect.Add(SceneObjectPartSnapshot.FromSceneObjectPart(part, flags));
                    }
                }

                partsSnap = partsCollect.ToArray();
            }
            else
            {
                //nope, just the root
                partsSnap = new SceneObjectPartSnapshot[0];
            }

            snapshot.ChildParts = partsSnap;
            snapshot.LinksetData = sog.LinksetData.ToBytes();   // null for an empty store
            snapshot.RezzerId = sog.RezzerId == LibreMetaverse.UUID.Zero ? (Guid?)null : sog.RezzerId.Guid;   // null for none
            snapshot.StartString = sog.StartString.Length == 0 ? null : System.Text.Encoding.UTF8.GetBytes(sog.StartString);

            if (sog.IsAttachment && sog.HasGroupChanged)
            {
                snapshot.TaintedAttachment = true;
            }
            else
            {
                snapshot.TaintedAttachment = false;
            }

            if (sog.IsAttachment && sog.IsTempAttachment)
            {
                snapshot.TempAttachment = true;
            }
            else
            {
                snapshot.TempAttachment = false;
            }


            return snapshot;
        }

        internal static SceneObjectGroupSnapshot FromBytes(byte[] bytes, int start)
        {
            using (MemoryStream ms = new MemoryStream(bytes, start, bytes.Length - start))
            {
                return ProtoBuf.Serializer.Deserialize<SceneObjectGroupSnapshot>(ms);
            }
        }

        internal SceneObjectGroup ToSceneObjectGroup()
        {
            SceneObjectGroup sog = new SceneObjectGroup();

            SceneObjectPart rootPart = RootPart.ToSceneObjectPart();

            sog.SetRootPart(rootPart);

            if (ChildParts != null)
            {
                foreach (var partSnap in ChildParts)
                {
                    SceneObjectPart childPart = partSnap.ToSceneObjectPart();

                    int originalLinkNum = childPart.LinkNum;
                    // an object asset may repeat a part's id: the first part of an id is kept
                    if (!sog.AddPartKeepingFirst(childPart))
                        continue;

                    // SceneObjectGroup.AddPart() tries to be smart and automatically set the LinkNum.
                    // We override that here
                    if (originalLinkNum != 0)
                        childPart.LinkNum = originalLinkNum;

                    childPart.StoreUndoState();
                }
            }

            sog.TaintedAttachment = this.TaintedAttachment;
            sog.IsTempAttachment = this.TempAttachment;
            if (LinksetData != null)
                sog.LoadLinksetData(LinksetData, "Thoosa");
            if (RezzerId.HasValue)
                sog.LoadRezzerId(new LibreMetaverse.UUID(RezzerId.Value));
            if (StartString != null)
                sog.LoadStartString(StartString, "Thoosa");

            return sog;
        }

        internal void SerializeToStream(Stream s)
        {
            ProtoBuf.Serializer.Serialize<SceneObjectGroupSnapshot>(s, this);
        }
    }
}

// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Linq;
using LibreMetaverse;
using ProtoBuf;

namespace Halcyon.Framework.Communications.Messages
{
    /// <summary>One animation override of an avatar in the form the crossing message carries it (<see cref="AgentPutMessage.AnimationOverrides"/>, handoff brief 123 item B9).</summary>
    [ProtoContract]
    public class PackedAnimationOverride
    {
        [ProtoMember(1)]
        public string State;

        [ProtoMember(2)]
        public Guid AnimID;

        [ProtoMember(3)]
        public string Name;

        [ProtoMember(4)]
        public Guid ObjectID;

        internal static PackedAnimationOverride[] FromEntries(AnimationOverrideEntry[] entries)
        {
            if (entries == null || entries.Length == 0)
                return null;   // nothing is written for none: the message is the bytes of the previous minor's
            return entries.Where(e => e != null).Select(e => new PackedAnimationOverride { State = e.State, AnimID = e.AnimID.Guid, Name = e.Name, ObjectID = e.ObjectID.Guid }).ToArray();
        }

        internal static AnimationOverrideEntry[] ToEntries(PackedAnimationOverride[] packed)
        {
            if (packed == null || packed.Length == 0)
                return null;
            return packed.Where(p => p != null).Select(p => new AnimationOverrideEntry { State = p.State, AnimID = new UUID(p.AnimID), Name = p.Name, ObjectID = new UUID(p.ObjectID) }).ToArray();
        }
    }
}

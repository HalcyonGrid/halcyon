// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;

namespace Halcyon.Region.CoreModules.Avatar.InstantMessage
{
    /// <summary>
    /// A stored instant message in the shape the <c>ReadOfflineMsgs</c> answer carries it (handoff brief 20 session B item 4, <c>docs/offline-messages/viewer-capability.md</c>), which is the shape
    /// the viewer reads it in (Firestorm <c>LLIMProcessing::requestOfflineMessagesCoro</c>: <c>from_agent_id</c>, <c>to_agent_id</c>, <c>from_group</c>, <c>offline</c>, <c>dialog</c>,
    /// <c>transaction-id</c>, <c>timestamp</c>, <c>from_agent_name</c>, <c>message</c>, <c>parent_estate_id</c>, <c>region_id</c>, <c>position</c>, <c>binary_bucket</c>; the hyphen in
    /// <c>transaction-id</c> is the viewer's own spelling).
    /// </summary>
    internal static class OfflineMessageLlsd
    {
        /// <summary>
        /// Whether the answer itself can carry the message: the ones nothing else in the region does anything with when it arrives (the instant message, friendship and group modules only pass them
        /// on to the viewer). The others (a friendship acceptance makes a calling card and a presence update, a group notice is rebuilt and its item is held for the member, an inventory offer
        /// starts a transfer) need the module that handles them, so they are handed to the scene as the UDP path hands them over.
        /// </summary>
        internal static bool IsCarried(GridInstantMessage im)
        {
            if (im.fromGroup)
                return im.dialog == (byte)InstantMessageDialog.GroupInvitation;

            return im.dialog == (byte)InstantMessageDialog.MessageFromAgent
                || im.dialog == (byte)InstantMessageDialog.MessageFromObject
                || im.dialog == (byte)InstantMessageDialog.FriendshipOffered
                || im.dialog == (byte)InstantMessageDialog.FriendshipDeclined
                || im.dialog == (byte)InstantMessageDialog.GroupInvitation;
        }

        /// <summary>
        /// The message as the viewer reads it. <c>offline</c> is 1 (<c>IM_OFFLINE</c>): it was read from the store, whatever the sender put in the byte, and it is what makes the viewer answer a
        /// friendship offer by <c>AcceptFriendship</c>. A friendship offer and a group invitation carry <b>no transaction id</b>: the viewer answers an offline one by the capability
        /// <c>AcceptFriendship</c> or <c>AcceptGroupInvite</c> when it has none (<c>use_offline_cap</c>), and the capability finds the offer by who made it, so the id the sender's viewer made up is no use to it.
        /// </summary>
        internal static OSDMap ToLlsd(GridInstantMessage im)
        {
            OSDMap map = new OSDMap
            {
                ["from_agent_id"] = OSD.FromUUID(new UUID(im.fromAgentID)),
                ["to_agent_id"] = OSD.FromUUID(new UUID(im.toAgentID)),
                ["from_group"] = OSD.FromInteger(im.fromGroup ? 1 : 0),
                ["offline"] = OSD.FromInteger(1),
                ["dialog"] = OSD.FromInteger(im.dialog),
                ["timestamp"] = OSD.FromInteger((int)Math.Min(im.timestamp, int.MaxValue)),
                ["from_agent_name"] = OSD.FromString(XmlSafeText.Clean(im.fromAgentName)),
                ["message"] = OSD.FromString(XmlSafeText.Clean(im.message)),
                ["parent_estate_id"] = OSD.FromInteger((int)Math.Min(im.ParentEstateID, int.MaxValue)),
                ["region_id"] = OSD.FromUUID(new UUID(im.RegionID)),
                ["position"] = new OSDArray { OSD.FromReal(Finite(im.Position.X)), OSD.FromReal(Finite(im.Position.Y)), OSD.FromReal(Finite(im.Position.Z)) },
                ["binary_bucket"] = OSD.FromBinary(im.binaryBucket ?? Array.Empty<byte>()),
            };

            if (im.dialog != (byte)InstantMessageDialog.FriendshipOffered && im.dialog != (byte)InstantMessageDialog.GroupInvitation)
                map["transaction-id"] = OSD.FromUUID(new UUID(im.imSessionID));

            return map;
        }

        private static double Finite(float value)
        {
            return float.IsNaN(value) || float.IsInfinity(value) ? 0.0 : value;
        }
    }
}

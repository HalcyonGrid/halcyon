/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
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

using System;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Data
{
    /// <summary>Why <see cref="InventoryItemRules.CheckUpdate"/> refused an item update.</summary>
    public enum InventoryItemRule
    {
        /// <summary>The item belongs to another agent.</summary>
        ItemNotOwned,
        /// <summary>The everyone, group or next-owner permissions of a worn item do not change.</summary>
        WornPermissions,
    }

    /// <summary>What <see cref="InventoryItemRules.CheckUpdate"/> decided: the item to store, or the rule that refused.</summary>
    public readonly struct InventoryItemUpdate
    {
        /// <summary>The item to store when allowed: a new object, the stored item with the update applied. Null when refused.</summary>
        public InventoryItemBase Item { get; }

        public InventoryItemRule? Refused { get; }

        /// <summary>True when the update changed the everyone, group or next-owner permissions.</summary>
        public bool PermissionsChanged { get; }

        /// <summary>
        /// True when the update asked to change the item's group or group-owned flag and the change was not made: the agent is not
        /// in the group, or nothing could say whether they are. The stored group fields are kept; the rest of the update applies.
        /// </summary>
        public bool GroupKept { get; }

        public InventoryItemUpdate(InventoryItemBase item, InventoryItemRule? refused, bool permissionsChanged, bool groupKept = false)
        {
            Item = item;
            Refused = refused;
            PermissionsChanged = permissionsChanged;
            GroupKept = groupKept;
        }
    }

    /// <summary>
    /// The rules for a viewer's update of an item's properties (ADR inventory/0002 point 3, "Items"): which fields a viewer
    /// may change, the permission masks limited by the base permissions, the slam bit and flag on an object whose
    /// permissions change, and the refusal of a permission change on a worn item. A mask is taken as the viewer sent it:
    /// viewers send every mask on every update, so a mask of 0 means none (the UDP path read an everyone mask of 0 as "no
    /// change", which the ADR corrects).
    ///
    /// It reads no asset and no scene: the caller says whether the item is worn (the region from the avatar's appearance,
    /// the inventory service from the stored attachment list). Pure: nothing here reads or writes storage.
    ///
    /// The one writer of an item's properties is the inventory service's AISv3 item update (<c>PATCH /item</c>, worn from the
    /// stored attachment list). The region's UDP <c>UpdateInventoryItem</c>, the second writer that ADR inventory/0002 point 3
    /// put these rules under (worn from the avatar's appearance), is retired (docs/inventory/udp-writers-migration.md).
    ///
    /// The slam flag (<see cref="InventoryItemFlags.ObjectSlamPerm"/>) is set after the viewer's flags are applied, so it is
    /// stored with the slam bit, as every other path that sets the bit stores it (a give, an item put into an object's
    /// contents). The UDP path used to set it and then overwrite it with the viewer's flags. Nothing observable depends on
    /// it: the rez reads the bit, and the region strips both before sending an item to a viewer.
    /// </summary>
    public static class InventoryItemRules
    {
        /// <summary>
        /// The slam bit in an item's current permissions: the next rez after a transfer sets the parts' next-owner and
        /// everyone masks from the item. The region reads it (<c>ScenePermBits.SLAM</c>, the same value).
        /// </summary>
        public const uint SlamBit = 0x00000008;

        /// <summary>The message a viewer is given when the permissions of a worn item are to change (the words the region's UDP update used; now the body of the service's 403).</summary>
        public const string WornPermissionsMessage = "To change an attachment's permissions, you must first drop it or detach it.";

        /// <summary>
        /// The owner mask to send a viewer: the stored current mask, without the slam bit for an item that is not an object (the
        /// region's UDP senders repair that in <c>LLClientView</c>; an object keeps it, the viewer expects it).
        /// </summary>
        public static uint OwnerMaskForViewer(InventoryItemBase item)
        {
            return item.InvType == (int)InventoryType.Object ? item.CurrentPermissions : item.CurrentPermissions & ~SlamBit;
        }

        /// <summary>The flags to send a viewer: the stored flags, without the slam flag for an item that is not an object.</summary>
        public static uint FlagsForViewer(InventoryItemBase item)
        {
            return item.InvType == (int)InventoryType.Object ? item.Flags : item.Flags & ~(uint)InventoryItemFlags.ObjectSlamPerm;
        }

        /// <summary>
        /// Decides an update of <paramref name="stored"/> to the properties of <paramref name="requested"/>, as
        /// <paramref name="agentId"/>. The fields a viewer may change are the name, description, the everyone, group and
        /// next-owner masks (each limited by the base mask), the group and group-owned flag (to a group the agent is in; see
        /// <paramref name="isGroupMember"/>), the creation date (0 means now),
        /// the sale price and type, and the flags (all but the bit that says the asset is a coalesced set). The inventory type, asset, asset type, folder, owner, creator, and the
        /// base and current masks are kept as stored (a move and an asset change are separate operations). When the
        /// permissions of an object change, the slam bit is set in the current mask and the slam flag in the flags, so the
        /// next rez after a transfer applies them.
        /// </summary>
        /// <param name="worn">Whether the item is worn as an attachment: its permissions then do not change.</param>
        /// <param name="isGroupMember">
        /// Whether the agent is a member of a group, for the group fields: a viewer may set an item's group only to a group the
        /// agent belongs to, and mark the item group-owned only for such a group (the rules do not read group data themselves).
        /// Clearing the group or the flag, and sending the stored values back (viewers send every field on every update), need
        /// no check. When null, nothing can be verified and a change to another group is not made: the stored group fields
        /// are kept (<see cref="InventoryItemUpdate.GroupKept"/>), as the inventory service, which has no group service, does.
        /// </param>
        public static InventoryItemUpdate CheckUpdate(UUID agentId, InventoryItemBase stored, InventoryItemBase requested, bool worn,
            Func<UUID, bool> isGroupMember = null)
        {
            if (stored == null)
                throw new ArgumentNullException(nameof(stored));
            if (requested == null)
                throw new ArgumentNullException(nameof(requested));

            if (stored.Owner != agentId)
                return new InventoryItemUpdate(null, InventoryItemRule.ItemNotOwned, false);

            uint everyone = requested.EveryOnePermissions & stored.BasePermissions;
            uint group = requested.GroupPermissions & stored.BasePermissions;
            uint next = requested.NextPermissions & stored.BasePermissions;

            // The export rule of the in-world edit (SceneObjectPart.UpdatePermissions): anyone may be given the export bit only
            // while the owner's current and the base permissions have it and the next owner may modify, copy and transfer; a
            // reduced next-owner mask clears it again. (In-world the next-owner test is "all bits"; an item's masks as a viewer
            // sends them are tested for the three permissions a viewer shows.)
            const uint export = (uint)PermissionMask.Export;
            const uint modifyCopyTransfer = (uint)(PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Transfer);
            if ((everyone & export) != 0 &&
                ((stored.CurrentPermissions & export) == 0 || (stored.BasePermissions & export) == 0 || (next & modifyCopyTransfer) != modifyCopyTransfer))
                everyone &= ~export;

            bool permissionsChanged = everyone != stored.EveryOnePermissions
                || group != stored.GroupPermissions
                || next != stored.NextPermissions;

            if (permissionsChanged && worn)
                return new InventoryItemUpdate(null, InventoryItemRule.WornPermissions, true);

            UUID groupId;
            bool groupOwned;
            bool groupKept = CheckGroupFields(stored, requested, isGroupMember, out groupId, out groupOwned);

            InventoryItemBase item = (InventoryItemBase)stored.Clone();
            item.Name = requested.Name;
            item.Description = requested.Description;
            item.EveryOnePermissions = everyone;
            item.GroupPermissions = group;
            item.NextPermissions = next;
            item.GroupID = groupId;
            item.GroupOwned = groupOwned;
            item.CreationDate = requested.CreationDate == 0 ? Util.UnixTimeSinceEpoch() : requested.CreationDate;
            // The type is the stored one (an update that names another is not a rename of the thing); so is the flag bit that says the
            // asset is a coalesced set, which the rez reads. The viewer's other flags (wearable type, the slam and overwrite flags) are applied.
            item.InvType = stored.InvType;
            item.SalePrice = requested.SalePrice;
            item.SaleType = requested.SaleType;
            const uint structural = (uint)InventoryItemBase.Flag.OBJECT_HAS_MULTIPLE_ITEMS;
            item.Flags = (requested.Flags & ~structural) | (stored.Flags & structural);

            // Whether it is an object is the stored item's type, not the one the update names (as the region always decided).
            if (permissionsChanged && stored.InvType == (int)InventoryType.Object)
            {
                item.CurrentPermissions |= SlamBit;
                item.Flags |= (uint)InventoryItemFlags.ObjectSlamPerm;
            }

            return new InventoryItemUpdate(item, null, permissionsChanged, groupKept);
        }

        /// <summary>
        /// The one rule for a viewer's change of the group of a thing (an item in an agent's inventory, an object, an item in a
        /// prim): clearing the group is always allowed, sending the stored group back is no change, and any other group only if the
        /// agent is a member of it. With no way to tell (<paramref name="isGroupMember"/> null) a different group is refused.
        /// </summary>
        public static bool GroupChangeAllowed(UUID storedGroup, UUID requestedGroup, Func<UUID, bool> isGroupMember)
        {
            return requestedGroup == UUID.Zero
                || requestedGroup == storedGroup
                || (isGroupMember != null && isGroupMember(requestedGroup));
        }

        /// <summary>
        /// The group and group-owned flag to store. The viewer's group picker lists only the groups the agent is in, and a viewer
        /// echoes the stored group and flag on every update, so a request naming any other group is not a viewer's: it is not
        /// believed. The pair is decided together: a group change that cannot be verified keeps both stored values. Returns true
        /// when something asked for was not done.
        /// </summary>
        private static bool CheckGroupFields(InventoryItemBase stored, InventoryItemBase requested, Func<UUID, bool> isGroupMember,
            out UUID group, out bool groupOwned)
        {
            group = stored.GroupID;
            groupOwned = stored.GroupOwned;

            Func<UUID, bool> isMember = id => isGroupMember != null && id != UUID.Zero && isGroupMember(id);

            if (requested.GroupID == UUID.Zero)
            {
                // Clearing is always allowed, and an item that is group-owned but has no group makes no sense.
                group = UUID.Zero;
                groupOwned = false;
                return false;
            }

            if (requested.GroupID != stored.GroupID)
            {
                if (!GroupChangeAllowed(stored.GroupID, requested.GroupID, isGroupMember))
                    return true;   // keep the stored group and flag
                group = requested.GroupID;
                groupOwned = false;
            }

            // The flag: clearing is always allowed; the stored value comes back as it is; setting needs a group the agent is in.
            if (!requested.GroupOwned)
            {
                groupOwned = false;
                return false;
            }
            if (groupOwned && group == stored.GroupID)
                return false;
            if (isMember(group))
            {
                groupOwned = true;
                return false;
            }
            return true;
        }
    }
}

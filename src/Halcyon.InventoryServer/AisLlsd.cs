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
using System.Collections.Generic;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using Halcyon.Framework;

namespace Halcyon.InventoryServer
{
    /// <summary>
    /// AISv3's LLSD for folders, items and links, both ways (ADR inventory/0002 point 10; the fields are those the viewers
    /// read, docs/inventory/inventory-service-survey.md section 1). What is written uses integers for every type and mask,
    /// which every viewer and LibreMetaverse read; what is read accepts what viewers send: types as integers or names,
    /// flags as an integer or the four big-endian bytes of <c>ll_sd_from_U32</c>.
    /// </summary>
    public static class AisLlsd
    {
        /// <summary>The length of a folder's and an item's name in code points (the column counts characters); longer names are cut, as the viewers cut them.</summary>
        public const int MaxNameLength = 63;

        /// <summary>The length of an item's description in code points.</summary>
        public const int MaxDescriptionLength = 127;

        public static bool IsLink(InventoryItemBase item)
        {
            return item.AssetType == (int)AssetType.Link || item.AssetType == (int)AssetType.LinkFolder;
        }

        private static OSD Mask(uint mask)
        {
            return OSD.FromInteger(unchecked((int)mask));
        }

        /// <summary>A folder: <c>category_id</c>, <c>parent_id</c>, <c>name</c>, <c>type_default</c>, <c>agent_id</c>, <c>version</c>.</summary>
        public static OSDMap Category(InventoryFolderBase folder)
        {
            return new OSDMap
            {
                ["category_id"] = OSD.FromUUID(folder.ID),
                ["parent_id"] = OSD.FromUUID(folder.ParentID),
                ["name"] = OSD.FromString(folder.Name ?? String.Empty),
                ["type_default"] = OSD.FromInteger(folder.Type),
                ["agent_id"] = OSD.FromUUID(folder.Owner),
                ["version"] = OSD.FromInteger(folder.Version),
            };
        }

        /// <summary>
        /// An item, or a link (<c>linked_id</c> in place of <c>asset_id</c>). A link's target is not embedded here; see
        /// <see cref="WithTarget"/>.
        /// </summary>
        /// <param name="parentOverride">The parent to report, or null for the item's own (an orphan is reported with none)</param>
        public static OSDMap Item(InventoryItemBase item, UUID? parentOverride = null)
        {
            OSDMap map = new OSDMap
            {
                ["item_id"] = OSD.FromUUID(item.ID),
                ["parent_id"] = OSD.FromUUID(parentOverride ?? item.Folder),
                ["agent_id"] = OSD.FromUUID(item.Owner),
                ["name"] = OSD.FromString(item.Name ?? String.Empty),
                ["desc"] = OSD.FromString(item.Description ?? String.Empty),
                ["type"] = OSD.FromInteger(item.AssetType),
                ["inv_type"] = OSD.FromInteger(item.InvType),
                ["flags"] = Mask(Halcyon.Data.InventoryItemRules.FlagsForViewer(item)),
                ["created_at"] = OSD.FromInteger(item.CreationDate),
                ["permissions"] = new OSDMap
                {
                    ["creator_id"] = OSD.FromUUID(item.CreatorIdAsUuid),
                    ["owner_id"] = OSD.FromUUID(item.Owner),
                    ["last_owner_id"] = OSD.FromUUID(item.Owner),
                    ["group_id"] = OSD.FromUUID(item.GroupID),
                    ["is_owner_group"] = OSD.FromBoolean(item.GroupOwned),
                    ["base_mask"] = Mask(item.BasePermissions),
                    ["owner_mask"] = Mask(Halcyon.Data.InventoryItemRules.OwnerMaskForViewer(item)),
                    ["group_mask"] = Mask(item.GroupPermissions),
                    ["everyone_mask"] = Mask(item.EveryOnePermissions),
                    ["next_owner_mask"] = Mask(item.NextPermissions),
                },
                ["sale_info"] = new OSDMap
                {
                    ["sale_price"] = OSD.FromInteger(item.SalePrice),
                    ["sale_type"] = OSD.FromInteger(item.SaleType),
                },
            };

            if (IsLink(item))
                map["linked_id"] = OSD.FromUUID(item.AssetID);
            else
                map["asset_id"] = OSD.FromUUID(item.AssetID);

            return map;
        }

        /// <summary>A link with its target embedded (<c>_embedded.item</c> or <c>_embedded.category</c>), as viewers expect.</summary>
        public static OSDMap WithTarget(OSDMap link, InventoryItemBase targetItem, InventoryFolderBase targetFolder)
        {
            if (targetItem != null)
                link["_embedded"] = new OSDMap { ["item"] = Item(targetItem) };
            else if (targetFolder != null)
                link["_embedded"] = new OSDMap { ["category"] = Category(targetFolder) };
            return link;
        }

        public static OSDArray Ids(IEnumerable<UUID> ids)
        {
            OSDArray array = new OSDArray();
            foreach (UUID id in ids)
                array.Add(OSD.FromUUID(id));
            return array;
        }

        public static OSDMap Versions(IReadOnlyDictionary<UUID, int> versions)
        {
            OSDMap map = new OSDMap();
            foreach (KeyValuePair<UUID, int> version in versions)
                map[version.Key.ToString()] = OSD.FromInteger(version.Value);
            return map;
        }

        /// <summary>An unsigned 32-bit value as a viewer may send it: an integer, the four big-endian bytes, a real or text.</summary>
        public static uint UInt(OSD value)
        {
            switch (value.Type)
            {
                case OSDType.Binary:
                    byte[] bytes = value.AsBinary();
                    if (bytes.Length < 4)
                        return 0;
                    return ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
                case OSDType.Integer:
                    return unchecked((uint)value.AsInteger());
                case OSDType.Real:
                    return unchecked((uint)(long)value.AsReal());
                case OSDType.String:
                    long parsed;
                    return long.TryParse(value.AsString(), out parsed) ? unchecked((uint)parsed) : 0;
                default:
                    return value.AsUInteger();
            }
        }

        /// <summary>An asset type as a viewer sends it: a number, or a name ("object", "link").</summary>
        public static int AssetTypeOf(OSD value)
        {
            if (value.Type == OSDType.String)
            {
                int number;
                if (Int32.TryParse(value.AsString(), out number))
                    return number;
                return (int)Utils.StringToAssetType(value.AsString());
            }
            return (sbyte)value.AsInteger();
        }

        /// <summary>An inventory type as a viewer sends it: a number, or a name ("object", "wearable").</summary>
        public static int InventoryTypeOf(OSD value)
        {
            if (value.Type == OSDType.String)
            {
                int number;
                if (Int32.TryParse(value.AsString(), out number))
                    return number;
                return (int)Utils.StringToInventoryType(value.AsString());
            }
            return (sbyte)value.AsInteger();
        }

        /// <summary>A sale type as a viewer sends it: a number, or a name ("not", "orig", "copy", "cntn").</summary>
        public static byte SaleTypeOf(OSD value)
        {
            if (value.Type == OSDType.String)
            {
                int number;
                if (Int32.TryParse(value.AsString(), out number))
                    return (byte)number;
                return (byte)Utils.StringToSaleType(value.AsString());
            }
            return (byte)value.AsInteger();
        }

        /// <summary>A folder type from a viewer's folder LLSD: <c>type_default</c>, or <c>type</c> (what viewers' rename sends).</summary>
        public static bool TryFolderType(OSDMap map, out short type)
        {
            OSD value;
            if (map.TryGetValue("type_default", out value) || map.TryGetValue("type", out value))
            {
                if (value.Type == OSDType.String)
                {
                    int number;
                    type = Int32.TryParse(value.AsString(), out number) ? (short)number : (short)Utils.StringToFolderType(value.AsString());
                }
                else
                {
                    type = (sbyte)value.AsInteger();
                }
                return true;
            }
            type = 0;
            return false;
        }

        public static string Cut(string text, int length)
        {
            if (text == null)
                return String.Empty;
            return TextLimits.TruncateCodePoints(text, length);
        }

        /// <summary>
        /// Applies the fields of a viewer's item LLSD (a whole item or only what changed) to a copy of the stored item, for
        /// <see cref="Halcyon.Data.InventoryItemRules.CheckUpdate"/>, which decides which of them may change. A field that
        /// is absent keeps the stored value. The parent, <c>hash_id</c> and the asset are not applied here.
        /// </summary>
        public static InventoryItemBase ApplyItemFields(InventoryItemBase stored, OSDMap update)
        {
            InventoryItemBase requested = (InventoryItemBase)stored.Clone();
            OSD value;

            // A name or description that is not a string is ignored: AsString on a map or an array reads as empty, which would blank the field.
            if (update.TryGetValue("name", out value) && value.Type == OSDType.String)
                requested.Name = Cut(value.AsString(), MaxNameLength);
            if (update.TryGetValue("desc", out value) && value.Type == OSDType.String)
                requested.Description = Cut(value.AsString(), MaxDescriptionLength);
            if (update.TryGetValue("flags", out value))
                requested.Flags = UInt(value);
            if (update.TryGetValue("inv_type", out value))
                requested.InvType = InventoryTypeOf(value);
            if (update.TryGetValue("created_at", out value))
                requested.CreationDate = value.AsInteger();

            if (update.TryGetValue("permissions", out value) && value is OSDMap permissions)
            {
                if (permissions.TryGetValue("everyone_mask", out value))
                    requested.EveryOnePermissions = UInt(value);
                if (permissions.TryGetValue("group_mask", out value))
                    requested.GroupPermissions = UInt(value);
                if (permissions.TryGetValue("next_owner_mask", out value))
                    requested.NextPermissions = UInt(value);
                if (permissions.TryGetValue("group_id", out value))
                    requested.GroupID = value.AsUUID();
                if (permissions.TryGetValue("is_owner_group", out value))
                    requested.GroupOwned = value.AsBoolean();
            }

            if (update.TryGetValue("sale_info", out value) && value is OSDMap sale)
            {
                if (sale.TryGetValue("sale_price", out value))
                    requested.SalePrice = Math.Max(0, value.AsInteger());
                if (sale.TryGetValue("sale_type", out value))
                    requested.SaleType = SaleTypeOf(value);
            }

            return requested;
        }
    }
}

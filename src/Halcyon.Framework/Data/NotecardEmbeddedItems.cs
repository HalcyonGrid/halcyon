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
using System.Globalization;
using System.Linq;
using System.Text;
using Halcyon.Configuration;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Data
{
    /// <summary>
    /// The two per-grid limits of the notecard record (ADR inventory/0004 point 9, the owner's answer of 2026-11-17): the size of a notecard
    /// asset a save may store and the number of embedded items a save checks. The region's <c>[Inventory]</c> section sets them
    /// (<c>notecard_max_bytes</c>, <c>notecard_max_embedded_items</c>); a value outside its bounds is not used, the default is, and
    /// <see cref="Warnings"/> says so.
    /// </summary>
    public sealed class NotecardLimits
    {
        public const int DefaultMaxBytes = 256 * 1024;
        public const int DefaultMaxEmbeddedItems = 256;

        /// <summary>At least the largest text a notecard may hold (64 KiB) with the smallest block a viewer writes.</summary>
        public const int MinMaxBytes = 70 * 1024;
        public const int MaxMaxBytes = 16 * 1024 * 1024;
        public const int MinMaxEmbeddedItems = 0;
        public const int MaxMaxEmbeddedItems = 4096;

        public int MaxBytes { get; }
        public int MaxEmbeddedItems { get; }

        /// <summary>What was wrong with the configuration, for the log (never a value that could be a secret: these are numbers).</summary>
        public IReadOnlyList<string> Warnings { get; }

        public NotecardLimits(int maxBytes = DefaultMaxBytes, int maxEmbeddedItems = DefaultMaxEmbeddedItems)
        {
            if (maxBytes < MinMaxBytes || maxBytes > MaxMaxBytes)
                throw new ArgumentOutOfRangeException(nameof(maxBytes));
            if (maxEmbeddedItems < MinMaxEmbeddedItems || maxEmbeddedItems > MaxMaxEmbeddedItems)
                throw new ArgumentOutOfRangeException(nameof(maxEmbeddedItems));
            MaxBytes = maxBytes;
            MaxEmbeddedItems = maxEmbeddedItems;
            Warnings = Array.Empty<string>();
        }

        private NotecardLimits(int maxBytes, int maxEmbeddedItems, List<string> warnings)
        {
            MaxBytes = maxBytes;
            MaxEmbeddedItems = maxEmbeddedItems;
            Warnings = warnings;
        }

        public static NotecardLimits Read(IConfigSource source)
        {
            IConfig config = source?.Configs["Inventory"];
            List<string> warnings = new List<string>();
            int bytes = ReadBounded(config, "notecard_max_bytes", DefaultMaxBytes, MinMaxBytes, MaxMaxBytes, warnings);
            int items = ReadBounded(config, "notecard_max_embedded_items", DefaultMaxEmbeddedItems, MinMaxEmbeddedItems, MaxMaxEmbeddedItems, warnings);
            return new NotecardLimits(bytes, items, warnings);
        }

        private static int ReadBounded(IConfig config, string key, int defaultValue, int min, int max, List<string> warnings)
        {
            if (config == null || !config.Contains(key))
                return defaultValue;

            long value;
            try
            {
                value = config.GetLong(key, defaultValue);
            }
            catch (Exception)
            {
                warnings.Add("[Inventory] " + key + " is not a whole number; the default " + defaultValue + " is used.");
                return defaultValue;
            }

            if (value < min || value > max)
            {
                warnings.Add("[Inventory] " + key + " must be from " + min + " to " + max + "; the default " + defaultValue + " is used.");
                return defaultValue;
            }

            return (int)value;
        }
    }

    /// <summary>What an item embedded in a notecard looks like in the notecard's own block (the viewer wrote it; nothing here is believed).</summary>
    public sealed class NotecardBlockItem
    {
        public UUID ItemId;
        public UUID AssetId;
        public int AssetType = -1;
        public int InvType = -1;
    }

    public enum NotecardParseStatus
    {
        /// <summary>Parsed: <see cref="NotecardParse.Items"/> are what the block names (possibly none).</summary>
        Ok,

        /// <summary>The asset is over the size limit: it is not parsed, and a save is refused.</summary>
        TooLarge,

        /// <summary>Not a notecard this code can read. Recorded as checked with nothing accepted.</summary>
        Unparseable,
    }

    public sealed class NotecardParse
    {
        public NotecardParseStatus Status;

        /// <summary>The items the block names, up to the limit, in order.</summary>
        public List<NotecardBlockItem> Items = new List<NotecardBlockItem>();

        /// <summary>How many the block names (the ones past the limit are counted, not listed).</summary>
        public int Named;
    }

    public enum NotecardCheckStatus
    {
        /// <summary>Checked: <see cref="NotecardCheck.Accepted"/> are the items to record (possibly none).</summary>
        Checked,

        /// <summary>Over the size limit: the save is refused.</summary>
        TooLarge,
    }

    public sealed class NotecardCheck
    {
        public NotecardCheckStatus Status;

        /// <summary>The items the block names, up to the limit (what the save saw).</summary>
        public int Embedded;

        public List<NotecardEmbeddedRow> Accepted = new List<NotecardEmbeddedRow>();
    }

    /// <summary>
    /// The parse and the check of a notecard's embedded items (ADR inventory/0004 decisions 1 and 7): the one function every save path, and the
    /// bridge, call. Pure: the inventory it checks against and the rows of the notecard it replaces are handed in. Never logs, never throws for
    /// bytes it is given (a notecard that does not parse is "checked, nothing accepted").
    /// </summary>
    public static class NotecardEmbeddedItems
    {
        private const string MagicId = "3c115e51-04f4-523c-9fa6-98aff1034730";   // LLInventoryItem's MAGIC_ID: the key of the shadow_id scramble
        private const uint ModifyCopyTransfer = (uint)(PermissionMask.Modify | PermissionMask.Copy | PermissionMask.Transfer);

        /// <summary>The bytes of a notecard with no items and no text, as a viewer writes one (the content of a notecard made new with no upload).</summary>
        public static byte[] EmptyNotecard()
        {
            return Encoding.UTF8.GetBytes("Linden text version 2\n{\nLLEmbeddedItems version 1\n{\ncount 0\n}\nText length 0\n}\n");
        }

        /// <summary>
        /// Reads the items a notecard's block names. The size limit is checked first and nothing of an asset over it is read. The block's
        /// permissions, creator, names and flags are ignored: only the item ID, the asset ID (or the <c>shadow_id</c>, unscrambled) and the two
        /// types are taken, because they are what is compared with the saver's own item.
        /// </summary>
        public static NotecardParse Parse(byte[] data, NotecardLimits limits)
        {
            NotecardParse result = new NotecardParse();
            if (data == null || data.Length == 0)
            {
                result.Status = NotecardParseStatus.Unparseable;
                return result;
            }

            if (data.Length > limits.MaxBytes)
            {
                result.Status = NotecardParseStatus.TooLarge;
                return result;
            }

            string text;
            try
            {
                text = Encoding.UTF8.GetString(data);
            }
            catch (Exception)
            {
                result.Status = NotecardParseStatus.Unparseable;
                return result;
            }

            int lineEnd = text.IndexOf('\n');
            string first = (lineEnd < 0 ? text : text.Substring(0, lineEnd)).Trim();
            if (!first.StartsWith("Linden text version ", StringComparison.Ordinal))
            {
                result.Status = NotecardParseStatus.Unparseable;
                return result;
            }

            result.Status = NotecardParseStatus.Ok;

            // Version 1 has no embedded items; version 2 may.
            if (first != "Linden text version 2")
                return result;

            NotecardBlockItem current = null;
            bool inBlock = false;
            int position = lineEnd < 0 ? text.Length : lineEnd + 1;
            while (position < text.Length)
            {
                int end = text.IndexOf('\n', position);
                if (end < 0)
                    end = text.Length;
                string line = text.Substring(position, end - position).Trim();
                position = end + 1;

                if (!inBlock)
                {
                    // The block begins at "LLEmbeddedItems version N"; a notecard may have none.
                    if (line.StartsWith("LLEmbeddedItems", StringComparison.Ordinal))
                        inBlock = true;
                    else if (line.StartsWith("Text length", StringComparison.Ordinal))
                        break;
                    continue;
                }

                if (line.StartsWith("Text length", StringComparison.Ordinal))
                    break;

                string key = line;
                string value = string.Empty;
                int split = line.IndexOfAny(new[] { '\t', ' ' });
                if (split > 0)
                {
                    key = line.Substring(0, split);
                    value = line.Substring(split + 1).Trim();
                }

                switch (key)
                {
                    case "inv_item":
                        result.Named++;
                        current = result.Named <= limits.MaxEmbeddedItems ? new NotecardBlockItem() : null;
                        if (current != null)
                            result.Items.Add(current);
                        break;
                    case "item_id":
                        if (current != null && UUID.TryParse(value, out UUID itemId))
                            current.ItemId = itemId;
                        break;
                    case "asset_id":
                        if (current != null && UUID.TryParse(value, out UUID assetId))
                            current.AssetId = assetId;
                        break;
                    case "shadow_id":
                        if (current != null && TryUnscramble(value, out UUID unscrambled))
                            current.AssetId = unscrambled;
                        break;
                    case "type":
                        if (current != null)
                            current.AssetType = AssetTypeOf(value);
                        break;
                    case "inv_type":
                        if (current != null)
                            current.InvType = InventoryTypeOf(value);
                        break;
                }
            }

            return result;
        }

        private static int AssetTypeOf(string name)
        {
            AssetType type = Utils.StringToAssetType(name);
            return type == LibreMetaverse.AssetType.Unknown ? -1 : (int)type;
        }

        private static int InventoryTypeOf(string name)
        {
            InventoryType type = Utils.StringToInventoryType(name);
            return type == LibreMetaverse.InventoryType.Unknown ? -1 : (int)type;
        }

        /// <summary>The viewer writes the asset ID of an item that is not full permission scrambled by XOR with a fixed key (LLInventoryItem::exportLegacyStream).</summary>
        private static bool TryUnscramble(string shadow, out UUID asset)
        {
            asset = UUID.Zero;
            if (!TryHex(shadow, out byte[] a) || !TryHex(MagicId, out byte[] key))
                return false;
            byte[] plain = new byte[16];
            for (int i = 0; i < 16; i++)
                plain[i] = (byte)(a[i] ^ key[i]);
            string hex = BitConverter.ToString(plain).Replace("-", string.Empty).ToLowerInvariant();
            return UUID.TryParse(hex.Substring(0, 8) + "-" + hex.Substring(8, 4) + "-" + hex.Substring(12, 4) + "-" + hex.Substring(16, 4) + "-" + hex.Substring(20), out asset);
        }

        private static bool TryHex(string uuid, out byte[] bytes)
        {
            bytes = null;
            string hex = (uuid ?? string.Empty).Replace("-", string.Empty);
            if (hex.Length != 32)
                return false;
            byte[] result = new byte[16];
            for (int i = 0; i < 16; i++)
                if (!byte.TryParse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out result[i]))
                    return false;
            bytes = result;
            return true;
        }

        /// <summary>
        /// Rule (a) of ADR inventory/0004 decision 1: <paramref name="held"/> is the item the saver (or the library) holds under the block's item ID, and
        /// the block names the same asset and the same two types; the saver owns it; its base, current and next-owner masks all include modify, copy and
        /// transfer; and it is not a link, a folder link or a folder.
        /// </summary>
        public static bool Holds(UUID saver, InventoryItemBase held, NotecardBlockItem named, bool library)
        {
            if (held == null || named == null)
                return false;
            if (!library && held.Owner != saver)
                return false;
            if (held.ID != named.ItemId || held.AssetID != named.AssetId)
                return false;
            if (held.AssetType != named.AssetType || held.InvType != named.InvType)
                return false;
            if (held.AssetType == (int)AssetType.Link || held.AssetType == (int)AssetType.LinkFolder || held.AssetType == (int)AssetType.Folder)
                return false;
            return (held.BasePermissions & ModifyCopyTransfer) == ModifyCopyTransfer
                && (held.CurrentPermissions & ModifyCopyTransfer) == ModifyCopyTransfer
                && (held.NextPermissions & ModifyCopyTransfer) == ModifyCopyTransfer;
        }

        /// <summary>
        /// The check made when a notecard is saved. Rule (b) first: an item of the block that is the same item and asset as a row of the notecard this save
        /// replaces (<paramref name="replacedRows"/>, called at most once and only for a notecard that names an item) keeps that row, with its saver and masks. Then rule (a) for the rest, with one call to
        /// <paramref name="findHeld"/> for all their IDs (the saver's inventory, or the library's for a library notecard). Anything else is not accepted
        /// and not refused: the save goes on. Over the size limit the check says so and nothing else.
        /// </summary>
        public static NotecardCheck Check(UUID saver, byte[] data, NotecardLimits limits,
            Func<IReadOnlyCollection<UUID>, IReadOnlyCollection<InventoryItemBase>> findHeld, Func<IReadOnlyCollection<NotecardEmbeddedRow>> replacedRows, bool library = false)
        {
            NotecardParse parse = Parse(data, limits);
            NotecardCheck check = new NotecardCheck();
            if (parse.Status == NotecardParseStatus.TooLarge)
            {
                check.Status = NotecardCheckStatus.TooLarge;
                return check;
            }

            check.Status = NotecardCheckStatus.Checked;
            if (parse.Status != NotecardParseStatus.Ok)
                return check;   // checked, nothing accepted

            check.Embedded = parse.Items.Count;
            HashSet<UUID> accepted = new HashSet<UUID>();
            List<NotecardBlockItem> toCheck = new List<NotecardBlockItem>();
            IReadOnlyCollection<NotecardEmbeddedRow> replaced = null;   // read at most once, and only when the notecard names an item
            foreach (NotecardBlockItem named in parse.Items)
            {
                if (named.ItemId == UUID.Zero || named.AssetId == UUID.Zero || accepted.Contains(named.ItemId))
                    continue;

                if (replaced == null)
                    replaced = replacedRows?.Invoke() ?? Array.Empty<NotecardEmbeddedRow>();
                NotecardEmbeddedRow carried = replaced.FirstOrDefault(r => r.ItemId == named.ItemId && r.AssetId == named.AssetId);
                if (carried != null)
                {
                    accepted.Add(named.ItemId);
                    check.Accepted.Add(carried);
                }
                else
                {
                    toCheck.Add(named);
                }
            }

            if (toCheck.Count > 0 && findHeld != null)
            {
                IReadOnlyCollection<InventoryItemBase> found = findHeld(toCheck.Select(n => n.ItemId).Distinct().ToList());
                Dictionary<UUID, InventoryItemBase> byId = new Dictionary<UUID, InventoryItemBase>();
                foreach (InventoryItemBase item in found)
                    byId[item.ID] = item;

                foreach (NotecardBlockItem named in toCheck)
                {
                    if (accepted.Contains(named.ItemId) || !byId.TryGetValue(named.ItemId, out InventoryItemBase held))
                        continue;
                    if (!Holds(saver, held, named, library))
                        continue;
                    accepted.Add(named.ItemId);
                    check.Accepted.Add(NotecardEmbeddedRow.From(held, saver, NotecardEmbeddedRow.SourceAcceptedAtSave));
                }
            }

            return check;
        }
    }
}

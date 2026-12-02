using System;
using System.Collections.Generic;

namespace Halcyon.WireCompare.Signature
{
    /// <summary>
    /// <c>reduce --share-safe</c> (docs/wire-comparison.md, "What the shape reveals"): a signature is not location-anonymous. The per-object lists in arrival order, the packet sizes, the lengths of the terrain
    /// and parcel overlay data and of the region handshake, and the counts of the avatar and object messages fingerprint a region, and anyone who can visit a candidate region can match them. They are what the
    /// comparer uses on the owner's own machine, so they are kept by default; a signature that leaves the machine is reduced with this option, which drops them and says so in its header
    /// (<c>share_safe</c>). A comparison of a share-safe signature compares only what both signatures hold.
    /// </summary>
    internal static class ShareSafe
    {
        /// <summary>
        /// The messages whose block counts say how many avatars, friends, groups or objects there are, with the blocks that do (null: every block). Their packet size says the count too. The ids in their blocks
        /// are written as aliases, and how many of them are set or distinct is a count, so their fields go as well.
        /// </summary>
        private static readonly Dictionary<string, string[]> Counted = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["CoarseLocationUpdate"] = null,
            ["OnlineNotification"] = null,
            ["OfflineNotification"] = null,
            ["AgentGroupDataUpdate"] = new[] { "GroupData" },
            ["ObjectUpdate"] = new[] { "ObjectData" },
            ["ImprovedTerseObjectUpdate"] = new[] { "ObjectData" },
            ["ObjectUpdateCompressed"] = new[] { "ObjectData" },
            ["ObjectUpdateCached"] = new[] { "ObjectData" },
            ["KillObject"] = new[] { "ObjectData" },
        };

        /// <summary>The messages whose byte lengths (the terrain patch, the overlay, the handshake's names) fingerprint the region.</summary>
        private static readonly HashSet<string> LengthsDropped = new HashSet<string>(StringComparer.Ordinal) { "LayerData", "ParcelOverlay", "RegionHandshake" };

        /// <summary>True for a message that <c>--share-safe</c> strips (its size, its block counts, its fields or its lengths): the comparer does not take a missing field of such a message for a default.</summary>
        public static bool Strips(string message)
        {
            return Counted.ContainsKey(message) || LengthsDropped.Contains(message);
        }

        /// <summary>
        /// True when the record is what <see cref="Apply"/> leaves of a packet of this message: no size, no block count, field or other entry's object where it drops them. A signature whose header says it is share-safe
        /// and whose records are not is mislabelled, and the comparer would take a stripped field for a default.
        /// </summary>
        public static bool IsStripped(string message, PacketRecord record)
        {
            bool counted = Counted.TryGetValue(message, out string[] blocks);
            bool lengths = LengthsDropped.Contains(message);
            if (!counted && !lengths)
                return true;
            if (record.Size != null)
                return false;
            if (lengths)
            {
                foreach (BlockShape block in record.Shape)
                {
                    foreach (FieldShape field in block.Fields)
                    {
                        if (field.Kind == FieldKind.Bytes)
                            return false;
                    }
                }
            }

            if (counted)
            {
                foreach (BlockShape block in record.Shape)
                {
                    if (blocks != null && Array.IndexOf(blocks, block.Name) < 0)
                        continue;
                    if (!block.CountHidden || block.Fields.Count > 0)
                        return false;
                    foreach (ObjectEntry o in block.Objects)
                    {
                        if (o.Alias == null || o.Alias.Name != "self" || o.Size != null)
                            return false;
                    }
                }
            }

            return true;
        }

        /// <summary>Drops what a region shows from one packet's record.</summary>
        public static void Apply(string message, PacketRecord record)
        {
            if (Counted.ContainsKey(message) || LengthsDropped.Contains(message))
                record.Size = null;

            if (LengthsDropped.Contains(message))
            {
                foreach (BlockShape block in record.Shape)
                {
                    foreach (FieldShape field in block.Fields)
                    {
                        if (field.Kind == FieldKind.Bytes)
                            field.Kind = FieldKind.Opaque;
                    }
                }
            }

            Counted.TryGetValue(message, out string[] blocks);
            if (!Counted.ContainsKey(message))
                return;
            foreach (BlockShape block in record.Shape)
            {
                if (blocks != null && Array.IndexOf(blocks, block.Name) < 0)
                    continue;
                block.CountHidden = true;
                block.Fields.Clear();
                // The owner's own entry is the owner's; every other entry is somebody else's, and the list's length is the count.
                block.Objects.RemoveAll(o => !o.IsSelf);
                foreach (ObjectEntry o in block.Objects)
                    o.Size = null;
            }
        }
    }
}

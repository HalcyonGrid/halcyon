// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using ProtoBuf;

namespace Halcyon.Region.Framework.Interfaces
{
    /// <summary>
    /// A region's terrain PBR materials as the region database holds them (the row of <c>region_terrain_materials</c>, database region upgrade 4, handoff brief 61, ADR 0043
    /// point 1): the four material ids of the four terrain slots, and the override of each slot (the record ADR 0042 stores for a face, the face being the slot, 0 to 3).
    /// No row means "textures, as before". The legacy terrain textures of <c>regionsettings</c> are never touched by this class or its rows.
    /// </summary>
    public sealed class StoredTerrainMaterials
    {
        public const int Slots = 4;

        /// <summary>The four material ids, or null when the region has no material set. All four are non-null ids or the set does not exist: a row with a null id reads as no set.</summary>
        public UUID[] Materials;

        /// <summary>The overrides of the slots, the slot in <see cref="GltfOverride.Face"/>: at most one per slot, none empty, every record normalised. The overrides are kept whether or not a set exists.</summary>
        public List<GltfOverride> Overrides = new List<GltfOverride>();

        /// <summary>True when all four material ids are present and none is the null id.</summary>
        public bool HasMaterials
        {
            get { return Materials != null && Materials.Length == Slots && Materials.All(m => m != UUID.Zero); }
        }

        /// <summary>True when the region has neither a set nor an override: nothing to keep a row for.</summary>
        public bool IsEmpty
        {
            get { return !HasMaterials && Overrides.Count == 0; }
        }

        public StoredTerrainMaterials Clone()
        {
            return new StoredTerrainMaterials
            {
                Materials = Materials == null ? null : (UUID[])Materials.Clone(),
                Overrides = Overrides.Select(o => o.Copy()).ToList(),
            };
        }

        /// <summary>
        /// The stored form of the overrides: a container contract of its own (a list, field 1, of the same <see cref="GltfOverride"/> records ADR 0042 stores). A stored format:
        /// the field number is never reused.
        /// </summary>
        [ProtoContract]
        internal sealed class OverridesContract
        {
            [ProtoMember(1)]
            public List<GltfOverride> Overrides { get; set; }
        }

        /// <summary>The blob for a list of overrides; null for none (the column is NULL).</summary>
        public static byte[] EncodeOverrides(IReadOnlyList<GltfOverride> overrides)
        {
            if (overrides == null || overrides.Count == 0)
                return null;
            using (MemoryStream stream = new MemoryStream())
            {
                Serializer.Serialize(stream, new OverridesContract { Overrides = overrides.ToList() });
                return stream.ToArray();
            }
        }

        /// <summary>
        /// The overrides a blob holds, each through <see cref="GltfOverride.Normalise"/>; a record that fails it, a slot of 4 or more, an empty record and a second record for a slot
        /// are dropped. A blob that cannot be read is <paramref name="corrupt"/> and reads as none (the caller logs the type of the failure).
        /// </summary>
        public static List<GltfOverride> DecodeOverrides(byte[] blob, out Exception corrupt)
        {
            corrupt = null;
            List<GltfOverride> kept = new List<GltfOverride>();
            if (blob == null || blob.Length == 0)
                return kept;

            OverridesContract contract;
            try
            {
                using (MemoryStream stream = new MemoryStream(blob))
                    contract = Serializer.Deserialize<OverridesContract>(stream);
            }
            catch (Exception e)
            {
                corrupt = e;
                return kept;
            }

            return contract == null ? kept : Sanitise(contract.Overrides);
        }

        /// <summary>
        /// Copies of the records that may be kept: each through <see cref="GltfOverride.Normalise"/> (a record that fails it is dropped), a slot of 4 or more, an empty record and a second record
        /// for a slot (the first stays) dropped, in slot order. The records given are not changed.
        /// </summary>
        public static List<GltfOverride> Sanitise(IEnumerable<GltfOverride> records)
        {
            List<GltfOverride> kept = new List<GltfOverride>();
            if (records == null)
                return kept;
            bool[] seen = new bool[Slots];
            foreach (GltfOverride given in records)
            {
                if (given == null || given.Face >= Slots || seen[given.Face])
                    continue;
                GltfOverride record = given.Copy();
                if (!record.Normalise() || record.IsEmpty)
                    continue;
                seen[record.Face] = true;
                kept.Add(record);
            }
            return kept.OrderBy(o => o.Face).ToList();
        }
    }
}

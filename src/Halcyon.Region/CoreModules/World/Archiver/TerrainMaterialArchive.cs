// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using LibreMetaverse;
using LibreMetaverse.StructuredData;

namespace Halcyon.Region.CoreModules.World.Archiver
{
    /// <summary>
    /// A region's terrain PBR materials in an archive (handoff brief 61 stage T4, ADR 0043 point 9; the environment entry is the model): its own entry, <c>terrain-materials/&lt;region name&gt;.xml</c>,
    /// written only when the region has a set or an override, LLSD XML <c>{ materials: [four uuids], overrides: [four maps] }</c>, the capability's own shape for the overrides. On load the entry is
    /// read here and <b>checked whole</b> before anything is applied: at most 64 KiB, through <see cref="LlsdGuard"/>, four non-null ids (or none, for a region with overrides and no set) and four override
    /// maps that read strictly (<see cref="GltfOverride.FromLlsd"/>: every number finite). What the ids name (stored, type 57, passing the checker, in the whitelist of a filtered load) is the reader's
    /// to ask of the asset store.
    /// </summary>
    public static class TerrainMaterialArchive
    {
        /// <summary>An entry of more than this is ignored unread (the worst honest entry is about 7 KiB).</summary>
        public const int MaxEntryBytes = 64 * 1024;

        /// <summary>The entry's text for the region's set and overrides, or null when the region has neither.</summary>
        public static string Write(UUID[] materials, IReadOnlyList<GltfOverride> overrides)
        {
            List<GltfOverride> kept = StoredTerrainMaterialsOverrides(overrides);
            bool hasSet = materials != null && materials.Length == 4 && materials.All(m => m != UUID.Zero);
            if (!hasSet && kept.Count == 0)
                return null;

            OSDArray ids = new OSDArray();
            if (hasSet)
            {
                foreach (UUID id in materials)
                    ids.Add(OSD.FromUUID(id));
            }

            OSDArray maps = new OSDArray();
            for (uint slot = 0; slot < 4; slot++)
            {
                GltfOverride found = kept.Find(o => o.Face == slot);
                maps.Add(found == null ? new OSDMap() : found.ToLlsd());
            }
            return OSDParser.SerializeLLSDXmlString(new OSDMap { ["materials"] = ids, ["overrides"] = maps });
        }

        private static List<GltfOverride> StoredTerrainMaterialsOverrides(IReadOnlyList<GltfOverride> overrides)
        {
            return Halcyon.Region.Framework.Interfaces.StoredTerrainMaterials.Sanitise(overrides);
        }

        /// <summary>
        /// Reads an entry whole. False, with a reason that names nothing of the entry, when it is larger than <see cref="MaxEntryBytes"/>, is not LLSD XML, is not a map with an <c>overrides</c> array of
        /// exactly four maps, has a <c>materials</c> array that is neither empty nor four non-null ids, or holds an override that does not read (a shape of the wrong kind, a number that is not finite).
        /// <paramref name="materials"/> is null when the entry has no set.
        /// </summary>
        public static bool TryRead(byte[] data, out UUID[] materials, out List<GltfOverride> overrides, out string reason)
        {
            materials = null;
            overrides = null;

            if (data == null || data.Length == 0 || data.Length > MaxEntryBytes)
            {
                reason = "the entry is empty or larger than " + (MaxEntryBytes / 1024) + " KiB";
                return false;
            }
            if (!LlsdGuard.TryRead(data, MaxEntryBytes, out string text, out bool isXml, out _) || !isXml
                || !LlsdGuard.TryParse(text, isXml, LlsdGuard.MaxStringLength, out OSD parsed, out _))
            {
                reason = "the entry is not LLSD XML";
                return false;
            }
            if (!(parsed is OSDMap map) || !map.TryGetValue("overrides", out OSD list) || !(list is OSDArray array) || array.Count != 4)
            {
                reason = "the entry does not hold four overrides";
                return false;
            }

            UUID[] ids = null;
            if (map.TryGetValue("materials", out OSD set))
            {
                if (!(set is OSDArray idArray) || (idArray.Count != 0 && idArray.Count != 4))
                {
                    reason = "the entry does not hold four materials";
                    return false;
                }
                if (idArray.Count == 4)
                {
                    ids = new UUID[4];
                    for (int i = 0; i < 4; i++)
                    {
                        if (idArray[i].Type != OSDType.UUID || (ids[i] = idArray[i].AsUUID()) == UUID.Zero)
                        {
                            reason = "a material id of the entry is missing";
                            return false;
                        }
                    }
                }
            }

            List<GltfOverride> read = new List<GltfOverride>();
            for (int slot = 0; slot < 4; slot++)
            {
                if (!(array[slot] is OSDMap entry) || !GltfOverride.FromLlsd(entry, out GltfOverride record))
                {
                    reason = "an override of the entry is not valid";
                    return false;
                }
                record.Face = (uint)slot;
                read.Add(record);
            }

            materials = ids;
            overrides = Halcyon.Region.Framework.Interfaces.StoredTerrainMaterials.Sanitise(read);
            reason = null;
            return true;
        }
    }
}

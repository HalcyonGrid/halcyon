// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>
    /// What one <c>texturedetail</c> message learns of an asset (handoff brief 61 stage T2, ADR 0043 point 3): each distinct id is read through the asset store <b>once</b> for the message, no cache
    /// (rule 7: nothing is kept past the message), and the classification (is it a material?) and the asset rule (is it a stored, checked material?) share that one read. <see cref="Read"/> throws when the
    /// read <b>failed</b>, as opposed to the store answering that the asset is not there: the caller refuses the whole message, so that an outage never makes four materials into four "textures".
    /// </summary>
    public sealed class TerrainAssetProbe
    {
        /// <summary>What a read found.</summary>
        public struct Found
        {
            /// <summary>The asset is stored and its type is 57 (a material), whether or not it passes the checker.</summary>
            public bool IsMaterialType;

            /// <summary>The asset is stored, type 57 and passes <see cref="GltfMaterialDocument.TryReadAsset"/>.</summary>
            public bool IsStoredMaterial;
        }

        private readonly Scene m_scene;
        private readonly Dictionary<UUID, Found> m_found = new Dictionary<UUID, Found>();

        internal TerrainAssetProbe(Scene scene)
        {
            m_scene = scene;
        }

        /// <summary>The asset's classification, read through the store the first time it is asked for this message. Throws when the read fails (the exception's text is never shown).</summary>
        public Found Read(UUID assetId)
        {
            if (m_found.TryGetValue(assetId, out Found known))
                return known;

            AssetBase asset = m_scene.ReadAssetForTerrain(assetId);
            Found found = new Found
            {
                IsMaterialType = asset != null && asset.Type == (sbyte)AssetType.Material,
                IsStoredMaterial = asset != null && asset.Type == (sbyte)AssetType.Material && asset.Data != null && GltfMaterialDocument.TryReadAsset(asset.Data, out _, out _),
            };
            m_found[assetId] = found;
            return found;
        }

        /// <summary>The question <see cref="MaterialAssetUse"/> asks: stored, type 57 and checked? Shares the read.</summary>
        public bool IsStoredMaterial(UUID assetId)
        {
            return Read(assetId).IsStoredMaterial;
        }
    }

    /// <summary>What <see cref="Scene.ApplyScriptTerrain"/> came to.</summary>
    public enum ScriptTerrainOutcome
    {
        /// <summary>Something changed and the viewers were told.</summary>
        Applied,
        /// <summary>The call asked for what the region already has.</summary>
        Unchanged,
        /// <summary>The call would have made the ground a mixture of textures and materials: nothing changed.</summary>
        Mixed,
        /// <summary>Refused for another reason (a material that fails the checks, an asset that could not be read, a feature the region has no table for, a store that failed): nothing changed.</summary>
        Refused,
    }

    /// <summary>
    /// What one <c>llSetGroundTexture</c> call asks for, parsed and checked for its types by the script layer (brief 123 item B2): the id each of the four slots is to have (the null id for the default), the
    /// low and high height of each corner (south-west, north-west, south-east, north-east, as the Terrain tab's corners are numbered), and the scale, rotation and offset of each slot's textures.
    /// </summary>
    public sealed class ScriptTerrainChange
    {
        /// <summary>The slot's id, the null id for "the default", null when the call does not name the slot.</summary>
        public readonly UUID?[] Slots = new UUID?[4];

        /// <summary>The low and high height of a corner, null when the call does not name it.</summary>
        public readonly (double Low, double High)?[] Heights = new (double Low, double High)?[4];

        /// <summary>The scale (x, y) of a slot's textures, null when not named.</summary>
        public readonly float[][] Scale = new float[4][];

        /// <summary>The offset (x, y) of a slot's textures, null when not named.</summary>
        public readonly float[][] Offset = new float[4][];

        /// <summary>The rotation, in radians, of a slot's textures, null when not named.</summary>
        public readonly float?[] Rotation = new float?[4];

        /// <summary>True when the call names a scale, a rotation or an offset.</summary>
        public bool HasTransforms
        {
            get { return Scale.Any(s => s != null) || Offset.Any(o => o != null) || Rotation.Any(r => r.HasValue); }
        }

        /// <summary>True when the call changes nothing it names (it names nothing).</summary>
        public bool IsEmpty
        {
            get { return Slots.All(s => !s.HasValue) && Heights.All(h => !h.HasValue) && !HasTransforms; }
        }

        /// <summary>Sets what the call names on the override of its slot (made when the slot has none), on each of the four textures of the material, and leaves everything else as it was.</summary>
        internal void MergeTransformsInto(List<GltfOverride> overrides)
        {
            for (int slot = 0; slot < 4; slot++)
            {
                if (Scale[slot] == null && Offset[slot] == null && !Rotation[slot].HasValue)
                    continue;
                GltfOverride target = overrides.Find(o => o.Face == (uint)slot);
                if (target == null)
                {
                    target = new GltfOverride { Face = (uint)slot };
                    overrides.Add(target);
                }

                target.BaseColorTransform = Merge(target.BaseColorTransform, slot);
                target.NormalTransform = Merge(target.NormalTransform, slot);
                target.MetallicRoughnessTransform = Merge(target.MetallicRoughnessTransform, slot);
                target.EmissiveTransform = Merge(target.EmissiveTransform, slot);
            }
        }

        private GltfTextureTransform Merge(GltfTextureTransform transform, int slot)
        {
            GltfTextureTransform result = transform == null ? new GltfTextureTransform() : transform.Copy();
            if (Scale[slot] != null)
                result.Scale = (float[])Scale[slot].Clone();
            if (Offset[slot] != null)
                result.Offset = (float[])Offset[slot].Clone();
            if (Rotation[slot].HasValue)
                result.Rotation = Rotation[slot];
            return result;
        }
    }

    /// <summary>The region's side of the terrain's PBR materials (handoff brief 61 stage T2, ADR 0043 points 3 and 4): the asset reads and the asset rule one <c>texturedetail</c> message makes.</summary>
    public partial class Scene
    {
        /// <summary>
        /// A test seam: how a terrain message reads an asset. It returns the asset, null when the store answers that it is not stored, and <b>throws</b> when the read failed (the asset servers could
        /// not answer). Null means the real thing, <see cref="AssetStore.TryGetAsset"/>.
        /// </summary>
        internal Func<UUID, AssetBase> TerrainAssetRead { get; set; }

        internal AssetBase ReadAssetForTerrain(UUID assetId)
        {
            System.Threading.Interlocked.Increment(ref m_storedMaterialReads);
            if (TerrainAssetRead != null)
                return TerrainAssetRead(assetId);

            if (!CommsManager.AssetCache.TryGetAsset(assetId, AssetRequestInfo.InternalRequest(), out AssetBase asset))
                throw new InvalidOperationException("the asset servers could not be read");
            return asset;
        }

        /// <summary>Calls of <c>llSetGroundTexture</c> a region allows in <see cref="ScriptTerrainWindowMilliseconds"/> (the wiki's four in two minutes).</summary>
        public const int ScriptTerrainCallsPerWindow = 4;

        /// <summary>The window of <see cref="ScriptTerrainCallsPerWindow"/>, in milliseconds.</summary>
        public const int ScriptTerrainWindowMilliseconds = 120_000;

        private readonly Queue<long> m_scriptTerrainTurns = new Queue<long>();

        /// <summary>A test seam: the clock, in milliseconds, of the script terrain limit (<see cref="TryTakeScriptTerrainTurn"/>). Null means the real one.</summary>
        internal Func<long> ScriptTerrainClock { get; set; }

        /// <summary>
        /// One of the <see cref="ScriptTerrainCallsPerWindow"/> turns the region's scripts have in <see cref="ScriptTerrainWindowMilliseconds"/> for <c>llSetGroundTexture</c> (a sliding window; the ground is the
        /// region's, so the turns are the region's and not a script's). False when none is left: the call is ignored and does not use a turn.
        /// </summary>
        public bool TryTakeScriptTerrainTurn()
        {
            long now = ScriptTerrainClock != null ? ScriptTerrainClock() : Environment.TickCount64;
            lock (m_scriptTerrainTurns)
            {
                while (m_scriptTerrainTurns.Count > 0 && now - m_scriptTerrainTurns.Peek() >= ScriptTerrainWindowMilliseconds)
                    m_scriptTerrainTurns.Dequeue();
                if (m_scriptTerrainTurns.Count >= ScriptTerrainCallsPerWindow)
                    return false;
                m_scriptTerrainTurns.Enqueue(now);
                return true;
            }
        }

        /// <summary>
        /// Applies what one <c>llSetGroundTexture</c> call asks for, decided as a whole (brief 123 item B2): the legacy textures and the heights of the region's settings, the material set and the overrides of the
        /// four slots, with the rules of the Terrain tab's <c>texturedetail</c> message and <b>one more</b>: the ground is textures or materials, never a mixture (a viewer draws a mixture grey). The permission
        /// and the rate limit are the caller's, as they are for that message. A slot named with the null key is the default (<see cref="RegionSettings.DEFAULT_TERRAIN_TEXTURE_1"/>, or the blank material while the
        /// ground is a set of materials); an id is a material when the asset store holds a type 57 asset of that id, a texture otherwise.
        /// <list type="bullet">
        /// <item>textures: while the region has a material set all four slots must be named (the set is then cleared, as the Terrain tab clears it); otherwise any number;</item>
        /// <item>materials: all four slots named, or the region already has a set and the named slots replace theirs; every one stored, type 57 and passing the checker (<see cref="MaterialAssetUse.MayNameOnLand"/>);</item>
        /// <item>a mixture, a material that fails the checker, a failed read, a call for a feature the region has no table for, and a store that fails: refused, nothing changed.</item>
        /// </list>
        /// The material store is written first, in one write, and the settings (which cannot fail on their own) after it, so a refusal leaves nothing half done. The viewers are told once.
        /// </summary>
        public ScriptTerrainOutcome ApplyScriptTerrain(ScriptTerrainChange change)
        {
            if (change == null || change.IsEmpty)
                return ScriptTerrainOutcome.Unchanged;

            RegionSettings settings = RegionInfo.RegionSettings;
            TerrainMaterialService terrain = TerrainMaterials;
            UUID[] currentSet = terrain.Ids();
            bool hasSet = currentSet != null;
            int named = change.Slots.Count(s => s.HasValue);

            bool textureMode = false;
            bool materialMode = false;
            TerrainAssetProbe probe = NewTerrainAssetProbe();
            if (named > 0)
            {
                UUID[] legacy = { settings.TerrainTexture1, settings.TerrainTexture2, settings.TerrainTexture3, settings.TerrainTexture4 };
                bool anyTexture = false;
                bool anyMaterial = false;
                try
                {
                    for (int slot = 0; slot < 4 && !(anyTexture && anyMaterial); slot++)
                    {
                        if (!change.Slots[slot].HasValue || change.Slots[slot].Value == UUID.Zero)
                            continue;
                        UUID id = change.Slots[slot].Value;
                        bool material;
                        if (id == GltfMaterialDocument.BlankAssetId || (hasSet && Array.IndexOf(currentSet, id) >= 0))
                            material = true;
                        else if (Array.IndexOf(legacy, id) >= 0 || !terrain.Available)
                            material = false;
                        else
                            material = probe.Read(id).IsMaterialType;
                        anyTexture |= !material;
                        anyMaterial |= material;
                    }
                }
                catch (Exception e)
                {
                    // The read failed (as opposed to "not stored"): neither a material nor a texture. The type only, never the text.
                    m_log.WarnFormat("[TERRAIN MATERIALS]: Region {0}: a script's terrain change was refused: an asset could not be read ({1})", RegionInfo.RegionID, e.GetType().Name);
                    return ScriptTerrainOutcome.Refused;
                }

                if (anyTexture && anyMaterial)
                    return ScriptTerrainOutcome.Mixed;
                if (anyTexture)
                {
                    if (hasSet && named != 4)
                        return ScriptTerrainOutcome.Mixed;
                    textureMode = true;
                }
                else if (anyMaterial)
                {
                    if (!hasSet && named != 4)
                        return ScriptTerrainOutcome.Mixed;
                    materialMode = true;
                }
                else if (named == 4 || !hasSet)
                    textureMode = true;     // only resets: all four are the default textures, and so is a region that has no set
                else
                    materialMode = true;    // only resets, of some slots of a set: the blank material
            }

            bool transforms = change.HasTransforms;
            if ((materialMode || transforms) && !terrain.Available)
                return ScriptTerrainOutcome.Refused;

            UUID[] newSet = currentSet;
            List<GltfOverride> overrides = terrain.Overrides();
            if (materialMode)
            {
                newSet = hasSet ? (UUID[])currentSet.Clone() : new[] { GltfMaterialDocument.BlankAssetId, GltfMaterialDocument.BlankAssetId, GltfMaterialDocument.BlankAssetId, GltfMaterialDocument.BlankAssetId };
                try
                {
                    MaterialAssetUse use = NewTerrainMaterialAssetUse(probe);
                    for (int slot = 0; slot < 4; slot++)
                    {
                        if (!change.Slots[slot].HasValue)
                            continue;
                        UUID id = change.Slots[slot].Value == UUID.Zero ? GltfMaterialDocument.BlankAssetId : change.Slots[slot].Value;
                        if (id != GltfMaterialDocument.BlankAssetId && !use.MayNameOnLand(id))
                            return ScriptTerrainOutcome.Refused;
                        newSet[slot] = id;
                    }
                }
                catch (Exception e)
                {
                    m_log.WarnFormat("[TERRAIN MATERIALS]: Region {0}: a script's terrain change was refused: {1}", RegionInfo.RegionID, e.GetType().Name);
                    return ScriptTerrainOutcome.Refused;
                }
            }
            else if (textureMode)
            {
                // The Terrain tab's rule: textures chosen are the manager choosing textures, so the set and the overrides go.
                newSet = null;
                overrides = new List<GltfOverride>();
            }

            if (transforms)
                change.MergeTransformsInto(overrides);

            bool changed = false;
            if (terrain.Available && (materialMode || textureMode || transforms))
            {
                TerrainChange stored = terrain.Replace(newSet, overrides);
                if (stored == TerrainChange.Failed)
                    return ScriptTerrainOutcome.Refused;
                changed = stored == TerrainChange.Changed;
            }

            bool settingsChanged = false;
            if (textureMode)
            {
                UUID[] defaults = { RegionSettings.DEFAULT_TERRAIN_TEXTURE_1, RegionSettings.DEFAULT_TERRAIN_TEXTURE_2, RegionSettings.DEFAULT_TERRAIN_TEXTURE_3, RegionSettings.DEFAULT_TERRAIN_TEXTURE_4 };
                for (int slot = 0; slot < 4; slot++)
                {
                    if (!change.Slots[slot].HasValue)
                        continue;
                    UUID id = change.Slots[slot].Value == UUID.Zero ? defaults[slot] : change.Slots[slot].Value;
                    UUID stored = slot == 0 ? settings.TerrainTexture1 : slot == 1 ? settings.TerrainTexture2 : slot == 2 ? settings.TerrainTexture3 : settings.TerrainTexture4;
                    if (stored == id)
                        continue;
                    settingsChanged = true;
                    switch (slot)
                    {
                        case 0: settings.TerrainTexture1 = id; break;
                        case 1: settings.TerrainTexture2 = id; break;
                        case 2: settings.TerrainTexture3 = id; break;
                        default: settings.TerrainTexture4 = id; break;
                    }
                }
            }

            for (int corner = 0; corner < 4; corner++)
            {
                if (!change.Heights[corner].HasValue)
                    continue;
                (double low, double high) = change.Heights[corner].Value;
                switch (corner)
                {
                    case 0:     // SW
                        settingsChanged |= settings.Elevation1SW != low || settings.Elevation2SW != high;
                        settings.Elevation1SW = low;
                        settings.Elevation2SW = high;
                        break;
                    case 1:     // NW
                        settingsChanged |= settings.Elevation1NW != low || settings.Elevation2NW != high;
                        settings.Elevation1NW = low;
                        settings.Elevation2NW = high;
                        break;
                    case 2:     // SE
                        settingsChanged |= settings.Elevation1SE != low || settings.Elevation2SE != high;
                        settings.Elevation1SE = low;
                        settings.Elevation2SE = high;
                        break;
                    default:    // NE
                        settingsChanged |= settings.Elevation1NE != low || settings.Elevation2NE != high;
                        settings.Elevation1NE = low;
                        settings.Elevation2NE = high;
                        break;
                }
            }

            if (settingsChanged)
            {
                settings.Save();
                MarkMapTileTainted(WorldMapTaintReason.TerrainTextureChange);
            }

            if (!changed && !settingsChanged)
                return ScriptTerrainOutcome.Unchanged;

            RequestModuleInterface<IEstateModule>()?.sendRegionHandshakeToAll();
            return ScriptTerrainOutcome.Applied;
        }

        /// <summary>The reads of one terrain message: each distinct id once, whatever asks.</summary>
        public TerrainAssetProbe NewTerrainAssetProbe()
        {
            return new TerrainAssetProbe(this);
        }

        /// <summary>
        /// The rule for which material assets a terrain slot may name, for one message (<see cref="MaterialAssetUse.MayNameOnLand"/>): wired to the probe's shared read and nothing else. Brief 98: no inventory
        /// or library read, so no agent and no budget; the permission to change the terrain is the caller's (<c>CanIssueEstateCommand</c>).
        /// </summary>
        public MaterialAssetUse NewTerrainMaterialAssetUse(TerrainAssetProbe probe)
        {
            return new MaterialAssetUse(probe.IsStoredMaterial);
        }
    }
}

// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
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

        /// <summary>The reads of one terrain message: each distinct id once, whatever asks.</summary>
        public TerrainAssetProbe NewTerrainAssetProbe()
        {
            return new TerrainAssetProbe(this);
        }

        /// <summary>
        /// The rule for which material assets <paramref name="agentId"/> may name in a terrain slot, for one message (<see cref="MaterialAssetUse.MayNameOnLand"/>): wired to the probe's shared read, the
        /// agent's own inventory (an item with <b>copy</b>) and the library; the inventory read spends the agent's shared budget. There is no wait.
        /// </summary>
        public MaterialAssetUse NewTerrainMaterialAssetUse(UUID agentId, TerrainAssetProbe probe)
        {
            return new MaterialAssetUse(() => AgentMaterialAssetsForLand(agentId), () => LibraryMaterialAssets(CommsManager.LibraryRoot), probe.IsStoredMaterial, 0,
                mayReadInventory: () => GltfMaterials.TryTakeInventoryRead(agentId));
        }

        /// <summary>The asset ids of the material items of the agent's own inventory that the agent may name on land (<see cref="MaterialAssetUse.AgentItemMayBeUsedOnLand"/>): one read. A storage failure is none.</summary>
        private ISet<UUID> AgentMaterialAssetsForLand(UUID agentId)
        {
            CachedUserInfo userInfo = CommsManager.UserService.GetUserDetails(agentId);
            return userInfo == null
                ? new HashSet<UUID>()
                : userInfo.AssetIdsOfItems((int)AssetType.Material, item => MaterialAssetUse.AgentItemMayBeUsedOnLand(item, agentId));
        }
    }
}

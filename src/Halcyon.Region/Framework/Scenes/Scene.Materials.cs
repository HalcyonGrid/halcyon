// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Framework.Materials;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The region's side of material items (handoff brief 17 stage c, ADR 0042 point 6, docs/pbr-materials.md "Material items and saving"): the items an agent's inventory and an object's contents hold that carry a PBR material.</summary>
    public partial class Scene
    {
        /// <summary>The inventory type of a material item: <c>IT_MATERIAL</c> is 26 in the viewers (llinventorytype.h); its asset type is 57 (<c>AT_MATERIAL</c>).</summary>
        public const int MaterialInventoryType = 26;

        /// <summary>
        /// The rule for which material assets <paramref name="agentId"/> may name, for one request (<see cref="MaterialAssetUse"/>), wired to the agent's inventory, the library and the asset store. Each
        /// distinct asset is read through the store once per rule; nothing is kept past it.
        /// </summary>
        public MaterialAssetUse NewMaterialAssetUse(UUID agentId, int graceMilliseconds = MaterialAssetUse.GraceMilliseconds)
        {
            return new MaterialAssetUse(() => AgentMaterialAssets(agentId), () => LibraryMaterialAssets(CommsManager.LibraryRoot), IsStoredMaterial, graceMilliseconds,
                enterWait: () => GltfMaterials.TryEnterWait(agentId), leaveWait: () => GltfMaterials.LeaveWait(agentId), mayReadInventory: () => GltfMaterials.TryTakeInventoryRead(agentId));
        }

        /// <summary>
        /// The rule for which materials a <b>script</b> may name, for one call (<see cref="MaterialAssetUse.MayNameHeld"/>): wired to the asset store only, since a script has no inventory of its own to
        /// take a material from. Each distinct asset is read through the store at most once per rule; nothing is kept past it.
        /// </summary>
        public MaterialAssetUse NewScriptMaterialAssetUse()
        {
            return new MaterialAssetUse(() => new HashSet<UUID>(), () => new HashSet<UUID>(), IsStoredMaterial, 0);
        }

        /// <summary>The asset ids of the material items of the agent's own inventory that the agent may use (<see cref="MaterialAssetUse.AgentItemMayBeUsed"/>): one read of the inventory. A storage failure is none.</summary>
        private ISet<UUID> AgentMaterialAssets(UUID agentId)
        {
            CachedUserInfo userInfo = CommsManager.UserService.GetUserDetails(agentId);
            return userInfo == null
                ? new HashSet<UUID>()
                : userInfo.AssetIdsOfItems((int)AssetType.Material, item => MaterialAssetUse.AgentItemMayBeUsed(item, agentId));
        }

        /// <summary>The asset ids of the material items of the library, in this folder and every folder below it: one walk.</summary>
        private static ISet<UUID> LibraryMaterialAssets(InventoryFolderImpl root)
        {
            HashSet<UUID> assets = new HashSet<UUID>();
            CollectLibraryMaterialAssets(root, assets);
            return assets;
        }

        private static void CollectLibraryMaterialAssets(InventoryFolderImpl folder, HashSet<UUID> assets)
        {
            if (folder == null)
                return;
            foreach (InventoryItemBase item in folder.RequestListOfItems())
            {
                if (MaterialAssetUse.LibraryItemMayBeUsed(item))
                    assets.Add(item.AssetID);
            }
            foreach (InventoryFolderImpl child in folder.RequestListOfFolderImpls())
                CollectLibraryMaterialAssets(child, assets);
        }

        private long m_storedMaterialReads;

        /// <summary>How many times a material asset has been read from the store to decide whether it may be used (<see cref="IsStoredMaterial"/>). A test seam: the count of reads a call makes.</summary>
        internal long StoredMaterialReads { get { return System.Threading.Interlocked.Read(ref m_storedMaterialReads); } }

        /// <summary>
        /// Is the asset stored, of type 57, and does it pass <see cref="GltfMaterialDocument.TryReadAsset"/>? Read through the asset store each time it is asked (rule 7: no cache): an asset stored before the
        /// store checked, or written outside a region, was never looked at, so every path that reads a material to use it reads it this way.
        /// </summary>
        private bool IsStoredMaterial(UUID assetId)
        {
            System.Threading.Interlocked.Increment(ref m_storedMaterialReads);
            AssetBase asset = CommsManager.AssetCache.GetAsset(assetId, AssetRequestInfo.InternalRequest());
            return asset != null && asset.Type == (sbyte)AssetType.Material && asset.Data != null && GltfMaterialDocument.TryReadAsset(asset.Data, out _, out _);
        }

        /// <summary>The material item (asset type 57, inventory type 26) in the agent's inventory that the agent may change, or false. The viewer is told why when there is a reason it can act on.</summary>
        public bool TryFindAgentMaterialToSave(IClientAPI client, UUID itemId, out InventoryItemBase item)
        {
            item = null;
            CachedUserInfo userInfo = CommsManager.UserService.GetUserDetails(client.AgentId);
            InventoryItemBase found = userInfo == null ? null : userInfo.FindItem(itemId, true);
            if (found == null || found.Owner != client.AgentId)
                return false;

            if (found.AssetType != (int)AssetType.Material || found.InvType != MaterialInventoryType)
            {
                client.SendAgentAlertMessage("That item is not a material.", false);
                return false;
            }
            if ((found.CurrentPermissions & (uint)PermissionMask.Modify) == 0)
            {
                client.SendAgentAlertMessage("You may not modify that material.", false);
                return false;
            }

            item = found;
            return true;
        }

        /// <summary>The material item in an object that the agent may change: the object and the item exist, the item is a material, and the agent may edit the object's contents and modify the item (the rule <see cref="TryFindTaskSettingsToSave"/> uses).</summary>
        public bool TryFindTaskMaterialToSave(IClientAPI client, UUID primId, UUID itemId, out SceneObjectPart part, out TaskInventoryItem item)
        {
            part = null;
            item = null;
            SceneObjectPart found = GetSceneObjectPart(primId);
            if (found == null || found.ParentGroup == null)
                return false;

            TaskInventoryItem candidate = found.Inventory.GetInventoryItem(itemId);
            if (candidate == null)
                return false;

            if (candidate.Type != (int)AssetType.Material || candidate.InvType != MaterialInventoryType)
            {
                client.SendAgentAlertMessage("That item is not a material.", false);
                return false;
            }
            if (!Permissions.CanEditObjectInventory(primId, client.AgentId) || (candidate.CurrentPermissions & (uint)PermissionMask.Modify) == 0)
            {
                client.SendAgentAlertMessage("You may not modify that material.", false);
                return false;
            }

            part = found;
            item = candidate;
            return true;
        }

        /// <summary>
        /// A viewer uploaded the bytes of a material asset for an item (<c>UpdateMaterialAgentInventory</c>, <c>UpdateMaterialTaskInventory</c>): they are checked (<see cref="GltfMaterialDocument.TryReadAsset"/>: size, the
        /// viewer's wrapper, the glTF subset) and, if they pass, stored as Halcyon's own rewrite of the values (a <b>new</b> asset: an asset never changes, faces that named the old one keep it) and the item is made to name it.
        /// A zero <paramref name="primId"/> is the agent's own inventory. An empty response means nothing was stored and the item still names its old asset.
        /// </summary>
        public UpdateItemResponse CapsUpdateMaterialAsset(UUID agentId, UUID itemId, UUID primId, byte[] data)
        {
            IClientAPI client = TryGetClientOrNull(agentId);
            if (client == null)
            {
                m_log.ErrorFormat("[MATERIALS]: Avatar {0} cannot be found to update a material item", agentId);
                return new UpdateItemResponse();
            }

            InventoryItemBase agentItem = null;
            SceneObjectPart part = null;
            TaskInventoryItem taskItem = null;
            string name, description;
            if (primId == UUID.Zero)
            {
                if (!TryFindAgentMaterialToSave(client, itemId, out agentItem))
                    return new UpdateItemResponse();
                name = agentItem.Name;
                description = agentItem.Description;
            }
            else
            {
                if (!TryFindTaskMaterialToSave(client, primId, itemId, out part, out taskItem))
                    return new UpdateItemResponse();
                name = taskItem.Name;
                description = taskItem.Description;
            }

            // The viewer's form only (LLMaterialEditor::getEncodedAsset): a document that is not in it could not be read back by any viewer, and what is stored is Halcyon's rewrite, never the bytes that came.
            if (!GltfMaterialDocument.TryReadAsset(data, out GltfMaterialValues values, out string reason))
            {
                client.SendAgentAlertMessage("That material cannot be saved: " + reason, false);
                return new UpdateItemResponse();
            }

            AssetBase asset = CreateAsset(name, description, (sbyte)AssetType.Material, GltfMaterialDocument.ToAssetBytes(values));
            try
            {
                CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            }
            catch (AssetServerException e)
            {
                m_log.ErrorFormat("[MATERIALS]: Material item {0} could not be saved: the asset write failed: {1}", itemId, e.GetType().Name);
                client.SendAgentAlertMessage("Unable to save the material. Try again later.", false);
                return new UpdateItemResponse();
            }
            catch (NotSupportedException e)
            {
                // The store's own check refused what the rewrite made (it should not): nothing was stored. The message carries a fixed reason, never data.
                m_log.ErrorFormat("[MATERIALS]: Material item {0} could not be saved: the store refused the rewrite: {1}", itemId, e.Message);
                client.SendAgentAlertMessage("Unable to save the material.", false);
                return new UpdateItemResponse();
            }

            if (agentItem != null)
            {
                CachedUserInfo userInfo = CommsManager.UserService.GetUserDetails(agentId);
                // Only the asset is written, onto the item as it is stored now: a viewer renames or describes a new material while it uploads it.
                if (userInfo == null || ModifyAgentItem(client, userInfo, itemId, "Updating material item " + itemId, i => { i.AssetID = asset.FullID; return true; }) == null)
                    return new UpdateItemResponse();
            }
            else
            {
                if (!part.Inventory.UpdateTaskInventoryItemAsset(part.UUID, taskItem.ItemID, asset.FullID))
                    return new UpdateItemResponse();   // the item left the object since the check: nothing points at the asset
                part.GetProperties(client);
            }

            return new UpdateItemResponse(asset.FullID, AssetType.Material);
        }

        /// <summary>
        /// A viewer asks the simulator to make a material item (a UDP <c>CreateInventoryItem</c> of asset type 57): it names the blank material whatever the transaction id says, as a new settings item gets its
        /// default. The inventory's "New Material" sends a null transaction id; the editor sends a generated one and then uploads the real document through <c>UpdateMaterialAgentInventory</c>, which replaces the
        /// asset. False for an inventory type that is not a material's.
        /// </summary>
        private bool TryCreateBlankMaterialItem(IClientAPI remoteClient, UUID folderID, string name, uint callbackID, string description, sbyte invType, uint nextOwnerMask, int creationDate)
        {
            if (invType != MaterialInventoryType)
                return false;

            CreateNewInventoryItem(remoteClient, folderID, name, 0, callbackID, GltfMaterialDocument.BlankAssetId, AssetType.Material, description, invType,
                nextOwnerMask, creationDate, remoteClient.AgentId.ToString());
            return true;
        }
    }
}

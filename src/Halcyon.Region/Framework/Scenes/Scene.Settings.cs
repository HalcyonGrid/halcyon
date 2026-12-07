// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using Halcyon.Region.CoreModules.World.LightShare;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>The region's side of settings items (handoff brief 16, docs/environment.md): the items an agent's inventory and an object's contents hold that carry a sky, a water or a day cycle.</summary>
    public partial class Scene
    {
        /// <summary>The settings item (asset type 56, inventory type 25) in the agent's inventory that the agent may change, or false. The viewer is told why when there is a reason it can act on.</summary>
        public bool TryFindAgentSettingsToSave(IClientAPI client, UUID itemId, out InventoryItemBase item)
        {
            item = null;
            CachedUserInfo userInfo = CommsManager.UserService.GetUserDetails(client.AgentId);
            InventoryItemBase found = userInfo == null ? null : userInfo.FindItem(itemId);
            if (found == null || found.Owner != client.AgentId)
                return false;

            if (found.AssetType != (int)AssetType.Settings || found.InvType != (int)InventoryType.Settings)
            {
                client.SendAgentAlertMessage("That item is not a settings item.", false);
                return false;
            }
            if ((found.CurrentPermissions & (uint)PermissionMask.Modify) == 0)
            {
                client.SendAgentAlertMessage("You may not modify those settings.", false);
                return false;
            }
            if (found.Flags > 0xff)
                found.Flags &= 0xff;   // only the sub type is ever set on one: anything above it was never meant

            item = found;
            return true;
        }

        /// <summary>May the agent name this settings asset when setting an environment: does an item in the agent's own inventory name it, and may the agent use that item (<see cref="SettingsAssetUse"/>)?</summary>
        public bool AgentMayUseSettingsAsset(UUID agentId, UUID assetId)
        {
            CachedUserInfo userInfo = CommsManager.UserService.GetUserDetails(agentId);
            return userInfo != null && userInfo.HasItemWithAsset(assetId, (int)AssetType.Settings, item => SettingsAssetUse.ItemMayBeUsed(item, agentId));
        }

        /// <summary>The settings item in an object that the agent may change: the object and the item exist, the item is a settings item, and the agent may edit the object's contents and modify the item.</summary>
        public bool TryFindTaskSettingsToSave(IClientAPI client, UUID primId, UUID itemId, out SceneObjectPart part, out TaskInventoryItem item)
        {
            part = null;
            item = null;
            SceneObjectPart found = GetSceneObjectPart(primId);
            if (found == null || found.ParentGroup == null)
                return false;

            TaskInventoryItem candidate = found.Inventory.GetInventoryItem(itemId);
            if (candidate == null)
                return false;

            if (candidate.Type != (int)AssetType.Settings || candidate.InvType != (int)InventoryType.Settings)
            {
                client.SendAgentAlertMessage("That item is not a settings item.", false);
                return false;
            }
            if (!Permissions.CanEditObjectInventory(primId, client.AgentId) || (candidate.CurrentPermissions & (uint)PermissionMask.Modify) == 0)
            {
                client.SendAgentAlertMessage("Insufficient permissions to edit settings.", false);
                return false;
            }

            part = found;
            item = candidate;
            return true;
        }

        /// <summary>
        /// A viewer uploaded the bytes of a settings asset for an item (<c>UpdateSettingsAgentInventory</c>, <c>UpdateSettingsTaskInventory</c>): they are checked (size, nesting, format, the viewers' own
        /// rules) and, if they are a sky, a water or a day cycle of the kind the item is, stored as the checked document and not as the bytes that came. A zero <paramref name="primId"/> is the agent's
        /// own inventory. An empty response means nothing was stored and the item still names its old asset.
        /// </summary>
        public UpdateItemResponse CapsUpdateSettingsAsset(UUID agentId, UUID itemId, UUID primId, byte[] data)
        {
            IClientAPI client = TryGetClientOrNull(agentId);
            if (client == null)
            {
                m_log.ErrorFormat("[SETTINGS]: Avatar {0} cannot be found to update a settings item", agentId);
                return new UpdateItemResponse();
            }

            InventoryItemBase agentItem = null;
            SceneObjectPart part = null;
            TaskInventoryItem taskItem = null;
            uint flags;
            string name, description;
            if (primId == UUID.Zero)
            {
                if (!TryFindAgentSettingsToSave(client, itemId, out agentItem))
                    return new UpdateItemResponse();
                flags = agentItem.Flags;
                name = agentItem.Name;
                description = agentItem.Description;
            }
            else
            {
                if (!TryFindTaskSettingsToSave(client, primId, itemId, out part, out taskItem))
                    return new UpdateItemResponse();
                flags = taskItem.Flags;
                name = taskItem.Name;
                description = taskItem.Description;
            }

            SettingsCheck check = SettingsAsset.Check(data);
            if (!check.Ok)
            {
                client.SendAgentAlertMessage("Those settings cannot be saved: " + check.Error, false);
                return new UpdateItemResponse();
            }
            if ((byte)check.Kind != (flags & 0xff))
            {
                client.SendAgentAlertMessage("Those settings are not the kind this item holds.", false);
                return new UpdateItemResponse();
            }

            AssetBase asset = CreateAsset(name, description, (sbyte)AssetType.Settings, SettingsAsset.ToAssetBytes(check.Settings));
            try
            {
                CommsManager.AssetCache.AddAsset(asset, AssetRequestInfo.GenericNetRequest());
            }
            catch (AssetServerException e)
            {
                m_log.ErrorFormat("[SETTINGS]: Settings item {0} could not be saved: the asset write failed: {1}", itemId, e.GetType().Name);
                client.SendAgentAlertMessage("Unable to save the settings. Try again later.", false);
                return new UpdateItemResponse();
            }

            if (agentItem != null)
            {
                CachedUserInfo userInfo = CommsManager.UserService.GetUserDetails(agentId);
                // Only the asset is written, onto the item as it is stored now, and only while it still holds this kind of settings.
                if (userInfo == null || ModifyAgentItem(client, userInfo, itemId, "Updating settings item " + itemId, i =>
                    {
                        if ((i.Flags & 0xff) != (byte)check.Kind)
                            return false;
                        i.AssetID = asset.FullID;
                        return true;
                    }) == null)
                    return new UpdateItemResponse();
            }
            else
            {
                if (!part.Inventory.UpdateTaskInventoryItemAsset(part.UUID, taskItem.ItemID, asset.FullID))
                    return new UpdateItemResponse();   // the item left the object since the check: nothing points at the asset
                part.GetProperties(client);
            }

            return new UpdateItemResponse(asset.FullID, AssetType.Settings);
        }

        /// <summary>
        /// A viewer asks the simulator to make a settings item with no asset of its own (a null transaction id): it is given the default of its kind (the sub type is in the low byte of the
        /// flags the message carries), which the viewer expects (llsettingsvo.cpp, <c>createNewInventoryItem</c>). False for a sub type that does not exist.
        /// </summary>
        private bool TryCreateDefaultSettingsItem(IClientAPI remoteClient, UUID folderID, string name, uint callbackID, string description, sbyte invType, uint nextOwnerMask, int creationDate, byte subType)
        {
            if (subType > (byte)SettingsKind.DayCycle || invType != (sbyte)InventoryType.Settings)
                return false;

            SettingsKind kind = (SettingsKind)subType;
            CreateNewInventoryItem(remoteClient, folderID, name, (uint)subType, callbackID, DefaultEnvironments.AssetIdOf(kind), AssetType.Settings, description, invType,
                nextOwnerMask, creationDate, remoteClient.AgentId.ToString());
            return true;
        }
    }
}

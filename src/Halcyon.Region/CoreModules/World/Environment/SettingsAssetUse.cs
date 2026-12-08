// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.CoreModules.World.LightShare
{
    /// <summary>
    /// Which settings assets an agent may name when setting a region's or a parcel's environment (docs/environment.md, "Which assets a set may name"). The decision is Halcyon's own rule: an asset
    /// id alone is a capability nobody else holds, so a set may name only an asset the agent has a right to see, which is one an item of the agent's own inventory names.
    /// </summary>
    public static class SettingsAssetUse
    {
        /// <summary>
        /// May <paramref name="agentId"/> use the settings asset an inventory item names? The item is the agent's, is a settings item, and is not a no-transfer item the agent did not make
        /// (the owner of such an item may use it for themselves but not show it to a region full of people; its creator already holds its contents).
        /// </summary>
        public static bool ItemMayBeUsed(InventoryItemBase item, UUID agentId)
        {
            if (item == null || item.Owner != agentId)
                return false;
            if (item.AssetType != (int)AssetType.Settings || item.InvType != (int)InventoryType.Settings)
                return false;
            return (item.CurrentPermissions & (uint)PermissionMask.Transfer) != 0 || item.CreatorIdAsUuid == agentId;
        }

        /// <summary>
        /// May <paramref name="ownerId"/>, the owner of a script, use the settings asset an item in the script's own prim names (<c>llReplaceEnvironment</c>)? The item is a settings item and is not a no-transfer item the
        /// owner did not make: the same rule as <see cref="ItemMayBeUsed"/>, since the object's contents are shown to a region full of people in the same way.
        /// </summary>
        public static bool TaskItemMayBeUsed(TaskInventoryItem item, UUID ownerId)
        {
            if (item == null || item.Type != (int)AssetType.Settings || item.InvType != (int)InventoryType.Settings)
                return false;
            return (item.CurrentPermissions & (uint)PermissionMask.Transfer) != 0 || item.CreatorID == ownerId;
        }
    }
}

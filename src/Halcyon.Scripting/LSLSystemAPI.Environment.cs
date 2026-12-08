// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using Halcyon.Region.CoreModules.World.LightShare;
using Halcyon.Region.Framework.Interfaces;
using LibreMetaverse;
using Halcyon.Framework;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// <c>llSetEnvironment</c> (docs/environment.md "llSetEnvironment"): a script changes the environment of the region or of a parcel. The rules, the ranges, the permission (the script's OWNER, as the viewers
    /// ask it of a person), the throttle, the storage and the telling of the agents are the region's (<see cref="IExtEnvironment.SetEnvironment"/>); this is the LSL side: the list as a script wrote it, the
    /// name of a texture in the script's own prim, and what is said on the debug channel.
    /// <para>
    /// <b>Security.</b> The function takes no permission (the wiki lists none): what the script's owner may do from the viewer is the whole of what it may do. A texture is the name of a texture item in the
    /// script's <b>own prim</b> or a key (as <c>PRIM_TEXTURE</c> takes: a texture id carries no right). A refusal is a return value; the ones that say a list is wrong are also a fixed phrase on the debug
    /// channel that never echoes a rule, a number or a name. A call that is not permitted or is throttled is only its return value: a loop of them is no stream of chat.
    /// </para>
    /// </summary>
    public partial class LSLSystemAPI
    {
        public int llSetEnvironment(LSL_Vector position, LSL_List parameters)
        {
            IExtEnvironment environment = World.RequestModuleInterface<IExtEnvironment>();
            if (environment == null)
                return EnvironmentStatus.NoEnvironment;

            // The list is handed on as it is, never copied here: a script's list can be as long as the VM's memory allows, and a copy made before the region has asked where, who and whether the
            // script is throttled would be a cost any script could impose for nothing (a stranger's too). The 512-item limit is therefore the rules' own, after those three checks (ScriptEnvironmentRules.Parse),
            // as it was: a list that is too long is the same answer as any other until the permission has passed, so its length tells a script that may not change the environment nothing.
            IReadOnlyList<object> rules = parameters.Data;

            int status;
            string reason;
            try
            {
                status = environment.SetEnvironment(m_host.OwnerID, m_itemID, position, rules, EnvironmentTexture, out reason);
            }
            catch (Exception e)
            {
                // The region side failed (the region is going away, a store threw): the type only is logged, and the script gets what it gets for an environment that is not there.
                m_log.DebugFormat("[LSL]: llSetEnvironment failed on the region side ({0})", e.GetType().Name);
                return EnvironmentStatus.NoEnvironment;
            }

            if (status == EnvironmentStatus.InvalidRule || status == EnvironmentStatus.ValidationFail)
                ScriptShoutError("llSetEnvironment: " + reason);
            return status;
        }

        public int llReplaceEnvironment(LSL_Vector position, string environment, int track_no, int day_length, int day_offset)
        {
            IExtEnvironment extended = World.RequestModuleInterface<IExtEnvironment>();
            if (extended == null)
                return EnvironmentStatus.NoEnvironment;

            int status;
            string reason;
            bool say;
            try
            {
                status = extended.ReplaceEnvironment(m_host.OwnerID, m_itemID, position, environment, track_no, day_length, day_offset, EnvironmentSettingsItem, out reason, out say);
            }
            catch (Exception e)
            {
                // The region side failed (the region is going away, a store threw): the type only is logged.
                m_log.DebugFormat("[LSL]: llReplaceEnvironment failed on the region side ({0})", e.GetType().Name);
                return EnvironmentStatus.NoEnvironment;
            }

            if (say)
                ScriptShoutError("llReplaceEnvironment: " + reason);
            return status;
        }

        /// <summary>
        /// The asset of a settings item of this script's own prim that its owner may use, found by its name first (so that no one can make an item's name a key) and then by its asset id; null when there is none.
        /// </summary>
        private UUID? EnvironmentSettingsItem(string nameOrKey)
        {
            if (string.IsNullOrEmpty(nameOrKey))
                return null;
            UUID owner = m_host.OwnerID;
            bool isKey = UUID.TryParse(nameOrKey, out UUID key);
            lock (m_host.TaskInventory)
            {
                foreach (TaskInventoryItem item in m_host.TaskInventory.Values)
                {
                    if (item.Name == nameOrKey)
                        return SettingsAssetUse.TaskItemMayBeUsed(item, owner) ? item.AssetID : (UUID?)null;
                }
                if (isKey)
                {
                    foreach (TaskInventoryItem item in m_host.TaskInventory.Values)
                    {
                        if (item.AssetID == key && SettingsAssetUse.TaskItemMayBeUsed(item, owner))
                            return item.AssetID;
                    }
                }
            }
            return null;
        }

        /// <summary>The id a texture rule names: a texture item of this script's own prim by its name (first, so that no one can make an item's name a key), else a key; null when it is neither.</summary>
        private UUID? EnvironmentTexture(string nameOrKey)
        {
            if (string.IsNullOrEmpty(nameOrKey))
                return null;
            UUID found = InventoryKey(nameOrKey, (int)AssetType.Texture);
            if (found != UUID.Zero)
                return found;
            return UUID.TryParse(nameOrKey, out UUID key) ? key : (UUID?)null;
        }
    }
}

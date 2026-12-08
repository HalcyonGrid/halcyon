// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Halcyon.Framework;
using Halcyon.Phlox.Types;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Scripting.Shared.ScriptBase;
using LibreMetaverse;
using LSL_List = Halcyon.Phlox.Types.LSLList;
using LSL_Vector = LibreMetaverse.Vector3;

namespace Halcyon.Scripting
{
    /// <summary>
    /// <c>llGiveAgentInventory</c>, <c>llTransferOwnership</c>, <c>llTeleportAgent</c> and <c>llTeleportAgentGlobalCoords</c> (brief 123 item B3, batch S1-6; SECURITY: what another resident receives and
    /// where an avatar is moved). The permission table is in docs/lsl-coverage.md. The house style of <c>llDerezObject</c> holds: a refusal the wiki gives no message for is silent and the same whatever its
    /// reason, and no line logged or shouted carries a name or text the script chose. The four calls read and write inventories and move avatars through the scene, so they run as long calls, off the script's
    /// thread, and every path out of them lets the script go (<c>SysReturn</c>).
    /// </summary>
    public partial class LSLSystemAPI
    {
        /// <summary>The forced delay of <c>llGiveAgentInventory</c> (the wiki: 3.0 seconds), taken after every answer, a refusal included.</summary>
        internal const int GiveAgentInventoryDelayMs = 3000;

        /// <summary>The forced delay of the two teleports: the wiki states none, and a short one is Halcyon's (listed for the check request).</summary>
        internal const int TeleportDelayMs = 100;

        /// <summary>The most names one <c>llGiveAgentInventory</c> call may list (the wiki states no limit; a longer list is "no items").</summary>
        internal const int MaxGiftEntries = 100;

        /// <summary>The most entries an options list may have (two options a call defines; a few more, for repeats that replace each other).</summary>
        internal const int MaxTransferOptionEntries = 8;

                // ---------------------------------------------------------------- llGiveAgentInventory

        public void llGiveAgentInventory(string agent, string folder, LSL_List inventory, LSL_List options)
        {
            int answer = ScriptBaseClass.TRANSFER_NO_TARGET;
            try
            {
                answer = GiveAgentInventory(agent, folder, inventory, options);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[LSL]: llGiveAgentInventory in object {0} failed ({1})", m_host.ParentGroup?.UUID, e.GetType().Name);
                answer = ScriptBaseClass.TRANSFER_NO_TARGET;
            }
            finally
            {
                m_ScriptEngine.SysReturn(m_itemID, answer, GiveAgentInventoryDelayMs);
            }
        }

        private int GiveAgentInventory(string agent, string folder, LSL_List inventory, LSL_List options)
        {
            SceneObjectGroup group = m_host.ParentGroup;
            SceneObjectPart root = group.RootPart;
            Scene scene = World;

            // who: an avatar that is in this region now (the wiki's "recently" is not read as more than that)
            if (!UUID.TryParse(agent, out UUID recipientId) || recipientId == UUID.Zero)
                return ScriptBaseClass.TRANSFER_NO_TARGET;
            ScenePresence recipient = scene.GetScenePresence(recipientId);
            if (recipient == null || recipient.IsChildAgent || recipient.IsBot)
                return ScriptBaseClass.TRANSFER_NO_TARGET;

            // the object: an object a group owns hands out nothing, and one that cannot be transferred hands out nothing (the wiki: "the object lacks transfer permissions")
            UUID owner = root.OwnerID;
            if (owner == UUID.Zero || owner == root.GroupID || (group.GetEffectivePermissions(false) & (uint)PermissionMask.Transfer) == 0)
                return ScriptBaseClass.TRANSFER_NO_PERMS;

            // the options and the folder's name
            if (!TryReadTransferOptions(options, out List<string> path, out bool hasPath, out bool pathOk))
                return ScriptBaseClass.TRANSFER_BAD_OPTS;
            if (hasPath && !pathOk)
                return ScriptBaseClass.TRANSFER_BAD_ROOT;
            string folderName = GiftFolderPath.CleanName(folder);
            if (folderName.Length == 0)
                return ScriptBaseClass.TRANSFER_BAD_OPTS;

            // the items: this prim's, by name, the owner's, copyable, and transferable unless the recipient is the owner
            List<UUID> itemIds = CollectGiftItems(inventory, recipientId == owner);
            if (itemIds.Count == 0)
                return ScriptBaseClass.TRANSFER_NO_ITEMS;

            // from here a resident's inventory is read for a script: a turn of the throttle is taken first, and a call that is refused later still used it
            if (!GiftRateLimiter.TryAcquire(scene.RegionInfo.RegionID, owner, recipientId))
                return ScriptBaseClass.TRANSFER_THROTTLE;

            GiftPathOutcome outcome = scene.PlanGift(recipientId, path, folderName, out GiftPlan plan);
            if (outcome == GiftPathOutcome.BadRoot)
                return ScriptBaseClass.TRANSFER_BAD_ROOT;
            if (outcome != GiftPathOutcome.Ok)
                return ScriptBaseClass.TRANSFER_NO_TARGET;

            // a recipient who muted the sender (the owner or this object) gets nothing and the sender is told the same as for a gift: what the wiki says of the transfer, it "cannot detect" an ignored one
            if (IsScriptMuted(recipientId))
                return ScriptBaseClass.TRANSFER_OK;

            return scene.GiveTaskItemsAsFolder(plan, m_host, folderName, itemIds) ? ScriptBaseClass.TRANSFER_OK : ScriptBaseClass.TRANSFER_NO_TARGET;
        }

        /// <summary>
        /// Reads the options list: pairs of an option (<c>TRANSFER_DEST</c>: a path as text; <c>TRANSFER_FLAGS</c>: a number, and no flag is defined so it must be 0), a later pair of the same option
        /// replacing the earlier. False when the list is not valid. <paramref name="hasPath"/> is whether a path was given, and <paramref name="pathOk"/> whether it is a usable one.
        /// </summary>
        private static bool TryReadTransferOptions(LSL_List options, out List<string> path, out bool hasPath, out bool pathOk)
        {
            path = new List<string>();
            hasPath = false;
            pathOk = true;
            if (options == null || options.Length == 0)
                return true;
            if (options.Length > MaxTransferOptionEntries || options.Length % 2 != 0)
                return false;

            string dest = null;
            for (int i = 0; i < options.Length; i += 2)
            {
                if (options.GetItemType(i) != VarType.Integer)
                    return false;
                int option = (int)options.Data[i];
                switch (option)
                {
                    case ScriptBaseClass.TRANSFER_DEST:
                        if (options.GetItemType(i + 1) != VarType.String)
                            return false;
                        dest = (string)options.Data[i + 1];
                        break;
                    case ScriptBaseClass.TRANSFER_FLAGS:
                        if (options.GetItemType(i + 1) != VarType.Integer || (int)options.Data[i + 1] != 0)
                            return false;
                        break;
                    default:
                        return false;
                }
            }

            if (dest != null)
            {
                hasPath = true;
                pathOk = GiftFolderPath.TryParse(dest, out path);
            }
            return true;
        }

        private List<UUID> CollectGiftItems(LSL_List inventory, bool recipientIsOwner)
        {
            List<UUID> ids = new List<UUID>();
            if (inventory == null || inventory.Length == 0 || inventory.Length > MaxGiftEntries)
                return ids;

            UUID owner = m_host.ParentGroup.RootPart.OwnerID;
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < inventory.Length; i++)
            {
                if (inventory.GetItemType(i) != VarType.String)
                    continue;
                string name = (string)inventory.Data[i];
                if (string.IsNullOrEmpty(name) || !seen.Add(name))
                    continue;

                lock (m_host.TaskInventory)
                {
                    foreach (TaskInventoryItem item in m_host.TaskInventory.Values)
                    {
                        if (item.Name != name || item.OwnerID != owner)
                            continue;
                        if ((item.CurrentPermissions & (uint)PermissionMask.Copy) == 0)
                            continue;
                        if (!recipientIsOwner && (item.CurrentPermissions & (uint)PermissionMask.Transfer) == 0)
                            continue;
                        ids.Add(item.ItemID);
                        break;
                    }
                }
            }
            return ids;
        }

        // ---------------------------------------------------------------- llTransferOwnership

        /// <summary>
        /// Gives the object this script is in to an avatar as an item of its objects folder: a copy (<c>TRANSFER_FLAG_COPY</c>) or the object itself (<c>TRANSFER_FLAG_TAKE</c>, which takes it out of the
        /// world). The two flags are the wiki's; no flag (an in-world change of owner) and both together are refused as bad options, and so is every option, as none is defined.
        /// </summary>
        public void llTransferOwnership(string agent_id, int flags, LSL_List options)
        {
            int answer = ScriptBaseClass.TRANSFER_NO_TARGET;
            try
            {
                answer = TransferOwnership(agent_id, flags, options);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[LSL]: llTransferOwnership in object {0} failed ({1})", m_host.ParentGroup?.UUID, e.GetType().Name);
                answer = ScriptBaseClass.TRANSFER_NO_TARGET;
            }
            finally
            {
                m_ScriptEngine.SysReturn(m_itemID, answer, 0);
            }
        }

        private int TransferOwnership(string agent, int flags, LSL_List options)
        {
            SceneObjectGroup group = m_host.ParentGroup;
            SceneObjectPart root = group.RootPart;
            Scene scene = World;

            if (options != null && options.Length != 0)
                return ScriptBaseClass.TRANSFER_BAD_OPTS;
            bool take = flags == ScriptBaseClass.TRANSFER_FLAG_TAKE;
            bool copy = flags == ScriptBaseClass.TRANSFER_FLAG_COPY;
            if (!take && !copy)
                return ScriptBaseClass.TRANSFER_BAD_OPTS;

            if (!UUID.TryParse(agent, out UUID recipientId) || recipientId == UUID.Zero)
                return ScriptBaseClass.TRANSFER_NO_TARGET;
            ScenePresence recipient = scene.GetScenePresence(recipientId);
            if (recipient == null || recipient.IsChildAgent || recipient.IsBot)
                return ScriptBaseClass.TRANSFER_NO_TARGET;

            if (group.IsAttachment)
                return ScriptBaseClass.TRANSFER_NO_ATTACHMENT;

            // an object a group owns is not an avatar's to give; the object and what it holds must be transferable, and a copy needs the object copyable
            UUID owner = root.OwnerID;
            uint effective = group.GetEffectivePermissions(true);
            if (owner == UUID.Zero || owner == root.GroupID || (effective & (uint)PermissionMask.Transfer) == 0 || (copy && (effective & (uint)PermissionMask.Copy) == 0))
                return ScriptBaseClass.TRANSFER_NO_PERMS;
            if (group.IsDeleted || group.InTransit || group.IsBeingDerezzed || scene.IsBadUser(owner))
                return ScriptBaseClass.TRANSFER_NO_PERMS;

            // giving the object to anyone but its owner needs the owner's consent (HAL_PERMISSION_TRANSFER_OWNERSHIP, ADR scripting/0006); a refusal for it uses no turn of the throttle
            if (recipientId != owner && !HasTransferConsent(owner))
            {
                if (!m_transferConsentShouted)
                {
                    m_transferConsentShouted = true;
                    ScriptShoutError("llTransferOwnership: giving this object to anyone but its owner needs HAL_PERMISSION_TRANSFER_OWNERSHIP: ask for it with llRequestPermissions(llGetOwner(), HAL_PERMISSION_TRANSFER_OWNERSHIP)");
                }
                return ScriptBaseClass.TRANSFER_NO_PERMS;
            }

            if (!GiftRateLimiter.TryAcquire(scene.RegionInfo.RegionID, owner, recipientId))
                return ScriptBaseClass.TRANSFER_THROTTLE;

            if (IsScriptMuted(recipientId))
                return ScriptBaseClass.TRANSFER_OK;   // as for a gift: an ignored transfer cannot be told from one that was taken

            // The consent is looked at again with every look at the object during the slow part (the reads, the claim, the serialising): a sale, a reset of this script or a change of the allowance undoes the gift,
            // as the owner who is asked now is the one who allowed it. A gift to the owner needs no consent and checks none.
            Func<bool> stillConsented = recipientId == owner ? (Func<bool>)null : () => group.RootPart.OwnerID == owner && HasTransferConsent(owner);
            return scene.GiveObjectToAgent(group, recipientId, take, owner, stillConsented) ? ScriptBaseClass.TRANSFER_OK : ScriptBaseClass.TRANSFER_NO_TARGET;
        }

        /// <summary>Did the object's owner allow this script to give the object away? The permission is this script's own, granted by the owner now, not by someone the object belonged to.</summary>
        private bool HasTransferConsent(UUID owner)
        {
            UUID itemId = InventorySelf();
            if (itemId == UUID.Zero)
                return false;
            TaskInventoryItem self;
            lock (m_host.TaskInventory)
            {
                if (!m_host.TaskInventory.TryGetValue(itemId, out self))
                    return false;
            }
            return owner != UUID.Zero && CheckRuntimePerms(self, owner, ScriptBaseClass.HAL_PERMISSION_TRANSFER_OWNERSHIP);
        }

        // ---------------------------------------------------------------- llTeleportAgent, llTeleportAgentGlobalCoords

        public void llTeleportAgent(string agent, string landmark, LSL_Vector position, LSL_Vector look_at)
        {
            try
            {
                TeleportAgent("llTeleportAgent", agent, landmark, position, look_at, false, LSL_Vector.Zero);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[LSL]: llTeleportAgent in object {0} failed ({1})", m_host.ParentGroup?.UUID, e.GetType().Name);
            }
            finally
            {
                m_ScriptEngine.SysReturn(m_itemID, null, TeleportDelayMs);
            }
        }

        public void llTeleportAgentGlobalCoords(string agent, LSL_Vector global_coordinates, LSL_Vector region_coordinates, LSL_Vector look_at)
        {
            try
            {
                TeleportAgent("llTeleportAgentGlobalCoords", agent, null, region_coordinates, look_at, true, global_coordinates);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.ErrorFormat("[LSL]: llTeleportAgentGlobalCoords in object {0} failed ({1})", m_host.ParentGroup?.UUID, e.GetType().Name);
            }
            finally
            {
                m_ScriptEngine.SysReturn(m_itemID, null, TeleportDelayMs);
            }
        }

        /// <summary>
        /// The teleports, in the order the wiki gives: the permission (an error on the debug channel, the same whether it was never asked, was refused or was granted by someone else), then who may be moved (the
        /// owner of the object, here; no group, no experience), and only then where the avatar is: not an avatar of this region, or one that sits, is a silent no-op. The throttle (four at once, then one in
        /// 1.4 seconds) announces itself once. The destination is the teleport a resident's own request makes, so a parcel's landing point or telehub and the region's rules apply.
        /// </summary>
        private void TeleportAgent(string function, string agent, string landmark, LSL_Vector position, LSL_Vector lookAt, bool global, LSL_Vector globalCoords)
        {
            SceneObjectGroup group = m_host.ParentGroup;
            SceneObjectPart root = group.RootPart;
            Scene scene = World;

            if (!UUID.TryParse(agent, out UUID agentId) || agentId == UUID.Zero)
                return;

            UUID itemId = InventorySelf();
            if (itemId == UUID.Zero)
                return;
            TaskInventoryItem self;
            lock (m_host.TaskInventory)
            {
                if (!m_host.TaskInventory.TryGetValue(itemId, out self))
                    return;
            }

            if (group.IsTempAttachment)
            {
                ScriptShoutError("Temporary attachments cannot request runtime permissions to teleport.");
                return;
            }
            if (!CheckRuntimePerms(self, agentId, ScriptBaseClass.PERMISSION_TELEPORT))
            {
                ScriptShoutError(function + ": PERMISSION_TELEPORT was not granted by that avatar");
                return;
            }

            // only the owner, and never a group (an experience, which would allow others, is not here)
            if (agentId != root.OwnerID || root.OwnerID == root.GroupID)
                return;
            ScenePresence avatar = scene.GetScenePresence(agentId);
            if (avatar == null || avatar.IsChildAgent || avatar.IsBot || avatar.IsInTransit || avatar.GetSitTargetPart() != null)
                return;

            // what can be judged without looking anything up costs no turn of the throttle
            ulong handle = scene.RegionInfo.RegionHandle;
            Vector3 where = position;
            bool viaLandmark = !global && !string.IsNullOrEmpty(landmark);
            if (global && !TryRegionHandle(globalCoords, out handle))
                return;
            if (!IsFinite(lookAt) || (!viaLandmark && (!IsFinite(where) || !Util.IsValidRegionXYZ(where))))
                return;

            if (!TeleportRateLimiter.TryAcquire(scene.RegionInfo.RegionID, agentId, out bool announce))
            {
                if (announce)
                    ScriptShoutError(function + ": teleports are throttled, try again in a few seconds");
                return;
            }

            TeleportFlags flags = TeleportFlags.ViaLocation | TeleportFlags.SetLastToTarget;
            if (viaLandmark)
            {
                if (!TryLandmarkDestination(function, landmark, agentId, out handle, out where))
                    return;
                flags = TeleportFlags.ViaLandmark | TeleportFlags.SetLastToTarget;
            }

            // the wiki: in the region the avatar is in, look_at is a place to face; in another it is a direction
            Vector3 facing = handle == scene.RegionInfo.RegionHandle ? (Vector3)lookAt - where : (Vector3)lookAt;
            facing = facing.Length() < 0.0001f ? Vector3.UnitX : Vector3.Normalize(facing);

            scene.ScriptTeleport(avatar, handle, where, facing, flags);
        }

        /// <summary>The handle of the region whose south-west corner is at these global coordinates (meters): it must be a corner of a region (a multiple of the region size) that the grid can hold.</summary>
        private static bool TryRegionHandle(Vector3 global, out ulong handle)
        {
            handle = 0;
            if (!IsFinite(global) || global.X < 0f || global.Y < 0f || global.X > 4294967040f || global.Y > 4294967040f)
                return false;
            if (global.X % Constants.RegionSize != 0f || global.Y % Constants.RegionSize != 0f)
                return false;
            handle = Util.UIntsToLong((uint)global.X, (uint)global.Y);
            return true;
        }

        /// <summary>The place a landmark in this prim's inventory holds: the landmark must be the owner's, a landmark, and name a region the grid knows. Any failure is one error line that names nothing.</summary>
        private bool TryLandmarkDestination(string function, string name, UUID agentId, out ulong handle, out Vector3 position)
        {
            handle = 0;
            position = Vector3.Zero;
            const string bad = ": the landmark is not a landmark in this object's inventory, or its region is not known";

            TaskInventoryItem found = null;
            lock (m_host.TaskInventory)
            {
                foreach (TaskInventoryItem item in m_host.TaskInventory.Values)
                {
                    if (item.Name == name)
                    {
                        found = item;
                        break;
                    }
                }
            }
            if (found == null || found.InvType != (int)InventoryType.Landmark || found.Type != (int)AssetType.Landmark || found.OwnerID != agentId)
            {
                ScriptShoutError(function + bad);
                return false;
            }

            if (!TryParseLandmark(found.AssetID, out UUID regionId, out position) || !IsFinite(position) || !Util.IsValidRegionXYZ(position))
            {
                ScriptShoutError(function + bad);
                return false;
            }

            if (regionId == World.RegionInfo.RegionID)
            {
                handle = World.RegionInfo.RegionHandle;
                return true;
            }

            Halcyon.Framework.RegionInfo info = null;
            try
            {
                info = World.CommsManager.GridService.RequestNeighbourInfo(regionId);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[LSL]: the region of a landmark in object {0} could not be looked up ({1})", m_host.ParentGroup?.UUID, e.GetType().Name);
            }
            if (info == null)
            {
                ScriptShoutError(function + bad);
                return false;
            }
            handle = info.RegionHandle;
            return true;
        }

        private bool TryParseLandmark(UUID assetId, out UUID regionId, out Vector3 position)
        {
            regionId = UUID.Zero;
            position = Vector3.Zero;

            AssetBase asset = World.CommsManager.AssetCache.GetAsset(assetId, AssetRequestInfo.InternalRequest());
            if (asset == null || asset.Data == null || asset.Data.Length == 0 || asset.Data.Length > 4096)
                return false;

            bool haveRegion = false, havePosition = false;
            foreach (string line in Encoding.UTF8.GetString(asset.Data).Split('\n'))
            {
                string[] words = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 2 && words[0] == "region_id" && UUID.TryParse(words[1], out regionId))
                    haveRegion = true;
                else if (words.Length == 4 && words[0] == "local_pos"
                    && float.TryParse(words[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                    && float.TryParse(words[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                    && float.TryParse(words[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                {
                    position = new Vector3(x, y, z);
                    havePosition = true;
                }
            }
            return haveRegion && havePosition;
        }
    }
}

// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Collections.Generic;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What a viewer may take back of the script permissions its avatar gave (handoff brief 123 item B9b, "Stop Animating Me").</summary>
    public partial class Scene
    {
        /// <summary>PERMISSION_TRIGGER_ANIMATION.</summary>
        public const int PERMISSION_TRIGGER_ANIMATION = 0x10;

        /// <summary>PERMISSION_OVERRIDE_ANIMATIONS.</summary>
        public const int PERMISSION_OVERRIDE_ANIMATIONS = 0x8000;

        /// <summary>
        /// The permission bits a viewer can revoke: the two the viewer's message is defined for (Firestorm's <c>LLAgent::sendRevokePermissions</c>: "only the bits for TRIGGER_ANIMATION and OVERRIDE_ANIMATIONS are
        /// supported by the server"), and Halcyon's force-sit bit, which stands in for an experience a resident could leave. A bit of another permission is never touched, a mask with none of these is ignored.
        /// Add a bit here when a permission is made to be taken back this way.
        /// </summary>
        public const int RevocableScriptPermissions = PERMISSION_TRIGGER_ANIMATION | PERMISSION_OVERRIDE_ANIMATIONS | HAL_PERMISSION_FORCE_SIT;

        /// <summary>
        /// HAL_PERMISSION_FORCE_SIT, the viewers' own "Force your avatar to sit" bit (ADR scripting/0008 point 7): the avatar gave it directly, so the avatar's viewer may take it back. Firestorm's Stop Animating Me
        /// asks for the two animation bits only and leaves it; a revoke that names an object with every bit (Firestorm's Animation Explorer, its FSRevokePerms setting) takes it from that object.
        /// </summary>
        public const int HAL_PERMISSION_FORCE_SIT = 0x20000;

        /// <summary>
        /// Takes <paramref name="permissions"/> (only the bits of <see cref="RevocableScriptPermissions"/>) from the scripts that hold them from the avatar <paramref name="agentId"/>: of the object
        /// <paramref name="target"/> (all its scripts, whichever of its prims the id names), or, for the region's own id, of every object in the region except the ones the avatar wears (the wiki: Stop Animating Me
        /// releases the permissions of objects that are not attached to the granter). A script keeps its other bits, and its granter while it keeps any; the grants of any other avatar are never read. A revoked
        /// script is not told (no run_time_permissions event: the wiki describes none), and llGetPermissions answers the new bits at once. The animations the revoked objects started on the avatar are stopped and the
        /// overrides they set are taken away; the stop of everything else and the reset of every override are the viewer's own messages.
        /// The region-wide case reads every object and locks every prim's task inventory (about 5 ms at 5,000 objects) and the region keeps no record of who granted what (a grant is a field of a script's inventory
        /// item, read from storage, copied and moved with it), so a presence lets one through a second (<see cref="ScenePresence.HandleRevokePermissions"/>); this method does no limiting of its own.
        /// </summary>
        public void RevokeAnimationPermissions(UUID agentId, UUID target, uint permissions)
        {
            int revoked = (int)(permissions & (uint)RevocableScriptPermissions);
            if (revoked == 0 || target == UUID.Zero)
                return;

            List<SceneObjectGroup> groups = new List<SceneObjectGroup>();
            bool wholeRegion = target == RegionInfo.RegionID;
            if (wholeRegion)
            {
                HashSet<UUID> seen = new HashSet<UUID>();
                foreach (EntityBase entity in GetEntities())
                {
                    if (entity is SceneObjectGroup group && seen.Add(group.UUID))
                        groups.Add(group);
                }

                // an object worn by another avatar can hold what this one gave it
                ForEachScenePresence(presence =>
                {
                    foreach (SceneObjectGroup group in presence.GetAttachments())
                    {
                        if (seen.Add(group.UUID))
                            groups.Add(group);
                    }
                });
            }
            else
            {
                SceneObjectPart named = GetSceneObjectPart(target);
                if (named == null || named.ParentGroup == null)
                    return;
                groups.Add(named.ParentGroup);
            }

            HashSet<UUID> triggerObjects = new HashSet<UUID>();
            HashSet<UUID> overrideObjects = new HashSet<UUID>();
            foreach (SceneObjectGroup group in groups)
            {
                if (wholeRegion && group.IsAttachment && group.RootPart.AttachedAvatar == agentId)
                    continue;

                group.ForEachPart(part =>
                {
                    int taken = 0;
                    lock (part.TaskInventory)
                    {
                        foreach (TaskInventoryItem item in part.TaskInventory.Values)
                        {
                            int held = item.PermsMask & revoked;
                            if (item.RevokePermissions(agentId, held))
                                taken |= held;
                        }
                    }

                    if (taken == 0)
                        return;

                    part.Inventory.ForceInventoryPersistence();
                    group.HasGroupChanged = true;
                    if ((taken & PERMISSION_TRIGGER_ANIMATION) != 0)
                        triggerObjects.Add(part.UUID);
                    if ((taken & PERMISSION_OVERRIDE_ANIMATIONS) != 0)
                        overrideObjects.Add(part.UUID);
                });
            }

            if (triggerObjects.Count == 0 && overrideObjects.Count == 0)
                return;

            ScenePresence agent = GetScenePresence(agentId);
            if (agent != null)
                agent.StopWhatObjectsStarted(triggerObjects, overrideObjects);
        }
    }
}

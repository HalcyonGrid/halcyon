// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Cache;
using log4net;
using LibreMetaverse;

namespace Halcyon.Region.Framework.Scenes
{
    /// <summary>What a script's transfer of an object found when it looked at the object again after the slow part: it is not the object it was allowed to give.</summary>
    internal sealed class GiftWindowException : Exception
    {
    }

    /// <summary>A destination the gift folder will be made under: the recipient and the deepest folder of the path that exists, and the levels of the path still to be made.</summary>
    internal sealed class GiftPlan
    {
        public CachedUserInfo Recipient;
        public UUID Parent;
        public List<string> ToMake = new List<string>();
    }

    /// <summary>
    /// The region's side of <c>llGiveAgentInventory</c>, <c>llTransferOwnership</c> and the script teleports (brief 123 item B3, SECURITY: what lands in another resident's inventory, and where an avatar is
    /// moved). The script-facing rules (who may be given to, the throttle, the answers) live in <c>LSLSystemAPI.Giving.cs</c>; this is the inventory and the movement. A line logged here carries ids and counts, never
    /// a name the script chose.
    /// </summary>
    public partial class Scene
    {
        private static readonly ILog s_giftLog = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Tests set this to see the teleports a script asked for instead of making them (the real teleport needs the event queue and the grid, which a test scene lacks).</summary>
        internal Action<ScenePresence, ulong, Vector3, Vector3, TeleportFlags> ScriptTeleportOverride;

        /// <summary>
        /// Tests set this to act inside the window of a script's transfer of an object, the time between its first look at the object and the item being stored (the reads of the recipient's folders, the
        /// serialising, the asset write are all slow, and the world goes on meanwhile). It is told the stage ("reads", "claimed", "serialised") and the object. Null in a running region.
        /// </summary>
        internal Action<string, SceneObjectGroup> GiftStageHook;

        // ---------------------------------------------------------------- gifts of items

        /// <summary>
        /// Reads the recipient's folders and finds where a destination path starts (and refuses a gift folder of a name no folder directly under the root may have). <see cref="GiftPathOutcome.NoRoot"/> also stands for an account that cannot be read (a store that is down): nothing can be
        /// given. A call that gets here has read a resident's inventory for a script, so the caller has taken its turn from the throttle first.
        /// </summary>
        internal GiftPathOutcome PlanGift(UUID recipient, IList<string> segments, string folderName, out GiftPlan plan)
        {
            plan = null;
            try
            {
                CachedUserInfo info = CommsManager.UserService.GetUserDetails(recipient);
                if (info == null)
                    return GiftPathOutcome.NoRoot;

                List<InventoryFolderBase> skeleton = info.GetFolderSkeleton();
                GiftPathOutcome outcome = GiftFolderPath.Resolve(skeleton, segments, out UUID parent, out int existing);
                if (outcome != GiftPathOutcome.Ok)
                    return outcome;

                // with no path the gift folder is made directly under the root, where the names a viewer or the region keeps are not made (the same names as for the first level of a path)
                if (segments.Count == 0 && GiftFolderPath.IsBarredUnderRoot(skeleton, folderName))
                    return GiftPathOutcome.BadRoot;

                plan = new GiftPlan { Recipient = info, Parent = parent };
                for (int i = existing; i < segments.Count; i++)
                    plan.ToMake.Add(segments[i]);
                return GiftPathOutcome.Ok;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                s_giftLog.ErrorFormat("[GIFT]: the folders of {0} could not be read for a script's gift ({1})", recipient, e.GetType().Name);
                return GiftPathOutcome.NoRoot;
            }
        }

        /// <summary>
        /// Makes the folders of the plan and the gift folder, and puts a copy of each item into it. The items go in through <see cref="MoveTaskInventoryItem"/>: its permission rules (next owner, no group or
        /// everyone rights, no-transfer only to the owner) are the ones every give uses. True when at least one item was delivered (the items that were not stay where they are: they were all copyable); false
        /// when nothing was, in which case what was made is taken out again.
        /// </summary>
        internal bool GiveTaskItemsAsFolder(GiftPlan plan, SceneObjectPart host, string folderName, IList<UUID> itemIds)
        {
            CachedUserInfo recipient = plan.Recipient;
            UUID recipientId = recipient.UserProfile.ID;
            List<InventoryFolderBase> made = new List<InventoryFolderBase>();
            UUID parent = plan.Parent;

            List<string> names = new List<string>(plan.ToMake) { folderName };
            foreach (string name in names)
            {
                InventoryFolderBase created = null;
                UUID newId = UUID.Random();
                UUID inside = parent;
                bool ran;
                try
                {
                    ran = InventoryWriteGuard.Run(null, "Creating folder " + newId + " for " + recipientId, () => created = recipient.CreateFolder(name, newId, (short)FolderType.None, inside));
                }
                catch (InventoryStorageException)
                {
                    ran = false;
                }

                if (!ran || created == null)
                {
                    TakeBack(recipient, made);
                    return false;
                }
                made.Add(created);
                parent = created.ID;
            }

            InventoryFolderBase gift = made[made.Count - 1];
            int delivered = 0;
            foreach (UUID itemId in itemIds)
            {
                string reason;
                InventoryItemBase given = MoveTaskInventoryItem(recipientId, null, gift.ID, host, itemId, true, out reason);
                if (given != null)
                    delivered++;
                else
                    s_giftLog.WarnFormat("[GIFT]: item {0} of object {1} was not given to {2} ({3})", itemId, host.UUID, recipientId, reason);
            }

            if (delivered == 0)
            {
                TakeBack(recipient, made);
                return false;
            }

            IClientAPI viewer = TryGetClientOrNull(recipientId);
            if (viewer != null)
            {
                try
                {
                    foreach (InventoryFolderBase folder in made)
                        viewer.SendBulkUpdateInventory(folder);
                    viewer.SendBulkUpdateInventory(recipient.GetFolder(gift.ID));
                    recipient.SendInventoryDecendents(viewer, gift.ID, false, true);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    // the gift is stored; a viewer that cannot be told sees it at its next fetch
                    s_giftLog.WarnFormat("[GIFT]: the viewer of {0} could not be told of a gift ({1})", recipientId, e.GetType().Name);
                }
            }
            return true;
        }

        /// <summary>Best effort: removes the folders a gift made when it ended with nothing in them (the outermost goes, and what is under it with it).</summary>
        private void TakeBack(CachedUserInfo recipient, List<InventoryFolderBase> made)
        {
            if (made.Count == 0)
                return;
            try
            {
                recipient.PurgeFolder(made[0]);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                s_giftLog.WarnFormat("[GIFT]: an empty gift folder {0} of {1} could not be removed ({2})", made[0].ID, recipient.UserProfile.ID, e.GetType().Name);
            }
        }

        // ---------------------------------------------------------------- gifts of an object

        /// <summary>
        /// Puts the object into the recipient's objects folder as an item: a copy of it (<paramref name="take"/> false) or the object itself (true: it is gone from the world once the item is stored, and
        /// is put back if it could not be). When <paramref name="expectedOwner"/> is given the object must still be its owner's at every look, and <paramref name="stillConsented"/> must still hold: the owner's consent (ADR scripting/0006) is looked at again with each look at the object. The item's permissions are the ones a take by the recipient would give it (the object's next-owner permissions folded with its contents'); the recipient is told
        /// as for any new item. False when nothing was stored (the object is then where it was).
        /// </summary>
        /// <remarks>
        /// The reads of the recipient's folders, the serialising and the asset write are slow and the world goes on meanwhile, so the object is looked at again and again. A take claims the object (so another
        /// take, a return, an attach or a derez to inventory cannot also store it) and hides it as the ordinary take does, and everything that would move it or its contents elsewhere refuses it meanwhile
        /// (attach, link, a crossing, the inventories of its prims). Immediately before serialising, and again after, the owner must be the one it was, the object must still be a plain object of the world that
        /// may be given (the contents counted: a no-transfer item put in makes it no-transfer, and a no-copy item makes it no-copy), and the layout of its prims and contents after must be the layout before, so
        /// what was serialised is what was allowed to be. A copy is not claimed and not hidden (the object stays in the world), so these two looks are its whole fence.
        /// </remarks>
        internal bool GiveObjectToAgent(SceneObjectGroup group, UUID recipientId, bool take, UUID? expectedOwner = null, Func<bool> stillConsented = null)
        {
            bool copy = !take;
            GiftStageHook?.Invoke("begin", group);
            // The owner the script's consent was given by, and whether it still stands, are looked at with every look at the object (ADR scripting/0006): a sale, or a reset of the script, at any point of the
            // slow part undoes the gift. A gift to the object's own owner passes neither (it needs no consent).
            bool Holds(TransferFence fence) => (expectedOwner == null || fence.Owner == expectedOwner.Value) && (stillConsented == null || stillConsented());

            TransferFence entry = group.TakeTransferFence();
            if (entry.IsDeleted || !entry.Allows(copy) || !Holds(entry))
                return false;

            CachedUserInfo recipient;
            InventoryFolderBase folder;
            try
            {
                recipient = CommsManager.UserService.GetUserDetails(recipientId);
                if (recipient == null)
                    return false;
                folder = recipient.FindFolderForType((int)AssetType.Object);
                if (folder == null)
                    return false;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                s_giftLog.ErrorFormat("[GIFT]: the objects folder of {0} could not be found for a script's transfer ({1})", recipientId, e.GetType().Name);
                return false;
            }

            GiftStageHook?.Invoke("reads", group);

            if (take && !group.TryClaim())
                return false;

            bool hidden = false;
            try
            {
                // The look before the object is hidden: once it is claimed nothing can attach it, cross it or change what it holds (the claim is refused while a no-copy item is being moved out, and a move out
                // is refused once the object is claimed), so what this sees is what is stored, and an object that may not be given (an attachment worn after the script asked, a changed owner) is never hidden on its
                // way to being refused.
                TransferFence before = group.TakeTransferFence();
                if (take && before.IsDeleted)
                {
                    group.ReleaseClaim();   // something else (llDie, a return) has it already
                    return false;
                }

                if (before.Owner != entry.Owner || !before.Allows(copy) || (copy && before.IsDeleted) || !Holds(before))
                {
                    s_giftLog.InfoFormat("[GIFT]: object {0} was not given to {1}: it is not what it was when the script asked", group.UUID, recipientId);
                    return Undo(group, take, false);
                }

                if (take)
                {
                    // What the ordinary take does first: the object is saved, so that a crash before the item is stored leaves it where it was, and then it is hidden: the world no longer has it to
                    // attach, cross, link or take from, and the viewers are told it has gone.
                    ForceBulkSceneObjectBackup(new List<SceneObjectGroup> { group });
                    group.DeleteGroup(false);
                    hidden = true;
                    GiftStageHook?.Invoke("claimed", group);
                }

                CopyItemsToFolder(recipient, folder.ID, new List<SceneObjectGroup> { group }, null, take, () =>
                {
                    GiftStageHook?.Invoke("serialised", group);
                    TransferFence after = group.TakeTransferFence();
                    return after.SameObjectAs(before) && after.Allows(copy) && Holds(after);
                });
            }
            catch (GiftWindowException)
            {
                s_giftLog.InfoFormat("[GIFT]: object {0} changed while it was stored for {1}; nothing was given", group.UUID, recipientId);
                return Undo(group, take, hidden);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                s_giftLog.ErrorFormat("[GIFT]: object {0} could not be stored for {1} ({2}); it stays where it is", group.UUID, recipientId, e.GetType().Name);
                return Undo(group, take, hidden);
            }

            if (take)
                DeleteSceneObject(group, false);
            return true;
        }

        /// <summary>
        /// Puts an object back where it was after a gift of it did not go through: an object that was hidden is shown again (its scripts started again), one that was only claimed is let go, and a copy, which
        /// claimed nothing, leaves the claim of whoever else holds the object alone. Always false.
        /// </summary>
        private static bool Undo(SceneObjectGroup group, bool take, bool hidden)
        {
            if (hidden)
                group.RestoreAfterFailedDerez();
            else if (take)
                group.ReleaseClaim();
            return false;
        }

        // ---------------------------------------------------------------- teleports

        /// <summary>
        /// Moves an avatar for a script: the same teleport a resident's own request makes (routing by the destination parcel's landing point or telehub, the region's rules, a transit to another region),
        /// not one that overrides them. Blocks until the teleport has been handed on, so it is called off the script thread.
        /// </summary>
        internal void ScriptTeleport(ScenePresence avatar, ulong regionHandle, Vector3 position, Vector3 lookAt, TeleportFlags flags)
        {
            Action<ScenePresence, ulong, Vector3, Vector3, TeleportFlags> seam = ScriptTeleportOverride;
            if (seam != null)
            {
                seam(avatar, regionHandle, position, lookAt, flags);
                return;
            }
            RequestTeleportToLocation(avatar, regionHandle, position, lookAt, flags);
        }
    }
}

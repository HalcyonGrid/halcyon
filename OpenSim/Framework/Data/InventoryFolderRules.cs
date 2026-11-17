/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System.Collections.Generic;
using System.Reflection;
using log4net;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Data
{
    /// <summary>The rules a folder change is checked against. The names are what a refusal logs.</summary>
    public enum InventoryFolderRule
    {
        /// <summary>The folder does not exist.</summary>
        FolderMissing,
        /// <summary>The folder belongs to another agent.</summary>
        FolderNotOwned,
        /// <summary>The root's parent and type never change, and it is never moved or re-typed.</summary>
        RootImmutable,
        /// <summary>The root is never removed, trashed or purged.</summary>
        RootRemoval,
        /// <summary>No folder other than the root has a zero parent.</summary>
        ZeroParent,
        /// <summary>The destination parent does not exist.</summary>
        ParentMissing,
        /// <summary>The destination parent belongs to another agent.</summary>
        ParentNotOwned,
        /// <summary>A folder is never moved into itself or its own subtree.</summary>
        IntoOwnSubtree,
        /// <summary>A system folder (a singleton type directly under the root) is not re-typed.</summary>
        SystemFolderRetype,
        /// <summary>A system folder is not moved out of the root.</summary>
        SystemFolderMove,
        /// <summary>A system folder is not removed or trashed.</summary>
        SystemFolderRemoval,
        /// <summary>A second folder of a system folder's type is not created, moved or re-typed under the root.</summary>
        DuplicateSystemFolder,
        /// <summary>A folder of the root's type (8) is never created.</summary>
        RootTypeCreation,
        /// <summary>A zero folder ID is never created.</summary>
        ZeroFolderId,
        /// <summary>A create never replaces a folder that exists.</summary>
        FolderExists,
    }

    /// <summary>What <see cref="InventoryFolderRules.CheckUpdate"/> decided.</summary>
    public readonly struct InventoryFolderUpdate
    {
        /// <summary>The folder as stored. Null when the folder does not exist.</summary>
        public InventoryFolderBase Current { get; }

        /// <summary>The rule that refused the whole update (the folder is missing or not the agent's), if any.</summary>
        public InventoryFolderRule? Refused { get; }

        /// <summary>The rule that refused the type or parent in the update, if any: the name alone is applied.</summary>
        public InventoryFolderRule? NameOnlyBecause { get; }

        public InventoryFolderUpdate(InventoryFolderBase current, InventoryFolderRule? refused, InventoryFolderRule? nameOnlyBecause)
        {
            Current = current;
            Refused = refused;
            NameOnlyBecause = nameOnlyBecause;
        }

        /// <summary>True when only the name of the update may be applied.</summary>
        public bool NameOnly { get { return NameOnlyBecause.HasValue; } }
    }

    /// <summary>
    /// Every rule that keeps a change to an account's folders from damaging its inventory (handoff brief 27 item 3),
    /// in one place. A viewer's UDP messages (<c>CheckedInventoryStorage</c> calls this for the simulator's handlers)
    /// and, later, the grid's AISv3 service (brief 18) ask the same class, so the two cannot disagree.
    ///
    /// The rules, by what they protect:
    /// <list type="bullet">
    /// <item>The root: its parent and type never change; it is never moved, removed or purged. A folder with a zero parent
    /// is the root; no other folder gets a zero parent.</item>
    /// <item>Hierarchy: no folder moves into itself or its own subtree; the destination parent exists and belongs to the same
    /// agent as the folder.</item>
    /// <item>System folders (a type from <see cref="InventorySkeleton"/>, directly under the root): not re-typed, not moved out
    /// of the root, not removed; a second folder of the type is not created, moved or re-typed under the root.</item>
    /// <item>Creation: a folder of type 8 (the root's) is never created, a zero ID is never created, and a create never
    /// replaces a folder that exists (the store would rewrite its parent and type: the old way to damage a root).</item>
    /// <item>Update: when the type or parent in an update is refused, the name alone is applied, so a rename still works.</item>
    /// </list>
    /// Each Check method returns null when the change is allowed, or the rule that refuses it, having logged a warning with
    /// the agent, the folder and the rule. Nothing here changes anything.
    /// </summary>
    public sealed class InventoryFolderRules
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>A folder deeper than this is treated as a loop in the parentage when walking up.</summary>
        private const int MaxDepth = 512;

        private readonly IInventoryStorage m_storage;

        public InventoryFolderRules(IInventoryStorage storage)
        {
            m_storage = storage;
        }

        /// <summary>Whether this is a type of which an account has one under its root. See <see cref="InventorySkeleton"/>.</summary>
        public static bool IsSystemFolderType(short type)
        {
            return InventorySkeleton.IsSystemFolderType(type);
        }

        /// <summary>The refusal as a sentence, for logs and exceptions.</summary>
        public static string Describe(InventoryFolderRule rule)
        {
            switch (rule)
            {
                case InventoryFolderRule.FolderMissing: return "the folder does not exist";
                case InventoryFolderRule.FolderNotOwned: return "the folder belongs to another agent";
                case InventoryFolderRule.RootImmutable: return "the root's parent and type never change";
                case InventoryFolderRule.RootRemoval: return "the root is never removed, trashed or purged";
                case InventoryFolderRule.ZeroParent: return "no folder other than the root has a zero parent";
                case InventoryFolderRule.ParentMissing: return "the destination parent does not exist";
                case InventoryFolderRule.ParentNotOwned: return "the destination parent belongs to another agent";
                case InventoryFolderRule.IntoOwnSubtree: return "a folder does not move into itself or its own subtree";
                case InventoryFolderRule.SystemFolderRetype: return "a system folder is not re-typed";
                case InventoryFolderRule.SystemFolderMove: return "a system folder is not moved out of the root";
                case InventoryFolderRule.SystemFolderRemoval: return "a system folder is not removed";
                case InventoryFolderRule.DuplicateSystemFolder: return "a second folder of a system folder's type is not allowed under the root";
                case InventoryFolderRule.RootTypeCreation: return "a folder of the root's type is never created";
                case InventoryFolderRule.ZeroFolderId: return "a folder with a zero ID is never created";
                case InventoryFolderRule.FolderExists: return "a create does not replace a folder that exists";
                default: return rule.ToString();
            }
        }

        // ---- the checks ----

        /// <summary>A new folder: <paramref name="folder"/> as the agent asks for it.</summary>
        public InventoryFolderRule? CheckCreate(UUID agentId, InventoryFolderBase folder)
        {
            if (folder.ID == UUID.Zero)
                return Refuse("create", agentId, folder, InventoryFolderRule.ZeroFolderId);
            if (folder.Owner != agentId)
                return Refuse("create", agentId, folder, InventoryFolderRule.FolderNotOwned);
            if (folder.Type == InventorySkeleton.RootType)
                return Refuse("create", agentId, folder, InventoryFolderRule.RootTypeCreation);
            if (folder.ParentID == UUID.Zero)
                return Refuse("create", agentId, folder, InventoryFolderRule.ZeroParent);
            if (m_storage.GetFolderAttributes(folder.ID) != null)
                return Refuse("create", agentId, folder, InventoryFolderRule.FolderExists);

            InventoryFolderBase parent = m_storage.GetFolderAttributes(folder.ParentID);
            if (parent == null)
                return Refuse("create", agentId, folder, InventoryFolderRule.ParentMissing);
            if (parent.Owner != agentId)
                return Refuse("create", agentId, folder, InventoryFolderRule.ParentNotOwned);

            if (IsSystemFolderType(folder.Type) && IsRoot(parent) && HasChildOfType(parent, folder.Type, folder.ID))
                return Refuse("create", agentId, folder, InventoryFolderRule.DuplicateSystemFolder);

            return null;
        }

        /// <summary>Moving a folder to a new parent.</summary>
        public InventoryFolderRule? CheckMove(UUID agentId, UUID folderId, UUID newParentId)
        {
            InventoryFolderBase folder = m_storage.GetFolderAttributes(folderId);
            if (folder == null)
                return Refuse("move", agentId, folderId, null, InventoryFolderRule.FolderMissing);
            return CheckMove(agentId, folder, newParentId, folder.Type);
        }

        /// <param name="typeAfter">The folder's type once the change is applied: a move that comes with a new type (an
        /// update) must be judged as the folder it would make, or one update could do what two refused ones cannot.</param>
        private InventoryFolderRule? CheckMove(UUID agentId, InventoryFolderBase folder, UUID newParentId, short typeAfter)
        {
            if (folder.Owner != agentId)
                return Refuse("move", agentId, folder, InventoryFolderRule.FolderNotOwned);
            if (IsRoot(folder))
                return Refuse("move", agentId, folder, InventoryFolderRule.RootImmutable);
            if (newParentId == UUID.Zero)
                return Refuse("move", agentId, folder, InventoryFolderRule.ZeroParent);
            if (newParentId == folder.ParentID)
                return null;    // nowhere to go; the storage ignores it

            InventoryFolderBase newParent = m_storage.GetFolderAttributes(newParentId);
            if (newParent == null)
                return Refuse("move", agentId, folder, InventoryFolderRule.ParentMissing);
            if (newParent.Owner != agentId)
                return Refuse("move", agentId, folder, InventoryFolderRule.ParentNotOwned);
            if (IsInSubtreeOf(newParent, folder.ID))
                return Refuse("move", agentId, folder, InventoryFolderRule.IntoOwnSubtree);
            if (IsSystemFolder(folder))
                return Refuse("move", agentId, folder, InventoryFolderRule.SystemFolderMove);
            if (IsSystemFolderType(typeAfter) && IsRoot(newParent) && HasChildOfType(newParent, typeAfter, folder.ID))
                return Refuse("move", agentId, folder, InventoryFolderRule.DuplicateSystemFolder);

            return null;
        }

        /// <summary>
        /// An update of a folder: the name, type and parent <paramref name="requested"/> carries. When the type or
        /// parent is refused, the result says to apply the name alone. The folder must exist and be the agent's, or the
        /// whole update is refused (<see cref="InventoryFolderUpdate.Refused"/>).
        /// </summary>
        public InventoryFolderUpdate CheckUpdate(UUID agentId, InventoryFolderBase requested)
        {
            InventoryFolderBase current = m_storage.GetFolderAttributes(requested.ID);
            if (current == null)
                return new InventoryFolderUpdate(null, Refuse("update", agentId, requested, InventoryFolderRule.FolderMissing), null);
            if (current.Owner != agentId)
                return new InventoryFolderUpdate(current, Refuse("update", agentId, current, InventoryFolderRule.FolderNotOwned), null);

            InventoryFolderRule? refusal = null;

            if (requested.Type != current.Type)
            {
                if (IsRoot(current))
                    refusal = Refuse("update the type of", agentId, current, InventoryFolderRule.RootImmutable);
                else if (IsSystemFolder(current))
                    refusal = Refuse("update the type of", agentId, current, InventoryFolderRule.SystemFolderRetype);
                else if (requested.Type == InventorySkeleton.RootType)
                    refusal = Refuse("update the type of", agentId, current, InventoryFolderRule.RootTypeCreation);
                else if (IsSystemFolderType(requested.Type))
                {
                    InventoryFolderBase parent = m_storage.GetFolderAttributes(current.ParentID);
                    if (parent != null && IsRoot(parent) && HasChildOfType(parent, requested.Type, current.ID))
                        refusal = Refuse("update the type of", agentId, current, InventoryFolderRule.DuplicateSystemFolder);
                }
            }

            if (refusal == null && requested.ParentID != current.ParentID)
                refusal = CheckMove(agentId, current, requested.ParentID, requested.Type);

            return new InventoryFolderUpdate(current, null, refusal);
        }

        /// <summary>Removing a folder (purging it, or sending it to the trash).</summary>
        public InventoryFolderRule? CheckRemove(UUID agentId, UUID folderId)
        {
            InventoryFolderBase folder = m_storage.GetFolderAttributes(folderId);
            if (folder == null)
                return Refuse("remove", agentId, folderId, null, InventoryFolderRule.FolderMissing);
            if (folder.Owner != agentId)
                return Refuse("remove", agentId, folder, InventoryFolderRule.FolderNotOwned);
            if (IsRoot(folder))
                return Refuse("remove", agentId, folder, InventoryFolderRule.RootRemoval);
            if (IsSystemFolder(folder))
                return Refuse("remove", agentId, folder, InventoryFolderRule.SystemFolderRemoval);
            return null;
        }

        /// <summary>Emptying a folder (a system folder such as the trash may be emptied; the root may not).</summary>
        public InventoryFolderRule? CheckPurgeContents(UUID agentId, UUID folderId)
        {
            InventoryFolderBase folder = m_storage.GetFolderAttributes(folderId);
            if (folder == null)
                return Refuse("purge the contents of", agentId, folderId, null, InventoryFolderRule.FolderMissing);
            if (folder.Owner != agentId)
                return Refuse("purge the contents of", agentId, folder, InventoryFolderRule.FolderNotOwned);
            if (IsRoot(folder))
                return Refuse("purge the contents of", agentId, folder, InventoryFolderRule.RootRemoval);
            return null;
        }

        // ---- helpers ----

        /// <summary>A folder with a zero parent is the root.</summary>
        private static bool IsRoot(InventoryFolderBase folder)
        {
            return folder.ParentID == UUID.Zero;
        }

        /// <summary>A system folder: a type the skeleton has, directly under a root.</summary>
        private bool IsSystemFolder(InventoryFolderBase folder)
        {
            if (!IsSystemFolderType(folder.Type) || folder.ParentID == UUID.Zero)
                return false;
            InventoryFolderBase parent = m_storage.GetFolderAttributes(folder.ParentID);
            return parent != null && IsRoot(parent);
        }

        private bool HasChildOfType(InventoryFolderBase parent, short type, UUID exceptFolder)
        {
            InventoryFolderBase withChildren = m_storage.GetFolder(parent.ID);
            foreach (InventorySubFolderBase child in withChildren.SubFolders)
            {
                if (child.Type == type && child.ID != exceptFolder)
                    return true;
            }
            return false;
        }

        /// <summary>Whether <paramref name="folder"/> is <paramref name="ancestorId"/> or lies under it.</summary>
        private bool IsInSubtreeOf(InventoryFolderBase folder, UUID ancestorId)
        {
            HashSet<UUID> seen = new HashSet<UUID>();
            InventoryFolderBase walker = folder;
            for (int depth = 0; walker != null && depth < MaxDepth; depth++)
            {
                if (walker.ID == ancestorId)
                    return true;
                if (walker.ParentID == UUID.Zero || !seen.Add(walker.ID))
                    return false;
                walker = m_storage.GetFolderAttributes(walker.ParentID);
            }
            // A walk that never ends is a loop already in the data: do not add to it.
            return walker != null;
        }

        private static InventoryFolderRule Refuse(string action, UUID agentId, InventoryFolderBase folder, InventoryFolderRule rule)
        {
            return Refuse(action, agentId, folder.ID, folder.Name, rule);
        }

        private static InventoryFolderRule Refuse(string action, UUID agentId, UUID folderId, string name, InventoryFolderRule rule)
        {
            m_log.WarnFormat("[AGENT INVENTORY]: Refusing to {0} folder {1} (\"{2}\") for agent {3}: rule {4}, {5}",
                action, folderId, name ?? "?", agentId, rule, Describe(rule));
            return rule;
        }
    }
}

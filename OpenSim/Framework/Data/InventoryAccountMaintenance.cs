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
using System.Linq;
using System.Reflection;
using log4net;
using LibreMetaverse;
using OpenSim.Framework;

namespace OpenSim.Data
{
    /// <summary>
    /// What the login does to an account's inventory before it reads the skeleton for the response (brief 27 items 2
    /// and 4): a folder the viewer needs and the account lacks is added, and a root that a bad message damaged is
    /// repaired. It never renames, deletes or purges anything a user has, and each change is logged at warning level
    /// with the agent.
    /// </summary>
    public static class InventoryAccountMaintenance
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// Brings the account's inventory to what the login can serve: repairs a damaged root, then adds the system
        /// folders the account lacks. Throws if the database cannot be read. An account that is as it should be costs one query.
        /// </summary>
        public static void PrepareForLogin(IInventoryStorage storage, UUID agentId)
        {
            List<InventoryFolderBase> top = storage.GetTopLevelFolders(agentId);

            if (top.Count(f => f.ParentID == UUID.Zero) != 1)
            {
                RepairRoot(storage, agentId);
                top = storage.GetTopLevelFolders(agentId);
            }

            EnsureSystemFolders(storage, agentId, top);
        }

        /// <summary>
        /// Repairs an account whose skeleton cannot be read because it has no folder with a zero parent, or more than one
        /// (a message that moved the root, or gave a second folder no parent). It finds the account's root, a type-8 folder
        /// (the one named "My Inventory" if that is not unique or not alone, the one with the most descendants), gives it a
        /// zero parent, and moves every other zero-parent folder under it. An account with no type-8 folder gets a new root
        /// and its zero-parent folders go under that; an account with no folders at all gets a new skeleton. Nothing is
        /// deleted or renamed, and every change is logged at warning level. Does nothing for an account with exactly one
        /// zero-parent folder.
        /// </summary>
        /// <returns>What it did, one line each; empty when the account needed nothing.</returns>
        public static List<string> RepairRoot(IInventoryStorage storage, UUID agentId)
        {
            List<string> changes = new List<string>();
            List<InventoryFolderBase> folders = storage.GetAllFolders(agentId);
            List<InventoryFolderBase> zeroParent = folders.Where(f => f.ParentID == UUID.Zero).ToList();
            if (zeroParent.Count == 1)
                return changes;

            if (folders.Count == 0)
            {
                // Nothing at all: an account that never had its inventory made. It cannot log in today, so this loses nothing.
                List<InventoryFolderBase> skeleton = InventorySkeleton.Create(agentId);
                try
                {
                    foreach (InventoryFolderBase folder in skeleton)
                        storage.CreateFolder(folder);
                    RequireStored(storage, agentId, skeleton[0]);
                }
                catch (InventoryStorageException)
                {
                    // A skeleton that stops half-way is one zero-parent root with some folders under it, which this repair would
                    // never complete (it only adds the viewer's folders to a root it finds). One transaction takes the whole partial
                    // tree back, so the next login finds an account with no folders and builds a full skeleton. The login is refused.
                    m_log.ErrorFormat("[AGENT INVENTORY]: The new inventory skeleton of agent {0} could not be completed; taking back what was made", agentId);
                    try
                    {
                        storage.PurgeFolder(skeleton[0]);
                    }
                    catch (InventoryStorageException)
                    {
                        m_log.ErrorFormat("[AGENT INVENTORY]: The partial inventory of agent {0} could not be taken back", agentId);
                    }
                    throw;
                }
                Record(changes, "Agent {0} has no inventory folders: created a new inventory skeleton", agentId);
                return changes;
            }

            InventoryFolderBase root = ChooseRoot(folders);
            if (root == null)
            {
                root = InventorySkeleton.NewFolder(agentId, UUID.Zero, InventorySkeleton.RootName, InventorySkeleton.RootType);
                storage.CreateFolder(root);
                RequireStored(storage, agentId, root);
                Record(changes, "Agent {0} has no root folder (type {1}): created a new root {2} \"{3}\"", agentId, InventorySkeleton.RootType, root.ID, root.Name);
            }
            else if (root.ParentID != UUID.Zero)
            {
                // First the root itself, so that a folder it was moved under can be moved under it without a loop.
                storage.SetFolderParent(root.ID, UUID.Zero);
                Record(changes, "Agent {0}: the root folder {1} \"{2}\" had parent {3}; gave it a zero parent", agentId, root.ID, root.Name, root.ParentID);
            }

            foreach (InventoryFolderBase other in zeroParent)
            {
                if (other.ID == root.ID)
                    continue;
                storage.SetFolderParent(other.ID, root.ID);
                Record(changes, "Agent {0}: folder {1} \"{2}\" (type {3}) had a zero parent like the root; moved it under the root {4}", agentId, other.ID, other.Name, other.Type, root.ID);
            }

            return changes;
        }

        /// <summary>
        /// The storage logs a failed write and carries on, so a create proves nothing: read the folder back before
        /// anything is moved under it. Refusing the login is better than pointing folders at a row that does not exist.
        /// </summary>
        private static void RequireStored(IInventoryStorage storage, UUID agentId, InventoryFolderBase folder)
        {
            if (storage.GetFolderAttributes(folder.ID) == null)
            {
                string message = string.Format("The folder {0} \"{1}\" for agent {2} was not stored; the repair of the inventory root stops here and nothing was moved",
                    folder.ID, folder.Name, agentId);
                m_log.Error("[AGENT INVENTORY]: " + message);
                throw new InventoryStorageException(message);
            }
        }

        private static void Record(List<string> changes, string format, params object[] args)
        {
            string line = string.Format(format, args);
            changes.Add(line);
            m_log.Warn("[AGENT INVENTORY]: " + line);
        }

        /// <summary>
        /// The account's root among all its folders: a type-8 folder. One that already has a zero parent is preferred (the
        /// root may have been renamed, and a nested type-8 folder named "My Inventory" must not displace it); among the
        /// candidates "My Inventory" by name if that narrows it, and of those the one with the most descendants. Null when
        /// there is no type-8 folder.
        /// </summary>
        private static InventoryFolderBase ChooseRoot(List<InventoryFolderBase> folders)
        {
            List<InventoryFolderBase> candidates = folders.Where(f => f.Type == InventorySkeleton.RootType).ToList();
            if (candidates.Count == 0)
                return null;

            List<InventoryFolderBase> detached = candidates.Where(f => f.ParentID == UUID.Zero).ToList();
            if (detached.Count > 0)
                candidates = detached;
            if (candidates.Count == 1)
                return candidates[0];

            List<InventoryFolderBase> named = candidates.Where(f => f.Name == InventorySkeleton.RootName).ToList();
            if (named.Count > 0)
                candidates = named;
            if (candidates.Count == 1)
                return candidates[0];

            Dictionary<UUID, List<UUID>> children = new Dictionary<UUID, List<UUID>>();
            foreach (InventoryFolderBase folder in folders)
            {
                List<UUID> list;
                if (!children.TryGetValue(folder.ParentID, out list))
                    children[folder.ParentID] = list = new List<UUID>();
                list.Add(folder.ID);
            }

            return candidates
                .OrderByDescending(c => CountDescendants(c.ID, children))
                .ThenBy(c => c.ID.ToString(), System.StringComparer.Ordinal)
                .First();
        }

        /// <summary>Folders below this one, counting each once even if the data has a loop.</summary>
        private static int CountDescendants(UUID folderId, Dictionary<UUID, List<UUID>> children)
        {
            HashSet<UUID> seen = new HashSet<UUID> { folderId };
            Stack<UUID> pending = new Stack<UUID>();
            pending.Push(folderId);
            while (pending.Count > 0)
            {
                List<UUID> below;
                if (!children.TryGetValue(pending.Pop(), out below))
                    continue;
                foreach (UUID child in below)
                {
                    if (seen.Add(child))
                        pending.Push(child);
                }
            }
            return seen.Count - 1;
        }

        /// <summary>
        /// Creates, directly under the account's root, each of <see cref="InventorySkeleton.ViewerFolders"/> that is
        /// not already there. One query reads the root and what is directly under it; an account that has them all
        /// (every account after its first login) costs only that. An account with no single root, or whose one
        /// zero-parent folder is not of the root's type, is left alone here (see <see cref="RepairRoot"/>).
        /// </summary>
        /// <returns>The folders created.</returns>
        public static List<InventoryFolderBase> EnsureSystemFolders(IInventoryStorage storage, UUID agentId)
        {
            return EnsureSystemFolders(storage, agentId, storage.GetTopLevelFolders(agentId));
        }

        private static List<InventoryFolderBase> EnsureSystemFolders(IInventoryStorage storage, UUID agentId, List<InventoryFolderBase> top)
        {
            List<InventoryFolderBase> created = new List<InventoryFolderBase>();
            List<InventoryFolderBase> roots = top.Where(f => f.ParentID == UUID.Zero).ToList();
            if (roots.Count != 1)
                return created;

            InventoryFolderBase root = roots[0];
            if (root.Type != InventorySkeleton.RootType)
            {
                // The one zero-parent folder is a stray, not the root; the real root (if any) is somewhere below it or
                // elsewhere. Adding folders here would write six into the wrong tree and tell the viewer it is the root.
                m_log.WarnFormat("[AGENT INVENTORY]: The only folder of agent {0} with a zero parent, {1} \"{2}\", has type {3}, not {4}: added no system folders",
                    agentId, root.ID, root.Name, root.Type, InventorySkeleton.RootType);
                return created;
            }
            HashSet<short> present = new HashSet<short>(top.Where(f => f.ParentID == root.ID).Select(f => f.Type));

            foreach (InventorySkeleton.SkeletonFolder wanted in InventorySkeleton.ViewerFolders)
            {
                if (present.Contains(wanted.Type))
                    continue;

                InventoryFolderBase folder = InventorySkeleton.NewFolder(agentId, root.ID, wanted.Name, wanted.Type);
                storage.CreateFolder(folder);
                if (storage.GetFolderAttributes(folder.ID) == null)
                {
                    m_log.ErrorFormat("[AGENT INVENTORY]: The missing system folder \"{0}\" (type {1}) of agent {2} could not be created under the root {3}",
                        folder.Name, folder.Type, agentId, root.ID);
                    continue;
                }
                created.Add(folder);
                m_log.WarnFormat("[AGENT INVENTORY]: Created the missing system folder \"{0}\" (type {1}, folder {2}) under the root {3} of agent {4}",
                    folder.Name, folder.Type, folder.ID, root.ID, agentId);
            }

            return created;
        }
    }
}

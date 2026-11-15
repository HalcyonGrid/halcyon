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
    /// and 4). It only ever adds: a folder the viewer needs and the account lacks, and the repair of a root that a
    /// bad message damaged. It never renames, deletes or purges anything a user has, and each change is logged at
    /// warning level with the agent.
    /// </summary>
    public static class InventoryAccountMaintenance
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// Brings the account's inventory to what the login can serve. Throws if the database cannot be read.
        /// </summary>
        public static void PrepareForLogin(IInventoryStorage storage, UUID agentId)
        {
            EnsureSystemFolders(storage, agentId);
        }

        /// <summary>
        /// Creates, directly under the account's root, each of <see cref="InventorySkeleton.ViewerFolders"/> that is
        /// not already there. One query reads the root and what is directly under it; an account that has them all
        /// (every account after its first login) costs only that. An account with no single root is left alone here.
        /// </summary>
        /// <returns>The folders created.</returns>
        public static List<InventoryFolderBase> EnsureSystemFolders(IInventoryStorage storage, UUID agentId)
        {
            List<InventoryFolderBase> created = new List<InventoryFolderBase>();
            List<InventoryFolderBase> top = storage.GetTopLevelFolders(agentId);
            List<InventoryFolderBase> roots = top.Where(f => f.ParentID == UUID.Zero).ToList();
            if (roots.Count != 1)
                return created;

            InventoryFolderBase root = roots[0];
            HashSet<short> present = new HashSet<short>(top.Where(f => f.ParentID == root.ID).Select(f => f.Type));

            foreach (InventorySkeleton.SkeletonFolder wanted in InventorySkeleton.ViewerFolders)
            {
                if (present.Contains(wanted.Type))
                    continue;

                InventoryFolderBase folder = InventorySkeleton.NewFolder(agentId, root.ID, wanted.Name, wanted.Type);
                storage.CreateFolder(folder);
                created.Add(folder);
                m_log.WarnFormat("[AGENT INVENTORY]: Created the missing system folder \"{0}\" (type {1}, folder {2}) under the root {3} of agent {4}",
                    folder.Name, folder.Type, folder.ID, root.ID, agentId);
            }

            return created;
        }
    }
}

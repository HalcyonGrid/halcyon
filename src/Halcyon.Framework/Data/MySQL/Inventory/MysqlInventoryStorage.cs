/*
 * Copyright (c) 2015, InWorldz Halcyon Developers
 * All rights reserved.
 * 
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 * 
 *   * Redistributions of source code must retain the above copyright notice, this
 *     list of conditions and the following disclaimer.
 * 
 *   * Redistributions in binary form must reproduce the above copyright notice,
 *     this list of conditions and the following disclaimer in the documentation
 *     and/or other materials provided with the distribution.
 * 
 *   * Neither the name of halcyon nor the names of its
 *     contributors may be used to endorse or promote products derived from
 *     this software without specific prior written permission.
 * 
 * THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
 * AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
 * IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
 * FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
 * DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
 * SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
 * CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
 * OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
 * OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using log4net;
using Halcyon.Data;
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Data.Inventory.MySQL
{
    /// <summary>
    /// IInventorystorage adapter to the old mysql inventory system
    /// </summary>
    public class MySqlInventoryStorage : IInventoryStorage
    {
        private static readonly ILog m_log
            = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        private MysqlStorageImpl _impl;

        public MySqlInventoryStorage(string connStr)
        {
            _impl = new MysqlStorageImpl(connStr);
        }

        public List<InventoryFolderBase> GetInventorySkeleton(UUID userId)
        {
            List<InventoryFolderBase> retFolders = new List<InventoryFolderBase>();

            InventoryFolderBase rootFolder = _impl.getUserRootFolder(userId);
            if (rootFolder != null)
            {
                retFolders.Add(rootFolder);
                retFolders.AddRange(_impl.getFolderHierarchy(rootFolder.ID));
            }
            else
            {
                // Handle a null here but throw the same exception Cassandra does.
                throw new InventoryStorageException("[MySqlInventoryStorage]: Unable to retrieve folder skeleton: root folder");
            }

            return retFolders;
        }

        public List<InventoryFolderBase> GetTopLevelFolders(UUID userId)
        {
            return _impl.getRootAndTopLevelFolders(userId);
        }

        public List<InventoryFolderBase> GetAllFolders(UUID userId)
        {
            return _impl.getAllFolders(userId);
        }

        public List<InventoryItemBase> GetItemsInFolders(IEnumerable<UUID> folderIds)
        {
            return _impl.getItemsInFoldersOrThrow(folderIds);
        }

        public List<InventoryItemBase> GetOrphanItems(UUID userId)
        {
            return _impl.getOrphanItems(userId);
        }

        public void SetFolderParent(UUID folderId, UUID parentId)
        {
            _impl.setFolderParent(folderId, parentId);
        }

        public InventoryFolderBase GetFolder(UUID folderId)
        {
            InventoryFolderBase folder = _impl.getInventoryFolder(folderId);

            if (folder == null)
            {
                throw new InventoryObjectMissingException(String.Format("Unable to find folder {0}", folderId));
            }

            //now we need the descendents
            List<InventoryItemBase> items = _impl.getInventoryInFolder(folderId);
            List<InventoryFolderBase> folders = _impl.getInventoryFolders(folderId);

            folder.Items.AddRange(items);

            foreach (InventoryFolderBase subFolder in folders)
            {
                InventorySubFolderBase sub= new InventorySubFolderBase
                {
                    ID = subFolder.ID,
                    Name = subFolder.Name,
                    Owner = subFolder.Owner,
                    Type = subFolder.Type
                };
                folder.SubFolders.Add(sub);
            }

            return folder;
        }

        public InventoryFolderBase GetFolderAttributes(UUID folderId)
        {
            return _impl.getInventoryFolder(folderId);
        }

        public IReadOnlyDictionary<UUID, int> CreateFolder(InventoryFolderBase folder)
        {
            return _impl.addInventoryFolder(folder);
        }

        public IReadOnlyDictionary<UUID, int> SaveFolder(InventoryFolderBase folder)
        {
            // The version is raised by the database, never guessed here (ADR inventory/0002 point 8); the caller's copy
            // is given the value the increment returned.
            IReadOnlyDictionary<UUID, int> versions = _impl.updateInventoryFolder(folder);
            int version;
            if (versions.TryGetValue(folder.ID, out version))
                folder.Version = version;
            return versions;
        }

        public IReadOnlyDictionary<UUID, int> ModifyFolder(UUID folderId, Func<InventoryFolderBase, bool> change)
        {
            return _impl.modifyInventoryFolder(folderId, change);
        }

        private static readonly IReadOnlyDictionary<UUID, int> NoVersions = new Dictionary<UUID, int>();

        public IReadOnlyDictionary<UUID, int> MoveFolder(InventoryFolderBase folder, UUID parentId)
        {
            // Don't do anything with a folder that wants to set its new parent to the same folder as its current parent.
            if (folder.ParentID == parentId)
            {
                m_log.WarnFormat("[Inventory]: Refusing to move folder {0} to new parent {1} for {2}. The source and destination are the same", folder.ID, parentId, folder.Owner);
                return NoVersions;
            }

            // Don't do anything with a folder that wants to set its new parent to UUID.Zero
            if (parentId == UUID.Zero)
            {
                m_log.WarnFormat("[Inventory]: Refusing to move folder {0} to new parent {1} for {2}. New parent has ID UUID.Zero", folder.ID, parentId, folder.Owner);
                return NoVersions;
            }

            return _impl.moveInventoryFolder(folder, parentId);
        }

        public UUID SendFolderToTrash(InventoryFolderBase folder, UUID trashFolderHint)
        {
            InventoryFolderBase trashFolder = _impl.findUserFolderForType(folder.Owner, (int)FolderType.Trash);
            this.MoveFolder(folder, trashFolder.ID);

            return trashFolder.ID;
        }

        public InventoryFolderBase FindFolderForType(UUID owner, AssetType type)
        {
            InventoryFolderBase folder = _impl.findUserFolderForType(owner, (int)type);

            if (folder != null)
            {
                return folder;
            }
            else if (type == (AssetType)FolderType.Root)
            {
                //this is a special case for the legacy inventory services. 
                //the root folder type asset type may have been incorrectly saved
                //as the old AssetType.RootFolder (which is 9),
                //rather than AssetType.Folder (which is 8) with FolderType.Root (which is also 8).
                folder = _impl.findUserFolderForType(owner, (int)FolderType.OldRoot);
                if (folder != null)
                    return folder;

                //this is another special case for the legacy inventory services.
                //the root folder type may be incorrectly set to folder instead of RootFolder
                //we must find it a different way in this case
                return _impl.getUserRootFolder(owner);
            }

            return null;
        }

        // Cassandra version searches the parentage tree for an ancestor folder with a matching type (e.g. Trash)
        public InventoryFolderBase FindTopLevelFolderFor(UUID owner, UUID folderID)
        {
            return _impl.findUserTopLevelFolderFor(owner, folderID);
        }

        public IReadOnlyDictionary<UUID, int> PurgeFolderContents(InventoryFolderBase folder)
        {
            return _impl.deleteFolderContents(folder.ID);
        }

        public IReadOnlyDictionary<UUID, int> PurgeFolder(InventoryFolderBase folder)
        {
            return _impl.deleteInventoryFolder(folder);
        }

        public void PurgeEmptyFolder(InventoryFolderBase folder)
        {
            PurgeFolder(folder);    // no optimization for this in the legacy implementation
        }

        public void PurgeFolders(IEnumerable<InventoryFolderBase> folders)
        {
            foreach (InventoryFolderBase folder in folders)
            {
                _impl.deleteInventoryFolder(folder);
            }
        }

        public InventoryItemBase GetItem(UUID itemId, UUID parentFolderHint)
        {
            return _impl.getInventoryItem(itemId);
        }

        public InventoryItemBase FindItem(UUID itemId)
        {
            try
            {
                return _impl.getInventoryItemOrThrow(itemId);
            }
            catch (InventoryStorageException)
            {
                throw;
            }
            catch (Exception e)
            {
                throw new InventoryStorageException(String.Format("[MySqlInventoryStorage]: Unable to read item {0}", itemId), e);
            }
        }

        public List<InventoryItemBase> GetItems(IEnumerable<UUID> itemIds, bool throwOnNotFound)
        {
            m_log.ErrorFormat("[Inventory]: GetItems NOT IMPLEMENTED");
            throw new NotImplementedException();
        }

        public IReadOnlyDictionary<UUID, int> CreateItem(InventoryItemBase item)
        {
            // TODO: Maybe. Cassandra does a CheckAndFixItemParentFolder(item) here.   Not sure if that should be replicated here too... ~Ricky 20151007

            return _impl.addInventoryItem(item);
        }

        public IReadOnlyDictionary<UUID, int> SaveItem(InventoryItemBase item)
        {
            // TODO: Maybe. Cassandra does a CheckAndFixItemParentFolder(item) here.   Not sure if that should be replicated here too... ~Ricky 20151007

            return _impl.updateInventoryItem(item);
        }

        public IReadOnlyDictionary<UUID, int> ModifyItem(UUID itemId, Func<InventoryItemBase, bool> change)
        {
            return _impl.modifyInventoryItem(itemId, change);
        }

        public IReadOnlyDictionary<UUID, int> MoveItem(InventoryItemBase item, InventoryFolderBase parentFolder)
        {
            // Only the folder is written (it used to write the whole copy, which undid a change stored since the copy was read); the
            // folder the item left and the folder it entered are raised.
            item.Folder = parentFolder.ID;
            return _impl.moveInventoryItem(item.ID, parentFolder.ID);
        }

        public UUID SendItemToTrash(InventoryItemBase item, UUID trashFolderHint)
        {
            InventoryFolderBase trashFolder = _impl.findUserFolderForType(item.Owner, (int)FolderType.Trash);
            this.MoveItem(item, trashFolder);

            return trashFolder.ID;
        }

        public IReadOnlyDictionary<UUID, int> PurgeItem(InventoryItemBase item)
        {
            return _impl.deleteInventoryItem(item);
        }

        public void PurgeItems(IEnumerable<InventoryItemBase> items)
        {
            foreach (InventoryItemBase item in items)
            {
                _impl.deleteInventoryItem(item);
            }
        }

        public void ActivateGestures(UUID userId, IEnumerable<UUID> itemIds)
        {
            SetGesturesActive(userId, itemIds, true);
        }

        public void DeactivateGestures(UUID userId, IEnumerable<UUID> itemIds)
        {
            SetGesturesActive(userId, itemIds, false);
        }

        private void SetGesturesActive(UUID userId, IEnumerable<UUID> itemIds, bool active)
        {
            foreach (UUID id in itemIds)
            {
                // The write is conditioned on the owner and the asset type. It used to read any item by ID and write it back whole with bit 0
                // changed: anyone could flip the flag of anyone's item (a wearable's type, a settings item's kind), and the stale copy could
                // undo a change made in between.
                if (!_impl.setGestureActive(userId, id, active))
                    m_log.WarnFormat("[Inventory]: {0} asked to {1} item {2}, which is not a gesture of theirs; nothing was written", userId, active ? "activate" : "deactivate", id);
            }
        }

        public List<InventoryItemBase> GetActiveGestureItems(UUID userId)
        {
            return _impl.fetchActiveGestures(userId);
        }
    }
}

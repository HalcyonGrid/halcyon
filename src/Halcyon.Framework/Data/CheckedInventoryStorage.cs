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
using System.Text;
using Halcyon.Data;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Data
{
    public class CheckedInventoryStorage : ICheckedInventoryStorage
    {
        private IInventoryStorage _storage;

        /// <summary>
        /// The rules every folder change is checked against (brief 27 item 3), or null for storage that is not a user's
        /// inventory: the groups' notice storage has roots of its own, owned by a group, that are not an account's.
        /// </summary>
        private InventoryFolderRules _rules;

        public CheckedInventoryStorage(IInventoryStorage storage)
            : this(storage, true)
        {
        }

        /// <param name="storage">The storage to check</param>
        /// <param name="enforceFolderRules">False only for the groups' storage, whose "root" folders are made here, owned by a group</param>
        public CheckedInventoryStorage(IInventoryStorage storage, bool enforceFolderRules)
        {
            _storage = storage;
            if (enforceFolderRules)
                _rules = new InventoryFolderRules(storage);
        }

        /// <summary>Throws the exception that says why a rule refused a change.</summary>
        private static void Refuse(UUID userId, string action, UUID folderId, InventoryFolderRule rule)
        {
            string message = String.Format("Not {0} folder {1} for user {2}: {3}", action, folderId, userId, InventoryFolderRules.Describe(rule));
            switch (rule)
            {
                case InventoryFolderRule.FolderMissing:
                    throw new InventoryObjectMissingException(message);
                case InventoryFolderRule.FolderNotOwned:
                case InventoryFolderRule.ParentNotOwned:
                    throw new InventorySecurityException(message);
                default:
                    throw new InventoryRuleException(rule.ToString(), message);
            }
        }



        public List<InventoryFolderBase> GetInventorySkeleton(UUID userId)
        {
            return _storage.GetInventorySkeleton(userId);
        }

        public List<InventoryFolderBase> GetAllFolders(UUID userId)
        {
            return _storage.GetAllFolders(userId);
        }

        public List<InventoryItemBase> GetItemsInFolders(UUID userId, IEnumerable<UUID> folderIds)
        {
            return _storage.GetItemsInFolders(folderIds).Where(item => item.Owner == userId).ToList();
        }

        public List<InventoryItemBase> GetOrphanItems(UUID userId)
        {
            return _storage.GetOrphanItems(userId);
        }

        public InventoryFolderBase GetFolder(UUID userId, UUID folderId)
        {
            InventoryFolderBase folder = _storage.GetFolder(folderId);

            if (folder != null && folder.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not retrieving folder {0} for user {1}. User does not own the folder", folderId, userId));
            }

            return folder;
        }

        public InventoryFolderBase GetFolderAttributes(UUID userId, UUID folderId)
        {
            InventoryFolderBase folder = _storage.GetFolderAttributes(folderId);

            if (folder != null && folder.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not retrieving folder {0} attributes for user {1}. User does not own the folder", folderId, userId));
            }

            return folder;
        }

        public IReadOnlyDictionary<UUID, int> CreateFolder(UUID userId, InventoryFolderBase folder)
        {
            if (folder.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not creating folder {0} for user {1}. User does not own the folder", folder.ID, userId));
            }

            if (_rules != null)
            {
                InventoryFolderRule? refused = _rules.CheckCreate(userId, folder);
                if (refused.HasValue)
                    Refuse(userId, "creating", folder.ID, refused.Value);
            }

            return _storage.CreateFolder(folder);
        }

        public IReadOnlyDictionary<UUID, int> ModifyFolder(UUID userId, UUID folderId, Func<InventoryFolderBase, bool> change)
        {
            Exception refused = null;
            bool found = false;
            IReadOnlyDictionary<UUID, int> versions = _storage.ModifyFolder(folderId, folder =>
            {
                refused = null;
                found = true;
                if (folder.Owner != userId)
                {
                    refused = new InventorySecurityException(String.Format("Not changing folder {0} for user {1}. User does not own the folder", folderId, userId));
                    return false;
                }

                if (!change(folder))
                    return false;

                if (_rules != null)
                {
                    InventoryFolderUpdate update = _rules.CheckUpdate(userId, folder);
                    if (update.Refused.HasValue)
                    {
                        try
                        {
                            Refuse(userId, "changing", folderId, update.Refused.Value);
                        }
                        catch (Exception e)
                        {
                            refused = e;
                        }
                        return false;
                    }

                    if (update.NameOnly)
                    {
                        // The type or parent is refused (and logged): what is stored stays, and the name still changes.
                        folder.Type = update.Current.Type;
                        folder.ParentID = update.Current.ParentID;
                    }
                }
                return true;
            });

            if (refused != null)
                throw refused;
            if (!found)
                throw new InventoryObjectMissingException(String.Format("Not changing folder {0} for user {1}. The folder could not be found", folderId, userId));
            return versions;
        }

        public IReadOnlyDictionary<UUID, int> MoveFolder(UUID userId, UUID folderId, UUID parentId)
        {
            if (_rules != null)
            {
                InventoryFolderRule? refused = _rules.CheckMove(userId, folderId, parentId);
                if (refused.HasValue)
                    Refuse(userId, "moving", folderId, refused.Value);
            }

            //retrieve both folders and verify the owners match
            InventoryFolderBase subjectFolder = _storage.GetFolderAttributes(folderId);
            InventoryFolderBase newParentFolder = _storage.GetFolderAttributes(parentId);

            if (subjectFolder == null || newParentFolder == null)
            {
                throw new InventoryObjectMissingException(String.Format("Not moving folder {0} for user {1}. The folder or its destination could not be found", folderId, userId));
            }

            if (subjectFolder.Owner != userId || newParentFolder.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not moving folder {0} for user {1}. User does not own the folder", subjectFolder.ID, userId));
            }

            return _storage.MoveFolder(subjectFolder, parentId);
        }

        public UUID SendFolderToTrash(UUID userId, UUID folderId, UUID trashFolderHint)
        {
            if (_rules != null)
            {
                InventoryFolderRule? refused = _rules.CheckRemove(userId, folderId);
                if (refused.HasValue)
                    Refuse(userId, "trashing", folderId, refused.Value);
            }

            //verify this user owns the folder
            InventoryFolderBase subjectFolder = _storage.GetFolderAttributes(folderId);

            if (subjectFolder == null)
            {
                throw new InventoryObjectMissingException(String.Format("Not trashing folder {0} for user {1}. The folder could not be found", folderId, userId));
            }

            if (subjectFolder.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not trashing folder {0} for user {1}. User does not own the folder", subjectFolder.ID, userId));
            }

            return _storage.SendFolderToTrash(subjectFolder, trashFolderHint);
        }

        public InventoryFolderBase FindFolderForType(UUID owner, AssetType type)
        {
            return _storage.FindFolderForType(owner, type);
        }

        // Searches the parentage tree for an ancestor folder with a matching type (e.g. Trash)
        public InventoryFolderBase FindTopLevelFolderFor(UUID owner, UUID folderID)
        {
            return _storage.FindTopLevelFolderFor(owner, folderID);
        }

        public IReadOnlyDictionary<UUID, int> PurgeFolderContents(UUID userId, UUID folderId)
        {
            if (_rules != null)
            {
                InventoryFolderRule? refused = _rules.CheckPurgeContents(userId, folderId);
                if (refused.HasValue)
                    Refuse(userId, "purging the contents of", folderId, refused.Value);
            }

            //verify this user owns the folder
            InventoryFolderBase subjectFolder = _storage.GetFolderAttributes(folderId);

            if (subjectFolder == null)
            {
                throw new InventoryObjectMissingException(String.Format("Not purging folder contents in folder {0} for user {1}. The folder could not be found", folderId, userId));
            }

            if (subjectFolder.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not purging folder contents in folder {0} for user {1}. User does not own the folder", subjectFolder.ID, userId));
            }

            return _storage.PurgeFolderContents(subjectFolder);
        }

        public IReadOnlyDictionary<UUID, int> PurgeFolder(UUID userId, UUID folderId)
        {
            if (_rules != null)
            {
                InventoryFolderRule? refused = _rules.CheckRemove(userId, folderId);
                if (refused.HasValue)
                    Refuse(userId, "purging", folderId, refused.Value);
            }

            //verify this user owns the folder
            InventoryFolderBase subjectFolder = _storage.GetFolderAttributes(folderId);

            if (subjectFolder != null && subjectFolder.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not purging folder {0} for user {1}. User does not own the folder", subjectFolder.ID, userId));
            }

            return _storage.PurgeFolder(subjectFolder);
        }

        public void PurgeFolders(UUID userId, IEnumerable<UUID> folderIds)
        {
            //this is a very uncommon operation, and normamly will only be executed
            //when a user selects individual items from their trash to purge
            //therefore, we will grab each folder individually
            List<InventoryFolderBase> folders = new List<InventoryFolderBase>();
            foreach (UUID id in folderIds)
            {
                InventoryFolderBase folder = _storage.GetFolderAttributes(id);

                if (folder != null)
                {
                    if (folder.Owner != userId)
                    {
                        throw new InventorySecurityException(String.Format("Not purging folder {0} for user {1}. User does not own the folder", folder.ID, userId));
                    }

                    // One the rules refuse (the root, a system folder) is left out and logged; the rest are purged.
                    if (_rules != null && _rules.CheckRemove(userId, id).HasValue)
                    {
                        continue;
                    }

                    folders.Add(folder);
                }
            }

            _storage.PurgeFolders(folders);
        }

        public InventoryItemBase GetItem(UUID userId, UUID itemId, UUID parentFolderHint)
        {
            //verify this user owns the item
            InventoryItemBase subjectItem = _storage.GetItem(itemId, parentFolderHint);

            if (subjectItem != null && subjectItem.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not retrieving item {0} for user {1}. User does not own the item", subjectItem.ID, userId));
            }

            return subjectItem;
        }

        public InventoryItemBase FindItem(UUID userId, UUID itemId)
        {
            InventoryItemBase subjectItem = _storage.FindItem(itemId);

            if (subjectItem != null && subjectItem.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not retrieving item {0} for user {1}. User does not own the item", subjectItem.ID, userId));
            }

            return subjectItem;
        }

        public List<InventoryItemBase> GetItems(UUID userId, List<UUID> itemIds, bool throwOnNotFound)
        {
            //verify this user owns the item
            List<InventoryItemBase> subjectItems = _storage.GetItems(itemIds, throwOnNotFound);

            foreach (InventoryItemBase subjectItem in subjectItems)
            {
                if (subjectItem.Owner != userId)
                {
                    throw new InventorySecurityException(String.Format("Not retrieving item {0} for user {1}. User does not own the item", subjectItem.ID, userId));
                }
            }

            return subjectItems;
        }

        public IReadOnlyDictionary<UUID, int> CreateItem(UUID userId, InventoryItemBase item)
        {
            if (item.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not creating item {0} for user {1}. User does not own the item", item.ID, userId));
            }

            // Nobody puts an item in another agent's folder (brief 29's finding). A folder that does not exist is left as
            // it was: callers that create into a folder they could not find keep working as before.
            InventoryFolderBase folder = item.Folder == UUID.Zero ? null : _storage.GetFolderAttributes(item.Folder);
            if (folder != null && folder.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not creating item {0} for user {1} in folder {2}. User does not own the folder", item.ID, userId, item.Folder));
            }

            return _storage.CreateItem(item);
        }

        public IReadOnlyDictionary<UUID, int> ModifyItem(UUID userId, UUID itemId, Func<InventoryItemBase, bool> change)
        {
            // The checks run on the copy the store locked, inside the change; an exception there would be the store's failure, so a
            // refusal is noted and thrown once the store has written nothing.
            Exception refused = null;
            bool found = false;
            IReadOnlyDictionary<UUID, int> versions = _storage.ModifyItem(itemId, item =>
            {
                refused = null;
                found = true;
                if (item.Owner != userId)
                {
                    refused = new InventorySecurityException(String.Format("Not changing item {0} for user {1}. User does not own the item", itemId, userId));
                    return false;
                }

                UUID folderBefore = item.Folder;
                if (!change(item))
                    return false;

                if (item.Folder != folderBefore)
                {
                    InventoryFolderBase folder = _storage.GetFolderAttributes(item.Folder);
                    if (folder == null)
                    {
                        refused = new InventoryObjectMissingException(String.Format("Not moving item {0} for user {1}. The destination folder could not be found", itemId, userId));
                        return false;
                    }
                    if (folder.Owner != userId)
                    {
                        refused = new InventorySecurityException(String.Format("Not moving item {0} for user {1}. User does not own the destination folder", itemId, userId));
                        return false;
                    }
                }
                return true;
            });

            if (refused != null)
                throw refused;
            if (!found)
                throw new InventoryObjectMissingException(String.Format("Not changing item {0} for user {1}. The item could not be found", itemId, userId));
            return versions;
        }

        public IReadOnlyDictionary<UUID, int> MoveItem(UUID userId, UUID itemId, UUID parentFolderId)
        {
            InventoryItemBase item = _storage.GetItem(itemId, UUID.Zero);
            InventoryFolderBase folder = _storage.GetFolderAttributes(parentFolderId);

            if (item == null)
            {
                throw new InventoryObjectMissingException(String.Format("Not moving null item for user {0}. The item could not be found", userId));
            }

            if (folder == null)
            {
                throw new InventoryObjectMissingException(String.Format("Not moving item {0} for user {1}. The destination folder could not be found", item.ID, userId));
            }

            if (item.Owner != userId || item.Owner != folder.Owner)
            {
                throw new InventorySecurityException(String.Format("Not moving item {0} for user {1}. User does not own the item or destination folder", item.ID, userId));
            }

            return _storage.MoveItem(item, folder);
        }

        public UUID SendItemToTrash(UUID userId, UUID itemId, UUID trashFolderHint)
        {
            InventoryItemBase item = _storage.GetItem(itemId, UUID.Zero);

            if (item == null)
            {
                throw new InventoryObjectMissingException(String.Format("Not trashing item {0} for user {1}. The item could not be found", itemId, userId));
            }

            if (item.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not trashing item {0} for user {1}. User does not own the item", item.ID, userId));
            }

            return _storage.SendItemToTrash(item, trashFolderHint);
        }

        public IReadOnlyDictionary<UUID, int> PurgeItem(UUID userId, UUID itemId)
        {
            InventoryItemBase item = _storage.GetItem(itemId, UUID.Zero);

            if (item == null)
            {
                throw new InventoryObjectMissingException(String.Format("Not purging item {0} for user {1}. The item could not be found", itemId, userId));
            }

            if (item.Owner != userId)
            {
                throw new InventorySecurityException(String.Format("Not purging item {0} for user {1}. User does not own the item", item.ID, userId));
            }

            return _storage.PurgeItem(item);
        }

        public void PurgeItems(UUID userId, IEnumerable<UUID> itemIds)
        {
            List<InventoryItemBase> items = _storage.GetItems(itemIds, false);

            foreach (InventoryItemBase item in items)
            {
                if (item.Owner != userId)
                {
                    throw new InventorySecurityException(String.Format("Not purging item {0} for user {1}. User does not own the item", item.ID, userId));
                }
            }

            _storage.PurgeItems(items);
        }

        public void ActivateGestures(UUID userId, IEnumerable<UUID> itemIds)
        {
            _storage.ActivateGestures(userId, itemIds);
        }

        public void DeactivateGestures(UUID userId, IEnumerable<UUID> itemIds)
        {
            _storage.DeactivateGestures(userId, itemIds);
        }

        public List<InventoryItemBase> GetActiveGestureItems(UUID userId)
        {
            return _storage.GetActiveGestureItems(userId);
        }
    }
}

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
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Data
{
    /// <summary>
    /// Interface to an inventory storage provider that checks the security of the operations
    /// being performed and denies the operation if it is invalid
    /// </summary>
    public interface ICheckedInventoryStorage
    {
        /// <summary>
        /// Returns a copy of all user inventory folders with subfolders and items excluded
        /// </summary>
        /// <returns>A list of all folders that belong to this user</returns>
        List<InventoryFolderBase> GetInventorySkeleton(UUID userId);

        /// <summary>
        /// Returns every folder of the user, in one query, whatever its parent. Throws on a database failure.
        /// </summary>
        List<InventoryFolderBase> GetAllFolders(UUID userId);

        /// <summary>
        /// Returns the user's items in the given folders; an item another agent owns is left out. Throws on a database
        /// failure.
        /// </summary>
        List<InventoryItemBase> GetItemsInFolders(UUID userId, IEnumerable<UUID> folderIds);

        /// <summary>
        /// Returns the user's items whose folder does not exist. Throws on a database failure.
        /// </summary>
        List<InventoryItemBase> GetOrphanItems(UUID userId);

        /// <summary>
        /// Returns a full copy of the requested folder including items and sub folder ids
        /// </summary>
        /// <param name="folderId">The ID of the folder to retrieve</param>
        /// <returns>The folder that was found</returns>
        InventoryFolderBase GetFolder(UUID userId, UUID folderId);

        /// <summary>
        /// Returns a copy of the requested folder's properties. Excludes items and subfolder ids.
        /// </summary>
        /// <param name="folderId">The ID of the folder to retrieve</param>
        /// <returns>The folder that was found</returns>
        InventoryFolderBase GetFolderAttributes(UUID userId, UUID folderId);

        /// <summary>
        /// Creates a new folder and sets its parent correctly as well as other properties
        /// </summary>
        /// <param name="folder"></param>
        /// <returns>The new version of each folder this raised, by folder ID (<see cref="IInventoryStorage"/>)</returns>
        IReadOnlyDictionary<UUID, int> CreateFolder(UUID userId, InventoryFolderBase folder);

        /// <summary>
        /// Changes a folder of <paramref name="userId"/>'s in one locked read, change and write (<see cref="IInventoryStorage.ModifyFolder"/>), under
        /// the folder rules: <paramref name="change"/> is given the folder as stored now and returns true to store its copy; a type or parent
        /// the rules refuse is dropped (and logged) and the name still changes. There is no way to write a whole folder from a copy read earlier.
        /// </summary>
        /// <returns>The new version of each folder this raised, by folder ID; null when the change returned false</returns>
        /// <exception cref="InventoryObjectMissingException">The folder does not exist.</exception>
        /// <exception cref="InventorySecurityException">The folder is not the user's.</exception>
        /// <exception cref="InventoryRuleException">The rules refuse the change whole.</exception>
        IReadOnlyDictionary<UUID, int> ModifyFolder(UUID userId, UUID folderId, Func<InventoryFolderBase, bool> change);

        /// <summary>
        /// Moves the specified folder to the new parent
        /// </summary>
        /// <param name="folder">The folder to move</param>
        /// <param name="parentId">The destination folder to move the folder into</param>
        /// <returns>The new version of each folder this raised, by folder ID (<see cref="IInventoryStorage"/>)</returns>
        IReadOnlyDictionary<UUID, int> MoveFolder(UUID userId, UUID folderId, UUID parentId);

        /// <summary>
        /// Moves a folder and its subitems into the trash folder
        /// </summary>
        /// <param name="folder">The folder to remove</param>
        /// <param name="trashFolderHint">The UUID of the trash folder if known, or a Zero UUID</param>
        /// <returns>The UUID of the trash folder for caching</returns>
        UUID SendFolderToTrash(UUID userId, UUID folderId, UUID trashFolderHint);

        /// <summary>
        /// Finds the best root folder to hold the given type
        /// </summary>
        /// <param name="type"></param>
        /// <returns>The best folder to put an object</returns>
        InventoryFolderBase FindFolderForType(UUID owner, AssetType type);

        /// <summary>
        /// Searches the parentage tree for an ancestor folder with a matching type (e.g. Trash)
        /// </summary>
        /// <param name="type"></param>
        /// <returns>The top-level parent folder</returns>
        InventoryFolderBase FindTopLevelFolderFor(UUID owner, UUID folderID);

        /// <summary>
        /// Purges all subfolders and items from the specified folder
        /// </summary>
        /// <param name="folder">The folder to purge</param>
        /// <returns>The new version of each folder this raised, by folder ID (<see cref="IInventoryStorage"/>)</returns>
        IReadOnlyDictionary<UUID, int> PurgeFolderContents(UUID userId, UUID folderId);

        /// <summary>
        /// Purges all subfolders and items from the specified folder and then removes the folder
        /// </summary>
        /// <param name="folder">The folder to purge</param>
        /// <returns>The new version of each folder this raised, by folder ID (<see cref="IInventoryStorage"/>)</returns>
        IReadOnlyDictionary<UUID, int> PurgeFolder(UUID userId, UUID folderId);

        /// <summary>
        /// Purges all subfolders and items from the specified folders and then removes the folders
        /// </summary>
        /// <param name="folder">The folder to purge</param>
        void PurgeFolders(UUID userId, IEnumerable<UUID> folders);

        /// <summary>
        /// Returns an item fetched by the given id
        /// </summary>
        /// <param name="itemId">The item id</param>
        /// <param name="parentFolderHint">An optional hint to the parent folder that contains the item. If unknown pass UUID.Zero</param>
        /// <returns>The item that matches the id, or null if none found</returns>
        InventoryItemBase GetItem(UUID userId, UUID itemId, UUID parentFolderHint);

        /// <summary>
        /// Returns the item with the given id, or null when there is none; throws <see cref="InventoryStorageException"/> on a
        /// database failure, where <see cref="GetItem"/> answers null for that too. Throws
        /// <see cref="InventorySecurityException"/> for an item the user does not own.
        /// </summary>
        InventoryItemBase FindItem(UUID userId, UUID itemId);

        /// <summary>
        /// Retrieves the given items by ID
        /// </summary>
        /// <param name="itemIds">A list of item ids to retrieve</param>
        /// <param name="throwOnNotFound">Whether or not to throw an exception if one or more items cant be found</param>
        /// <returns>The items that were found</returns>
        /// <remarks>THIS IS A CONVENIENCE FUNCTION. IT IS NOT GUARANTEED TO BE NETWORK EFFICIENT</remarks>
        List<InventoryItemBase> GetItems(UUID userId, List<UUID> itemIds, bool throwOnNotFound);

        /// <summary>
        /// Creates a new item in the given folder
        /// </summary>
        /// <param name="item">The item to create</param>
        /// <returns>The new version of each folder this raised, by folder ID (<see cref="IInventoryStorage"/>)</returns>
        IReadOnlyDictionary<UUID, int> CreateItem(UUID userId, InventoryItemBase item);

        /// <summary>
        /// Changes an item of <paramref name="userId"/>'s in one locked read, change and write (<see cref="IInventoryStorage.ModifyItem"/>):
        /// <paramref name="change"/> is given the item as stored now and returns true to store its copy. A change of folder is a move
        /// into a folder the user owns. There is no way to write a whole item from a copy read earlier: that lost the changes other
        /// writers made in between.
        /// </summary>
        /// <returns>The new version of each folder this raised, by folder ID; null when the change returned false</returns>
        /// <exception cref="InventoryObjectMissingException">The item, or the folder it is moved to, does not exist.</exception>
        /// <exception cref="InventorySecurityException">The item, or the folder it is moved to, is not the user's.</exception>
        IReadOnlyDictionary<UUID, int> ModifyItem(UUID userId, UUID itemId, Func<InventoryItemBase, bool> change);

        /// <summary>
        /// Moves the given item to the given folder
        /// </summary>
        /// <param name="item">The item to move</param>
        /// <param name="parentFolder">The parent folder to move the item into</param>
        /// <returns>The new version of each folder this raised, by folder ID (<see cref="IInventoryStorage"/>)</returns>
        IReadOnlyDictionary<UUID, int> MoveItem(UUID userId, UUID itemId, UUID parentFolderId);

        /// <summary>
        /// Sends the given item to the trash folder
        /// </summary>
        /// <param name="item">The item to send to the trash</param>
        /// <param name="trashFolderHint">The UUID of the trash folder if known, or a Zero UUID</param>
        UUID SendItemToTrash(UUID userId, UUID item, UUID trashFolderHint);

        /// <summary>
        /// Purges a single item from the inventory. Verifies the user owns the item only.
        /// </summary>
        /// <param name="item">The item to purge</param>
        /// <returns>The new version of each folder this raised, by folder ID (<see cref="IInventoryStorage"/>)</returns>
        IReadOnlyDictionary<UUID, int> PurgeItem(UUID userId, UUID itemId);

        /// <summary>
        /// Purges multiple items from the inventory
        /// </summary>
        /// <param name="item">The item to purge</param>
        void PurgeItems(UUID userId, IEnumerable<UUID> items);

        /// <summary>
        /// Marks the given gesture items active: sets bit 0 of the flags of each item that is a gesture owned by
        /// <paramref name="userId"/>, and writes nothing else. An item that is not that user's gesture is left alone (a viewer
        /// names the items, and anyone's item ID can be learned, from a notecard's embedded items for one).
        /// </summary>
        /// <param name="userId">The user that owns the gestures</param>
        /// <param name="itemIds">The items that are to be activated</param>
        void ActivateGestures(UUID userId, IEnumerable<UUID> itemIds);

        /// <summary>
        /// Marks the given gesture items inactive: clears bit 0 of the flags of each item that is a gesture owned by
        /// <paramref name="userId"/>, and writes nothing else; any other item is left alone.
        /// </summary>
        /// <param name="userId">The user that owns the gestures</param>
        /// <param name="itemIds">The items that are to be deactivated</param>
        void DeactivateGestures(UUID userId, IEnumerable<UUID> itemIds);

        /// <summary>
        /// Returns the inventory items corresponding to the active gestures the
        /// user currently has set
        /// </summary>
        /// <param name="userId">The ID for the user we want to search</param>
        /// <returns>A list or empty list of gestures</returns>
        List<InventoryItemBase> GetActiveGestureItems(UUID userId);
    }
}

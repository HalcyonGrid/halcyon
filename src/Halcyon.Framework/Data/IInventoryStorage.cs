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
using LibreMetaverse;
using Halcyon.Framework;

namespace Halcyon.Data
{
    /// <summary>
    /// Inventory storage interface.
    ///
    /// The writes that change a folder's contents return the new version of each folder they raised, as the database's
    /// atomic increment returned it (ADR inventory/0002 point 8): a version is never computed by a caller, and a caller
    /// that sends one to a viewer takes it from here or reads it from the store.
    ///
    /// A write that the store did not complete throws <see cref="InventoryWriteFailedException"/> (the fixed text, nothing else:
    /// docs/inventory/write-failures.md); an empty result is not a failure, it is a write that had nothing to write. A throw may still
    /// have committed (the connection can drop during the commit): a caller that must not lose something prefers a duplicate.
    /// </summary>
    public interface IInventoryStorage
    {
        /// <summary>
        /// Returns a copy of all user inventory folders with subfolders and items excluded
        /// </summary>
        /// <returns>A list of all folders that belong to this user</returns>
        List<InventoryFolderBase> GetInventorySkeleton(UUID userId);

        /// <summary>
        /// Returns the user's folders that have a zero parent (the root, and any that should not be) and the folders
        /// directly under them, in one query. Throws on a database failure rather than returning less, so a caller
        /// can tell an account with no root from a database that did not answer. Used by the login (account maintenance).
        /// </summary>
        List<InventoryFolderBase> GetTopLevelFolders(UUID userId);

        /// <summary>
        /// Returns every folder of the user, in one query, whatever its parent. Throws on a database failure.
        /// Used by the login's repair of a damaged root.
        /// </summary>
        List<InventoryFolderBase> GetAllFolders(UUID userId);

        /// <summary>
        /// Returns the items in the given folders, in as few queries as the store allows. Throws on a database failure.
        /// Used by the inventory service's AISv3 fetch of a folder tree.
        /// </summary>
        List<InventoryItemBase> GetItemsInFolders(IEnumerable<UUID> folderIds);
        /// <summary>
        /// Returns the user's items whose folder does not exist (AISv3 <c>/orphans</c>). Throws on a database failure.
        /// </summary>
        List<InventoryItemBase> GetOrphanItems(UUID userId);
        /// <summary>
        /// Sets a folder's parent with no rules applied, a zero parent included, and no version change. For the
        /// repair of a damaged root at login only (<see cref="InventoryAccountMaintenance"/>); everything a viewer asks
        /// for goes through <see cref="MoveFolder"/> and <see cref="InventoryFolderRules"/>.
        /// </summary>
        void SetFolderParent(UUID folderId, UUID parentId);

        /// <summary>
        /// Returns a full copy of the requested folder including items and sub folder ids
        /// </summary>
        /// <param name="folderId">The ID of the folder to retrieve</param>
        /// <returns>The folder that was found</returns>
        InventoryFolderBase GetFolder(UUID folderId);

        /// <summary>
        /// Returns a copy of the requested folder's properties. Excludes items and subfolder ids.
        /// </summary>
        /// <param name="folderId">The ID of the folder to retrieve</param>
        /// <returns>The folder that was found</returns>
        InventoryFolderBase GetFolderAttributes(UUID folderId);

        /// <summary>
        /// Creates a new folder and sets its parent correctly as well as other properties
        /// </summary>
        /// <param name="folder"></param>
        /// <returns>The new version of each folder this raised, by folder ID</returns>
        IReadOnlyDictionary<UUID, int> CreateFolder(InventoryFolderBase folder);

        /// <summary>
        /// Writes the folder's name, type and parent as given. A move another writer stored after the caller read its copy is
        /// undone: nothing in Halcyon's own code calls it (an architecture test holds that). Change a stored folder with
        /// <see cref="ModifyFolder"/>.
        /// </summary>
        /// <param name="folder">The folder to save</param>
        /// <returns>The new version of each folder this raised, by folder ID</returns>
        IReadOnlyDictionary<UUID, int> SaveFolder(InventoryFolderBase folder);

        /// <summary>
        /// Changes a stored folder's name, type or parent in one locked read, change and write, as <see cref="ModifyItem"/>
        /// does for an item: <paramref name="change"/> is given the folder as stored now, with every other writer of it held,
        /// and returns true to store the copy or false to store nothing; it may run more than once. Its ID, owner and version
        /// are not taken from the copy. The folder is raised; a change of parent raises the old and the new parent too.
        /// </summary>
        /// <returns>The new version of each folder this raised, by folder ID; null when the folder does not exist or the change returned false</returns>
        IReadOnlyDictionary<UUID, int> ModifyFolder(UUID folderId, Func<InventoryFolderBase, bool> change);

        /// <summary>
        /// Moves the specified folder to the new parent
        /// </summary>
        /// <param name="folder">The folder to move</param>
        /// <param name="parentId">The destination folder to move the folder into</param>
        /// <returns>The new version of each folder this raised, by folder ID</returns>
        IReadOnlyDictionary<UUID, int> MoveFolder(InventoryFolderBase folder, UUID parentId);

        /// <summary>
        /// Moves a folder and its subitems into the trash folder
        /// </summary>
        /// <param name="folder">The folder to remove</param>
        /// <param name="trashFolderHint">The UUID of the trash folder if known, or a Zero UUID</param>
        /// <returns>The UUID of the trash folder for caching</returns>
        UUID SendFolderToTrash(InventoryFolderBase folder, UUID trashFolderHint);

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
        /// <returns>The new version of each folder this raised, by folder ID</returns>
        IReadOnlyDictionary<UUID, int> PurgeFolderContents(InventoryFolderBase folder);

        /// <summary>
        /// Purges all subfolders and items from the specified folder and then removes the folder
        /// </summary>
        /// <param name="folder">The folder to purge</param>
        /// <returns>The new version of each folder this raised, by folder ID</returns>
        IReadOnlyDictionary<UUID, int> PurgeFolder(InventoryFolderBase folder);

        /// <summary>
        /// Removes (deletes) a folder that is KNOWN to be empty.
        /// Caller must ensure it is already empty: no items or subfolders.
        /// </summary>
        /// <param name="folder">The folder to purge</param>
        void PurgeEmptyFolder(InventoryFolderBase folder);

        /// <summary>
        /// Purges all subfolders and items from the specified folders and then removes the folders
        /// </summary>
        /// <param name="folder">The folder to purge</param>
        void PurgeFolders(IEnumerable<InventoryFolderBase> folders);

        /// <summary>
        /// Returns an item fetched by the given id
        /// </summary>
        /// <param name="itemId">The item id</param>
        /// <param name="parentFolderHint">An optional hint to the parent folder that contains the item. If unknown pass UUID.Zero</param>
        /// <returns>The item that matches the id, or null if none found</returns>
        InventoryItemBase GetItem(UUID itemId, UUID parentFolderHint);

        /// <summary>
        /// Returns the item with the given id, or null when there is none. Unlike <see cref="GetItem"/>, which answers null
        /// for a database failure too, this throws <see cref="InventoryStorageException"/> on one, so a caller that has to
        /// tell an item that is not there from a read that failed can (a group notice reads back the item it stored).
        /// </summary>
        InventoryItemBase FindItem(UUID itemId);

        /// <summary>
        /// Retrieves the given items by ID
        /// </summary>
        /// <param name="itemIds">A list of item ids to retrieve</param>
        /// <param name="throwOnNotFound">Whether or not to throw an exception if one or more items cant be found</param>
        /// <returns>The items that were found</returns>
        /// <remarks>THIS IS A CONVENIENCE FUNCTION. IT IS NOT GUARANTEED TO BE NETWORK EFFICIENT</remarks>
        List<InventoryItemBase> GetItems(IEnumerable<UUID> itemIds, bool throwOnNotFound);

        /// <summary>
        /// Creates a new item in the given folder
        /// </summary>
        /// <param name="item">The item to create</param>
        /// <returns>The new version of each folder this raised, by folder ID</returns>
        IReadOnlyDictionary<UUID, int> CreateItem(InventoryItemBase item);

        /// <summary>
        /// Writes the whole item as given, over the stored row. Every column is written from the caller's copy, so a change
        /// another writer stored after the caller read its copy is lost: nothing in Halcyon's own code calls it (an
        /// architecture test holds that). Change a stored item with <see cref="ModifyItem"/>.
        /// </summary>
        /// <param name="item">The item to store</param>
        /// <returns>The new version of each folder this raised, by folder ID</returns>
        IReadOnlyDictionary<UUID, int> SaveItem(InventoryItemBase item);

        /// <summary>
        /// Changes a stored item in one locked read, change and write: the only way Halcyon changes an item that exists. The
        /// region and every copy of the inventory service write the same rows; a writer that read the item, did something slow
        /// (stored an asset) and wrote its whole copy back undid whatever another writer stored in between (a viewer's rename
        /// lost to an upload, or the upload lost to the rename). <paramref name="change"/> is given the item as it is stored now,
        /// with every other writer of that item held until this one is stored, changes the copy and returns true to store it or
        /// false to store nothing. Its ID and owner must not change. It may run more than once (a deadlock reruns the whole
        /// write), so it decides and changes the copy and does nothing else: slow work, and anything that must happen once, is
        /// done before. A change of folder is a move: both folders are raised.
        /// </summary>
        /// <returns>The new version of each folder this raised, by folder ID; null when the item does not exist or the change returned false</returns>
        IReadOnlyDictionary<UUID, int> ModifyItem(UUID itemId, Func<InventoryItemBase, bool> change);

        /// <summary>
        /// Moves the given item to the given folder: writes the item's folder and nothing else of it, so a change of its
        /// other properties made since <paramref name="item"/> was read is kept.
        /// </summary>
        /// <param name="item">The item to move</param>
        /// <param name="parentFolder">The parent folder to move the item into</param>
        /// <returns>The new version of each folder this raised, by folder ID</returns>
        IReadOnlyDictionary<UUID, int> MoveItem(InventoryItemBase item, InventoryFolderBase parentFolder);

        /// <summary>
        /// Sends the given item to the trash folder
        /// </summary>
        /// <param name="item">The item to send to the trash</param>
        /// <param name="trashFolderHint">The UUID of the trash folder if known, or a Zero UUID</param>
        UUID SendItemToTrash(InventoryItemBase item, UUID trashFolderHint);

        /// <summary>
        /// Purges a single item from the inventory
        /// </summary>
        /// <param name="item">The item to purge</param>
        /// <returns>The new version of each folder this raised, by folder ID</returns>
        IReadOnlyDictionary<UUID, int> PurgeItem(InventoryItemBase item);

        /// <summary>
        /// Purges multiple items from the inventory
        /// </summary>
        /// <param name="item">The item to purge</param>
        void PurgeItems(IEnumerable<InventoryItemBase> items);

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

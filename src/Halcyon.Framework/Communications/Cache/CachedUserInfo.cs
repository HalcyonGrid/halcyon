/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using log4net;
using LibreMetaverse;
using Halcyon.Data;

namespace Halcyon.Framework.Communications.Cache
{
    internal delegate void AddItemDelegate(InventoryItemBase itemInfo);
    internal delegate void UpdateItemDelegate(InventoryItemBase itemInfo);
    internal delegate void DeleteItemDelegate(UUID itemID);
    internal delegate void QueryItemDelegate(UUID itemID);
    internal delegate void QueryFolderDelegate(UUID folderID);

    internal delegate void CreateFolderDelegate(string folderName, UUID folderID, ushort folderType, UUID parentID);
    internal delegate void MoveFolderDelegate(UUID folderID, UUID parentID);
    internal delegate void PurgeFolderDelegate(UUID folderID);
    internal delegate void UpdateFolderDelegate(string name, UUID folderID, ushort type, UUID parentID);

    internal delegate void SendInventoryDescendentsDelegate(
        IClientAPI client, UUID folderID, bool fetchFolders, bool fetchItems);

    public delegate void OnItemReceivedDelegate(UUID itemID);

    /// <summary>
    /// Stores user profile and inventory data received from backend services for a particular user.
    /// </summary>
    public class CachedUserInfo
    {
        public event OnItemReceivedDelegate OnItemReceived;

        private static readonly ILog m_log
            = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// The comms manager holds references to services (user, grid, inventory, etc.)
        /// </summary>
        private readonly CommunicationsManager m_commsManager;

        public UserProfileData UserProfile { get { return m_userProfile; } }
        private UserProfileData m_userProfile;

        /// <summary>
        /// Have we received the user's inventory from the inventory service?
        /// </summary>
        public bool HasReceivedInventory { get { return true; } }

        /// <summary>
        /// This is a list of all of the inventory items that are of type "CallingCard" in the
        ///   "Calling Card"/Friends/All folder to work around a bug with the viewer creating
        ///   multiple copies of the same calling card
        /// </summary>
        private List<string> _namesOfCallingCardsInCallingCardsFriendsAllFolder = null;
        private object _namesOfCallingCardsInCallingCardsFriendsAllFolderLock = new object();
        private System.Threading.AutoResetEvent _namesOfCallingCardsInCallingCardsFriendsAllFolderWaitLock = null;

        /// <summary>
        /// The ID of the folder found for each type. IDs only: the folder itself (its version, name and contents) is read
        /// from the store each time, because another writer (another region, the inventory service) may have changed it
        /// (ADR inventory/0002 point 8). The ID of a system folder stays right because the folder rules forbid every writer
        /// to move, re-type or remove one. The root is never cached as the stand-in for a type that has no folder, so a
        /// folder of that type created later is found.
        /// </summary>
        private Dictionary<int, UUID> _folderTypeCache = new Dictionary<int, UUID>();

        public UUID SessionID
        {
            get { return m_session_id; }
            set { m_session_id = value; }
        }
        private UUID m_session_id = UUID.Zero;

        /// <summary>
        /// List of friends for this user
        /// </summary>
        private List<FriendListItem> _friends;

        /// <summary>
        /// Stores the permissions that were given to me by friends
        /// </summary>
        private Dictionary<UUID, uint> _permissionsGivenByFriends = new Dictionary<UUID, uint>();


        /// <summary>
        /// Constructor
        /// </summary>
        /// <param name="commsManager"></param>
        /// <param name="userProfile"></param>
        public CachedUserInfo(CommunicationsManager commsManager, UserProfileData userProfile, List<FriendListItem> friendInfos)
        {
            m_commsManager = commsManager;
            m_userProfile = userProfile;
            _friends = friendInfos;
            this.IndexFriendPermissions();
        }

        private void FetchFriends(bool force)
        {
            if (m_userProfile == null) return;    // no current user
            if (force || (_friends == null))
            {
                _friends = m_commsManager.UserService.GetUserFriendList(m_userProfile.ID);
                this.IndexFriendPermissions();
            }
        }

        public bool HasPermissionFromFriend(UUID friendId, uint permissionMask)
        {
            FetchFriends(false);
            lock (_permissionsGivenByFriends)
            {
                uint permsGiven;
                if (_permissionsGivenByFriends.TryGetValue(friendId, out permsGiven))
                {
                    if ((permsGiven & permissionMask) != 0)
                    {
                        return true;    // friend has permission
                    }
                    else
                    {
                        return false;   // friend does not have permission
                    }
                }
                else
                {
                    return false;       // not a friend
                }
            }
        }

        private void IndexFriendPermissions()
        {
            lock (_permissionsGivenByFriends)
            {
                _permissionsGivenByFriends.Clear();

                if (_friends == null)
                    return;

                //index user permissions given by each friend
                foreach (FriendListItem friendItem in _friends)
                {
                    _permissionsGivenByFriends.Add(friendItem.Friend, friendItem.FriendListOwnerPerms);
                }
            }
        }

        public void AdjustPermissionsFromFriend(UUID friendId, uint newPermissions)
        {
            lock (_permissionsGivenByFriends)
            {
                _permissionsGivenByFriends[friendId] = newPermissions;
            }
        }

        public void RemoveFromFriendsCache(UUID friendId)
        {
            lock (_permissionsGivenByFriends)
            {
                if (_permissionsGivenByFriends.ContainsKey(friendId))
                    _permissionsGivenByFriends.Remove(friendId);
            }
        }

        /// <summary>
        /// Check if a calling card already exists in the given folder with the name given
        /// </summary>
        /// <param name="folderId">Folder to check for calling cards in</param>
        /// <param name="name">Name of user whose name may be on one of the calling cards</param>
        /// <returns></returns>
        public bool CheckIfCallingCardAlreadyExistsForUser(UUID folderId, string name)
        {
            //On 2015-12-15, a problem with calling cards occurred such that all calling cards
            // would be duplicated by the viewer when logging in, which caused users to not
            // display themselves and in extreme cases, would block them from doing anything
            // along with generating 65000 calling cards for one user
            //To address this issue, we make sure that the viewer cannot add calling cards
            // that already exist for that user in the "Calling Cards"/Friends/All folder. 
            // We will ignore the requests.
            PopulateCallingCardCache(folderId);
            lock (_namesOfCallingCardsInCallingCardsFriendsAllFolderLock)
            {
                if (_namesOfCallingCardsInCallingCardsFriendsAllFolder != null)
                {
                    return _namesOfCallingCardsInCallingCardsFriendsAllFolder.Contains(name);
                }
                //Something went wrong and we weren't able to populate the calling card cache
                return false;
            }
        }

        /// <summary>
        /// Populates the calling card cache for the user for the given folder
        /// </summary>
        /// <param name="folderId"></param>
        private void PopulateCallingCardCache(UUID folderId)
        {
            bool mustWait = true;
            //Make sure that multiple threads are not trying to populate the cache at the same time
            // as the inventory operations are heavy
            lock (_namesOfCallingCardsInCallingCardsFriendsAllFolderLock)
            {
                if (_namesOfCallingCardsInCallingCardsFriendsAllFolder != null)
                {
                    //The cache exists, we don't need to populate it
                    return;
                }

                if (_namesOfCallingCardsInCallingCardsFriendsAllFolderWaitLock == null)
                {
                    //We were the first one here, we get to create the lock and have the other threads wait
                    // as we don't want all threads that might come in here requesting all of the folder contents multiple times
                    mustWait = false;
                    _namesOfCallingCardsInCallingCardsFriendsAllFolderWaitLock = new System.Threading.AutoResetEvent(false);
                }
            }

            if (mustWait)
            {
                //Wait for another thread to finish populating the cache, but dDo not block indefinitely - wait a max of 10 seconds
                // before proceeding on even though the other thread hasn't finished... this might allow some duplicate calling
                // cards, but if something is going so wrong that after 10 seconds it hasn't gotten the folders, we should just
                // give up and try to move on
                _namesOfCallingCardsInCallingCardsFriendsAllFolderWaitLock.WaitOne(10000);
                return;
            }

            List<string> callingCardItemNames = null;
            try
            {
                InventoryFolderBase potentialCallingCardsFolder = FindTopLevelFolderFor(folderId);
                if (potentialCallingCardsFolder == null || //This can happen if MySQL is used for inventory
                    potentialCallingCardsFolder.Type == (short)InventoryType.CallingCard)
                {
                    InventoryFolderBase newCallingCardFolder = GetFolder(folderId);
                    //We only check in the All folder as the bug with calling card duplication
                    // only occurs in "Calling Cards"/Friends/All - not other folders
                    if (newCallingCardFolder.Name == "All")
                    {
                        callingCardItemNames = new List<string>();
                        foreach (InventoryItemBase itm in newCallingCardFolder.Items)
                        {
                            if (itm.AssetType == (int)AssetType.CallingCard)
                            {
                                //Add the item name to the list - as the user cannot edit this in the viewer
                                // as it is disabled, it is safe to check just based on the name
                                callingCardItemNames.Add(itm.Name);
                            }
                        }

                    }
                }
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[INVENTORY] An exception occurred finding calling cards in folderID {0}: {1}", folderId, e);
            }
            finally
            {
                //Now under the lock, set the list of calling cards and then pulse the wait lock to inform other threads
                // that they can run now too
                lock (_namesOfCallingCardsInCallingCardsFriendsAllFolderLock)
                {
                    _namesOfCallingCardsInCallingCardsFriendsAllFolder = callingCardItemNames;
                    _namesOfCallingCardsInCallingCardsFriendsAllFolderWaitLock.Set();
                    if (callingCardItemNames == null)
                    {
                        //It failed, so clear the wait lock and let someone else try later
                        _namesOfCallingCardsInCallingCardsFriendsAllFolderWaitLock = null;
                    }
                }
            }
        }

        public InventoryFolderBase GetFolderAttributes(UUID folderId)
        {
            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            InventoryFolderBase folderInfo = inventorySelect.GetProvider().GetFolderAttributes(folderId);

            return folderInfo;
        }

        public InventoryFolderBase GetFolderAttributesChecked(UUID folderId)
        {
            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            InventoryFolderBase folderInfo = inventorySelect.GetCheckedProvider().GetFolderAttributes(m_userProfile.ID, folderId);

            return folderInfo;
        }

        /// <summary>
        /// True only when the inventory says the item is not there for this avatar: no row, or a row another avatar owns. A read that failed for any other reason (the store is away, a timeout)
        /// is a no: the caller must not take an item it could not read for one that was deleted (a worn attachment that did not rez at login stays in the stored list, issue #62).
        /// This asks <c>FindItem</c>, not <c>GetItem</c>: the MySQL storage's <c>GetItem</c> logs every failure and answers null, so with the database away it says "not there" for every item.
        /// </summary>
        public bool IsItemMissing(UUID itemId)
        {
            try
            {
                InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
                return inventorySelect.GetCheckedProvider().FindItem(m_userProfile.ID, itemId) == null;
            }
            catch (InventoryObjectMissingException)
            {
                return true;
            }
            catch (InventorySecurityException)
            {
                // an item another avatar owns is not this avatar's to wear; it would otherwise stay in the list and warn at every login
                return true;
            }
            catch (InventoryStorageException)
            {
                return false;
            }
        }

        public InventoryItemBase FindItem(UUID itemId, bool quiet=false)
        {
            try
            {
                InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
                InventoryItemBase itemInfo = inventorySelect.GetCheckedProvider().GetItem(m_userProfile.ID, itemId, UUID.Zero);

                return itemInfo;
            }
            catch (InventoryStorageException e)
            {
                if ((!quiet) || !e.ErrorDetails.Contains("Item was not found")) // don't report "not found" when quiet == true
                    m_log.ErrorFormat("[INVENTORY] Could not find requested item {0}: {1}", itemId, e);
            }

            return null;
        }

        /// <summary>
        /// True when an item of the user's of the given asset type names the asset and <paramref name="accept"/> takes it. There is no storage query by asset id, so this reads folders: those of the
        /// asset's own folder type first (where a viewer saves such an item), the rest only when none of those has it. A storage failure is a no (the caller refuses rather than guesses).
        /// </summary>
        public bool HasItemWithAsset(UUID assetId, int assetType, Func<InventoryItemBase, bool> accept)
        {
            ICheckedInventoryStorage storage;
            try
            {
                storage = ProviderRegistry.Instance.Get<InventoryProviders>().GetCheckedProvider();
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[INVENTORY] Could not look for an item of asset {0} ({1})", assetId, e.GetType().Name);
                return false;
            }
            return HasItemWithAsset(storage, assetId, assetType, accept);
        }

        /// <summary>
        /// The asset ids of the user's items of the given asset type that <paramref name="accept"/> takes, in one read of the inventory (the folders of the asset's own folder type first, then the rest, as
        /// <see cref="HasItemWithAsset(UUID, int, Func{InventoryItemBase, bool})"/> reads them, but all of them: a caller that asks about many ids reads once). A storage failure is an empty set (the caller refuses rather than guesses).
        /// </summary>
        public HashSet<UUID> AssetIdsOfItems(int assetType, Func<InventoryItemBase, bool> accept)
        {
            ICheckedInventoryStorage storage;
            try
            {
                storage = ProviderRegistry.Instance.Get<InventoryProviders>().GetCheckedProvider();
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[INVENTORY] Could not read the items of asset type {0} ({1})", assetType, e.GetType().Name);
                return new HashSet<UUID>();
            }
            return AssetIdsOfItems(storage, assetType, accept);
        }

        /// <summary>The same against a given storage (what a test with its own storage calls).</summary>
        public HashSet<UUID> AssetIdsOfItems(ICheckedInventoryStorage storage, int assetType, Func<InventoryItemBase, bool> accept)
        {
            HashSet<UUID> assets = new HashSet<UUID>();
            try
            {
                List<InventoryFolderBase> folders = storage.GetAllFolders(m_userProfile.ID);
                foreach (bool own in new[] { true, false })
                {
                    List<UUID> ids = new List<UUID>();
                    foreach (InventoryFolderBase folder in folders)
                    {
                        if ((folder.Type == assetType) == own)
                            ids.Add(folder.ID);
                    }
                    if (ids.Count == 0)
                        continue;
                    foreach (InventoryItemBase item in storage.GetItemsInFolders(m_userProfile.ID, ids))
                    {
                        if (item.AssetType == assetType && accept(item))
                            assets.Add(item.AssetID);
                    }
                }
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[INVENTORY] Could not read the items of asset type {0} ({1})", assetType, e.GetType().Name);
                return new HashSet<UUID>();
            }
            return assets;
        }

        /// <summary>The same against a given storage (what a test with its own storage calls).</summary>
        public bool HasItemWithAsset(ICheckedInventoryStorage storage, UUID assetId, int assetType, Func<InventoryItemBase, bool> accept)
        {
            try
            {
                List<InventoryFolderBase> folders = storage.GetAllFolders(m_userProfile.ID);
                foreach (bool own in new[] { true, false })
                {
                    List<UUID> ids = new List<UUID>();
                    foreach (InventoryFolderBase folder in folders)
                    {
                        if ((folder.Type == assetType) == own)
                            ids.Add(folder.ID);
                    }
                    if (ids.Count == 0)
                        continue;
                    foreach (InventoryItemBase item in storage.GetItemsInFolders(m_userProfile.ID, ids))
                    {
                        if (item.AssetType == assetType && item.AssetID == assetId && accept(item))
                            return true;
                    }
                }
            }
            catch (Exception e)
            {
                m_log.WarnFormat("[INVENTORY] Could not look for an item of asset {0} ({1})", assetId, e.GetType().Name);
            }
            return false;
        }

        /// <summary>
        /// Fetch inventory for this user.
        /// </summary>
        /// This has to be executed as a separate step once user information is retreived.  
        /// This will occur synchronously if the inventory service is in the same process as this class, and
        /// asynchronously otherwise.
        public void FetchInventory()
        {
        }

        /// <summary>
        /// Flushes the folder type cache
        /// </summary>
        public void DropInventory()
        {
            lock (_folderTypeCache)
            {
                _folderTypeCache.Clear();
            }
        }

        /// <summary>
        /// Callback invoked when an item is received from an async request to the inventory service.
        ///
        /// We're assuming here that items are always received after all the folders
        /// received.
        /// If folder is null, we will search for it starting from RootFolder (an O(n) operation),
        /// otherwise we'll just put it into folder
        /// </summary>
        /// <param name="folderInfo"></param>
        private void ItemReceive(InventoryItemBase itemInfo, InventoryFolderImpl folder)
        {
            if (OnItemReceived != null)
                OnItemReceived(itemInfo.ID);
        }

        /// <summary>
        /// Create a folder in this agent's inventory.
        /// </summary>
        ///
        /// If the inventory service has not yet delievered the inventory
        /// for this user then the request will be queued.
        /// 
        /// <param name="parentID"></param>
        /// <returns>The folder, or null when the folder rules refused to create it</returns>
        public InventoryFolderBase CreateFolder(string folderName, UUID folderID, short folderType, UUID parentID)
        {
            InventoryFolderBase createdBaseFolder = new InventoryFolderBase();
            createdBaseFolder.Owner = UserProfile.ID;
            createdBaseFolder.ID = folderID;
            createdBaseFolder.Name = folderName;
            createdBaseFolder.ParentID = parentID;
            createdBaseFolder.Type = (short)folderType;
            createdBaseFolder.Version = 1;

            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            try
            {
                inventorySelect.GetCheckedProvider().CreateFolder(UserProfile.ID, createdBaseFolder);
            }
            catch (InventoryStorageException e) when (InventoryStorageException.IsRefusal(e))
            {
                // The folder rules refused it (and logged why: InventoryFolderRules): nothing was created. A failed write is not
                // a refusal and is not caught here: the caller that has a viewer tells it (InventoryWriteGuard).
                return null;
            }

            return createdBaseFolder;
        }

        /// <summary>
        /// Handle a client request to update the inventory folder
        /// </summary>
        ///
        /// If the inventory service has not yet delievered the inventory
        /// for this user then the request will be queued.
        ///
        /// FIXME: We call add new inventory folder because in the data layer, we happen to use an SQL REPLACE
        /// so this will work to rename an existing folder.  Needless to say, to rely on this is very confusing,
        /// and needs to be changed.        
        ///
        /// <param name="folderID"></param>
        /// <param name="type"></param>
        /// <param name="name"></param>
        /// <param name="parentID"></param>
        public bool UpdateFolder(InventoryFolderBase baseFolder)
        {
            // Through the checked storage, so the folder rules apply: a type or parent that is refused is dropped
            // and the name still changes.
            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            try
            {
                inventorySelect.GetCheckedProvider().SaveFolder(m_userProfile.ID, baseFolder);
            }
            catch (InventoryStorageException e) when (InventoryStorageException.IsRefusal(e))
            {
                return false;
            }

            return true;
        }

        /// <summary>
        /// Handle an inventory folder move request from the client.
        ///
        /// If the inventory service has not yet delievered the inventory
        /// for this user then the request will be queued.
        /// </summary>
        ///
        /// <param name="folderID"></param>
        /// <param name="parentID"></param>
        /// <returns>
        /// true if the delete was successful, or if it was queued pending folder receipt
        /// false if the folder to be deleted did not exist.
        /// </returns>
        public bool MoveFolder(UUID folderID, UUID parentID)
        {
            try
            {
                InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
                inventorySelect.GetCheckedProvider().MoveFolder(m_userProfile.ID, folderID, parentID);
                return true;
            }
            catch (InventoryStorageException e) when (InventoryStorageException.IsRefusal(e))
            {
            }

            return false;
        }

        /// <summary>
        /// This method will delete all the items and folders in the given folder.
        /// </summary>
        /// If the inventory service has not yet delievered the inventory
        /// for this user then the request will be queued.
        ///
        /// <param name="folderID"></param>
        public bool PurgeFolderContents(InventoryFolderBase folder)
        {
            try
            {
                InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
                inventorySelect.GetCheckedProvider().PurgeFolderContents(m_userProfile.ID, folder.ID);

                return true;
            }
            catch (InventoryStorageException e) when (InventoryStorageException.IsRefusal(e))
            {
            }

            return false;
        }

        /// <summary>
        /// This method will delete the given folder and all the items and folders in it.
        /// </summary>
        /// If the inventory service has not yet delievered the inventory
        /// for this user then the request will be queued.
        ///
        /// <param name="folderID"></param>
        public bool PurgeFolder(InventoryFolderBase folder)
        {
            try
            {
                InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
                inventorySelect.GetCheckedProvider().PurgeFolder(m_userProfile.ID, folder.ID);

                return true;
            }
            catch (InventoryStorageException e) when (InventoryStorageException.IsRefusal(e))
            {
            }

            return false;
        }

        /// <summary>
        /// Add an item to the user's inventory.
        /// </summary>
        /// If the item has no folder set (i.e. it is UUID.Zero), then it is placed in the most appropriate folder
        /// for that type.
        /// <param name="itemInfo"></param>
        public void AddItem(InventoryItemBase item)
        {
            if (item.Folder == UUID.Zero)
            {
                InventoryFolderBase f = FindFolderForType(item.AssetType);
                if (f != null)
                {
                    item.Folder = f.ID;
                }
                else
                {
                    InventoryFolderBase folder = FindFolderForType((int)FolderType.Root);
                    item.Folder = folder.ID;
                }
            }

            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            selector.GetCheckedProvider().CreateItem(m_userProfile.ID, item);

            

            ItemReceive(item, null);
        }

        public InventoryItemBase ResolveLink(InventoryItemBase baseItem)
        {
            // Resolve Links if needed
            const int LINK_RECURSION_LIMIT = 32;
            int counter = 0;

            while ((baseItem != null) && (baseItem.AssetType == (int)AssetType.Link) && (++counter < LINK_RECURSION_LIMIT))
            {
                baseItem = this.FindItem(baseItem.AssetID);
            }

            if (baseItem == null)
            {
                //broken link cannot be followed
                return null;
            }

            if (baseItem.AssetType == (int)AssetType.Link)
            {
                //recursion limit was hit
                return null;
            }

            return baseItem;
        }

        /// <summary>
        /// Update an item in the user's inventory
        /// </summary>
        /// <param name="userID"></param>
        /// <param name="itemInfo"></param>
        public void UpdateItem(InventoryItemBase item)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            selector.GetProvider().SaveItem(item);
        }

        /// <summary>
        /// Delete an item from the user's inventory
        ///
        /// If the inventory service has not yet delievered the inventory
        /// for this user then the request will be queued.
        /// </summary>
        /// <param name="item"></param>
        /// <returns>
        /// true on a successful delete or a if the request is queued.
        /// Returns false on an immediate failure
        /// </returns>
        public bool DeleteItem(InventoryItemBase item)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            IInventoryStorage provider = selector.GetProvider();
            provider.PurgeItem(item);

            return true;
        }

        /// <summary>
        /// Send details of the inventory items and/or folders in a given folder to the client.
        /// </summary>
        /// <param name="client"></param>
        /// <param name="folderID"></param>
        /// <param name="fetchFolders"></param>
        /// <param name="fetchItems"></param>
        /// <returns>true if the request was queued or successfully processed, false otherwise</returns>
        public bool SendInventoryDecendents(IClientAPI client, UUID folderID, bool fetchFolders, bool fetchItems)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            InventoryFolderBase folder = selector.GetCheckedProvider().GetFolder(client.AgentId, folderID);

            List<InventoryFolderBase> subFolders = new List<InventoryFolderBase>();
            List<InventoryItemBase> items = new List<InventoryItemBase>();

            //sort into items and folders
            foreach (InventorySubFolderBase subFolder in folder.SubFolders)
            {
                subFolders.Add(new InventoryFolderBase { 
                    ID = subFolder.ID, ParentID = folderID, Name = subFolder.Name, Owner = subFolder.Owner, Type = subFolder.Type });
            }

            items.AddRange(folder.Items);

            client.SendInventoryFolderDetails(client.AgentId, folder, items, subFolders, fetchFolders, fetchItems);

            return true;
        }

        /// <summary>
        /// Find an appropriate folder for the given asset type
        /// </summary>
        /// <param name="type"></param>
        /// <returns>null if no appropriate folder exists</returns>
        public InventoryFolderBase FindFolderForType(int type)
        {
            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            IInventoryStorage provider = inventorySelect.GetProvider();

            UUID cachedId;
            bool cached;
            lock (_folderTypeCache)
            {
                cached = _folderTypeCache.TryGetValue(type, out cachedId);
            }

            InventoryFolderBase bestFolderForType = null;
            if (cached)
            {
                try
                {
                    bestFolderForType = provider.GetFolderAttributes(cachedId);
                }
                catch
                { }

                if (bestFolderForType != null && bestFolderForType.Owner == m_userProfile.ID)
                    return bestFolderForType;

                // Gone (or never this user's): forget it and look again.
                bestFolderForType = null;
                lock (_folderTypeCache)
                {
                    _folderTypeCache.Remove(type);
                }
            }

            try
            {
                bestFolderForType = provider.FindFolderForType(m_userProfile.ID, (AssetType)type);
            }
            catch
            { }

            if (bestFolderForType != null)
            {
                lock (_folderTypeCache)
                {
                    _folderTypeCache[type] = bestFolderForType.ID;
                }
                return bestFolderForType;
            }

            //next best folder will be the user root folder, it has to exist. Not cached for this type: a folder of the
            //type may be created later, by this region or another writer.
            try
            {
                bestFolderForType = provider.FindFolderForType(m_userProfile.ID, (AssetType)FolderType.Root);
            }
            catch
            { }

            if (bestFolderForType == null)
            {
                throw new InventoryStorageException(
                    String.Format("Can not retrieve a destination folder for types, user {0} has no root folder", m_userProfile.ID));
            }

            return bestFolderForType;
        }

        // Searches the parentage tree for an ancestor folder with a matching type (e.g. Trash)
        public InventoryFolderBase FindTopLevelFolderFor(UUID folderID)
        {
            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            IInventoryStorage provider = inventorySelect.GetProvider();
            InventoryFolderBase folder;
            try
            {
                folder = provider.FindTopLevelFolderFor(m_userProfile.ID, folderID);
            }
            catch
            {
                folder = null;
            }

            return folder;

        }

        // Load additional items that other regions have put into the database
        // The item will be added tot he local cache. Returns true if the item
        // was found and can be sent to the client
        //
        public bool QueryItem(UUID itemId)
        {
            try
            {
                InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
                InventoryItemBase itemInfo = inventorySelect.GetCheckedProvider().GetItem(m_userProfile.ID, itemId, UUID.Zero);
                if (itemInfo != null)
                {
                    ItemReceive(itemInfo, null);
                    return true;
                }
            }
            catch (InventoryStorageException)
            {
            }

            return false;
        }

        public bool QueryFolder(InventoryFolderBase folder)
        {
            return true; 
        }

        public void MoveItemToTrash(InventoryItemBase item, InventoryFolderBase trashFolder)
        {
            InventoryProviders inventorySelect = ProviderRegistry.Instance.Get<InventoryProviders>();
            inventorySelect.GetProvider().SendItemToTrash(item, trashFolder.ID);
        }

        public void CheckedDeleteItem(UUID userId, UUID inventoryID)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            ICheckedInventoryStorage provider = selector.GetCheckedProvider();
            provider.PurgeItem(userId, inventoryID);
        }

        public InventoryFolderBase GetFolder(UUID folderId)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            ICheckedInventoryStorage provider = selector.GetCheckedProvider();

            return provider.GetFolder(m_userProfile.ID, folderId);
        }

        public void MoveItem(UUID itemId, UUID folderID)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            ICheckedInventoryStorage provider = selector.GetCheckedProvider();
            provider.MoveItem(m_userProfile.ID, itemId, folderID);
        }

        public void ModifyAndMoveItem(InventoryItemBase item, UUID folderID)
        {
            InventoryProviders selector = ProviderRegistry.Instance.Get<InventoryProviders>();
            ICheckedInventoryStorage provider = selector.GetCheckedProvider();
            provider.ModifyAndMoveItem(m_userProfile.ID, item, folderID);
        }
    }

    /// <summary>
    /// Should be implemented by callers which require a callback when the user's inventory is received
    /// </summary>
    public interface IInventoryRequest
    {
        /// <summary>
        /// This is the method executed once we have received the user's inventory by which the request can be fulfilled.
        /// </summary>
        void Execute();
    }

    /// <summary>
    /// Generic inventory request
    /// </summary>
    class InventoryRequest : IInventoryRequest
    {
        private Delegate m_delegate;
        private Object[] m_args;

        internal InventoryRequest(Delegate delegat, Object[] args)
        {
            m_delegate = delegat;
            m_args = args;
        }

        public void Execute()
        {
            if (m_delegate != null)
                m_delegate.DynamicInvoke(m_args);
        }
    }
}

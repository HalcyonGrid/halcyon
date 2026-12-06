using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data;
using Halcyon.Framework;
using LibreMetaverse;

namespace Halcyon.Testing
{
    /// <summary>
    /// An inventory storage for tests that only need to read items by id: <see cref="Add"/> puts an item in, <c>GetItem</c>, <c>FindItem</c> and <c>GetItems</c> read it, and every other
    /// member throws. <see cref="FailReads"/> makes a read fail as the MySQL storage's reads do (a database that is down): <c>GetItem</c> logs and answers null, so a failed read looks like an item that is not there,
    /// and <c>FindItem</c> throws <see cref="InventoryStorageException"/>; an item that is not there is null from both. Register it with <see cref="InventoryProvidersSwap"/>.
    /// </summary>
    public sealed class ItemsOnlyInventoryStorage : IInventoryStorage
    {
        private readonly Dictionary<UUID, InventoryItemBase> m_items = new Dictionary<UUID, InventoryItemBase>();

        /// <summary>When true, a read fails: <c>GetItem</c> answers null (as <c>MysqlStorageImpl.getInventoryItem</c> does after logging), <c>FindItem</c> and <c>GetItems</c> throw <see cref="InventoryStorageException"/>.</summary>
        public bool FailReads { get; set; }

        /// <summary>Called with the item id at the start of every read; a test uses it to do something while a login's rez is between two items (a save timer firing, a client going away).</summary>
        public Action<UUID> OnRead { get; set; }

        /// <summary>The number of item reads made.</summary>
        public int Reads { get; private set; }

        public InventoryItemBase Add(UUID owner, UUID id, AssetType assetType = AssetType.Object, InventoryType invType = InventoryType.Object)
        {
            InventoryItemBase item = new InventoryItemBase { ID = id, Owner = owner, AssetType = (int)assetType, InvType = (int)invType, Name = "A worn thing", AssetID = UUID.Random() };
            m_items[id] = item;
            return item;
        }

        public InventoryItemBase GetItem(UUID itemId, UUID parentFolderHint)
        {
            // as the MySQL storage: every exception is caught and logged, and the answer is null
            try
            {
                return Read(itemId);
            }
            catch (InventoryStorageException)
            {
                return null;
            }
        }
        public InventoryItemBase FindItem(UUID itemId) { return Read(itemId); }
        public List<InventoryItemBase> GetItems(IEnumerable<UUID> itemIds, bool throwOnNotFound) { return itemIds.Select(Read).Where(i => i != null).ToList(); }

        private InventoryItemBase Read(UUID id)
        {
            Reads++;
            OnRead?.Invoke(id);
            if (FailReads)
                throw new InventoryStorageException("The database is down");
            m_items.TryGetValue(id, out InventoryItemBase item);
            return item;
        }

        public List<InventoryFolderBase> GetInventorySkeleton(UUID userId) { throw new NotSupportedException(); }
        public List<InventoryFolderBase> GetTopLevelFolders(UUID userId) { throw new NotSupportedException(); }
        public List<InventoryFolderBase> GetAllFolders(UUID userId) { throw new NotSupportedException(); }
        public List<InventoryItemBase> GetItemsInFolders(IEnumerable<UUID> folderIds) { throw new NotSupportedException(); }
        public List<InventoryItemBase> GetOrphanItems(UUID userId) { throw new NotSupportedException(); }
        public InventoryFolderBase GetFolder(UUID folderId) { throw new NotSupportedException(); }
        public InventoryFolderBase GetFolderAttributes(UUID folderId) { throw new NotSupportedException(); }
        public InventoryFolderBase FindFolderForType(UUID owner, AssetType type) { throw new NotSupportedException(); }
        public InventoryFolderBase FindTopLevelFolderFor(UUID owner, UUID folderID) { throw new NotSupportedException(); }
        public List<InventoryItemBase> GetActiveGestureItems(UUID userId) { throw new NotSupportedException(); }
        public void SetFolderParent(UUID folderId, UUID parentId) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> CreateFolder(InventoryFolderBase folder) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> SaveFolder(InventoryFolderBase folder) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> ModifyFolder(UUID folderId, Func<InventoryFolderBase, bool> change) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> MoveFolder(InventoryFolderBase folder, UUID parentId) { throw new NotSupportedException(); }
        public UUID SendFolderToTrash(InventoryFolderBase folder, UUID trashFolderHint) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> PurgeFolderContents(InventoryFolderBase folder) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> PurgeFolder(InventoryFolderBase folder) { throw new NotSupportedException(); }
        public void PurgeEmptyFolder(InventoryFolderBase folder) { throw new NotSupportedException(); }
        public void PurgeFolders(IEnumerable<InventoryFolderBase> folders) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> CreateItem(InventoryItemBase item) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> SaveItem(InventoryItemBase item) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> ModifyItem(UUID itemId, Func<InventoryItemBase, bool> change) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> MoveItem(InventoryItemBase item, InventoryFolderBase parentFolder) { throw new NotSupportedException(); }
        public UUID SendItemToTrash(InventoryItemBase item, UUID trashFolderHint) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> PurgeItem(InventoryItemBase item) { throw new NotSupportedException(); }
        public void PurgeItems(IEnumerable<InventoryItemBase> items) { throw new NotSupportedException(); }
        public void ActivateGestures(UUID userId, IEnumerable<UUID> itemIds) { throw new NotSupportedException(); }
        public void DeactivateGestures(UUID userId, IEnumerable<UUID> itemIds) { throw new NotSupportedException(); }
    }
}

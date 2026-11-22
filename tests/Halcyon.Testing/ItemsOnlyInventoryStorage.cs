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
    /// member throws. <see cref="FailReads"/> makes a read throw the storage's own exception (a database that is down). Register it with <see cref="InventoryProvidersSwap"/>.
    /// </summary>
    public sealed class ItemsOnlyInventoryStorage : IInventoryStorage
    {
        private readonly Dictionary<UUID, InventoryItemBase> m_items = new Dictionary<UUID, InventoryItemBase>();

        /// <summary>When true, a read throws <see cref="InventoryStorageException"/>.</summary>
        public bool FailReads { get; set; }

        /// <summary>The number of item reads made.</summary>
        public int Reads { get; private set; }

        public InventoryItemBase Add(UUID owner, UUID id, AssetType assetType = AssetType.Object, InventoryType invType = InventoryType.Object)
        {
            InventoryItemBase item = new InventoryItemBase { ID = id, Owner = owner, AssetType = (int)assetType, InvType = (int)invType, Name = "A worn thing", AssetID = UUID.Random() };
            m_items[id] = item;
            return item;
        }

        public InventoryItemBase GetItem(UUID itemId, UUID parentFolderHint) { return Read(itemId); }
        public InventoryItemBase FindItem(UUID itemId)
        {
            // as the MySQL storage: an item that is not there is an exception, a null is only GetItem's answer
            return Read(itemId) ?? throw new InventoryObjectMissingException("Item was not found");
        }
        public List<InventoryItemBase> GetItems(IEnumerable<UUID> itemIds, bool throwOnNotFound) { return itemIds.Select(Read).Where(i => i != null).ToList(); }

        private InventoryItemBase Read(UUID id)
        {
            Reads++;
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
        public IReadOnlyDictionary<UUID, int> MoveFolder(InventoryFolderBase folder, UUID parentId) { throw new NotSupportedException(); }
        public UUID SendFolderToTrash(InventoryFolderBase folder, UUID trashFolderHint) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> PurgeFolderContents(InventoryFolderBase folder) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> PurgeFolder(InventoryFolderBase folder) { throw new NotSupportedException(); }
        public void PurgeEmptyFolder(InventoryFolderBase folder) { throw new NotSupportedException(); }
        public void PurgeFolders(IEnumerable<InventoryFolderBase> folders) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> CreateItem(InventoryItemBase item) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> SaveItem(InventoryItemBase item) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> MoveItem(InventoryItemBase item, InventoryFolderBase parentFolder) { throw new NotSupportedException(); }
        public UUID SendItemToTrash(InventoryItemBase item, UUID trashFolderHint) { throw new NotSupportedException(); }
        public IReadOnlyDictionary<UUID, int> PurgeItem(InventoryItemBase item) { throw new NotSupportedException(); }
        public void PurgeItems(IEnumerable<InventoryItemBase> items) { throw new NotSupportedException(); }
        public void ActivateGestures(UUID userId, IEnumerable<UUID> itemIds) { throw new NotSupportedException(); }
        public void DeactivateGestures(UUID userId, IEnumerable<UUID> itemIds) { throw new NotSupportedException(); }
    }
}

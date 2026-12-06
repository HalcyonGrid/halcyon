using System;
using System.Collections.Generic;
using System.Reflection;
using LibreMetaverse;
using Halcyon.Data;
using Halcyon.Framework;

namespace Halcyon.Testing
{
    /// <summary>
    /// A decorator for tests (handoff brief 36): reads, and the writes it is not told to fail, pass through to the wrapped
    /// storage; while <see cref="FailWrites"/> is true, or for a write <see cref="FailOnly"/> names, the write throws the
    /// <see cref="InventoryWriteFailedException"/> the real storage throws when its transaction does not commit
    /// (<see cref="FailureMessage"/>) and changes nothing. A test double with one purpose: the real storage is exercised
    /// with triggers in the integration tests of <c>MysqlStorageImpl.Write</c>.
    /// </summary>
    public sealed class FailingWritesInventoryStorage : IInventoryStorage
    {
        /// <summary>The fixed text of the exception a failed write throws.</summary>
        public const string FailureMessage = InventoryWriteFailedException.FixedMessage;

        private readonly IInventoryStorage m_inner;
        private int m_failed;

        public FailingWritesInventoryStorage(IInventoryStorage inner)
        {
            m_inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        /// <summary>When true, every write fails.</summary>
        public bool FailWrites { get; set; }

        /// <summary>
        /// When set, only the writes it answers true for fail (it is given the storage method's name, such as
        /// <c>PurgeItem</c>), whatever <see cref="FailWrites"/> says. For a test that needs the first call of a sequence to
        /// work and the second to fail.
        /// </summary>
        public Func<string, bool> FailOnly { get; set; }

        /// <summary>How many writes were refused.</summary>
        public int FailedWrites => System.Threading.Volatile.Read(ref m_failed);

        /// <summary>
        /// When true, a failing write is made and then reported as failed: a transaction whose commit was lost on the way back
        /// (the connection dropped after the server committed). The limit "a throw may still have committed" (review of brief 36,
        /// A6): the tests that use it pin which way each caller goes, and none may lose a no-copy item.
        /// </summary>
        public bool CommitThenThrow { get; set; }

        private void Gate(string write)
        {
            bool fail = FailOnly != null ? FailOnly(write) : FailWrites;
            if (!fail)
                return;
            System.Threading.Interlocked.Increment(ref m_failed);
            throw new InventoryWriteFailedException();
        }

        /// <summary>Runs a write, the way the storage's callers see it: failing writes throw, before or (CommitThenThrow) after the change. The predicate is asked once.</summary>
        private T Write<T>(string write, Func<T> inner)
        {
            bool fail = FailOnly != null ? FailOnly(write) : FailWrites;
            if (!fail)
                return inner();
            if (CommitThenThrow)
                inner();
            System.Threading.Interlocked.Increment(ref m_failed);
            throw new InventoryWriteFailedException();
        }

        public List<InventoryFolderBase> GetInventorySkeleton(UUID userId) { return m_inner.GetInventorySkeleton(userId); }
        public List<InventoryFolderBase> GetTopLevelFolders(UUID userId) { return m_inner.GetTopLevelFolders(userId); }
        public List<InventoryFolderBase> GetAllFolders(UUID userId) { return m_inner.GetAllFolders(userId); }
        public List<InventoryItemBase> GetItemsInFolders(IEnumerable<UUID> folderIds) { return m_inner.GetItemsInFolders(folderIds); }
        public List<InventoryItemBase> GetOrphanItems(UUID userId) { return m_inner.GetOrphanItems(userId); }
        public InventoryFolderBase GetFolder(UUID folderId) { return m_inner.GetFolder(folderId); }
        public InventoryFolderBase GetFolderAttributes(UUID folderId) { return m_inner.GetFolderAttributes(folderId); }
        public InventoryFolderBase FindFolderForType(UUID owner, AssetType type) { return m_inner.FindFolderForType(owner, type); }
        public InventoryFolderBase FindTopLevelFolderFor(UUID owner, UUID folderID) { return m_inner.FindTopLevelFolderFor(owner, folderID); }
        public InventoryItemBase GetItem(UUID itemId, UUID parentFolderHint) { return m_inner.GetItem(itemId, parentFolderHint); }
        public InventoryItemBase FindItem(UUID itemId) { return m_inner.FindItem(itemId); }
        public List<InventoryItemBase> GetItems(IEnumerable<UUID> itemIds, bool throwOnNotFound) { return m_inner.GetItems(itemIds, throwOnNotFound); }
        public List<InventoryItemBase> GetActiveGestureItems(UUID userId) { return m_inner.GetActiveGestureItems(userId); }

        public void SetFolderParent(UUID folderId, UUID parentId) { Gate(nameof(SetFolderParent)); m_inner.SetFolderParent(folderId, parentId); }
        public IReadOnlyDictionary<UUID, int> CreateFolder(InventoryFolderBase folder) { return Write(nameof(CreateFolder), () => m_inner.CreateFolder(folder)); }
        public IReadOnlyDictionary<UUID, int> SaveFolder(InventoryFolderBase folder) { return Write(nameof(SaveFolder), () => m_inner.SaveFolder(folder)); }
        public IReadOnlyDictionary<UUID, int> ModifyFolder(UUID folderId, Func<InventoryFolderBase, bool> change) { return Write(nameof(ModifyFolder), () => m_inner.ModifyFolder(folderId, change)); }
        public IReadOnlyDictionary<UUID, int> MoveFolder(InventoryFolderBase folder, UUID parentId) { return Write(nameof(MoveFolder), () => m_inner.MoveFolder(folder, parentId)); }
        public UUID SendFolderToTrash(InventoryFolderBase folder, UUID trashFolderHint) { Gate(nameof(SendFolderToTrash)); return m_inner.SendFolderToTrash(folder, trashFolderHint); }
        public IReadOnlyDictionary<UUID, int> PurgeFolderContents(InventoryFolderBase folder) { return Write(nameof(PurgeFolderContents), () => m_inner.PurgeFolderContents(folder)); }
        public IReadOnlyDictionary<UUID, int> PurgeFolder(InventoryFolderBase folder) { return Write(nameof(PurgeFolder), () => m_inner.PurgeFolder(folder)); }
        public void PurgeEmptyFolder(InventoryFolderBase folder) { Gate(nameof(PurgeEmptyFolder)); m_inner.PurgeEmptyFolder(folder); }
        public void PurgeFolders(IEnumerable<InventoryFolderBase> folders) { Gate(nameof(PurgeFolders)); m_inner.PurgeFolders(folders); }
        public IReadOnlyDictionary<UUID, int> CreateItem(InventoryItemBase item) { return Write(nameof(CreateItem), () => m_inner.CreateItem(item)); }
        public IReadOnlyDictionary<UUID, int> SaveItem(InventoryItemBase item) { return Write(nameof(SaveItem), () => m_inner.SaveItem(item)); }
        public IReadOnlyDictionary<UUID, int> ModifyItem(UUID itemId, Func<InventoryItemBase, bool> change) { return Write(nameof(ModifyItem), () => m_inner.ModifyItem(itemId, change)); }
        public IReadOnlyDictionary<UUID, int> MoveItem(InventoryItemBase item, InventoryFolderBase parentFolder) { return Write(nameof(MoveItem), () => m_inner.MoveItem(item, parentFolder)); }
        public UUID SendItemToTrash(InventoryItemBase item, UUID trashFolderHint) { Gate(nameof(SendItemToTrash)); return m_inner.SendItemToTrash(item, trashFolderHint); }
        public IReadOnlyDictionary<UUID, int> PurgeItem(InventoryItemBase item) { return Write(nameof(PurgeItem), () => m_inner.PurgeItem(item)); }
        public void PurgeItems(IEnumerable<InventoryItemBase> items) { Gate(nameof(PurgeItems)); m_inner.PurgeItems(items); }
        public void ActivateGestures(UUID userId, IEnumerable<UUID> itemIds) { Gate(nameof(ActivateGestures)); m_inner.ActivateGestures(userId, itemIds); }
        public void DeactivateGestures(UUID userId, IEnumerable<UUID> itemIds) { Gate(nameof(DeactivateGestures)); m_inner.DeactivateGestures(userId, itemIds); }
    }

    /// <summary>
    /// Puts an <see cref="InventoryProviders"/> in the process's <see cref="ProviderRegistry"/> in place of the one there
    /// (the registry keeps the first one registered and ignores the rest) and puts the old one back on dispose. For a test
    /// that wraps the storage in <see cref="FailingWritesInventoryStorage"/>. Fixtures run one at a time.
    /// </summary>
    public sealed class InventoryProvidersSwap : IDisposable
    {
        private readonly Dictionary<Type, object> m_modules;
        private readonly object m_previous;
        private readonly bool m_hadPrevious;

        public InventoryProvidersSwap(InventoryProviders replacement)
        {
            FieldInfo core = typeof(ProviderRegistry).GetField("_workerCore", BindingFlags.Instance | BindingFlags.NonPublic);
            object registryCore = core.GetValue(ProviderRegistry.Instance);
            FieldInfo modules = typeof(RegistryCore).GetField("m_moduleInterfaces", BindingFlags.Instance | BindingFlags.NonPublic);
            m_modules = (Dictionary<Type, object>)modules.GetValue(registryCore);
            lock (m_modules)
            {
                m_hadPrevious = m_modules.TryGetValue(typeof(InventoryProviders), out m_previous);
                m_modules[typeof(InventoryProviders)] = replacement;
            }
        }

        public void Dispose()
        {
            lock (m_modules)
            {
                if (m_hadPrevious)
                    m_modules[typeof(InventoryProviders)] = m_previous;
                else
                    m_modules.Remove(typeof(InventoryProviders));
            }
        }
    }
}

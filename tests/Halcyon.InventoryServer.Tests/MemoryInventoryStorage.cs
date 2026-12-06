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

using System;
using System.Collections.Generic;
using System.Linq;
using LibreMetaverse;
using Halcyon.Data;
using Halcyon.Framework;

namespace Halcyon.InventoryServer.Tests
{
    /// <summary>
    /// A test double for the MySQL inventory store, in memory, with the same version rules (ADR inventory/0002 point 8): every
    /// write raises each folder it changes by one and returns the new versions; a create of an existing folder, like the
    /// store's INSERT, fails and returns nothing. <see cref="FailWrites"/> makes every write fail the way the store does when its
    /// transaction does not commit: it throws the plain <see cref="InventoryStorageException"/> with the fixed text (handoff brief
    /// 36). Not a second implementation of anything in the product: it stands in for MySQL only.
    /// </summary>
    public sealed class MemoryInventoryStorage : IInventoryStorage
    {
        private readonly object m_lock = new object();
        private readonly Dictionary<UUID, InventoryFolderBase> m_folders = new Dictionary<UUID, InventoryFolderBase>();
        private readonly Dictionary<UUID, InventoryItemBase> m_items = new Dictionary<UUID, InventoryItemBase>();

        /// <summary>
        /// When true, every write changes nothing and throws <see cref="InventoryStorageException"/> with the text the store uses
        /// ("The inventory store did not complete the change."), as the store does when MySQL fails.
        /// </summary>
        public bool FailWrites { get; set; }

        private int m_failAfter = -1;

        /// <summary>
        /// Lets this many writes work and then fails every one, for a request that makes several store calls and loses a later one.
        /// </summary>
        public void FailWritesAfter(int successfulWrites)
        {
            m_failAfter = successfulWrites;
        }

        private void ThrowIfWritesFail()
        {
            if (FailWrites || m_failAfter == 0)
                throw new InventoryWriteFailedException();
            if (m_failAfter > 0)
                m_failAfter--;
        }

        /// <summary>When true, every read that may throw throws, as a store that cannot be reached.</summary>
        public bool FailReads { get; set; }

        private static readonly IReadOnlyDictionary<UUID, int> None = new Dictionary<UUID, int>();

        private static InventoryFolderBase Copy(InventoryFolderBase f)
        {
            return new InventoryFolderBase(f.ID, f.Name, f.Owner, f.Type, f.ParentID, f.Version);
        }

        private static InventoryItemBase Copy(InventoryItemBase i)
        {
            return (InventoryItemBase)i.Clone();
        }

        private void Bump(UUID folderId, Dictionary<UUID, int> versions)
        {
            InventoryFolderBase folder;
            if (folderId != UUID.Zero && m_folders.TryGetValue(folderId, out folder))
            {
                folder.Version++;
                versions[folderId] = folder.Version;
            }
        }

        /// <summary>When set, the reads that may throw throw this (a read failure that is a plain InventoryStorageException, such as "no root").</summary>
        public Exception ReadFailure { get; set; }

        private void ThrowIfReadsFail()
        {
            if (ReadFailure != null)
                throw ReadFailure;
            if (FailReads)
                throw new InvalidOperationException("The store cannot be reached (test).");
        }

        /// <summary>Puts a folder in without rules or versions: test set-up.</summary>
        public void Seed(InventoryFolderBase folder)
        {
            lock (m_lock)
                m_folders[folder.ID] = Copy(folder);
        }

        /// <summary>Puts an item in without rules or versions: test set-up.</summary>
        public void Seed(InventoryItemBase item)
        {
            lock (m_lock)
                m_items[item.ID] = Copy(item);
        }

        public int VersionOf(UUID folderId)
        {
            lock (m_lock)
                return m_folders[folderId].Version;
        }

        public bool HasFolder(UUID id) { lock (m_lock) return m_folders.ContainsKey(id); }
        public bool HasItem(UUID id) { lock (m_lock) return m_items.ContainsKey(id); }
        public InventoryItemBase Item(UUID id) { lock (m_lock) return m_items.TryGetValue(id, out var i) ? Copy(i) : null; }
        public InventoryFolderBase Folder(UUID id) { lock (m_lock) return m_folders.TryGetValue(id, out var f) ? Copy(f) : null; }
        public List<InventoryItemBase> ItemsIn(UUID folderId) { lock (m_lock) return m_items.Values.Where(i => i.Folder == folderId).Select(Copy).ToList(); }
        public List<InventoryFolderBase> FoldersIn(UUID folderId) { lock (m_lock) return m_folders.Values.Where(f => f.ParentID == folderId).Select(Copy).ToList(); }

        public List<InventoryFolderBase> GetInventorySkeleton(UUID userId)
        {
            lock (m_lock)
                return m_folders.Values.Where(f => f.Owner == userId).Select(Copy).ToList();
        }

        public List<InventoryFolderBase> GetTopLevelFolders(UUID userId)
        {
            lock (m_lock)
            {
                List<InventoryFolderBase> roots = m_folders.Values.Where(f => f.Owner == userId && f.ParentID == UUID.Zero).ToList();
                HashSet<UUID> rootIds = new HashSet<UUID>(roots.Select(r => r.ID));
                return roots.Concat(m_folders.Values.Where(f => f.Owner == userId && rootIds.Contains(f.ParentID))).Select(Copy).ToList();
            }
        }

        public List<InventoryFolderBase> GetAllFolders(UUID userId)
        {
            ThrowIfReadsFail();
            lock (m_lock)
                return m_folders.Values.Where(f => f.Owner == userId).Select(Copy).ToList();
        }

        public List<InventoryItemBase> GetItemsInFolders(IEnumerable<UUID> folderIds)
        {
            ThrowIfReadsFail();
            HashSet<UUID> wanted = new HashSet<UUID>(folderIds);
            lock (m_lock)
                return m_items.Values.Where(i => wanted.Contains(i.Folder)).Select(Copy).ToList();
        }

        public List<InventoryItemBase> GetOrphanItems(UUID userId)
        {
            ThrowIfReadsFail();
            lock (m_lock)
                return m_items.Values.Where(i => i.Owner == userId && !m_folders.ContainsKey(i.Folder)).Select(Copy).ToList();
        }

        public void SetFolderParent(UUID folderId, UUID parentId)
        {
            lock (m_lock)
                m_folders[folderId].ParentID = parentId;
        }

        public InventoryFolderBase GetFolder(UUID folderId)
        {
            lock (m_lock)
            {
                InventoryFolderBase stored;
                if (!m_folders.TryGetValue(folderId, out stored))
                    throw new InventoryObjectMissingException("Unable to find folder " + folderId);

                InventoryFolderBase folder = Copy(stored);
                folder.Items.AddRange(m_items.Values.Where(i => i.Folder == folderId).Select(Copy));
                foreach (InventoryFolderBase sub in m_folders.Values.Where(f => f.ParentID == folderId))
                    folder.SubFolders.Add(new InventorySubFolderBase { ID = sub.ID, Name = sub.Name, Owner = sub.Owner, Type = sub.Type });
                return folder;
            }
        }

        public InventoryFolderBase GetFolderAttributes(UUID folderId)
        {
            lock (m_lock)
                return m_folders.TryGetValue(folderId, out var f) ? Copy(f) : null;
        }

        public IReadOnlyDictionary<UUID, int> CreateFolder(InventoryFolderBase folder)
        {
            lock (m_lock)
            {
                ThrowIfWritesFail();
                if (folder.ID == UUID.Zero || m_folders.ContainsKey(folder.ID))
                    return None;
                m_folders[folder.ID] = Copy(folder);
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(folder.ParentID, versions);
                return versions;
            }
        }

        public IReadOnlyDictionary<UUID, int> ModifyFolder(UUID folderId, Func<InventoryFolderBase, bool> change)
        {
            RunAnotherWriterFirst();
            lock (m_lock)
            {
                InventoryFolderBase stored;
                ThrowIfWritesFail();
                if (!m_folders.TryGetValue(folderId, out stored))
                    return null;
                InventoryFolderBase copy = Copy(stored);
                if (!change(copy))
                    return null;
                UUID oldParent = stored.ParentID;
                stored.Name = copy.Name;
                stored.Type = copy.Type;
                stored.ParentID = copy.ParentID;
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(folderId, versions);
                if (oldParent != copy.ParentID)
                {
                    Bump(oldParent, versions);
                    Bump(copy.ParentID, versions);
                }
                return versions;
            }
        }

        public IReadOnlyDictionary<UUID, int> SaveFolder(InventoryFolderBase folder)
        {
            lock (m_lock)
            {
                InventoryFolderBase stored;
                ThrowIfWritesFail();
                if (!m_folders.TryGetValue(folder.ID, out stored))
                    return None;
                UUID oldParent = stored.ParentID;
                stored.Name = folder.Name;
                stored.Type = folder.Type;
                stored.ParentID = folder.ParentID;
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(folder.ID, versions);
                if (oldParent != folder.ParentID)
                {
                    Bump(oldParent, versions);
                    Bump(folder.ParentID, versions);
                }
                folder.Version = stored.Version;
                return versions;
            }
        }

        public IReadOnlyDictionary<UUID, int> MoveFolder(InventoryFolderBase folder, UUID parentId)
        {
            lock (m_lock)
            {
                InventoryFolderBase stored;
                ThrowIfWritesFail();
                if (parentId == UUID.Zero || !m_folders.TryGetValue(folder.ID, out stored) || stored.ParentID == parentId)
                    return None;
                UUID oldParent = stored.ParentID;
                stored.ParentID = parentId;
                folder.ParentID = parentId;
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(oldParent, versions);
                Bump(parentId, versions);
                return versions;
            }
        }

        public UUID SendFolderToTrash(InventoryFolderBase folder, UUID trashFolderHint)
        {
            InventoryFolderBase trash = FindFolderForType(folder.Owner, (AssetType)FolderType.Trash);
            MoveFolder(folder, trash.ID);
            return trash.ID;
        }

        public InventoryFolderBase FindFolderForType(UUID owner, AssetType type)
        {
            lock (m_lock)
            {
                InventoryFolderBase found = m_folders.Values.FirstOrDefault(f => f.Owner == owner && f.Type == (short)type);
                if (found == null && type == (AssetType)FolderType.Root)
                    found = m_folders.Values.FirstOrDefault(f => f.Owner == owner && f.ParentID == UUID.Zero);
                return found == null ? null : Copy(found);
            }
        }

        public InventoryFolderBase FindTopLevelFolderFor(UUID owner, UUID folderID)
        {
            throw new NotSupportedException();
        }

        private List<UUID> SubtreeOf(UUID folderId)
        {
            List<UUID> result = new List<UUID> { folderId };
            for (int i = 0; i < result.Count; i++)
                result.AddRange(m_folders.Values.Where(f => f.ParentID == result[i] && !result.Contains(f.ID)).Select(f => f.ID));
            return result;
        }

        public IReadOnlyDictionary<UUID, int> PurgeFolderContents(InventoryFolderBase folder)
        {
            lock (m_lock)
            {
                ThrowIfWritesFail();
                if (!m_folders.ContainsKey(folder.ID))
                    return None;
                List<UUID> subtree = SubtreeOf(folder.ID);
                foreach (UUID id in subtree)
                {
                    foreach (UUID item in m_items.Values.Where(i => i.Folder == id).Select(i => i.ID).ToList())
                        m_items.Remove(item);
                    if (id != folder.ID)
                        m_folders.Remove(id);
                }
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(folder.ID, versions);
                return versions;
            }
        }

        public IReadOnlyDictionary<UUID, int> PurgeFolder(InventoryFolderBase folder)
        {
            lock (m_lock)
            {
                InventoryFolderBase stored;
                ThrowIfWritesFail();
                if (!m_folders.TryGetValue(folder.ID, out stored))
                    return None;
                UUID parent = stored.ParentID;
                foreach (UUID id in SubtreeOf(folder.ID))
                {
                    foreach (UUID item in m_items.Values.Where(i => i.Folder == id).Select(i => i.ID).ToList())
                        m_items.Remove(item);
                    m_folders.Remove(id);
                }
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(parent, versions);
                return versions;
            }
        }

        public void PurgeEmptyFolder(InventoryFolderBase folder) { PurgeFolder(folder); }

        public void PurgeFolders(IEnumerable<InventoryFolderBase> folders)
        {
            foreach (InventoryFolderBase folder in folders)
                PurgeFolder(folder);
        }

        public InventoryItemBase GetItem(UUID itemId, UUID parentFolderHint)
        {
            lock (m_lock)
                return m_items.TryGetValue(itemId, out var i) ? Copy(i) : null;
        }

        public InventoryItemBase FindItem(UUID itemId)
        {
            ThrowIfReadsFail();
            lock (m_lock)
                return m_items.TryGetValue(itemId, out var i) ? Copy(i) : null;
        }

        public List<InventoryItemBase> GetItems(IEnumerable<UUID> itemIds, bool throwOnNotFound)
        {
            throw new NotSupportedException();
        }

        public IReadOnlyDictionary<UUID, int> CreateItem(InventoryItemBase item)
        {
            lock (m_lock)
            {
                ThrowIfWritesFail();
                m_items[item.ID] = Copy(item);
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(item.Folder, versions);
                return versions;
            }
        }

        public IReadOnlyDictionary<UUID, int> SaveItem(InventoryItemBase item)
        {
            lock (m_lock)
            {
                InventoryItemBase stored;
                ThrowIfWritesFail();
                if (!m_items.TryGetValue(item.ID, out stored))
                    return None;
                UUID oldFolder = stored.Folder;
                m_items[item.ID] = Copy(item);
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(item.Folder, versions);
                if (oldFolder != item.Folder)
                    Bump(oldFolder, versions);
                return versions;
            }
        }

        /// <summary>
        /// When set, runs once at the start of the next <see cref="ModifyItem"/> or <see cref="ModifyFolder"/>, before its read: another writer (the
        /// region) whose change lands between the caller's own read and its write. It may write through this store.
        /// </summary>
        public Action AnotherWriterFirst { get; set; }

        private void RunAnotherWriterFirst()
        {
            Action other = AnotherWriterFirst;
            AnotherWriterFirst = null;
            other?.Invoke();
        }

        public IReadOnlyDictionary<UUID, int> ModifyItem(UUID itemId, Func<InventoryItemBase, bool> change)
        {
            RunAnotherWriterFirst();
            lock (m_lock)
            {
                InventoryItemBase stored;
                ThrowIfWritesFail();
                if (!m_items.TryGetValue(itemId, out stored))
                    return null;
                InventoryItemBase copy = Copy(stored);
                if (!change(copy))
                    return null;
                if (copy.ID != stored.ID || copy.Owner != stored.Owner)
                    throw new InvalidOperationException("A change may not alter an item's ID or owner.");
                m_items[itemId] = Copy(copy);
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(copy.Folder, versions);
                if (stored.Folder != copy.Folder)
                    Bump(stored.Folder, versions);
                return versions;
            }
        }

        public IReadOnlyDictionary<UUID, int> MoveItem(InventoryItemBase item, InventoryFolderBase parentFolder)
        {
            // The folder alone, as the MySQL store writes it.
            item.Folder = parentFolder.ID;
            lock (m_lock)
            {
                InventoryItemBase stored;
                ThrowIfWritesFail();
                if (!m_items.TryGetValue(item.ID, out stored))
                    return None;
                UUID oldFolder = stored.Folder;
                stored.Folder = parentFolder.ID;
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(parentFolder.ID, versions);
                if (oldFolder != parentFolder.ID)
                    Bump(oldFolder, versions);
                return versions;
            }
        }

        public UUID SendItemToTrash(InventoryItemBase item, UUID trashFolderHint)
        {
            InventoryFolderBase trash = FindFolderForType(item.Owner, (AssetType)FolderType.Trash);
            MoveItem(item, trash);
            return trash.ID;
        }

        public IReadOnlyDictionary<UUID, int> PurgeItem(InventoryItemBase item)
        {
            lock (m_lock)
            {
                InventoryItemBase stored;
                ThrowIfWritesFail();
                if (!m_items.TryGetValue(item.ID, out stored))
                    return None;
                m_items.Remove(item.ID);
                Dictionary<UUID, int> versions = new Dictionary<UUID, int>();
                Bump(stored.Folder, versions);
                return versions;
            }
        }

        public void PurgeItems(IEnumerable<InventoryItemBase> items)
        {
            foreach (InventoryItemBase item in items)
                PurgeItem(item);
        }

        public void ActivateGestures(UUID userId, IEnumerable<UUID> itemIds) { throw new NotSupportedException(); }
        public void DeactivateGestures(UUID userId, IEnumerable<UUID> itemIds) { throw new NotSupportedException(); }
        public List<InventoryItemBase> GetActiveGestureItems(UUID userId) { throw new NotSupportedException(); }
    }
}

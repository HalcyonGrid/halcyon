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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Data.Inventory.MySQL;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Data;
using OpenSim.Data.SimpleDB;
using OpenSim.Framework;
using OpenSim.Framework.Communications.Cache;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The two-writer rule of ADR inventory/0002 point 8, in the storage the region, the user server and the inventory
    /// service share: a version changes only by one atomic increment in SQL that returns the new value, each operation
    /// raises each folder it changes once, versions are 32-bit, a create never overwrites a row, and no cached copy is
    /// trusted for a folder.
    /// </summary>
    [TestFixture]
    public class InventoryFolderVersionTests
    {
        private MySqlInventoryStorage m_storage;
        private UUID m_agent;
        private InventoryFolderBase m_root;
        private Dictionary<short, InventoryFolderBase> m_system;

        [OneTimeSetUp]
        public void Storage()
        {
            m_storage = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
        }

        [SetUp]
        public void NewAccount()
        {
            m_agent = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(m_agent))
                m_storage.CreateFolder(folder);

            List<InventoryFolderBase> all = m_storage.GetAllFolders(m_agent);
            m_root = all.Single(f => f.ParentID == UUID.Zero);
            m_system = all.Where(f => f.ParentID == m_root.ID).ToDictionary(f => f.Type);
        }

        private InventoryFolderBase Objects { get { return m_system[6]; } }
        private InventoryFolderBase Notecards { get { return m_system[7]; } }

        private int VersionOf(UUID folderId) { return m_storage.GetFolderAttributes(folderId).Version; }

        private InventoryFolderBase NewFolder(UUID parent, string name)
        {
            InventoryFolderBase folder = InventorySkeleton.NewFolder(m_agent, parent, name, -1);
            m_storage.CreateFolder(folder);
            return folder;
        }

        private InventoryItemBase NewItem(UUID folder)
        {
            InventoryItemBase item = new InventoryItemBase
            {
                ID = UUID.Random(),
                AssetID = UUID.Random(),
                AssetType = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                Folder = folder,
                Owner = m_agent,
                CreatorId = m_agent.ToString(),
                Name = "note",
                Description = String.Empty,
                BasePermissions = 0x7fffffff,
                CurrentPermissions = 0x7fffffff,
                NextPermissions = 0x7fffffff,
            };
            m_storage.CreateItem(item);
            return item;
        }

        private static void Sql(string query, Dictionary<string, object> parms)
        {
            using (ISimpleDB conn = new ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString).GetConnection())
                conn.QueryNoResults(query, parms);
        }

        [Test]
        public void CreatingAFolderRaisesItsParentOnceAndReturnsTheNewVersion()
        {
            int before = VersionOf(Objects.ID);
            InventoryFolderBase folder = InventorySkeleton.NewFolder(m_agent, Objects.ID, "new", -1);

            IReadOnlyDictionary<UUID, int> versions = m_storage.CreateFolder(folder);

            Assert.That(VersionOf(Objects.ID), Is.EqualTo(before + 1));
            Assert.That(versions, Is.EquivalentTo(new Dictionary<UUID, int> { { Objects.ID, before + 1 } }));
            Assert.That(VersionOf(folder.ID), Is.EqualTo(1));
        }

        [Test]
        public void ACreateNamingAFolderThatExistsDoesNotOverwriteIt()
        {
            // The storage itself, no rules in front: INSERT, not REPLACE.
            InventoryFolderBase impostor = new InventoryFolderBase(m_root.ID, "impostor", m_agent, -1, Objects.ID, 1);

            int objectsBefore = VersionOf(Objects.ID);
            // The duplicate key fails the INSERT: the write throws (brief 36; it used to be logged and answer an empty set).
            Assert.That(() => m_storage.CreateFolder(impostor), Throws.TypeOf<InventoryWriteFailedException>());

            InventoryFolderBase stored = m_storage.GetFolderAttributes(m_root.ID);
            Assert.That(stored.ParentID, Is.EqualTo(UUID.Zero));
            Assert.That(stored.Name, Is.EqualTo(m_root.Name));
            Assert.That(stored.Type, Is.EqualTo(m_root.Type));
            Assert.That(VersionOf(Objects.ID), Is.EqualTo(objectsBefore), "a failed create raises nothing");
        }

        [Test]
        public void MovingAFolderRaisesTheOldAndTheNewParentOnceEach()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "moving");
            int objects = VersionOf(Objects.ID);
            int notecards = VersionOf(Notecards.ID);
            int own = VersionOf(folder.ID);

            IReadOnlyDictionary<UUID, int> versions = m_storage.MoveFolder(folder, Notecards.ID);

            Assert.That(VersionOf(Objects.ID), Is.EqualTo(objects + 1), "the folder it left");
            Assert.That(VersionOf(Notecards.ID), Is.EqualTo(notecards + 1), "the folder it entered");
            Assert.That(VersionOf(folder.ID), Is.EqualTo(own), "the folder moved");
            Assert.That(versions, Is.EquivalentTo(new Dictionary<UUID, int> { { Objects.ID, objects + 1 }, { Notecards.ID, notecards + 1 } }));
            Assert.That(m_storage.GetFolderAttributes(folder.ID).ParentID, Is.EqualTo(Notecards.ID));
        }

        [Test]
        public void MovingAnItemRaisesTheFolderItLeftAndTheFolderItEntered()
        {
            InventoryItemBase item = NewItem(Objects.ID);
            int objects = VersionOf(Objects.ID);
            int notecards = VersionOf(Notecards.ID);

            IReadOnlyDictionary<UUID, int> versions = m_storage.MoveItem(item, Notecards);

            Assert.That(VersionOf(Objects.ID), Is.EqualTo(objects + 1));
            Assert.That(VersionOf(Notecards.ID), Is.EqualTo(notecards + 1));
            Assert.That(versions, Is.EquivalentTo(new Dictionary<UUID, int> { { Objects.ID, objects + 1 }, { Notecards.ID, notecards + 1 } }));
        }

        [Test]
        public void CreatingSavingAndRemovingAnItemRaiseItsFolderOnceEach()
        {
            int start = VersionOf(Notecards.ID);
            InventoryItemBase item = NewItem(Notecards.ID);
            Assert.That(VersionOf(Notecards.ID), Is.EqualTo(start + 1));

            item.Name = "renamed";
            Assert.That(m_storage.SaveItem(item)[Notecards.ID], Is.EqualTo(start + 2));

            Assert.That(m_storage.PurgeItem(item)[Notecards.ID], Is.EqualTo(start + 3));
            Assert.That(VersionOf(Notecards.ID), Is.EqualTo(start + 3));
        }

        [Test]
        public void SavingAFolderWritesItsNameTypeAndParentAndTakesTheVersionFromTheDatabase()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "before");
            int objects = VersionOf(Objects.ID);
            int notecards = VersionOf(Notecards.ID);

            InventoryFolderBase update = new InventoryFolderBase(folder.ID, "after", m_agent, 3, Notecards.ID, 999);
            IReadOnlyDictionary<UUID, int> versions = m_storage.SaveFolder(update);

            InventoryFolderBase stored = m_storage.GetFolderAttributes(folder.ID);
            Assert.That(stored.Name, Is.EqualTo("after"));
            Assert.That(stored.Type, Is.EqualTo((short)3));
            Assert.That(stored.ParentID, Is.EqualTo(Notecards.ID));
            Assert.That(stored.Version, Is.EqualTo(2), "raised once from 1, not from the caller's 999");
            Assert.That(update.Version, Is.EqualTo(2), "the caller's copy is given the stored version");
            Assert.That(VersionOf(Objects.ID), Is.EqualTo(objects + 1));
            Assert.That(VersionOf(Notecards.ID), Is.EqualTo(notecards + 1));
            Assert.That(versions.Count, Is.EqualTo(3));
        }

        [Test]
        public void PurgingRaisesThePurgedFolderOrTheParentOfTheRemovedOne()
        {
            InventoryFolderBase folder = NewFolder(Objects.ID, "doomed");
            NewItem(folder.ID);
            NewFolder(folder.ID, "child");
            int own = VersionOf(folder.ID);
            int objects = VersionOf(Objects.ID);

            Assert.That(m_storage.PurgeFolderContents(folder)[folder.ID], Is.EqualTo(own + 1));
            Assert.That(m_storage.GetFolder(folder.ID).Items, Is.Empty);

            Assert.That(m_storage.PurgeFolder(folder)[Objects.ID], Is.EqualTo(objects + 1));
            Assert.That(m_storage.GetFolderAttributes(folder.ID), Is.Null);
        }

        [Test]
        public void AVersionPast65535ReadsBackAsItIs()
        {
            Sql("UPDATE inventoryfolders SET version = 70000 WHERE folderID = ?id", new Dictionary<string, object> { { "?id", Notecards.ID.ToString() } });
            Assert.That(VersionOf(Notecards.ID), Is.EqualTo(70000));

            NewItem(Notecards.ID);

            Assert.That(VersionOf(Notecards.ID), Is.EqualTo(70001));
        }

        [Test]
        public void TwoWritersRaisingTheSameFolderAtOnceLoseNoIncrementAndEachSeesItsOwnValue()
        {
            // Two storages, as a region and the inventory service each have, each with its own connections.
            MySqlInventoryStorage other = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            int start = VersionOf(Notecards.ID);
            const int perWriter = 25;
            ConcurrentBag<int> seen = new ConcurrentBag<int>();

            Parallel.For(0, perWriter * 2, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
            {
                MySqlInventoryStorage storage = i % 2 == 0 ? m_storage : other;
                InventoryFolderBase folder = InventorySkeleton.NewFolder(m_agent, Notecards.ID, "f" + i, -1);
                IReadOnlyDictionary<UUID, int> versions = storage.CreateFolder(folder);
                seen.Add(versions[Notecards.ID]);
            });

            Assert.That(VersionOf(Notecards.ID), Is.EqualTo(start + perWriter * 2));
            Assert.That(seen.OrderBy(v => v), Is.EqualTo(Enumerable.Range(start + 1, perWriter * 2)), "every increment returned its own value");
        }

        [Test]
        public void TheFolderForATypeIsReadFreshAndARootStandInIsNotCached()
        {
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(
                new InventoryProviders(m_storage));
            CachedUserInfo user = new CachedUserInfo(null, new UserProfileData { ID = m_agent }, new List<FriendListItem>());
            const short marketplace = 53; // no skeleton folder has this type

            Assert.That(user.FindFolderForType(marketplace).ID, Is.EqualTo(m_root.ID), "no folder of the type: the root stands in");

            InventoryFolderBase created = InventorySkeleton.NewFolder(m_agent, m_root.ID, "Marketplace Listings", marketplace);
            m_storage.CreateFolder(created);   // as another writer would

            Assert.That(user.FindFolderForType(marketplace).ID, Is.EqualTo(created.ID), "the root was not cached for the type");

            int cachedVersion = user.FindFolderForType(6).Version;
            NewItem(Objects.ID);                // another writer changes Objects
            Assert.That(user.FindFolderForType(6).Version, Is.EqualTo(cachedVersion + 1), "the version comes from the store, not a cached copy");
        }
    }
}

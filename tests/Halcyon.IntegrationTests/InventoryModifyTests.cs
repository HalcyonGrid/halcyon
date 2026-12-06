// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Framework;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The region and every copy of the inventory service write the same rows. A writer that read an item, did something slow (stored
    /// an asset) and wrote its whole copy back undid what another writer stored in between: a new material's upload and the viewer's
    /// rename of it, sent at once, and one of the two was lost (the PBR viewer test that failed on the 10.0.1 pull request). A change is
    /// now one locked read, change and write; a move writes the folder alone.
    /// </summary>
    [TestFixture]
    public class InventoryModifyTests
    {
        private MySqlInventoryStorage m_storage;

        [OneTimeSetUp]
        public void Storage()
        {
            m_storage = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
        }

        private (UUID Agent, Dictionary<short, InventoryFolderBase> Folders) NewAgent()
        {
            UUID agent = UUID.Random();
            foreach (InventoryFolderBase folder in InventorySkeleton.Create(agent))
                m_storage.CreateFolder(folder);
            List<InventoryFolderBase> all = m_storage.GetAllFolders(agent);
            InventoryFolderBase root = all.Single(f => f.ParentID == UUID.Zero);
            return (agent, all.Where(f => f.ParentID == root.ID).ToDictionary(f => f.Type));
        }

        private InventoryItemBase NewItem(UUID owner, InventoryFolderBase folder)
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), owner)
            {
                Name = "New Material", Description = "", Folder = folder.ID, CreatorId = owner.ToString(), AssetID = UUID.Random(),
                AssetType = (int)AssetType.Material, InvType = 57, BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
                NextPermissions = (uint)PermissionMask.All, CreationDate = Util.UnixTimeSinceEpoch(),
            };
            m_storage.CreateItem(item);
            return item;
        }

        private InventoryItemBase Stored(UUID id) { return m_storage.GetItem(id, UUID.Zero); }

        private int VersionOf(UUID folder) { return m_storage.GetFolderAttributes(folder).Version; }

        [Test]
        public void ARenameMadeWhileAnUploadIsWrittenWaitsForItAndBothAreKept()
        {
            var alice = NewAgent();
            InventoryItemBase item = NewItem(alice.Agent, alice.Folders[(short)FolderType.Material]);
            UUID upload = UUID.Random();
            int before = VersionOf(item.Folder);

            using (ManualResetEventSlim inside = new ManualResetEventSlim())
            {
                Task region = Task.Run(() => m_storage.ModifyItem(item.ID, i =>
                {
                    i.AssetID = upload;
                    inside.Set();
                    Thread.Sleep(500);   // the other writer asks for the row now, and must wait
                    return true;
                }));
                Assert.That(inside.Wait(TimeSpan.FromSeconds(10)), Is.True);

                UUID seenAsset = UUID.Zero;
                IReadOnlyDictionary<UUID, int> renamed = m_storage.ModifyItem(item.ID, i =>
                {
                    seenAsset = i.AssetID;
                    i.Name = "Polished brass";
                    i.Description = "for the door";
                    return true;
                });
                Assert.That(region.Wait(TimeSpan.FromSeconds(10)), Is.True);

                Assert.That(seenAsset, Is.EqualTo(upload), "the rename was given the item as the upload left it");
                Assert.That(renamed[item.Folder], Is.EqualTo(before + 2), "each write raised the folder once");
            }

            InventoryItemBase stored = Stored(item.ID);
            Assert.That(stored.AssetID, Is.EqualTo(upload));
            Assert.That(stored.Name, Is.EqualTo("Polished brass"));
            Assert.That(stored.Description, Is.EqualTo("for the door"));
        }

        [Test]
        public void ManyConcurrentChangesOfDifferentFieldsAreAllKept()
        {
            var alice = NewAgent();
            InventoryItemBase item = NewItem(alice.Agent, alice.Folders[(short)FolderType.Material]);
            UUID upload = UUID.Random();

            Task[] writers =
            {
                Task.Run(() => m_storage.ModifyItem(item.ID, i => { i.AssetID = upload; return true; })),
                Task.Run(() => m_storage.ModifyItem(item.ID, i => { i.Name = "renamed"; return true; })),
                Task.Run(() => m_storage.ModifyItem(item.ID, i => { i.Description = "described"; return true; })),
                Task.Run(() => m_storage.ModifyItem(item.ID, i => { i.SalePrice = 25; return true; })),
                Task.Run(() => m_storage.ModifyItem(item.ID, i => { i.EveryOnePermissions = (uint)PermissionMask.Copy; return true; })),
            };
            Assert.That(Task.WaitAll(writers, TimeSpan.FromSeconds(30)), Is.True);

            InventoryItemBase stored = Stored(item.ID);
            Assert.That(stored.AssetID, Is.EqualTo(upload));
            Assert.That(stored.Name, Is.EqualTo("renamed"));
            Assert.That(stored.Description, Is.EqualTo("described"));
            Assert.That(stored.SalePrice, Is.EqualTo(25));
            Assert.That(stored.EveryOnePermissions, Is.EqualTo((uint)PermissionMask.Copy));
        }

        [Test]
        public void AChangeOfFolderIsAMoveThatRaisesBothFolders()
        {
            var alice = NewAgent();
            InventoryFolderBase from = alice.Folders[(short)FolderType.Material];
            InventoryFolderBase to = alice.Folders[(short)FolderType.Object];
            InventoryItemBase item = NewItem(alice.Agent, from);
            int fromBefore = VersionOf(from.ID), toBefore = VersionOf(to.ID);

            IReadOnlyDictionary<UUID, int> raised = m_storage.ModifyItem(item.ID, i => { i.Name = "moved"; i.Folder = to.ID; return true; });

            Assert.That(raised[from.ID], Is.EqualTo(fromBefore + 1));
            Assert.That(raised[to.ID], Is.EqualTo(toBefore + 1));
            Assert.That(Stored(item.ID).Folder, Is.EqualTo(to.ID));
            Assert.That(Stored(item.ID).Name, Is.EqualTo("moved"));
        }

        [Test]
        public void AChangeThatDeclinesOrAnItemThatIsNotThereWritesNothing()
        {
            var alice = NewAgent();
            InventoryItemBase item = NewItem(alice.Agent, alice.Folders[(short)FolderType.Material]);
            int before = VersionOf(item.Folder);

            Assert.That(m_storage.ModifyItem(item.ID, i => { i.Name = "never"; return false; }), Is.Null);
            Assert.That(m_storage.ModifyItem(UUID.Random(), i => true), Is.Null);

            Assert.That(Stored(item.ID).Name, Is.EqualTo("New Material"));
            Assert.That(VersionOf(item.Folder), Is.EqualTo(before));
        }

        [Test]
        public void AChangeMayNotGiveTheItemAnotherOwner()
        {
            var alice = NewAgent();
            InventoryItemBase item = NewItem(alice.Agent, alice.Folders[(short)FolderType.Material]);

            Assert.That(() => m_storage.ModifyItem(item.ID, i => { i.Owner = UUID.Random(); i.Name = "taken"; return true; }), Throws.InstanceOf<InventoryStorageException>());

            Assert.That(Stored(item.ID).Owner, Is.EqualTo(alice.Agent));
            Assert.That(Stored(item.ID).Name, Is.EqualTo("New Material"));
        }

        [Test]
        public void AMoveFromAnEarlierCopyWritesTheFolderAloneAndKeepsARenameMadeSince()
        {
            var alice = NewAgent();
            InventoryFolderBase to = alice.Folders[(short)FolderType.Object];
            InventoryItemBase item = NewItem(alice.Agent, alice.Folders[(short)FolderType.Material]);
            InventoryItemBase earlier = Stored(item.ID);

            m_storage.ModifyItem(item.ID, i => { i.Name = "renamed meanwhile"; return true; });
            m_storage.MoveItem(earlier, to);

            InventoryItemBase stored = Stored(item.ID);
            Assert.That(stored.Folder, Is.EqualTo(to.ID));
            Assert.That(stored.Name, Is.EqualTo("renamed meanwhile"));
        }

        [Test]
        public void AFolderRenamedWhileItIsMovedKeepsBoth()
        {
            var alice = NewAgent();
            InventoryFolderBase objects = alice.Folders[(short)FolderType.Object];
            InventoryFolderBase folder = new InventoryFolderBase(UUID.Random(), "Projects", alice.Agent, -1, objects.ID, 1);
            m_storage.CreateFolder(folder);
            InventoryFolderBase notecards = alice.Folders[(short)FolderType.Notecard];

            using (ManualResetEventSlim inside = new ManualResetEventSlim())
            {
                Task rename = Task.Run(() => m_storage.ModifyFolder(folder.ID, f =>
                {
                    f.Name = "Builds";
                    inside.Set();
                    Thread.Sleep(500);
                    return true;
                }));
                Assert.That(inside.Wait(TimeSpan.FromSeconds(10)), Is.True);
                m_storage.ModifyFolder(folder.ID, f => { f.ParentID = notecards.ID; return true; });
                Assert.That(rename.Wait(TimeSpan.FromSeconds(10)), Is.True);
            }

            InventoryFolderBase stored = m_storage.GetFolderAttributes(folder.ID);
            Assert.That(stored.Name, Is.EqualTo("Builds"));
            Assert.That(stored.ParentID, Is.EqualTo(notecards.ID));
        }

        [Test]
        public void TheCheckedChangeRefusesAnotherAgentsItemAndAMoveIntoAnotherAgentsFolder()
        {
            var alice = NewAgent();
            var bob = NewAgent();
            CheckedInventoryStorage store = new CheckedInventoryStorage(m_storage);
            InventoryItemBase alices = NewItem(alice.Agent, alice.Folders[(short)FolderType.Material]);
            int before = VersionOf(alices.Folder);

            Assert.That(() => store.ModifyItem(bob.Agent, alices.ID, i => { i.Name = "Bob's now"; return true; }), Throws.TypeOf<InventorySecurityException>());
            Assert.That(() => store.ModifyItem(alice.Agent, alices.ID, i => { i.Folder = bob.Folders[(short)FolderType.Object].ID; return true; }),
                Throws.TypeOf<InventorySecurityException>());
            Assert.That(() => store.ModifyItem(alice.Agent, alices.ID, i => { i.Folder = UUID.Random(); return true; }), Throws.TypeOf<InventoryObjectMissingException>());
            Assert.That(() => store.ModifyItem(alice.Agent, UUID.Random(), i => true), Throws.TypeOf<InventoryObjectMissingException>());

            InventoryItemBase stored = Stored(alices.ID);
            Assert.That(stored.Name, Is.EqualTo("New Material"));
            Assert.That(stored.Folder, Is.EqualTo(alices.Folder));
            Assert.That(VersionOf(alices.Folder), Is.EqualTo(before));

            Assert.That(store.ModifyItem(alice.Agent, alices.ID, i => { i.Name = "mine"; return true; }), Is.Not.Null);
            Assert.That(Stored(alices.ID).Name, Is.EqualTo("mine"));
        }
    }
}

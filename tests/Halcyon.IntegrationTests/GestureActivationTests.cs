// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Gestures;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A viewer's ActivateGestures and DeactivateGestures name items by ID, and anyone's item IDs can be learned (a notecard's embedded items carry the
    /// embedder's own item IDs, a worn attachment's update carries the wearer's). The store used to read any item by ID and write it back whole with bit 0
    /// of its flags changed, so any agent could flip that bit on anyone's item: a gesture on or off, a wearable's type (shirt and pants differ in bit 0),
    /// a settings item's kind. Now only the flag of a gesture of the asker's own is written, and nothing else of the row.
    /// </summary>
    [TestFixture]
    public class GestureActivationTests
    {
        private const uint OtherFlags = 0x00010100;   // bits a gesture's flags may carry besides bit 0; they are kept

        private MySqlInventoryStorage m_storage;

        [OneTimeSetUp]
        public void Storage()
        {
            m_storage = new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString);
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(m_storage));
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

        private InventoryItemBase NewItem(UUID owner, InventoryFolderBase folder, AssetType assetType, InventoryType invType, uint flags)
        {
            InventoryItemBase item = new InventoryItemBase(UUID.Random(), owner)
            {
                Name = "item " + assetType, Description = "", Folder = folder.ID, CreatorId = owner.ToString(), AssetID = UUID.Random(),
                AssetType = (int)assetType, InvType = (int)invType, BasePermissions = (uint)PermissionMask.All, CurrentPermissions = (uint)PermissionMask.All,
                NextPermissions = (uint)PermissionMask.All, CreationDate = Util.UnixTimeSinceEpoch(), Flags = flags,
            };
            m_storage.CreateItem(item);
            return item;
        }

        private InventoryItemBase Stored(UUID id) { return m_storage.GetItem(id, UUID.Zero); }

        private int VersionOf(InventoryFolderBase folder) { return m_storage.GetFolderAttributes(folder.ID).Version; }

        private static void AssertSameRow(InventoryItemBase expected, InventoryItemBase actual)
        {
            Assert.That(actual.AssetID, Is.EqualTo(expected.AssetID));
            Assert.That(actual.Folder, Is.EqualTo(expected.Folder));
            Assert.That(actual.Name, Is.EqualTo(expected.Name));
            Assert.That(actual.CurrentPermissions, Is.EqualTo(expected.CurrentPermissions));
            Assert.That(actual.Flags, Is.EqualTo(expected.Flags));
        }

        [Test]
        public void TheOwnerActivatesAndDeactivatesTheirGestureAndOnlyBitZeroChanges()
        {
            var alice = NewAgent();
            InventoryFolderBase gestures = alice.Folders[(short)FolderType.Gesture];
            InventoryItemBase gesture = NewItem(alice.Agent, gestures, AssetType.Gesture, InventoryType.Gesture, OtherFlags);
            int before = VersionOf(gestures);

            m_storage.ActivateGestures(alice.Agent, new[] { gesture.ID });
            Assert.That(Stored(gesture.ID).Flags, Is.EqualTo(OtherFlags | 1));
            Assert.That(VersionOf(gestures), Is.EqualTo(before + 1), "the folder is raised, as any change of an item raises it");
            Assert.That(m_storage.GetActiveGestureItems(alice.Agent).Select(i => i.ID), Is.EqualTo(new[] { gesture.ID }));

            m_storage.DeactivateGestures(alice.Agent, new[] { gesture.ID });
            Assert.That(Stored(gesture.ID).Flags, Is.EqualTo(OtherFlags));
            Assert.That(m_storage.GetActiveGestureItems(alice.Agent), Is.Empty);
            InventoryItemBase expected = gesture;
            AssertSameRow(expected, Stored(gesture.ID));
        }

        [Test]
        public void AnotherAgentCannotActivateOrDeactivateSomeoneElsesGesture()
        {
            var alice = NewAgent();
            var bob = NewAgent();
            InventoryFolderBase gestures = alice.Folders[(short)FolderType.Gesture];
            InventoryItemBase off = NewItem(alice.Agent, gestures, AssetType.Gesture, InventoryType.Gesture, OtherFlags);
            InventoryItemBase on = NewItem(alice.Agent, gestures, AssetType.Gesture, InventoryType.Gesture, OtherFlags | 1);
            int before = VersionOf(gestures);

            m_storage.ActivateGestures(bob.Agent, new[] { off.ID });
            m_storage.DeactivateGestures(bob.Agent, new[] { on.ID });

            AssertSameRow(off, Stored(off.ID));
            AssertSameRow(on, Stored(on.ID));
            Assert.That(VersionOf(gestures), Is.EqualTo(before), "nothing of Alice's was written, not even her folder's version");
        }

        [Test]
        public void ActivatingAnItemThatIsNotAGestureChangesNothingEvenForItsOwner()
        {
            // Bit 0 of a wearable's flags is part of its type (a shirt is 4, pants 5), of a settings item's its kind (sky 0, water 1).
            var alice = NewAgent();
            InventoryItemBase shirt = NewItem(alice.Agent, alice.Folders[(short)FolderType.Clothing], AssetType.Clothing, InventoryType.Wearable, (uint)WearableType.Shirt);
            InventoryItemBase pants = NewItem(alice.Agent, alice.Folders[(short)FolderType.Clothing], AssetType.Clothing, InventoryType.Wearable, (uint)WearableType.Pants);

            m_storage.ActivateGestures(alice.Agent, new[] { shirt.ID });
            m_storage.DeactivateGestures(alice.Agent, new[] { pants.ID });

            AssertSameRow(shirt, Stored(shirt.ID));
            AssertSameRow(pants, Stored(pants.ID));
        }

        [Test]
        public void TheGesturesModuleWritesOnlyTheAskersOwnGestures()
        {
            // The UDP path end to end below the packet: the module asks the checked store for the client's agent.
            var alice = NewAgent();
            var bob = NewAgent();
            InventoryItemBase alices = NewItem(alice.Agent, alice.Folders[(short)FolderType.Gesture], AssetType.Gesture, InventoryType.Gesture, 0);
            InventoryItemBase bobs = NewItem(bob.Agent, bob.Folders[(short)FolderType.Gesture], AssetType.Gesture, InventoryType.Gesture, 0);
            MockClientAPI bobsViewer = new MockClientAPI { AgentId = bob.Agent };

            new GesturesModule().ActivateGestures(bobsViewer, new List<UUID> { alices.ID, bobs.ID });

            Assert.That(Stored(alices.ID).Flags, Is.EqualTo(0u), "Alice's gesture is not Bob's to activate");
            Assert.That(Stored(bobs.ID).Flags, Is.EqualTo(1u), "Bob's own is activated in the same request");
            Assert.That(bobsViewer.Alerts, Is.Empty, "a refused item is not a failed write: the viewer is not told the store failed");
        }
    }
}

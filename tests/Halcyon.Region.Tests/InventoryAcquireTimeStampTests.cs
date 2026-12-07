using System;
using System.Linq;
using Halcyon.Framework;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// When an item counts as acquired (handoff brief 123 item B1b, ADR scripting/0005): the moment it is added to a prim's inventory (dropped, given, put in by a script or a viewer, made
    /// there); not when it is edited, recompiled, stored, loaded, sent across a border, or when the object that holds it is copied, taken or rezzed.
    /// </summary>
    [TestFixture]
    public class InventoryAcquireTimeStampTests
    {
        private Scene m_scene;
        private UUID m_owner;

        [SetUp]
        public void SetUp()
        {
            m_scene = SceneHelper.CreateFullScene(19143, 1000, 1000);
            m_owner = UUID.Random();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        private SceneObjectGroup Group(bool inScene = false)
        {
            SceneObjectPart root = new SceneObjectPart(m_owner, PrimitiveBaseShape.CreateBox(), new Vector3(100f, 100f, 40f), Quaternion.Identity, Vector3.Zero, false) { Name = "holder", OwnerID = m_owner, CreatorID = m_owner };
            root.NextOwnerMask = 0x2000;
            SceneObjectGroup group = new SceneObjectGroup(root);
            if (inScene)
                m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static TaskInventoryItem Item(string name, uint acquired = 0)
        {
            return new TaskInventoryItem
            {
                ItemID = UUID.Random(),
                AssetID = UUID.Random(),
                Name = name,
                Type = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                BasePermissions = (uint)PermissionMask.All,
                CurrentPermissions = (uint)PermissionMask.All,
                CreationDate = 1_000_000_000,
                AcquiredDate = acquired,
            };
        }

        private static uint Now()
        {
            return (uint)Util.UnixTimeSinceEpoch();
        }

        [Test]
        public void AnItemAddedToAPrimIsStampedWithTheMomentItCame()
        {
            SceneObjectGroup group = Group();
            uint before = Now();
            TaskInventoryItem item = Item("note");

            group.RootPart.Inventory.AddInventoryItem(item, false, false);

            Assert.That(item.AcquiredDate, Is.InRange(before, Now()));
            Assert.That(item.CreationDate, Is.EqualTo(1_000_000_000u), "the creation date is the item's own and is not touched");
        }

        [Test]
        public void AnItemThatCarriesATimeKeepsIt()
        {
            SceneObjectGroup group = Group();
            TaskInventoryItem item = Item("note", 1_600_000_000);

            group.RootPart.Inventory.AddInventoryItem(item, false, false);

            Assert.That(item.AcquiredDate, Is.EqualTo(1_600_000_000u));
        }

        [Test]
        public void AnItemDroppedIntoAPrimByAnAgentIsStamped()
        {
            SceneObjectGroup group = Group(inScene: true);
            uint before = Now();
            InventoryItemBase fromInventory = new InventoryItemBase
            {
                ID = UUID.Random(),
                AssetID = UUID.Random(),
                Name = "dropped",
                Owner = UUID.Random(),
                AssetType = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                CreationDate = 1_000_000_000,
                BasePermissions = (uint)PermissionMask.All,
                CurrentPermissions = (uint)PermissionMask.All,
                NextPermissions = (uint)PermissionMask.All,
            };

            Assert.That(group.AddInventoryItem(null, group.RootPart.LocalId, fromInventory, UUID.Zero), Is.True);

            TaskInventoryItem item = group.RootPart.Inventory.GetInventoryItem(fromInventory.ID);
            Assert.That(item.AcquiredDate, Is.InRange(before, Now()), "the time it came to this prim");
            Assert.That(item.CreationDate, Is.EqualTo(1_000_000_000u), "not the item's creation in the inventory it came from");
        }

        [Test]
        public void AnEditOfTheItemKeepsItsTime()
        {
            SceneObjectGroup group = Group(inScene: true);
            TaskInventoryItem item = Item("note", 1_600_000_000);
            group.RootPart.Inventory.AddInventoryItem(item, false, false);

            TaskInventoryItem edit = (TaskInventoryItem)item.Clone();
            edit.Name = "renamed";
            edit.Description = "described";
            edit.AcquiredDate = 0;      // what a viewer's update carries: it knows nothing of the time
            Assert.That(group.RootPart.Inventory.UpdateTaskInventoryItemFromItem(edit), Is.True);
            Assert.That(group.RootPart.Inventory.UpdateTaskInventoryItemAsset(group.RootPart.UUID, item.ItemID, UUID.Random()), Is.True, "a new asset: a script's recompile or a notecard's save");

            TaskInventoryItem after = group.RootPart.Inventory.GetInventoryItem(item.ItemID);
            Assert.That(after.Name, Is.EqualTo("renamed"));
            Assert.That(after.AcquiredDate, Is.EqualTo(1_600_000_000u));
        }

        [Test]
        public void ACopyOfTheObjectKeepsTheTimeOfEachItemAndDoesNotStampAnItemWithNone()
        {
            SceneObjectGroup group = Group(inScene: true);
            group.RootPart.Inventory.AddInventoryItem(Item("recorded", 1_600_000_000), false, false);
            TaskInventoryItem unrecorded = Item("unrecorded");
            group.RootPart.Inventory.RestoreSingleInventoryItem(unrecorded);   // what a load does: no stamp
            Assert.That(unrecorded.AcquiredDate, Is.EqualTo(0u), "the setup");

            foreach (SceneObjectGroup copy in new[] { group.Copy(m_owner, UUID.Zero, true), group.Copy(m_owner, UUID.Zero, false, true) })
            {
                var items = copy.RootPart.Inventory.GetInventoryList().Select(id => copy.RootPart.Inventory.GetInventoryItem(id)).OrderBy(i => i.Name).ToArray();
                Assert.That(items.Select(i => i.Name), Is.EqualTo(new[] { "recorded", "unrecorded" }));
                Assert.That(items[0].AcquiredDate, Is.EqualTo(1_600_000_000u), "it came to this prim then, and the copy is the same prim's contents");
                Assert.That(items[1].AcquiredDate, Is.EqualTo(0u), "a copy does not make an unrecorded item new");
            }
        }

        [Test]
        public void NewIdsAfterATakeAndARezKeepTheTime()
        {
            SceneObjectGroup group = Group();
            group.RootPart.Inventory.AddInventoryItem(Item("note", 1_600_000_000), false, false);
            string taken = SceneObjectSerializer.ToXml2Format(group, false);

            SceneObjectGroup rezzed = SceneObjectSerializer.FromXml2Format(taken);
            rezzed.RootPart.Inventory.ResetInventoryIDs();

            TaskInventoryItem item = rezzed.RootPart.Inventory.GetInventoryList().Select(id => rezzed.RootPart.Inventory.GetInventoryItem(id)).Single();
            Assert.That(item.AcquiredDate, Is.EqualTo(1_600_000_000u));
        }

        [Test]
        public void ARestoredItemIsNotStamped()
        {
            SceneObjectGroup group = Group();
            TaskInventoryItem item = Item("note");

            group.RootPart.Inventory.RestoreSingleInventoryItem(item);

            Assert.That(item.AcquiredDate, Is.EqualTo(0u), "a load is not an arrival");
        }
    }
}

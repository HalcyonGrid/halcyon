using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Tests;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The time an item came to its prim in the region database (handoff brief 123 item B1b, ADR scripting/0005, region upgrade 5), against MySQL: the table <c>primitem_acquired</c>, keyed by the item
    /// id, written beside <c>primitems</c> and never as a column of it; read back with the item; removed with the item, the prim and the object; and what a region of 10.0.x leaves behind (an item with
    /// no row, a row of an item it deleted) is read as no time and swept away. Run by <c>mise run test:integration</c>, filter <c>PrimItemAcquiredStoreTests</c>.
    /// </summary>
    [TestFixture]
    public class PrimItemAcquiredStoreTests
    {
        private MySQLDataStore m_store;
        private Scene m_scene;
        private UUID m_regionId;

        [SetUp]
        public void SetUp()
        {
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            m_store = new MySQLDataStore();
            m_store.Initialize(HalcyonDatabase.RegionConnectionString);
            m_scene = SceneHelper.CreateFullScene(9002, 1000, 1000);
            m_regionId = UUID.Random();
            m_scene.RegionInfo.RegionID = m_regionId;
            Execute("DELETE FROM primitem_acquired");   // the database is the run's, shared by every fixture: start this test with the table as a fresh region has it
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_store.Dispose();
        }

        private SceneObjectGroup Group(int parts)
        {
            SceneObjectGroup group = new SceneObjectGroup(SceneUtil.RandomSOP("Root", 1));
            for (int i = 1; i < parts; i++)
                group.AddPart(SceneUtil.RandomSOP("Child" + i, (uint)(i + 1)));
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static TaskInventoryItem Item(string name, uint acquired)
        {
            return new TaskInventoryItem
            {
                ItemID = UUID.Random(),
                AssetID = UUID.Random(),
                Name = name,
                Type = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                BasePermissions = 0x7fffffff,
                CurrentPermissions = 0x7fffffff,
                AcquiredDate = acquired,
            };
        }

        /// <summary>Items are put in as a load puts them, so that the time is what the test gave, and are stored the way the scene's backup does: the prims, then the inventories.</summary>
        private void Store(SceneObjectGroup group, params (SceneObjectPart Part, TaskInventoryItem Item)[] items)
        {
            foreach (var (part, item) in items)
                Put(part, item);
            StoreAll(group);
        }

        private static void Put(SceneObjectPart part, TaskInventoryItem item)
        {
            item.ParentID = part.UUID;
            item.ParentPartID = part.UUID;
            part.Inventory.RestoreSingleInventoryItem(item);
        }

        private void StoreAll(SceneObjectGroup group)
        {
            m_store.BulkStoreObjects(new[] { group });
            m_store.BulkStoreObjectInventories(
                group.GetParts().Select(p => p.Inventory.CollectInventoryForBackup()).ToList(),
                group.GetParts().Select(p => p.Inventory.GetDeletedItemList()).ToList());
        }

        private IDictionary<string, long> Rows()
        {
            Dictionary<string, long> rows = new Dictionary<string, long>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT itemID, acquired FROM primitem_acquired";
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            rows[reader[0].ToString()] = reader.GetInt64(1);
                    }
                }
            }
            return rows;
        }

        private static void Execute(string sql, params (string, object)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = sql;
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    command.ExecuteNonQuery();
                }
            }
        }

        private TaskInventoryItem Loaded(SceneObjectGroup group, SceneObjectPart part, TaskInventoryItem item)
        {
            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            return back.GetParts().Single(p => p.UUID == part.UUID).Inventory.GetInventoryItem(item.ItemID);
        }

        [Test]
        public void TheTimeSurvivesAStoreAndALoadAndIsNotAColumnOfPrimitems()
        {
            SceneObjectGroup group = Group(2);
            SceneObjectPart child = group.GetParts().Single(p => p != group.RootPart);
            TaskInventoryItem recorded = Item("recorded", 1_600_000_000);
            TaskInventoryItem none = Item("none", 0);

            Store(group, (child, recorded), (child, none));

            Assert.That(Rows(), Is.EquivalentTo(new Dictionary<string, long> { [recorded.ItemID.ToString()] = 1_600_000_000 }), "a row only for an item that has a time");
            Assert.That(Loaded(group, child, recorded).AcquiredDate, Is.EqualTo(1_600_000_000u));
            Assert.That(Loaded(group, child, none).AcquiredDate, Is.EqualTo(0u));
            Assert.That(Loaded(group, child, recorded).CreationDate, Is.EqualTo(recorded.CreationDate), "the creation date is the item's own column and is untouched");
        }

        [Test]
        public void ItemsOfManyPrimsAndOfManyObjectsLoadWithTheirOwnTimes()
        {
            SceneObjectGroup a = Group(2);
            SceneObjectGroup b = Group(1);
            var items = new List<(SceneObjectGroup, SceneObjectPart, TaskInventoryItem)>();
            uint t = 1_500_000_000;
            foreach (SceneObjectGroup g in new[] { a, b })
                foreach (SceneObjectPart p in g.GetParts())
                    for (int i = 0; i < 3; i++)
                        items.Add((g, p, Item("i" + i, t += 1000)));
            foreach (var (g, p, item) in items) Put(p, item);

            StoreAll(a);
            StoreAll(b);

            Assert.That(Rows().Count, Is.EqualTo(items.Count));
            List<SceneObjectGroup> back = m_store.LoadObjects(m_regionId);
            foreach (var (g, p, item) in items)
                Assert.That(back.Single(x => x.UUID == g.UUID).GetParts().Single(x => x.UUID == p.UUID).Inventory.GetInventoryItem(item.ItemID).AcquiredDate, Is.EqualTo(item.AcquiredDate));
        }

        [Test]
        public void TheRowOfAnItemTakenOutIsRemovedAndNoOtherIs()
        {
            SceneObjectGroup group = Group(1);
            TaskInventoryItem keep = Item("keep", 1_600_000_001);
            TaskInventoryItem gone = Item("gone", 1_600_000_002);
            Store(group, (group.RootPart, keep), (group.RootPart, gone));
            Assert.That(Rows().Count, Is.EqualTo(2), "the setup");

            group.RootPart.Inventory.RemoveInventoryItem(gone.ItemID);
            StoreAll(group);

            Assert.That(Rows().Keys, Is.EquivalentTo(new[] { keep.ItemID.ToString() }));
            Assert.That(Loaded(group, group.RootPart, keep).AcquiredDate, Is.EqualTo(1_600_000_001u));
        }

        [Test]
        public void TheRowsOfAnObjectAreRemovedWithIt()
        {
            SceneObjectGroup single = Group(2);
            SceneObjectGroup bulk1 = Group(2);
            SceneObjectGroup bulk2 = Group(1);
            SceneObjectGroup stays = Group(1);
            foreach (SceneObjectGroup g in new[] { single, bulk1, bulk2, stays })
                foreach (SceneObjectPart p in g.GetParts())
                    Put(p, Item("n", 1_600_000_000));
            foreach (SceneObjectGroup g in new[] { single, bulk1, bulk2, stays })
                StoreAll(g);
            Assert.That(Rows().Count, Is.EqualTo(6), "the setup");

            m_store.RemoveObject(single.UUID, m_regionId);
            Assert.That(Rows().Count, Is.EqualTo(4), "RemoveObject: both prims' rows");
            m_store.BulkRemoveObjects(new[] { bulk1, bulk2 });

            Assert.That(Rows().Keys, Is.EquivalentTo(stays.GetParts().Single().Inventory.GetInventoryList().Select(id => id.ToString())), "the others stay");
        }

        [Test]
        public void AnItemANewerRegionReadsWithNoRowHasNoTimeAndOneItGetsLaterIsWritten()
        {
            // what a region of 10.0.x leaves: an item in primitems (it writes that table and no other) and no row
            SceneObjectGroup group = Group(1);
            TaskInventoryItem item = Item("from-10.0", 0);
            Store(group, (group.RootPart, item));
            Assert.That(Rows(), Is.Empty);

            Assert.That(Loaded(group, group.RootPart, item).AcquiredDate, Is.EqualTo(0u));

            item.AcquiredDate = 1_700_000_000;
            StoreAll(group);
            Assert.That(Rows()[item.ItemID.ToString()], Is.EqualTo(1_700_000_000));
        }

        [Test]
        public void ARowOfAnItemAnOlderRegionDeletedIsSweptWhenTheRegionLoads()
        {
            // a region of 10.0.x deletes the primitems row of an item taken out and knows nothing of the other table
            SceneObjectGroup group = Group(1);
            TaskInventoryItem keep = Item("keep", 1_600_000_001);
            TaskInventoryItem orphan = Item("orphan", 1_600_000_002);
            Store(group, (group.RootPart, keep), (group.RootPart, orphan));
            Execute("DELETE FROM primitems WHERE itemID = @i", ("@i", orphan.ItemID.ToString()));
            Assert.That(Rows().Count, Is.EqualTo(2), "the setup");

            m_store.LoadObjects(m_regionId);

            Assert.That(Rows().Keys, Is.EquivalentTo(new[] { keep.ItemID.ToString() }));
        }

        [Test]
        public void AnOlderRegionSavingAnObjectLeavesTheTimeInPlaceAndTheNewerReadsItAgain()
        {
            // 10.0.x reads the object (without the time), saves it: primitems is rewritten (same columns, same item id), the other table is not touched
            SceneObjectGroup group = Group(1);
            TaskInventoryItem item = Item("kept", 1_600_000_000);
            Store(group, (group.RootPart, item));

            Execute("UPDATE primitems SET name = 'renamed by 10.0' WHERE itemID = @i", ("@i", item.ItemID.ToString()));

            TaskInventoryItem back = Loaded(group, group.RootPart, item);
            Assert.That(back.Name, Is.EqualTo("renamed by 10.0"));
            Assert.That(back.AcquiredDate, Is.EqualTo(1_600_000_000u));
        }
    }
}

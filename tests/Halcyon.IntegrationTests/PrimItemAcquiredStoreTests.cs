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
    /// The time an item came to its prim in the region database (handoff brief 123 item B1b, ADR scripting/0005, region upgrade 5), against MySQL: the nullable column <c>primitems.acquiredDate</c>,
    /// written with the item's row (NULL for an item with no recorded time, which is never given one) and read back with the item; and what a region of 10.0.x does to it: its write names the old
    /// columns only, so it leaves the value as it was and an item it adds has none. Run by <c>mise run test:integration</c>, filter <c>PrimItemAcquiredStoreTests</c>.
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
                    command.CommandText = "SELECT itemID, acquiredDate FROM primitems WHERE acquiredDate IS NOT NULL AND primID IN (SELECT UUID FROM prims WHERE RegionUUID = '" + m_regionId + "')";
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

        private object Column(TaskInventoryItem item)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT acquiredDate FROM primitems WHERE itemID = @i";
                    command.Parameters.AddWithValue("@i", item.ItemID.ToString());
                    return command.ExecuteScalar();
                }
            }
        }

        /// <summary>The statement a region of 10.0.x writes an item with: the same upsert of the twenty columns that table had, the new one not named.</summary>
        private static void WriteAsRegionOfTenPointZero(TaskInventoryItem item, string name)
        {
            Execute("INSERT INTO primitems (invType, assetType, name, description, creationDate, nextPermissions, currentPermissions, basePermissions, everyonePermissions, groupPermissions, flags, itemID, primID, assetID, " +
                    "parentFolderID, creatorID, ownerID, groupID, lastOwnerID, canDebitOwner) VALUES " +
                    "(7, 7, @name, '', 1700000000, 0, 0, 0, 0, 0, 0, @itemID, @primID, @assetID, @primID, @creator, @creator, @creator, @creator, 0) " +
                    "ON DUPLICATE KEY UPDATE invType=VALUES(invType), assetType=VALUES(assetType), name=VALUES(name), description=VALUES(description), creationDate=VALUES(creationDate), " +
                    "nextPermissions=VALUES(nextPermissions), currentPermissions=VALUES(currentPermissions), basePermissions=VALUES(basePermissions), everyonePermissions=VALUES(everyonePermissions), " +
                    "groupPermissions=VALUES(groupPermissions), flags=VALUES(flags), primID=VALUES(primID), assetID=VALUES(assetID), parentFolderID=VALUES(parentFolderID), creatorID=VALUES(creatorID), " +
                    "ownerID=VALUES(ownerID), groupID=VALUES(groupID), lastOwnerID=VALUES(lastOwnerID), canDebitOwner=VALUES(canDebitOwner)",
                ("@name", name), ("@itemID", item.ItemID.ToString()), ("@primID", item.ParentPartID.ToString()), ("@assetID", item.AssetID.ToString()), ("@creator", UUID.Zero.ToString()));
        }

        [Test]
        public void TheTimeSurvivesAStoreAndALoadAndAnItemWithNoneIsNullInTheColumn()
        {
            SceneObjectGroup group = Group(2);
            SceneObjectPart child = group.GetParts().Single(p => p != group.RootPart);
            TaskInventoryItem recorded = Item("recorded", 1_600_000_000);
            TaskInventoryItem none = Item("none", 0);

            Store(group, (child, recorded), (child, none));

            Assert.That(Rows(), Is.EquivalentTo(new Dictionary<string, long> { [recorded.ItemID.ToString()] = 1_600_000_000 }), "a value only for an item that has a time");
            Assert.That(Column(none), Is.EqualTo(DBNull.Value), "NULL, not 0 and not a time made up");
            Assert.That(Loaded(group, child, recorded).AcquiredDate, Is.EqualTo(1_600_000_000u));
            Assert.That(Loaded(group, child, none).AcquiredDate, Is.EqualTo(0u), "no time");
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
        public void AnItemTakenOutLeavesNoValueAndNoOtherItemLosesIt()
        {
            SceneObjectGroup group = Group(1);
            TaskInventoryItem keep = Item("keep", 1_600_000_001);
            TaskInventoryItem gone = Item("gone", 1_600_000_002);
            Store(group, (group.RootPart, keep), (group.RootPart, gone));
            Assert.That(Rows().Count, Is.EqualTo(2), "the setup");

            group.RootPart.Inventory.RemoveInventoryItem(gone.ItemID);
            StoreAll(group);

            Assert.That(Rows().Keys, Is.EquivalentTo(new[] { keep.ItemID.ToString() }));
            Assert.That(Column(gone), Is.Null, "the row is gone");
            Assert.That(Loaded(group, group.RootPart, keep).AcquiredDate, Is.EqualTo(1_600_000_001u));
        }

        [Test]
        public void ARegionOfTenPointZeroSavingAnItemLeavesTheTimeAsItWasAndTheNewerReadsItAgain()
        {
            // The rolling upgrade (ADR 0047 point 6): 10.0.x reads the object without the time and saves it, an upsert that names the old columns only, so the new column is not touched.
            SceneObjectGroup group = Group(1);
            TaskInventoryItem item = Item("kept", 1_600_000_000);
            Store(group, (group.RootPart, item));

            WriteAsRegionOfTenPointZero(item, "renamed by 10.0");

            Assert.That(Column(item), Is.EqualTo(1_600_000_000L), "the value is as it was");
            TaskInventoryItem back = Loaded(group, group.RootPart, item);
            Assert.That(back.Name, Is.EqualTo("renamed by 10.0"), "the write did happen");
            Assert.That(back.AcquiredDate, Is.EqualTo(1_600_000_000u));
        }

        [Test]
        public void AnItemARegionOfTenPointZeroAddsHasNoTimeAndOneItGetsLaterIsWritten()
        {
            SceneObjectGroup group = Group(1);
            TaskInventoryItem item = Item("from-10.0", 0);
            Store(group, (group.RootPart, item));
            item.ParentPartID = group.RootPart.UUID;
            TaskInventoryItem added = Item("added-by-10.0", 0);
            added.ParentPartID = group.RootPart.UUID;
            WriteAsRegionOfTenPointZero(added, added.Name);   // a new row from the old statement: no value

            Assert.That(Column(added), Is.EqualTo(DBNull.Value));
            Assert.That(m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID).RootPart.Inventory.GetInventoryItem(added.ItemID).AcquiredDate, Is.EqualTo(0u), "read as no time");

            item.AcquiredDate = 1_700_000_000;
            StoreAll(group);
            Assert.That(Rows()[item.ItemID.ToString()], Is.EqualTo(1_700_000_000));
        }
    }
}

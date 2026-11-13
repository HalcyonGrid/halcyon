/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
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

using LibreMetaverse;

using System.Collections.Generic;
using System.Linq;
using InWorldz.Testing;
using OpenSim.Region.FrameworkTests;
using LibreMetaverse;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.World.Land;
using OpenSim.Data.MySQL;
using OpenSim.Region.Framework.Scenes;
using OpenSim.Region.Framework.Scenes.Serialization;
using InWorldz.Region.Data.Thoosa.Engines;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// What a region keeps in its database survives a store and a load: objects with their
    /// inventory, terrain, parcels and region settings. These replace the old per-database
    /// fixtures, whose test bodies lived in base classes that no longer exist.
    /// </summary>
    [TestFixture]
    public class RegionStoreTests
    {
        private MySQLDataStore m_store;
        private Scene m_scene;
        private UUID m_regionId;

        [SetUp]
        public void SetUp()
        {
            // Storing a prim serializes its keyframe animation through the registered engine.
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());

            m_store = new MySQLDataStore();
            m_store.Initialize(HalcyonDatabase.RegionConnectionString);

            m_scene = SceneHelper.CreateFullScene(9000, 1000, 1000);
            m_regionId = UUID.Random();
            m_scene.RegionInfo.RegionID = m_regionId;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_store.Dispose();
        }

        [Test]
        public void ObjectWithInventoryRoundTrips()
        {
            SceneObjectPart root = SceneUtil.RandomSOP("Root", 1);
            SceneObjectPart child = SceneUtil.RandomSOP("Child", 2);
            SceneObjectGroup group = new SceneObjectGroup(root);
            group.AddPart(child);
            m_scene.AddNewSceneObject(group, false);

            TaskInventoryItem item = new TaskInventoryItem
            {
                ItemID = UUID.Random(),
                AssetID = UUID.Random(),
                Name = "A notecard",
                Description = "In the child prim",
                OwnerID = UUID.Random(),
                CreatorID = UUID.Random(),
                ParentID = child.UUID,
                ParentPartID = child.UUID,
                Type = (int)AssetType.Notecard,
                InvType = (int)InventoryType.Notecard,
                BasePermissions = 0x7fffffff,
                CurrentPermissions = 0x7fffffff,
            };
            child.Inventory.AddInventoryItem(item, false, false);

            // Prims and their inventories are stored by separate calls, as the scene's backup does.
            m_store.BulkStoreObjects(new[] { group });
            m_store.BulkStoreObjectInventories(
                new[] { child.Inventory.CollectInventoryForBackup() },
                new[] { child.Inventory.GetDeletedItemList() });

            List<SceneObjectGroup> loaded = m_store.LoadObjects(m_regionId);

            SceneObjectGroup back = loaded.SingleOrDefault(g => g.UUID == group.UUID);
            Assert.That(back, Is.Not.Null, "The stored object did not come back");
            Assert.That(back.GetParts().Count, Is.EqualTo(2));
            Assert.That(back.RootPart.Name, Is.EqualTo("Root"));

            SceneObjectPart backChild = back.GetParts().Single(p => p.UUID == child.UUID);
            Assert.That(backChild.Name, Is.EqualTo("Child"));
            TaskInventoryItem backItem = backChild.Inventory.GetInventoryItem(item.ItemID);
            Assert.That(backItem, Is.Not.Null, "The inventory item did not come back");
            Assert.That(backItem.Name, Is.EqualTo(item.Name));
            Assert.That(backItem.AssetID, Is.EqualTo(item.AssetID));
            Assert.That(backItem.OwnerID, Is.EqualTo(item.OwnerID));
        }

        [Test]
        public void RemovedObjectIsNotLoaded()
        {
            SceneObjectGroup group = new SceneObjectGroup(SceneUtil.RandomSOP("Doomed", 1));
            m_scene.AddNewSceneObject(group, false);
            m_store.BulkStoreObjects(new[] { group });
            Assert.That(m_store.LoadObjects(m_regionId).Any(g => g.UUID == group.UUID), Is.True);

            m_store.RemoveObject(group.UUID, m_regionId);

            Assert.That(m_store.LoadObjects(m_regionId).Any(g => g.UUID == group.UUID), Is.False);
        }

        [Test]
        public void TerrainRoundTripsWithItsRevision()
        {
            double[,] terrain = new double[256, 256];
            for (int x = 0; x < 256; x++)
                for (int y = 0; y < 256; y++)
                    terrain[x, y] = 20.0 + (x % 16) * 0.25 + (y % 8) * 0.5;

            m_store.StoreTerrain(terrain, m_regionId, 7);
            var loaded = m_store.LoadTerrain(m_regionId);

            Assert.That(loaded.Item1, Is.Not.Null);
            Assert.That(loaded.Item2, Is.EqualTo(7));
            Assert.That(loaded.Item1[0, 0], Is.EqualTo(terrain[0, 0]).Within(0.001));
            Assert.That(loaded.Item1[17, 9], Is.EqualTo(terrain[17, 9]).Within(0.001));
            Assert.That(loaded.Item1[255, 255], Is.EqualTo(terrain[255, 255]).Within(0.001));
        }

        [Test]
        public void ParcelRoundTrips()
        {
            LandObject parcel = new LandObject(UUID.Random(), false, m_scene);
            parcel.landData.GlobalID = UUID.Random();
            parcel.landData.LocalID = 1;
            parcel.landData.Name = "Test parcel";
            parcel.landData.Description = "A parcel for a test";
            parcel.landData.Area = 65536;
            parcel.landData.Bitmap = new byte[512];
            parcel.landData.SalePrice = 42;

            m_store.StoreLandObject(parcel);
            List<LandData> loaded = m_store.LoadLandObjects(m_regionId);

            LandData back = loaded.SingleOrDefault(l => l.GlobalID == parcel.landData.GlobalID);
            Assert.That(back, Is.Not.Null, "The stored parcel did not come back");
            Assert.That(back.Name, Is.EqualTo("Test parcel"));
            Assert.That(back.Description, Is.EqualTo("A parcel for a test"));
            Assert.That(back.OwnerID, Is.EqualTo(parcel.landData.OwnerID));
            Assert.That(back.Area, Is.EqualTo(65536));
            Assert.That(back.SalePrice, Is.EqualTo(42));

            m_store.RemoveLandObject(parcel.landData.GlobalID);
            Assert.That(m_store.LoadLandObjects(m_regionId).Any(l => l.GlobalID == parcel.landData.GlobalID), Is.False);
        }

        [Test]
        public void RegionSettingsRoundTrip()
        {
            RegionSettings settings = m_store.LoadRegionSettings(m_regionId);
            Assert.That(settings, Is.Not.Null, "Loading settings for a new region should give defaults");

            settings.WaterHeight = 31.5;
            settings.Elevation1NW = 12.5;
            settings.BlockTerraform = true;
            settings.DisableScripts = true;
            settings.Sandbox = true;
            m_store.StoreRegionSettings(settings);

            RegionSettings back = m_store.LoadRegionSettings(m_regionId);
            Assert.That(back.WaterHeight, Is.EqualTo(31.5).Within(0.001));
            Assert.That(back.Elevation1NW, Is.EqualTo(12.5).Within(0.001));
            Assert.That(back.BlockTerraform, Is.True);
            Assert.That(back.DisableScripts, Is.True);
            Assert.That(back.Sandbox, Is.True);
        }
    }
}

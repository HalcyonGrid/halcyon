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

using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Testing;
using Halcyon.Region.Tests;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Framework.Materials;
using MySqlConnector;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Data.MySQL;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Data.Thoosa.Engines;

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
        public void MaterialsAndOverridesOnTwoFacesEachSurviveAStoreAndALoad()
        {
            // Handoff brief 17 stage a: a face's PBR material rides in primshapes.ExtraParams (parameter 0x80) and its override in primshapes.Materials (member 2).
            UUID materialA = UUID.Random();
            UUID materialB = UUID.Random();
            SceneObjectPart root = SceneUtil.RandomSOP("Root", 1);
            root.Shape.SetGltfMaterial(1, materialA);
            root.Shape.SetGltfMaterial(3, materialB);
            root.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 1, Metallic = 0f, BaseColor = new[] { 0.5f, 0.25f, 0.125f, 1f }, BaseColorTexture = UUID.Random().Guid, DoubleSided = false });
            root.Shape.RenderMaterials.SetOverride(new GltfOverride { Face = 3, Roughness = 0.75f, AlphaMode = 2, EmissiveTransform = new GltfTextureTransform { Offset = new[] { 0.5f, -0.5f }, Rotation = 1f } });
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(group, false);

            m_store.BulkStoreObjects(new[] { group });
            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);

            PrimitiveBaseShape shape = back.RootPart.Shape;
            Assert.That(shape.GltfMaterials.Select(m => (int)m.Face), Is.EqualTo(new[] { 1, 3 }));
            Assert.That(shape.GltfMaterials[0].Asset, Is.EqualTo(materialA));
            Assert.That(shape.GltfMaterials[1].Asset, Is.EqualTo(materialB));
            Assert.That(shape.RenderMaterials, Is.EqualTo(root.Shape.RenderMaterials));
            Assert.That(shape.RenderMaterials.GetOverrides().Count, Is.EqualTo(2));
            Assert.That(shape.RenderMaterials.GetOverride(1).Metallic, Is.EqualTo(0f), "an explicit zero is still present");
            Assert.That(shape.ExtraParams, Is.EqualTo(root.Shape.ExtraParams));
        }

        [Test]
        public void APrimWithNoPbrStoresTheSameExtraParamsAndMaterialsBytesAsBefore()
        {
            // The two golden values were captured from the code before the PBR change: every other extra parameter, and one legacy material.
            SceneObjectPart root = SceneUtil.RandomSOP("Root", 1);
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.FlexiEntry = true;
            shape.FlexiSoftness = 2;
            shape.FlexiTension = 1.5f;
            shape.FlexiDrag = 2f;
            shape.FlexiGravity = 0.5f;
            shape.FlexiWind = 0.25f;
            shape.FlexiForceX = 1;
            shape.FlexiForceY = 2;
            shape.FlexiForceZ = 3;
            shape.LightEntry = true;
            shape.LightColorR = 0.5f;
            shape.LightColorG = 0.25f;
            shape.LightColorB = 0.75f;
            shape.LightRadius = 5f;
            shape.LightCutoff = 0.5f;
            shape.LightFalloff = 0.75f;
            shape.LightIntensity = 0.5f;
            shape.SculptEntry = true;
            shape.SculptTexture = new UUID("12345678-1234-1234-1234-123456789012");
            shape.SculptType = 5;
            shape.ProjectionEntry = true;
            shape.ProjectionTextureUUID = new UUID("abcdefab-1234-1234-1234-123456789012");
            shape.ProjectionFOV = 1f;
            shape.ProjectionFocus = 2f;
            shape.ProjectionAmbiance = 0.5f;
            shape.ExtendedMeshFlags = 1;
            shape.RenderMaterials.AddMaterial(new RenderMaterial(new UUID("11111111-2222-3333-4444-555555555555"), new UUID("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee")));
            root.Shape = shape;
            SceneObjectGroup group = new SceneObjectGroup(root);
            m_scene.AddNewSceneObject(group, false);

            m_store.BulkStoreObjects(new[] { group });

            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT ExtraParams, Materials FROM primshapes WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", root.UUID.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        Assert.That(reader.Read(), Is.True, "the prim's shape row");
                        Assert.That(Convert.ToHexString((byte[])reader["ExtraParams"]), Is.EqualTo(
                            "051000100000008F1469020000803F00000040000040402000100000007F3FBF7F0000A0400000003F0000403F300011000000123456781234123412341234567890120540001C000000ABCDEFAB1234123412341234567890120000803F000000400000003F70000400000001000000"));
                        Assert.That(Convert.ToHexString((byte[])reader["Materials"]), Is.EqualTo(
                            "0A650A1209CE1FC254FCA9702711C49F0FA0D7CA9F7F124F0A12091111111122223333114444555555555555250000803F2D0000803F3A1209AAAAAAAABBBBCCCC11DDDDEEEEEEEEEEEE550000803F5D0000803F68FF0170FF0178FF018001FF01880133980101"));
                    }
                }
            }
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

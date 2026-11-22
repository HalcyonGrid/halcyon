using System;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Materials;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Framework;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A region's terrain PBR materials survive a store and a load (handoff brief 61 stage T1, region database upgrade 4, ADR 0043 point 1): four ids and four overrides in one row,
    /// no row meaning nothing, a row with a null id meaning no set (the overrides kept), a replace, a clear, a hostile blob read as none, the other regions' rows left alone, and
    /// <c>regionsettings</c> never touched.
    /// </summary>
    [TestFixture]
    public class TerrainMaterialsStoreTests
    {
        private MySQLDataStore m_store;

        [SetUp]
        public void SetUp()
        {
            m_store = new MySQLDataStore();
            m_store.Initialize(HalcyonDatabase.RegionConnectionString);
        }

        [TearDown]
        public void TearDown()
        {
            m_store.Dispose();
        }

        private static StoredTerrainMaterials Sample()
        {
            return new StoredTerrainMaterials
            {
                Materials = new[] { UUID.Random(), UUID.Random(), UUID.Random(), UUID.Random() },
                Overrides =
                {
                    new GltfOverride { Face = 0, BaseColorTransform = new GltfTextureTransform { Scale = new[] { 2f, 2f }, Offset = new[] { 0.5f, -0.5f }, Rotation = 1.25f } },
                    new GltfOverride { Face = 2, Roughness = 0.75f, BaseColorTexture = Guid.NewGuid() },
                },
            };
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

        [Test]
        public void ASetAndItsOverridesRoundTrip()
        {
            UUID region = UUID.Random();
            StoredTerrainMaterials sent = Sample();
            Assert.That(m_store.LoadTerrainMaterials(region), Is.Null, "no row: textures, as before");

            m_store.StoreTerrainMaterials(region, sent);
            StoredTerrainMaterials back = m_store.LoadTerrainMaterials(region);

            Assert.That(back, Is.Not.Null);
            Assert.That(back.HasMaterials, Is.True);
            Assert.That(back.Materials, Is.EqualTo(sent.Materials));
            Assert.That(back.Overrides, Is.EqualTo(sent.Overrides));
        }

        [Test]
        public void OverridesAreKeptWithNoSet()
        {
            UUID region = UUID.Random();
            StoredTerrainMaterials sent = new StoredTerrainMaterials { Overrides = Sample().Overrides };

            m_store.StoreTerrainMaterials(region, sent);
            StoredTerrainMaterials back = m_store.LoadTerrainMaterials(region);

            Assert.That(back.HasMaterials, Is.False);
            Assert.That(back.Materials, Is.Null);
            Assert.That(back.Overrides, Is.EqualTo(sent.Overrides));
        }

        [Test]
        public void ARowWithANullIdIsNoSetAndItsOverridesAreKept()
        {
            UUID region = UUID.Random();
            m_store.StoreTerrainMaterials(region, Sample());
            Execute("UPDATE region_terrain_materials SET material_3 = '00000000-0000-0000-0000-000000000000' WHERE region_id = @id", ("@id", region.ToString()));

            StoredTerrainMaterials back = m_store.LoadTerrainMaterials(region);

            Assert.That(back.HasMaterials, Is.False, "all four non-null or none");
            Assert.That(back.Overrides, Has.Count.EqualTo(2));
        }

        [Test]
        public void ASetWithNoOverridesWritesANullBlob()
        {
            UUID region = UUID.Random();
            m_store.StoreTerrainMaterials(region, new StoredTerrainMaterials { Materials = Sample().Materials });

            Assert.That(m_store.LoadTerrainMaterials(region).Overrides, Is.Empty);
        }

        [Test]
        public void AStoreReplacesTheWholeRow()
        {
            UUID region = UUID.Random();
            m_store.StoreTerrainMaterials(region, Sample());
            StoredTerrainMaterials second = new StoredTerrainMaterials { Materials = Sample().Materials };

            m_store.StoreTerrainMaterials(region, second);
            StoredTerrainMaterials back = m_store.LoadTerrainMaterials(region);

            Assert.That(back.Materials, Is.EqualTo(second.Materials));
            Assert.That(back.Overrides, Is.Empty, "the overrides of the first store are gone: a store writes the whole value");
        }

        [Test]
        public void AClearRemovesTheRowAndOnlyThatRegionsRow()
        {
            UUID region = UUID.Random();
            UUID other = UUID.Random();
            StoredTerrainMaterials kept = Sample();
            m_store.StoreTerrainMaterials(region, Sample());
            m_store.StoreTerrainMaterials(other, kept);

            m_store.ClearTerrainMaterials(region);

            Assert.That(m_store.LoadTerrainMaterials(region), Is.Null);
            Assert.That(m_store.LoadTerrainMaterials(other).Materials, Is.EqualTo(kept.Materials));
        }

        [Test]
        public void ACorruptBlobReadsAsNoOverridesAndTheSetIsKept()
        {
            UUID region = UUID.Random();
            StoredTerrainMaterials sent = Sample();
            m_store.StoreTerrainMaterials(region, sent);
            Execute("UPDATE region_terrain_materials SET overrides = @blob WHERE region_id = @id", ("@blob", new byte[] { 0x0A, 0xFF, 0x7F, 0x01 }), ("@id", region.ToString()));

            StoredTerrainMaterials back = m_store.LoadTerrainMaterials(region);

            Assert.That(back.Materials, Is.EqualTo(sent.Materials));
            Assert.That(back.Overrides, Is.Empty);
        }

        [Test]
        public void ASlotOfFourOrMoreInTheBlobIsDropped()
        {
            UUID region = UUID.Random();
            m_store.StoreTerrainMaterials(region, Sample());
            byte[] blob = StoredTerrainMaterials.EncodeOverrides(new[] { new GltfOverride { Face = 1, Roughness = 0.5f }, new GltfOverride { Face = 9, Roughness = 0.5f } });
            Execute("UPDATE region_terrain_materials SET overrides = @blob WHERE region_id = @id", ("@blob", blob), ("@id", region.ToString()));

            Assert.That(m_store.LoadTerrainMaterials(region).Overrides.Select(o => o.Face), Is.EqualTo(new uint[] { 1 }));
        }

        [Test]
        public void StoringTerrainMaterialsNeverTouchesTheLegacyTerrainTextures()
        {
            UUID region = UUID.Random();
            RegionSettings settings = m_store.LoadRegionSettings(region);
            UUID legacy = UUID.Random();
            settings.TerrainTexture1 = legacy;
            m_store.StoreRegionSettings(settings);

            m_store.StoreTerrainMaterials(region, Sample());

            Assert.That(m_store.LoadRegionSettings(region).TerrainTexture1, Is.EqualTo(legacy));
        }
    }
}

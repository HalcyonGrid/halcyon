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
    /// A prim's damage, damage type and health in the region database (handoff brief 123 item B6 stage 1, region upgrade 8, ADR scripting/0010 point 4), against MySQL: each survives a store and a load on
    /// the prim's own row (every prim of a linkset has its own), each column is NULL while the value is 0 (a prim that was never given any is NULL on every row, as a region of 10.0.x leaves it), a value
    /// that is set back to 0 is written back as NULL, and a row a region of 10.0.x wrote (the columns NULL) loads as 0. Run by <c>mise run test:integration</c>, filter <c>PrimDamageStoreTests</c>.
    /// </summary>
    [TestFixture]
    public class PrimDamageStoreTests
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
            m_scene = SceneHelper.CreateFullScene(9005, 1000, 1000);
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

        private static IList<(double? Damage, int? Type, double? Health)> Columns(UUID group)
        {
            List<(double?, int?, double?)> values = new List<(double?, int?, double?)>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT Damage, DamageType, Health FROM prims WHERE SceneGroupID = @g ORDER BY (UUID = SceneGroupID) DESC, LinkNumber";
                    command.Parameters.AddWithValue("@g", group.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            values.Add((reader.IsDBNull(0) ? (double?)null : reader.GetDouble(0), reader.IsDBNull(1) ? (int?)null : reader.GetInt32(1), reader.IsDBNull(2) ? (double?)null : reader.GetDouble(2)));
                    }
                }
            }
            return values;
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
        public void TheThreeValuesSurviveAStoreAndALoadOnEachPrimsOwnRow()
        {
            SceneObjectGroup group = Group(3);
            SceneObjectPart[] parts = group.GetParts().OrderBy(p => p.LinkNum).ToArray();
            parts[0].Damage = 25.5f; parts[0].DamageType = 5; parts[0].Health = 300f;
            parts[1].Damage = -40f; parts[1].DamageType = -1;
            parts[2].Health = 0.25f;

            m_store.BulkStoreObjects(new[] { group });

            var columns = Columns(group.UUID);
            Assert.That(columns, Has.Count.EqualTo(3));
            Assert.That(columns[0], Is.EqualTo(((double?)25.5, (int?)5, (double?)300.0)));
            Assert.That(columns[1], Is.EqualTo(((double?)-40.0, (int?)-1, (double?)null)), "a value that is 0 is NULL");
            Assert.That(columns[2], Is.EqualTo(((double?)null, (int?)null, (double?)0.25)));

            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            SceneObjectPart[] loaded = back.GetParts().OrderBy(p => p.LinkNum).ToArray();
            Assert.That((loaded[0].Damage, loaded[0].DamageType, loaded[0].Health), Is.EqualTo((25.5f, 5, 300f)));
            Assert.That((loaded[1].Damage, loaded[1].DamageType, loaded[1].Health), Is.EqualTo((-40f, -1, 0f)));
            Assert.That((loaded[2].Damage, loaded[2].DamageType, loaded[2].Health), Is.EqualTo((0f, 0, 0.25f)));
        }

        [Test]
        public void APrimThatWasNeverGivenAnyIsNullOnEveryRowAndLoadsWithZero()
        {
            SceneObjectGroup group = Group(2);

            m_store.BulkStoreObjects(new[] { group });

            Assert.That(Columns(group.UUID), Is.All.EqualTo(((double?)null, (int?)null, (double?)null)));
            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            Assert.That(back.GetParts().Select(p => (p.Damage, p.DamageType, p.Health)), Is.All.EqualTo((0f, 0, 0f)));
        }

        [Test]
        public void AValueThatIsSetBackToZeroIsWrittenBackAsNull()
        {
            SceneObjectGroup group = Group(1);
            group.RootPart.Damage = 10f; group.RootPart.DamageType = 3; group.RootPart.Health = 50f;
            m_store.BulkStoreObjects(new[] { group });
            group.RootPart.Damage = 0f; group.RootPart.DamageType = 0; group.RootPart.Health = 0f;

            m_store.BulkStoreObjects(new[] { group });

            Assert.That(Columns(group.UUID).Single(), Is.EqualTo(((double?)null, (int?)null, (double?)null)));
        }

        [Test]
        public void ARowARegionOfTenZeroWroteHasTheColumnsNullAndLoadsAsZeroAndAValueOnItIsRead()
        {
            SceneObjectGroup group = Group(1);
            m_store.BulkStoreObjects(new[] { group });
            Execute("UPDATE prims SET Damage = NULL, DamageType = NULL, Health = NULL WHERE UUID = @u", ("@u", group.UUID.ToString()));
            SceneObjectPart part = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID).RootPart;
            Assert.That((part.Damage, part.DamageType, part.Health), Is.EqualTo((0f, 0, 0f)));

            Execute("UPDATE prims SET Damage = 99.5, DamageType = 12, Health = 7 WHERE UUID = @u", ("@u", group.UUID.ToString()));
            part = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID).RootPart;
            Assert.That((part.Damage, part.DamageType, part.Health), Is.EqualTo((99.5f, 12, 7f)));
        }
    }
}

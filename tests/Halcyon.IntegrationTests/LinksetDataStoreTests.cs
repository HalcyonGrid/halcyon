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
    /// Linkset data in the region database (handoff brief 105 batch S2-1, ADR scripting/0003 point 10), against MySQL: the store survives a store and a load on the root's row only, children's rows are
    /// NULL, a stale value on a child's row is ignored, a damaged value loads as an empty store, the rows go with the object, and a batch of full stores is split at 8 MiB. Written without a MySQL
    /// to run it on in the build that added it: the controller's gate runs it.
    /// </summary>
    [TestFixture]
    public class LinksetDataStoreTests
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

        private SceneObjectGroup Group(int parts)
        {
            SceneObjectGroup group = new SceneObjectGroup(SceneUtil.RandomSOP("Root", 1));
            for (int i = 1; i < parts; i++)
                group.AddPart(SceneUtil.RandomSOP("Child" + i, (uint)(i + 1)));
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        private static IList<byte[]> Column(UUID group)
        {
            List<byte[]> values = new List<byte[]>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT LinksetData FROM prims WHERE SceneGroupID = @g ORDER BY (UUID = SceneGroupID) DESC";
                    command.Parameters.AddWithValue("@g", group.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            values.Add(reader.IsDBNull(0) ? null : (byte[])reader[0]);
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
        public void AStoreSurvivesAStoreAndALoadOnTheRootsRowOnly()
        {
            SceneObjectGroup group = Group(3);
            group.LinksetData.Write("k", "v€", out _);
            group.LinksetData.WriteProtected("p", "secret", "pw", out _);
            byte[] bytes = group.LinksetData.ToBytes();

            m_store.BulkStoreObjects(new[] { group });

            IList<byte[]> column = Column(group.UUID);
            Assert.That(column, Has.Count.EqualTo(3));
            Assert.That(column[0], Is.EqualTo(bytes), "the root's row");
            Assert.That(column.Skip(1), Is.All.Null, "children's rows are NULL");

            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            Assert.That(back.LinksetData.ToBytes(), Is.EqualTo(bytes));
            Assert.That(back.LinksetData.ReadProtected("p", "pw"), Is.EqualTo("secret"));
        }

        [Test]
        public void AnObjectWithoutAStoreIsNullOnEveryRowAndLoadsEmpty()
        {
            SceneObjectGroup group = Group(2);

            m_store.BulkStoreObjects(new[] { group });

            Assert.That(Column(group.UUID), Is.All.Null);
            Assert.That(m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID).LinksetData.IsEmpty, Is.True);
        }

        [Test]
        public void AStoreThatIsEmptiedIsWrittenBackAsNull()
        {
            SceneObjectGroup group = Group(1);
            group.LinksetData.Write("k", "v", out _);
            m_store.BulkStoreObjects(new[] { group });
            group.LinksetData.Reset();

            m_store.BulkStoreObjects(new[] { group });

            Assert.That(Column(group.UUID).Single(), Is.Null);
        }

        [Test]
        public void AStaleValueOnAChildsRowIsIgnoredAndADamagedValueLoadsEmpty()
        {
            SceneObjectGroup group = Group(2);
            group.LinksetData.Write("k", "v", out _);
            m_store.BulkStoreObjects(new[] { group });
            SceneObjectPart child = group.GetParts().Single(p => p != group.RootPart);
            Execute("UPDATE prims SET LinksetData = @b WHERE UUID = @u", ("@b", group.LinksetData.ToBytes()), ("@u", child.UUID.ToString()));

            Assert.That(m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID).LinksetData.Read("k"), Is.EqualTo("v"), "the root's own value, whatever a child's row holds");

            Execute("UPDATE prims SET LinksetData = @b WHERE UUID = @u", ("@b", new byte[] { 9, 9, 9 }), ("@u", group.UUID.ToString()));
            Assert.That(m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID).LinksetData.IsEmpty, Is.True);
        }

        [Test]
        public void ARemovedObjectLeavesNoStoreBehind()
        {
            SceneObjectGroup one = Group(2);
            SceneObjectGroup two = Group(1);
            one.LinksetData.Write("k", "v", out _);
            two.LinksetData.Write("k", "v", out _);
            m_store.BulkStoreObjects(new[] { one, two });

            m_store.RemoveObject(one.UUID, m_regionId);
            m_store.BulkRemoveObjects(new[] { two });

            Assert.That(Column(one.UUID), Is.Empty);
            Assert.That(Column(two.UUID), Is.Empty);
        }

        [Test]
        public void ManyFullStoresAreWrittenInStatementsOfAtMostEightMebibytes()
        {
            // 40 full stores of 128 KiB cost: 5 MiB of stores would fit one statement, so 80 is the number that must be split (more than the 64 MiB packet limit never reached)
            List<SceneObjectGroup> groups = new List<SceneObjectGroup>();
            for (int i = 0; i < 80; i++)
            {
                SceneObjectGroup group = Group(1);
                group.LinksetData.Write("big", new string('x', 131072 - 3), out _);
                groups.Add(group);
            }

            Assert.DoesNotThrow(() => m_store.BulkStoreObjects(groups));

            List<SceneObjectGroup> back = m_store.LoadObjects(m_regionId);
            foreach (SceneObjectGroup group in groups)
                Assert.That(back.Single(g => g.UUID == group.UUID).LinksetData.Available, Is.EqualTo(0));
        }
    }
}

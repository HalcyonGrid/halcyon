using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
    /// The rez origin in the region database (handoff brief 105 batch S1-4), against MySQL: the rezzer's key and the start string survive a store and a load on the root's row only, children's rows
    /// are NULL, a stale value on a child's row is ignored, damaged values load as none, and an object with no origin is NULL on every row. Written without a MySQL to run it on in the build that
    /// added it: the controller's gate runs it (<c>mise run test:integration</c>, filter <c>RezOriginStoreTests|LinksetDataStoreTests</c>).
    /// </summary>
    [TestFixture]
    public class RezOriginStoreTests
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
            m_scene = SceneHelper.CreateFullScene(9001, 1000, 1000);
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

        private static IList<(byte[] Rezzer, byte[] Start)> Columns(UUID group)
        {
            List<(byte[], byte[])> values = new List<(byte[], byte[])>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT RezzerKey, StartString FROM prims WHERE SceneGroupID = @g ORDER BY (UUID = SceneGroupID) DESC";
                    command.Parameters.AddWithValue("@g", group.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            values.Add((reader.IsDBNull(0) ? null : (byte[])reader[0], reader.IsDBNull(1) ? null : (byte[])reader[1]));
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
        public void TheOriginSurvivesAStoreAndALoadOnTheRootsRowOnly()
        {
            SceneObjectGroup group = Group(3);
            UUID rezzer = UUID.Random();
            string start = "start \U0001F600 with trailing space   ";
            group.SetRezOrigin(rezzer, start);

            m_store.BulkStoreObjects(new[] { group });

            var columns = Columns(group.UUID);
            Assert.That(columns, Has.Count.EqualTo(3));
            Assert.That(columns[0].Rezzer, Is.EqualTo(rezzer.GetBytes()), "the root's row");
            Assert.That(columns[0].Start, Is.EqualTo(Encoding.UTF8.GetBytes(start)), "bytes, so no collation can fold or trim the string");
            Assert.That(columns.Skip(1).Select(c => c.Rezzer), Is.All.Null, "children's rows are NULL");
            Assert.That(columns.Skip(1).Select(c => c.Start), Is.All.Null);

            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            Assert.That(back.RezzerId, Is.EqualTo(rezzer));
            Assert.That(back.StartString, Is.EqualTo(start));
        }

        [Test]
        public void AnObjectWithNoOriginIsNullOnEveryRowAndLoadsWithNone()
        {
            SceneObjectGroup group = Group(2);

            m_store.BulkStoreObjects(new[] { group });

            Assert.That(Columns(group.UUID).Select(c => c.Rezzer), Is.All.Null);
            Assert.That(Columns(group.UUID).Select(c => c.Start), Is.All.Null);
            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            Assert.That(back.RezzerId, Is.EqualTo(UUID.Zero));
            Assert.That(back.StartString, Is.EqualTo(string.Empty));
        }

        [Test]
        public void AnOriginThatIsClearedIsWrittenBackAsNull()
        {
            SceneObjectGroup group = Group(1);
            group.SetRezOrigin(UUID.Random(), "s");
            m_store.BulkStoreObjects(new[] { group });
            group.SetRezOrigin(UUID.Zero, null);

            m_store.BulkStoreObjects(new[] { group });

            Assert.That(Columns(group.UUID).Single().Rezzer, Is.Null);
            Assert.That(Columns(group.UUID).Single().Start, Is.Null);
        }

        [Test]
        public void AStaleValueOnAChildsRowIsIgnoredAndDamagedValuesLoadAsNone()
        {
            SceneObjectGroup group = Group(2);
            UUID rezzer = UUID.Random();
            group.SetRezOrigin(rezzer, "s");
            m_store.BulkStoreObjects(new[] { group });
            SceneObjectPart child = group.GetParts().Single(p => p != group.RootPart);
            Execute("UPDATE prims SET RezzerKey = @k, StartString = @s WHERE UUID = @u", ("@k", UUID.Random().GetBytes()), ("@s", Encoding.UTF8.GetBytes("child")), ("@u", child.UUID.ToString()));

            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            Assert.That(back.RezzerId, Is.EqualTo(rezzer), "the root's own value, whatever a child's row holds");
            Assert.That(back.StartString, Is.EqualTo("s"));

            Execute("UPDATE prims SET StartString = @s WHERE UUID = @u", ("@s", new byte[] { 0xFF, 0xFE }), ("@u", group.UUID.ToString()));
            Assert.That(m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID).StartString, Is.EqualTo(string.Empty));
            Execute("UPDATE prims SET RezzerKey = @k WHERE UUID = @u", ("@k", new byte[7]), ("@u", group.UUID.ToString()));
            Assert.That(m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID).RezzerId, Is.EqualTo(UUID.Zero));
        }

        [Test]
        public void AStartStringWiderThanTheColumnIsNeverWritten()
        {
            SceneObjectGroup group = Group(1);
            group.SetRezOrigin(UUID.Random(), new string('x', 5000));   // cut to 1024 bytes before it is stored

            Assert.DoesNotThrow(() => m_store.BulkStoreObjects(new[] { group }));

            Assert.That(Columns(group.UUID).Single().Start.Length, Is.EqualTo(1024));
        }
    }
}

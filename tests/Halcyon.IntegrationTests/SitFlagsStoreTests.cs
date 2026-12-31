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
    /// The sit flags of a prim are four new bits of the server flags the region database stores (ADR scripting/0008 point 8): <c>prims.ServerFlags</c>, an <c>int</c> that 10.1.0's writer now names. The column holds
    /// every bit but the two sit target bits, so a bit that a later minor defines survives a save by this build. No column, table or upgrade is added.
    /// </summary>
    [TestFixture]
    public class SitFlagsStoreTests
    {
        private const uint TheFourBits = 0x200 | 0x400 | 0x1000 | 0x2000;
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

        private SceneObjectGroup Group()
        {
            SceneObjectGroup group = new SceneObjectGroup(SceneUtil.RandomSOP("Root", 1));
            group.RootPart.SetSitTarget(true, new Vector3(0f, 0f, 0.5f), Quaternion.Identity, false);
            group.RootPart.SetSitFlags(0x4 | 0x10 | 0x20);   // allow-unsit off, scripted only, no collide, no damage
            SceneObjectPart child = SceneUtil.RandomSOP("Child", 2);
            group.AddPart(child);
            child.SetSitFlags(0x2 | 0x20);
            m_scene.AddNewSceneObject(group, false);
            return group;
        }

        /// <summary>The ServerFlags column of the object's prims: the root's first, then the others.</summary>
        private static List<long> StoredFlags(UUID group)
        {
            List<long> values = new List<long>();
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT ServerFlags FROM prims WHERE SceneGroupID = @g ORDER BY (UUID = SceneGroupID) DESC";
                    command.Parameters.AddWithValue("@g", group.ToString());
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                            values.Add(System.Convert.ToInt64(reader[0]));
                    }
                }
            }
            return values;
        }

        [Test]
        public void AllFourBitsSurviveAStoreAndALoadAndLiveInTheExistingColumn()
        {
            SceneObjectGroup group = Group();

            m_store.BulkStoreObjects(new[] { group });

            List<long> stored = StoredFlags(group.UUID);
            Assert.That(stored, Has.Count.EqualTo(2));
            Assert.That((uint)stored[0] & TheFourBits, Is.EqualTo(TheFourBits), "in prims.ServerFlags, the column that was always there");
            Assert.That((uint)stored[1] & TheFourBits, Is.EqualTo(0x2000u), "each prim has its own");
            Assert.That(stored[0] & 3, Is.EqualTo(0), "the two sit target bits are not written, as before: the target's own columns say whether it is active");
            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            Assert.That(back.RootPart.SitFlags, Is.EqualTo(0x4 | 0x10 | 0x20));
            Assert.That(back.RootPart.SitTargetActive, Is.True, "the sit target bits are as they were");
            Assert.That(back.GetParts().Single(p => p.UUID != back.RootPart.UUID).SitFlags, Is.EqualTo(0x2 | 0x20));
        }

        [Test]
        public void ABitALaterMinorDefinesSurvivesAStoreAndALoadIncludingTheHighBitOfTheSignedColumn()
        {
            SceneObjectGroup group = Group();
            group.RootPart.ServerFlags |= 0x4000u | 0x8000_0000u;

            m_store.BulkStoreObjects(new[] { group });

            Assert.That((uint)(int)StoredFlags(group.UUID)[0] & (0x4000u | 0x8000_0000u), Is.EqualTo(0x4000u | 0x8000_0000u), "written as the column's own bit pattern");
            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            Assert.That(back.RootPart.ServerFlags & (0x4000u | 0x8000_0000u), Is.EqualTo(0x4000u | 0x8000_0000u), "and read back");
            Assert.That(back.RootPart.SitFlags, Is.EqualTo(0x4 | 0x10 | 0x20), "the sit flags are as they were");
        }

        [Test]
        public void TheThreeRezBitsOfTheCollisionRulesSurviveAStoreAndALoadInTheSameColumn()
        {
            SceneObjectGroup group = Group();
            group.RootPart.DieOnCollide = true;
            group.RootPart.NoCollideOwner = true;
            group.RootPart.NoCollideFamily = true;

            m_store.BulkStoreObjects(new[] { group });

            Assert.That((uint)StoredFlags(group.UUID)[0] & (0x10000u | 0x20000u | 0x40000u), Is.EqualTo(0x10000u | 0x20000u | 0x40000u), "in prims.ServerFlags, with the sit flags");
            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);
            Assert.That((back.RootPart.DieOnCollide, back.RootPart.NoCollideOwner, back.RootPart.NoCollideFamily), Is.EqualTo((true, true, true)), "and read back");
            Assert.That(back.RootPart.SitFlags, Is.EqualTo(0x4 | 0x10 | 0x20), "the sit flags are as they were");
        }

        [Test]
        public void AnObjectStoredBeforeTheFlagsLoadsAllowingStanding()
        {
            SceneObjectGroup group = new SceneObjectGroup(SceneUtil.RandomSOP("Plain", 1));
            m_scene.AddNewSceneObject(group, false);
            m_store.BulkStoreObjects(new[] { group });

            SceneObjectGroup back = m_store.LoadObjects(m_regionId).Single(g => g.UUID == group.UUID);

            Assert.That(back.RootPart.SitFlags, Is.EqualTo(0x2), "the clear bit means allowed: no back-fill is needed");
        }
    }
}

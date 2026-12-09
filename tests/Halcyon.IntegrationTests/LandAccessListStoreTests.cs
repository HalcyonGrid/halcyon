using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A parcel's pass and ban lists in the region database (handoff brief 123 item L1, region upgrade 7, ADR 0047), against MySQL: an entry keeps the time it expires across a store and a load
    /// (<c>landaccesslist.Expires</c>, seconds since 1970 UTC, NULL for an entry that does not expire), an entry that has expired is neither written nor loaded, and an entry a region of 10.0.x wrote (the three old
    /// columns, no time) loads as one that does not expire. Run by <c>mise run test:integration</c>, filter <c>LandAccessListStoreTests</c>.
    /// </summary>
    [TestFixture]
    public class LandAccessListStoreTests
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
            m_scene = SceneHelper.CreateFullScene(9004, 1000, 1000);
            m_regionId = UUID.Random();
            m_scene.RegionInfo.RegionID = m_regionId;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_store.Dispose();
        }

        private LandObject Parcel()
        {
            LandObject parcel = new LandObject(UUID.Random(), false, m_scene);
            parcel.landData.GlobalID = UUID.Random();
            parcel.landData.LocalID = 1;
            parcel.landData.Name = "Lists parcel";
            parcel.landData.Bitmap = new byte[512];
            return parcel;
        }

        private static string Scalar(string sql, params (string, object)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = sql;
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    return Convert.ToString(command.ExecuteScalar());
                }
            }
        }

        private LandData Loaded(UUID parcel)
        {
            return m_store.LoadLandObjects(m_regionId).Single(l => l.GlobalID == parcel);
        }

        [Test]
        public void AnEntryKeepsItsTimeThroughAStoreAndALoadAndAnEntryWithNoneStaysWithNone()
        {
            LandObject parcel = Parcel();
            UUID timed = UUID.Random(), forGood = UUID.Random(), guest = UUID.Random();
            DateTime expires = DateTime.UtcNow.AddHours(5);
            parcel.landData.SetAccessEntry(timed, AccessList.Ban, expires);
            parcel.landData.SetAccessEntry(forGood, AccessList.Ban, default(DateTime));
            parcel.landData.SetAccessEntry(guest, AccessList.Access, expires);

            m_store.StoreLandObject(parcel);

            List<ParcelAccessEntry> back = Loaded(parcel.landData.GlobalID).ParcelAccessList;
            Assert.That(back, Has.Count.EqualTo(3));
            Assert.That(LandData.AccessExpiryUtc(back.Single(e => e.AgentID == timed && e.Flags == AccessList.Ban)), Is.EqualTo(expires).Within(TimeSpan.FromSeconds(1)));
            Assert.That(back.Single(e => e.AgentID == forGood).Time, Is.EqualTo(new DateTime()), "no time: it does not expire");
            Assert.That(LandData.AccessExpiryUtc(back.Single(e => e.AgentID == guest && e.Flags == AccessList.Access)), Is.EqualTo(expires).Within(TimeSpan.FromSeconds(1)));
            Assert.That(Scalar("SELECT COUNT(*) FROM landaccesslist WHERE LandUUID = @id AND Expires IS NULL", ("@id", parcel.landData.GlobalID.ToString())), Is.EqualTo("1"), "NULL for the one that does not expire");
        }

        [Test]
        public void AnEntryThatHasExpiredIsNeitherWrittenNorLoaded()
        {
            LandObject parcel = Parcel();
            UUID gone = UUID.Random(), live = UUID.Random();
            parcel.landData.ParcelAccessList.Add(new ParcelAccessEntry { AgentID = gone, Flags = AccessList.Ban, Time = DateTime.UtcNow.AddMinutes(-5) });
            parcel.landData.SetAccessEntry(live, AccessList.Ban, DateTime.UtcNow.AddHours(1));

            m_store.StoreLandObject(parcel);

            Assert.That(Scalar("SELECT COUNT(*) FROM landaccesslist WHERE LandUUID = @id", ("@id", parcel.landData.GlobalID.ToString())), Is.EqualTo("1"), "not written");

            // and one that ran out while the region was down
            Scalar("INSERT INTO landaccesslist (LandUUID, AccessUUID, Flags, Expires) VALUES (@land, @agent, 2, @expires)",
                ("@land", parcel.landData.GlobalID.ToString()), ("@agent", UUID.Random().ToString()), ("@expires", DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds()));
            List<ParcelAccessEntry> back = Loaded(parcel.landData.GlobalID).ParcelAccessList;
            Assert.That(back.Select(e => e.AgentID), Is.EqualTo(new[] { live }), "not loaded");
        }

        [Test]
        public void AnEntryARegionOfTenPointZeroWroteWithNoTimeLoadsAsOneThatDoesNotExpire()
        {
            LandObject parcel = Parcel();
            m_store.StoreLandObject(parcel);
            UUID agent = UUID.Random();
            Scalar("INSERT INTO landaccesslist (LandUUID, AccessUUID, Flags) VALUES (@land, @agent, 2)", ("@land", parcel.landData.GlobalID.ToString()), ("@agent", agent.ToString()));

            ParcelAccessEntry entry = Loaded(parcel.landData.GlobalID).ParcelAccessList.Single();

            Assert.That(entry.AgentID, Is.EqualTo(agent));
            Assert.That(entry.Flags, Is.EqualTo(AccessList.Ban));
            Assert.That(entry.Time, Is.EqualTo(new DateTime()));
        }

        [Test]
        public void AScriptedBanThatWentThroughTheLandUpdateIsStoredWithItsTime()
        {
            LandObject parcel = Parcel();
            UUID agent = UUID.Random();
            DateTime expires = DateTime.UtcNow.AddHours(3);

            LandData changed = parcel.landData.Copy();
            changed.SetAccessEntry(agent, AccessList.Ban, expires);
            parcel.landData = changed;
            m_store.StoreLandObject(parcel);

            ParcelAccessEntry back = Loaded(parcel.landData.GlobalID).ParcelAccessList.Single();
            Assert.That(back.AgentID, Is.EqualTo(agent));
            Assert.That(LandData.AccessExpiryUtc(back), Is.EqualTo(expires).Within(TimeSpan.FromSeconds(1)), "a reload does not make a timed ban one that does not expire");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Search;
using Halcyon.Region.CoreModules.World.Land;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A grid that keeps its region tables (<c>land</c>, <c>regionsettings</c>) in a database of their own, apart from the core database, and has not filled the core <c>RdbHosts</c> table:
    /// the parcel lookups and the places search read the region database the region itself stores in (<c>storage_connection_string</c>), never the core database, which has no <c>land</c> table.
    /// Against the real MySQL, with the core and the region database as two schemas.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class RegionTablesOutsideTheCoreDatabaseTests
    {
        private sealed class RecordingClient : MockClientAPI, IClientAPI
        {
            public List<DirPlacesReplyData> Places = new List<DirPlacesReplyData>();

            void IClientAPI.SendDirPlacesReply(UUID queryID, DirPlacesReplyData[] data) { Places.AddRange(data); }
        }

        private static void Exec(string connection, string sql)
        {
            using (MySqlConnection c = new MySqlConnection(connection))
            {
                c.Open();
                using (MySqlCommand command = new MySqlCommand(sql, c))
                    command.ExecuteNonQuery();
            }
        }

        private static ConfigSource Config()
        {
            ConfigSource config = new ConfigSource();
            IConfig startup = config.AddConfig("Startup");
            startup.Set("core_connection_string", HalcyonDatabase.CoreConnectionString);
            startup.Set("storage_connection_string", HalcyonDatabase.RegionConnectionString);
            return config;
        }

        private readonly string m_tag = "_Rtc" + Guid.NewGuid().ToString("N").Substring(0, 8);
        private readonly UUID m_parcel = UUID.Random();
        private Scene m_scene;

        [SetUp]
        public void SetUp()
        {
            // No region database host is registered: the lookups have nowhere to go but the region's own database.
            Exec(HalcyonDatabase.CoreConnectionString, "DELETE FROM RdbHosts");
            m_scene = SceneHelper.CreateFullScene(9293, 1000, 1000);
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            Exec(HalcyonDatabase.RegionConnectionString, "DELETE FROM land WHERE Name LIKE '" + m_tag + "%'");
            Exec(HalcyonDatabase.RegionConnectionString, "DELETE FROM land WHERE UUID = '" + m_parcel + "'");
            Exec(HalcyonDatabase.CoreConnectionString, "DELETE FROM regions WHERE uuid = '" + m_scene.RegionInfo.RegionID + "'");
        }

        [Test]
        public void AParcelLookupReadsTheRegionDatabaseWhenNoRegionDatabaseHostIsRegistered()
        {
            LandManagementModule land = new LandManagementModule();
            land.Initialize(m_scene, Config());
            land.NoLandDataFromStorage();
            ILandObject defaultParcel = land.GetLandObject(128, 128);
            Assert.That(defaultParcel, Is.Not.Null, "the region has its default parcel");
            Exec(HalcyonDatabase.RegionConnectionString, "INSERT INTO land (UUID, RegionUUID, LocalLandID, Name, Description) VALUES ('" + m_parcel + "', '" + m_scene.RegionInfo.RegionID + "', " + defaultParcel.landData.LocalID + ", '" + m_tag + "Lookup', 'a place')");

            MethodInfo query = typeof(LandManagementModule).GetMethod("QueryParcelID", BindingFlags.Instance | BindingFlags.NonPublic);
            object found = null;
            Assert.DoesNotThrow(() => found = query.Invoke(land, new object[] { m_parcel }), "the lookup does not read a land table of the core database");
            Assert.That(found, Is.Not.Null, "the parcel row in the region database is found");
        }

        [Test]
        public void ThePlacesSearchReadsTheRegionDatabaseWhenNoRegionDatabaseHostIsRegistered()
        {
            Exec(HalcyonDatabase.RegionConnectionString, "INSERT INTO land (UUID, RegionUUID, Name, Description, Area, SalePrice, LandFlags, Category) VALUES ('" + m_parcel + "', '" + m_scene.RegionInfo.RegionID + "', '" + m_tag + "Search', 'a place', 1024, 0, " + (uint)ParcelFlags.ShowDirectory + ", 0)");
            Exec(HalcyonDatabase.CoreConnectionString, "INSERT INTO regions (uuid, regionHandle, regionName) VALUES ('" + m_scene.RegionInfo.RegionID + "', " + (0x7100000000L + (Math.Abs(m_tag.GetHashCode()) % 1000000) * 256) + ", '" + m_tag + "')");

            AvatarSearchModule search = new AvatarSearchModule();
            search.Initialize(m_scene, Config());
            try
            {
                RecordingClient client = new RecordingClient { AgentId = UUID.Random(), Scene = m_scene };
                search.DirPlacesQuery(client, UUID.Random(), m_tag, 0, 0, string.Empty, 0);
                Assert.That(client.Places.Where(p => p.parcelID == m_parcel).Select(p => p.name), Is.EqualTo(new[] { m_tag + "Search" }));
            }
            finally
            {
                search.Close();
            }
        }
    }
}

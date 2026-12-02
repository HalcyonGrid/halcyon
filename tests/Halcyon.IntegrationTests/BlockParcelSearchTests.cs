using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.Search;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using DirFindFlags = LibreMetaverse.DirectoryManager.DirFindFlags;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The region's "Block Land Show in Search" switch (<c>block_parcel_search</c> of <c>DispatchRegionInfo</c>, <c>RegionSettings.BlockShowInSearch</c>, the <c>regionsettings.block_show_in_search</c> column; brief 20
    /// session C review): it was stored and announced to the viewer and never enforced. Now the places and land searches leave out the parcels of a region that has it, read from the region's database at each
    /// query, so a change is seen at once and by every region of the grid (the search is grid wide). Against the real MySQL, through the search module's own handlers.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class BlockParcelSearchTests
    {
        private sealed class RecordingClient : MockClientAPI, IClientAPI
        {
            public List<DirPlacesReplyData> Places = new List<DirPlacesReplyData>();
            public List<DirLandReplyData> Land = new List<DirLandReplyData>();

            void IClientAPI.SendDirPlacesReply(UUID queryID, DirPlacesReplyData[] data) { Places.AddRange(data); }

            void IClientAPI.SendDirLandReply(UUID queryID, DirLandReplyData[] data) { Land.AddRange(data); }
        }

        private Scene m_scene;
        private AvatarSearchModule m_module;
        private RecordingClient m_client;
        // The names sort by the collation and a search lists at most 100 parcels: a leading underscore sorts before every letter and digit, so what an earlier fixture left behind cannot push these out of the first 100.
        private readonly string m_tag = "_Blk" + Guid.NewGuid().ToString("N").Substring(0, 8);
        private long m_rdbHostRow;
        private readonly UUID m_openRegion = UUID.Random(), m_blockedRegion = UUID.Random(), m_noSettingsRegion = UUID.Random();
        private readonly UUID m_openParcel = UUID.Random(), m_blockedParcel = UUID.Random(), m_noSettingsParcel = UUID.Random();
        private const uint ShowDirectoryAndForSale = (uint)(ParcelFlags.ShowDirectory | ParcelFlags.ForSale);

        private static long Exec(string connection, string sql)
        {
            using (MySqlConnection c = new MySqlConnection(connection))
            {
                c.Open();
                using (MySqlCommand command = new MySqlCommand(sql, c))
                {
                    command.ExecuteNonQuery();
                    return command.LastInsertedId;
                }
            }
        }

        private string RegionIds
        {
            get { return "'" + m_openRegion + "', '" + m_blockedRegion + "', '" + m_noSettingsRegion + "'"; }
        }

        [SetUp]
        public void SetUp()
        {
            string region = HalcyonDatabase.RegionConnectionString;
            // A parcel in a region that does not block, one in a region that does, and one whose region has no settings row at all (older data): the third is listed, as before.
            Exec(region, "INSERT INTO regionsettings (regionUUID, block_show_in_search, maturity) VALUES ('" + m_openRegion + "', 0, 0), ('" + m_blockedRegion + "', 1, 0)");
            foreach ((UUID parcel, UUID owner, string name) in new[] { (m_openParcel, m_openRegion, "Open"), (m_blockedParcel, m_blockedRegion, "Blocked"), (m_noSettingsParcel, m_noSettingsRegion, "NoSettings") })
                Exec(region, "INSERT INTO land (UUID, RegionUUID, Name, Description, Area, SalePrice, LandFlags, Category) VALUES ('" + parcel + "', '" + owner + "', '" + m_tag + name + "', 'a place', 1024, 100, " + ShowDirectoryAndForSale + ", 0)");

            // The search keeps a parcel only when its region is in the core `regions` table, unless that table is empty (then it filters nothing): whatever an earlier fixture left there, these three regions have to be in it.
            long handle = 0x7000000000L + (Math.Abs(m_tag.GetHashCode()) % 1000000) * 256;
            foreach (UUID id in new[] { m_openRegion, m_blockedRegion, m_noSettingsRegion })
                Exec(HalcyonDatabase.CoreConnectionString, "INSERT INTO regions (uuid, regionHandle, regionName) VALUES ('" + id + "', " + (handle++) + ", '" + m_tag + id.ToString().Substring(0, 8) + "')");

            // Only this fixture's own row of RdbHosts, and removed by its id.
            m_rdbHostRow = Exec(HalcyonDatabase.CoreConnectionString, "INSERT INTO RdbHosts (host_name) VALUES ('" + new MySqlConnectionStringBuilder(region).Server + "')");

            ConfigSource config = new ConfigSource();
            IConfig startup = config.AddConfig("Startup");
            startup.Set("core_connection_string", HalcyonDatabase.CoreConnectionString);
            MySqlConnectionStringBuilder builder = new MySqlConnectionStringBuilder(region);
            startup.Set("rdb_connection_template", "Data Source={0};Port=" + builder.Port + ";User ID=root;Password=halcyon-test;Database=" + builder.Database + ";Pooling=True;");

            m_scene = SceneHelper.CreateFullScene(9291, 1000, 1000);
            m_module = new AvatarSearchModule();
            m_module.Initialize(m_scene, config);
            m_client = new RecordingClient { AgentId = UUID.Random(), Scene = m_scene };
        }

        [TearDown]
        public void TearDown()
        {
            m_module.Close();
            SceneHelper.TearDownScene(m_scene);
            string region = HalcyonDatabase.RegionConnectionString;
            Exec(region, "DELETE FROM land WHERE Name LIKE '" + m_tag + "%'");
            Exec(region, "DELETE FROM regionsettings WHERE regionUUID IN (" + RegionIds + ")");
            Exec(HalcyonDatabase.CoreConnectionString, "DELETE FROM regions WHERE uuid IN (" + RegionIds + ")");
            Exec(HalcyonDatabase.CoreConnectionString, "DELETE FROM RdbHosts WHERE id = " + m_rdbHostRow);
        }

        private List<string> PlacesFound()
        {
            m_client.Places.Clear();
            m_module.DirPlacesQuery(m_client, UUID.Random(), m_tag, 0, 0, string.Empty, 0);
            return m_client.Places.Where(p => p.parcelID != UUID.Zero).Select(p => p.name.Substring(m_tag.Length)).OrderBy(n => n).ToList();
        }

        private List<string> LandFound()
        {
            m_client.Land.Clear();
            m_module.DirLandQuery(m_client, UUID.Random(), (uint)(DirFindFlags.IncludePG | DirFindFlags.NameSort | DirFindFlags.SortAsc), 0, 0, 0, 0);
            return m_client.Land.Where(p => p.name != null && p.name.StartsWith(m_tag, StringComparison.Ordinal)).Select(p => p.name.Substring(m_tag.Length)).OrderBy(n => n).ToList();
        }

        [Test]
        public void ThePlacesSearchLeavesOutTheParcelsOfARegionThatBlocksAndListsTheOthers()
        {
            Assert.That(PlacesFound(), Is.EqualTo(new[] { "NoSettings", "Open" }), "the blocked region's parcel is not listed; a region with no settings row is listed as before");
        }

        [Test]
        public void TheLandSearchLeavesOutTheParcelsOfARegionThatBlocks()
        {
            Assert.That(LandFound(), Is.EqualTo(new[] { "Open" }), "(a parcel whose region has no settings row has never been in a land search: the maturity test needs the row)");
        }

        [Test]
        public void TheSwitchIsReadAtEachQueryNothingIsCachedAndUnsettingItListsTheParcelsAgain()
        {
            Assert.That(PlacesFound(), Does.Not.Contain("Blocked"));
            Assert.That(LandFound(), Does.Not.Contain("Blocked"));

            Exec(HalcyonDatabase.RegionConnectionString, "UPDATE regionsettings SET block_show_in_search = 0 WHERE regionUUID = '" + m_blockedRegion + "'");
            Assert.That(PlacesFound(), Does.Contain("Blocked"), "unset: listed at once");
            Assert.That(LandFound(), Does.Contain("Blocked"));

            Exec(HalcyonDatabase.RegionConnectionString, "UPDATE regionsettings SET block_show_in_search = 1 WHERE regionUUID = '" + m_blockedRegion + "'");
            Assert.That(PlacesFound(), Does.Not.Contain("Blocked"), "set again: gone at once");
            Assert.That(LandFound(), Does.Not.Contain("Blocked"));
        }

        [Test]
        public void TheOpenRegionsParcelsAreOnlyAffectedByTheirOwnRegionsSwitch()
        {
            Exec(HalcyonDatabase.RegionConnectionString, "UPDATE regionsettings SET block_show_in_search = 1 WHERE regionUUID = '" + m_openRegion + "'");

            Assert.That(PlacesFound(), Is.EqualTo(new[] { "NoSettings" }));
            Assert.That(LandFound(), Is.Empty);
        }
    }
}

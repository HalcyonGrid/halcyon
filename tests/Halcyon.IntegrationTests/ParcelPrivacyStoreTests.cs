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
    /// A parcel's privacy settings in the region database (handoff brief 123 item P1, region upgrade 6, ADR 0047), against MySQL: the table <c>parcel_privacy</c>, keyed by the parcel's id, holds a row
    /// only for a parcel with a setting that is off; a parcel with no row is open in every way, which is how every parcel stored before this release reads. The row goes with its parcel, and a row whose
    /// parcel is gone (a region of 10.0.x removed it and does not know the table) is never read and is swept when the region's parcels are loaded. <c>land</c> is untouched: a region of 10.0.x
    /// writes it a whole row at a time and leaves the row of this table alone. Run by <c>mise run test:integration</c>, filter <c>ParcelPrivacyStoreTests</c>.
    /// </summary>
    [TestFixture]
    public class ParcelPrivacyStoreTests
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
            m_scene = SceneHelper.CreateFullScene(9003, 1000, 1000);
            m_regionId = UUID.Random();
            m_scene.RegionInfo.RegionID = m_regionId;
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(m_scene);
            m_store.Dispose();
        }

        private LandObject Parcel(bool see = true, bool any = true, bool group = true)
        {
            LandObject parcel = new LandObject(UUID.Random(), false, m_scene);
            parcel.landData.GlobalID = UUID.Random();
            parcel.landData.LocalID = 1;
            parcel.landData.Name = "Privacy parcel";
            parcel.landData.Bitmap = new byte[512];
            parcel.landData.SeeAVs = see;
            parcel.landData.AnyAVSounds = any;
            parcel.landData.GroupAVSounds = group;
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

        private static void Execute(string sql, params (string, object)[] parameters)
        {
            Scalar(sql, parameters);
        }

        private static int Rows(UUID parcel)
        {
            return int.Parse(Scalar("SELECT COUNT(*) FROM parcel_privacy WHERE parcel_id = @id", ("@id", parcel.ToString())));
        }

        private LandData Loaded(UUID parcel)
        {
            return m_store.LoadLandObjects(m_regionId).Single(l => l.GlobalID == parcel);
        }

        [Test]
        public void AParcelThatIsOpenInEveryWayWritesNoRowAndReadsOpen()
        {
            LandObject parcel = Parcel();

            m_store.StoreLandObject(parcel);

            Assert.That(Rows(parcel.landData.GlobalID), Is.EqualTo(0));
            LandData back = Loaded(parcel.landData.GlobalID);
            Assert.That(new[] { back.SeeAVs, back.AnyAVSounds, back.GroupAVSounds }, Is.EqualTo(new[] { true, true, true }));
        }

        [TestCase(false, true, true)]
        [TestCase(true, false, true)]
        [TestCase(true, true, false)]
        [TestCase(false, false, false)]
        public void AParcelWithASettingOffKeepsItsThreeThroughAStoreAndALoad(bool see, bool any, bool group)
        {
            LandObject parcel = Parcel(see, any, group);

            m_store.StoreLandObject(parcel);

            Assert.That(Rows(parcel.landData.GlobalID), Is.EqualTo(1));
            LandData back = Loaded(parcel.landData.GlobalID);
            Assert.That(new[] { back.SeeAVs, back.AnyAVSounds, back.GroupAVSounds }, Is.EqualTo(new[] { see, any, group }));
        }

        [Test]
        public void TheRowRecordsTheRegionAndStoringAgainReplacesItInPlace()
        {
            LandObject parcel = Parcel(see: false);
            m_store.StoreLandObject(parcel);
            parcel.landData.AnyAVSounds = false;

            m_store.StoreLandObject(parcel);

            Assert.That(Rows(parcel.landData.GlobalID), Is.EqualTo(1));
            Assert.That(Scalar("SELECT region_id FROM parcel_privacy WHERE parcel_id = @id", ("@id", parcel.landData.GlobalID.ToString())), Is.EqualTo(m_regionId.ToString()));
            LandData back = Loaded(parcel.landData.GlobalID);
            Assert.That(new[] { back.SeeAVs, back.AnyAVSounds, back.GroupAVSounds }, Is.EqualTo(new[] { false, false, true }));
        }

        [Test]
        public void OpeningAParcelAgainRemovesItsRow()
        {
            LandObject parcel = Parcel(see: false);
            m_store.StoreLandObject(parcel);
            parcel.landData.SeeAVs = true;

            m_store.StoreLandObject(parcel);

            Assert.That(Rows(parcel.landData.GlobalID), Is.EqualTo(0), "all three are on again: no row, as for a parcel that was never closed");
            Assert.That(Loaded(parcel.landData.GlobalID).SeeAVs, Is.True);
        }

        [Test]
        public void TheRowGoesWithTheParcelWhenItIsRemovedAsAJoinOrASubdivisionOrAClearOfTheLandDoes()
        {
            LandObject parcel = Parcel(see: false);
            m_store.StoreLandObject(parcel);

            m_store.RemoveLandObject(parcel.landData.GlobalID);

            Assert.That(Rows(parcel.landData.GlobalID), Is.EqualTo(0));
            Assert.That(m_store.LoadLandObjects(m_regionId).Any(l => l.GlobalID == parcel.landData.GlobalID), Is.False);
        }

        [Test]
        public void ARowOfAParcelThatIsGoneIsNotReadAndIsSweptWhenTheRegionsParcelsAreLoaded()
        {
            // what a region of 10.0.x leaves when it removes a parcel (a join): it deletes the land row and does not know this table
            LandObject kept = Parcel(see: false);
            m_store.StoreLandObject(kept);
            UUID orphan = UUID.Random();
            Execute("INSERT INTO parcel_privacy (parcel_id, region_id, see_avs) VALUES (@p, @r, 0)", ("@p", orphan.ToString()), ("@r", m_regionId.ToString()));

            List<LandData> loaded = m_store.LoadLandObjects(m_regionId);

            Assert.That(loaded.Select(l => l.GlobalID), Is.EqualTo(new[] { kept.landData.GlobalID }), "the orphan makes no parcel");
            Assert.That(Rows(orphan), Is.EqualTo(0), "and its row is gone");
            Assert.That(Rows(kept.landData.GlobalID), Is.EqualTo(1), "the row of a parcel that is there is not touched");
        }

        [Test]
        public void TheSweepOfOneRegionLeavesTheRowsOfAnotherAlone()
        {
            UUID otherRegion = UUID.Random();
            UUID otherParcel = UUID.Random();
            Execute("INSERT INTO parcel_privacy (parcel_id, region_id, see_avs) VALUES (@p, @r, 0)", ("@p", otherParcel.ToString()), ("@r", otherRegion.ToString()));

            m_store.LoadLandObjects(m_regionId);

            Assert.That(Rows(otherParcel), Is.EqualTo(1));
            Execute("DELETE FROM parcel_privacy WHERE parcel_id = @p", ("@p", otherParcel.ToString()));
        }

        /// <summary>The statement a region of 10.0.x sends for a parcel: a REPLACE of every column of land (the 10.1 writer is an upsert, <c>MySQLDataStore.UpsertLandSql</c>).</summary>
        private static readonly string OldReplaceLandSql =
            "replace into land (UUID, RegionUUID, " +
            "LocalLandID, Bitmap, Name, Description, " +
            "OwnerUUID, IsGroupOwned, Area, AuctionID, " +
            "Category, ClaimDate, ClaimPrice, GroupUUID, " +
            "SalePrice, LandStatus, LandFlags, LandingType, " +
            "MediaAutoScale, MediaTextureUUID, MediaURL, " +
            "MusicURL, PassHours, PassPrice, SnapshotUUID, " +
            "UserLocationX, UserLocationY, UserLocationZ, " +
            "UserLookAtX, UserLookAtY, UserLookAtZ, " +
            "AuthbuyerID, OtherCleanTime, Dwell) values (" +
            "?UUID, ?RegionUUID, " +
            "?LocalLandID, ?Bitmap, ?Name, ?Description, " +
            "?OwnerUUID, ?IsGroupOwned, ?Area, ?AuctionID, " +
            "?Category, ?ClaimDate, ?ClaimPrice, ?GroupUUID, " +
            "?SalePrice, ?LandStatus, ?LandFlags, ?LandingType, " +
            "?MediaAutoScale, ?MediaTextureUUID, ?MediaURL, " +
            "?MusicURL, ?PassHours, ?PassPrice, ?SnapshotUUID, " +
            "?UserLocationX, ?UserLocationY, ?UserLocationZ, " +
            "?UserLookAtX, ?UserLookAtY, ?UserLookAtZ, " +
            "?AuthbuyerID, ?OtherCleanTime, ?Dwell)";

        [Test]
        public void ARegionOf10Point0WritingTheLandRowAgainLeavesTheSettingsAsTheyWere()
        {
            // 10.0.x writes land a whole row at a time (replace into land, every column) and knows nothing of parcel_privacy
            LandObject parcel = Parcel(see: false, any: false);
            m_store.StoreLandObject(parcel);
            parcel.landData.Name = "renamed by an older region";
            parcel.landData.Flags = 0;

            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.RegionConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = connection.CreateCommand())
                {
                    command.CommandText = OldReplaceLandSql;
                    MySQLDataStore.FillLandCommand(command, parcel.landData, m_regionId);
                    command.ExecuteNonQuery();
                }
            }

            LandData back = Loaded(parcel.landData.GlobalID);
            Assert.That(back.Name, Is.EqualTo("renamed by an older region"));
            Assert.That(new[] { back.SeeAVs, back.AnyAVSounds, back.GroupAVSounds }, Is.EqualTo(new[] { false, false, true }));
        }

        [Test]
        public void AParcelWithNoRowReadsOpenAsEveryParcelStoredBeforeThisReleaseDoes()
        {
            // a land row with no row of this table: what a parcel stored by a region of 10.0.x is, and a parcel it made by dividing a closed one
            LandObject parcel = Parcel();
            m_store.StoreLandObject(parcel);
            Execute("DELETE FROM parcel_privacy WHERE parcel_id = @id", ("@id", parcel.landData.GlobalID.ToString()));

            LandData back = Loaded(parcel.landData.GlobalID);

            Assert.That(new[] { back.SeeAVs, back.AnyAVSounds, back.GroupAVSounds }, Is.EqualTo(new[] { true, true, true }));
        }

        [Test]
        public void ARowHoldingAnythingButZeroOrOneIsReadAsOnAndNothingThrows()
        {
            LandObject parcel = Parcel(see: false);
            m_store.StoreLandObject(parcel);
            Execute("UPDATE parcel_privacy SET see_avs = 7, any_av_sounds = 0 WHERE parcel_id = @id", ("@id", parcel.landData.GlobalID.ToString()));

            LandData back = Loaded(parcel.landData.GlobalID);

            Assert.That(new[] { back.SeeAVs, back.AnyAVSounds, back.GroupAVSounds }, Is.EqualTo(new[] { true, false, true }), "any non-zero value is on: only a zero is off");
        }
    }
}

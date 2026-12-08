using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Region upgrade 6 (handoff brief 123 item P1, ADR 0047): the table of a parcel's privacy settings, from the dump and from the script, a minor's second script.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private void AssertTheParcelPrivacyTable(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', IFNULL(collation_name, '-'), ' ', is_nullable, ' ', column_key, ' ', IFNULL(column_default, '-')) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'parcel_privacy' ORDER BY ordinal_position"),
                Is.EqualTo(new[]
                {
                    "parcel_id char(36) utf8mb4 utf8mb4_unicode_520_ci NO PRI -",
                    "region_id char(36) utf8mb4 utf8mb4_unicode_520_ci NO MUL -",
                    "see_avs tinyint(1) - - NO  1",
                    "any_av_sounds tinyint(1) - - NO  1",
                    "group_av_sounds tinyint(1) - - NO  1",
                    "updated int unsigned - - NO  0",
                }), "one row per parcel with a setting off: the parcel's id, its region, the three settings (on by default) and the time of the last change");
            Assert.That(Query("SELECT table_collation FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'parcel_privacy'"), Is.EqualTo(new[] { "utf8mb4_unicode_520_ci" }));
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'land' AND (column_name LIKE '%AV%' OR column_name LIKE '%av\\_%')"), Is.EqualTo(new[] { "0" }), "land gains no column");
        }

        [Test]
        public void AFreshRegionDatabaseHasTheParcelPrivacyTableWithNoRowAndRecordsRegionUpgradeSix()
        {
            Assert.That(RunTool(InitArguments("rdb", "tool_fresh_privacy")).ExitCode, Is.EqualTo(0));

            AssertTheParcelPrivacyTable("tool_fresh_privacy");
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM tool_fresh_privacy.parcel_privacy"), Is.EqualTo(new[] { "0" }));
            Assert.That(Query("SELECT CONCAT(version, ' ', name) FROM tool_fresh_privacy.schema_version WHERE series = 'rdb' AND version = 6"), Is.EqualTo(new[] { "6 parcel-privacy" }));
            Assert.That(RunTool(UpgradeArguments("rdb", "tool_fresh_privacy")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheSixthRegionUpgradeOfAGridInUseCreatesTheTableTouchesNothingElseWritesNoRowAndIsSafeTwice()
        {
            string schema = "tool_privacy_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            // A database as 10.0 left it: no table, and a parcel stored
            Execute("DROP TABLE parcel_privacy", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 6", schema);
            Execute("INSERT INTO land (UUID, RegionUUID, LocalLandID, Name) VALUES ('66666666-6666-6666-6666-666666666666', '55555555-5555-5555-5555-555555555555', 1, 'a parcel')", schema);
            string[] before = Query("SELECT CONCAT_WS('|', UUID, RegionUUID, LocalLandID, Name) FROM " + schema + ".land").ToArray();

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 6: parcel-privacy"));
            AssertTheParcelPrivacyTable(schema);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".parcel_privacy"), Is.EqualTo(new[] { "0" }), "no row is written: no row means open, as before");
            Assert.That(Query("SELECT CONCAT_WS('|', UUID, RegionUUID, LocalLandID, Name) FROM " + schema + ".land"), Is.EqualTo(before), "the parcels are as they were");

            Execute("INSERT INTO parcel_privacy (parcel_id, region_id, see_avs) VALUES ('66666666-6666-6666-6666-666666666666', '55555555-5555-5555-5555-555555555555', 0)", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 6", schema);
            var again = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(Query("SELECT CAST(see_avs AS CHAR) FROM " + schema + ".parcel_privacy"), Is.EqualTo(new[] { "0" }), "a row is not lost by running the script again");
        }
    }
}

using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Region upgrade 2 (handoff brief 16): the extended environment's two tables, from the dump and from the script.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private void AssertTheExtendedEnvironmentTables(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', is_nullable, ' ', column_key) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'region_environment' ORDER BY ordinal_position"),
                Is.EqualTo(new[]
                {
                    "region_id char(36) utf8mb4 NO PRI",
                    "env_version int - NO ",
                    "day_cycle mediumtext utf8mb4 YES ",
                    "day_asset_id char(36) utf8mb4 NO ",
                    "day_name varchar(63) utf8mb4 NO ",
                    "day_length int - NO ",
                    "day_offset int - NO ",
                    "track_alt1 double - NO ",
                    "track_alt2 double - NO ",
                    "track_alt3 double - NO ",
                    "flags int unsigned - NO ",
                    "allow_parcel_override tinyint(1) - NO ",
                    "source tinyint unsigned - NO ",
                    "updated int unsigned - NO ",
                }), "one row per region: the day cycle (null: the default), the version, the lengths, the altitudes, the flags, the override switch and the source");
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', is_nullable, ' ', column_key) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'parcel_environment' ORDER BY ordinal_position"),
                Is.EqualTo(new[]
                {
                    "parcel_id char(36) utf8mb4 NO PRI",
                    "region_id char(36) utf8mb4 NO MUL",
                    "env_version int - NO ",
                    "day_cycle mediumtext utf8mb4 YES ",
                    "day_asset_id char(36) utf8mb4 NO ",
                    "day_name varchar(63) utf8mb4 NO ",
                    "day_length int - NO ",
                    "day_offset int - NO ",
                    "flags int unsigned - NO ",
                    "updated int unsigned - NO ",
                }), "one row per parcel, keyed by the land UUID and found by region");
            Assert.That(Query("SELECT CONCAT(table_name, ' ', table_collation) FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name LIKE '%\\_environment' ORDER BY 1"),
                Is.EqualTo(new[] { "parcel_environment utf8mb4_unicode_520_ci", "region_environment utf8mb4_unicode_520_ci" }));
        }

        [Test]
        public void AFreshRegionDatabaseHasTheExtendedEnvironmentTablesWithNoRowsAndRecordsRegionUpgradeTwo()
        {
            Assert.That(RunTool(InitArguments("rdb", "tool_fresh_eep")).ExitCode, Is.EqualTo(0));

            AssertTheExtendedEnvironmentTables("tool_fresh_eep");
            Assert.That(Query("SELECT CAST((SELECT COUNT(*) FROM tool_fresh_eep.region_environment) + (SELECT COUNT(*) FROM tool_fresh_eep.parcel_environment) AS CHAR)"), Is.EqualTo(new[] { "0" }));
            Assert.That(Query("SELECT CONCAT(series, ' ', version, ' ', name) FROM tool_fresh_eep.schema_version WHERE series = 'rdb' ORDER BY version"),
                Is.EqualTo(new[] { "rdb 1 utf8mb4-resident-text", "rdb 2 extended-environment" }));
            Assert.That(RunTool(UpgradeArguments("rdb", "tool_fresh_eep")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheUpgradeOfARegionDatabaseCreatesTheTablesTouchesTheLegacyRowWritesNoRowAndIsSafeTwice()
        {
            string schema = "tool_eep_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            // Region upgrade 2 undone, and a region that had set its legacy Windlight settings.
            Execute("DROP TABLE region_environment, parcel_environment", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 2", schema);
            Execute("INSERT INTO regionenvironment (regionUUID, llsd_text) VALUES ('11111111-1111-1111-1111-111111111111', '<llsd><array/></llsd>')", schema);

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 2: extended-environment"));
            AssertTheExtendedEnvironmentTables(schema);
            Assert.That(Query("SELECT CAST((SELECT COUNT(*) FROM " + schema + ".region_environment) + (SELECT COUNT(*) FROM " + schema + ".parcel_environment) AS CHAR)"), Is.EqualTo(new[] { "0" }), "no row is written: the conversion of the legacy row is the region's, at its next start");
            Assert.That(Query("SELECT llsd_text FROM " + schema + ".regionenvironment"), Is.EqualTo(new[] { "<llsd><array/></llsd>" }), "the legacy row is as it was");

            Execute("INSERT INTO region_environment (region_id) VALUES ('22222222-2222-2222-2222-222222222222')", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 2", schema);
            var again = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(Query("SELECT CAST(region_id AS CHAR) FROM " + schema + ".region_environment"), Is.EqualTo(new[] { "22222222-2222-2222-2222-222222222222" }), "a row is not lost by running the script again");
        }
    }
}

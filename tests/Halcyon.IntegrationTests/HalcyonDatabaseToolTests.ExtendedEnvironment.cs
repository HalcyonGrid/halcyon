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
                    "script_overrides mediumtext utf8mb4 YES ",
                }), "one row per region: the day cycle (null: the default), the version, the lengths, the altitudes, the flags, the override switch, the source and (region upgrade 3) what scripts set");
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
                    "script_overrides mediumtext utf8mb4 YES ",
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
                Is.EqualTo(new[] { "rdb 1 utf8mb4-resident-text", "rdb 2 extended-environment", "rdb 3 script-environment-overrides", "rdb 4 terrain-pbr-materials", "rdb 5 primitem-acquired", "rdb 6 parcel-privacy", "rdb 7 landaccesslist-expires", "rdb 8 damage-and-health" }));
            Assert.That(RunTool(UpgradeArguments("rdb", "tool_fresh_eep")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheUpgradeOfARegionDatabaseCreatesTheTablesTouchesTheLegacyRowWritesNoRowAndIsSafeTwice()
        {
            string schema = "tool_eep_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            // Region upgrade 2 undone, and a region that had set its legacy Windlight settings.
            Execute("DROP TABLE region_environment, parcel_environment", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version IN (2, 3)", schema);
            Execute("INSERT INTO regionenvironment (regionUUID, llsd_text) VALUES ('11111111-1111-1111-1111-111111111111', '<llsd><array/></llsd>')", schema);

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 2: extended-environment"));
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 3: script-environment-overrides"));
            AssertTheExtendedEnvironmentTables(schema);
            Assert.That(Query("SELECT CAST((SELECT COUNT(*) FROM " + schema + ".region_environment) + (SELECT COUNT(*) FROM " + schema + ".parcel_environment) AS CHAR)"), Is.EqualTo(new[] { "0" }), "no row is written: the conversion of the legacy row is the region's, at its next start");
            Assert.That(Query("SELECT llsd_text FROM " + schema + ".regionenvironment"), Is.EqualTo(new[] { "<llsd><array/></llsd>" }), "the legacy row is as it was");

            Execute("INSERT INTO region_environment (region_id) VALUES ('22222222-2222-2222-2222-222222222222')", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 2", schema);
            var again = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(Query("SELECT CAST(region_id AS CHAR) FROM " + schema + ".region_environment"), Is.EqualTo(new[] { "22222222-2222-2222-2222-222222222222" }), "a row is not lost by running the script again");
        }

        [Test]
        public void TheThirdRegionUpgradeAddsTheScriptOverridesColumnsLeavesEveryRowAsItWasAndIsSafeTwice()
        {
            string schema = "tool_eep_script_overrides";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            // The database as region upgrade 2 left it: no column, and a row in each table.
            Execute("ALTER TABLE region_environment DROP COLUMN script_overrides", schema);
            Execute("ALTER TABLE parcel_environment DROP COLUMN script_overrides", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 3", schema);
            Execute("INSERT INTO region_environment (region_id, env_version, day_name) VALUES ('33333333-3333-3333-3333-333333333333', 7, 'Kept')", schema);
            Execute("INSERT INTO parcel_environment (parcel_id, region_id, env_version) VALUES ('44444444-4444-4444-4444-444444444444', '33333333-3333-3333-3333-333333333333', 5)", schema);

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 3: script-environment-overrides"));
            AssertTheExtendedEnvironmentTables(schema);
            Assert.That(Query("SELECT CONCAT(env_version, ' ', day_name, ' ', IFNULL(script_overrides, 'none')) FROM " + schema + ".region_environment"), Is.EqualTo(new[] { "7 Kept none" }), "a row means what it meant: nothing set by a script");
            Assert.That(Query("SELECT CONCAT(env_version, ' ', IFNULL(script_overrides, 'none')) FROM " + schema + ".parcel_environment"), Is.EqualTo(new[] { "5 none" }));

            // The script again, by hand, on a database that has the columns: it does nothing and loses nothing.
            Execute("UPDATE region_environment SET script_overrides = 'x'", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 3", schema);
            var again = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(Query("SELECT script_overrides FROM " + schema + ".region_environment"), Is.EqualTo(new[] { "x" }));
        }
    }
}

using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Region upgrade 4 (handoff brief 61, ADR 0043 point 1): the terrain's materials table, from the dump and from the script.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private void AssertTheTerrainMaterialsTable(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', IFNULL(collation_name, '-'), ' ', is_nullable, ' ', column_key, ' ', IFNULL(column_default, '-')) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'region_terrain_materials' ORDER BY ordinal_position"),
                Is.EqualTo(new[]
                {
                    "region_id char(36) utf8mb4 utf8mb4_unicode_520_ci NO PRI -",
                    "material_1 char(36) utf8mb4 utf8mb4_unicode_520_ci NO  00000000-0000-0000-0000-000000000000",
                    "material_2 char(36) utf8mb4 utf8mb4_unicode_520_ci NO  00000000-0000-0000-0000-000000000000",
                    "material_3 char(36) utf8mb4 utf8mb4_unicode_520_ci NO  00000000-0000-0000-0000-000000000000",
                    "material_4 char(36) utf8mb4 utf8mb4_unicode_520_ci NO  00000000-0000-0000-0000-000000000000",
                    "overrides blob - - YES  -",
                    "updated int unsigned - - NO  0",
                }), "one row per region: the four material ids (the null id means none) and the overrides blob (null: none)");
            Assert.That(Query("SELECT table_collation FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'region_terrain_materials'"),
                Is.EqualTo(new[] { "utf8mb4_unicode_520_ci" }));
        }

        [Test]
        public void AFreshRegionDatabaseHasTheTerrainMaterialsTableWithNoRowAndRecordsRegionUpgradeFour()
        {
            Assert.That(RunTool(InitArguments("rdb", "tool_fresh_terrain")).ExitCode, Is.EqualTo(0));

            AssertTheTerrainMaterialsTable("tool_fresh_terrain");
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM tool_fresh_terrain.region_terrain_materials"), Is.EqualTo(new[] { "0" }));
            Assert.That(Query("SELECT CONCAT(version, ' ', name) FROM tool_fresh_terrain.schema_version WHERE series = 'rdb' AND version = 4"), Is.EqualTo(new[] { "4 terrain-pbr-materials" }));
            Assert.That(RunTool(UpgradeArguments("rdb", "tool_fresh_terrain")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheFourthRegionUpgradeCreatesTheTableLeavesTheLegacyTerrainAloneWritesNoRowAndIsSafeTwice()
        {
            string schema = "tool_terrain_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            // A database as it was at region upgrade 3, with a region that has terrain stored.
            Execute("DROP TABLE region_terrain_materials", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 4", schema);
            Execute("INSERT INTO terrain (RegionUUID, Revision) VALUES ('55555555-5555-5555-5555-555555555555', 3)", schema);

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 4: terrain-pbr-materials"));
            AssertTheTerrainMaterialsTable(schema);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".region_terrain_materials"), Is.EqualTo(new[] { "0" }), "no row is written: no row means textures, as before");
            Assert.That(Query("SELECT CONCAT(RegionUUID, ' ', Revision) FROM " + schema + ".terrain"), Is.EqualTo(new[] { "55555555-5555-5555-5555-555555555555 3" }), "the legacy terrain is as it was");

            Execute("INSERT INTO region_terrain_materials (region_id, material_1) VALUES ('55555555-5555-5555-5555-555555555555', 'eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee')", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 4", schema);
            var again = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(Query("SELECT CAST(material_1 AS CHAR) FROM " + schema + ".region_terrain_materials"), Is.EqualTo(new[] { "eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee" }), "a row is not lost by running the script again");
        }

        [Test]
        public void TheFourthRegionUpgradeAddsTheLinksetDataColumnLastInPrimsAndLeavesAnExistingValueAlone()
        {
            // The column belongs to the linkset-data change (handoff brief 105 batch S2-1, ADR scripting/0003) and is in region upgrade 4, which is unreleased (AGENTS.md rule 16).
            string schema = "tool_linkset_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            string column = "SELECT CONCAT(column_name, ' ', column_type, ' ', is_nullable, ' ', IFNULL(column_default, '-')) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'prims' AND column_name NOT IN ('Damage', 'DamageType', 'Health') ORDER BY ordinal_position DESC LIMIT 1";
            Assert.That(Query(column), Is.EqualTo(new[] { "StartString varbinary(1024) YES -" }), "a database made from the dump has the S1-4 columns last in the table");
            string linkset = "SELECT CONCAT(column_name, ' ', column_type, ' ', is_nullable, ' ', IFNULL(column_default, '-')) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'prims' AND column_name = 'LinksetData'";
            Assert.That(Query(linkset), Is.EqualTo(new[] { "LinksetData mediumblob YES -" }));

            Execute("ALTER TABLE prims DROP COLUMN LinksetData", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 4", schema);
            var result = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(Query(linkset), Is.EqualTo(new[] { "LinksetData mediumblob YES -" }), "the script adds it");

            Execute("INSERT INTO prims (UUID, LinksetData) VALUES ('66666666-6666-6666-6666-666666666666', 0x010203)", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 4", schema);
            Assert.That(RunTool(UpgradeArguments("rdb", schema)).ExitCode, Is.EqualTo(0), "safe to run twice");
            Assert.That(Query("SELECT HEX(LinksetData) FROM " + schema + ".prims WHERE UUID = '66666666-6666-6666-6666-666666666666'"), Is.EqualTo(new[] { "010203" }), "a value is not touched");
        }

        [Test]
        public void TheFourthRegionUpgradeAddsTheRezOriginColumnsLastInPrimsAndLeavesExistingValuesAlone()
        {
            // The two columns belong to the rez origin of handoff brief 105 batch S1-4 and are in region upgrade 4, which is unreleased (AGENTS.md rule 16): binary, so no collation applies.
            string schema = "tool_rezorigin_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            string columns = "SELECT CONCAT(column_name, ' ', column_type, ' ', is_nullable, ' ', IFNULL(column_default, '-')) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'prims' AND column_name NOT IN ('Damage', 'DamageType', 'Health') ORDER BY ordinal_position DESC LIMIT 2";
            Assert.That(Query(columns), Is.EqualTo(new[] { "StartString varbinary(1024) YES -", "RezzerKey binary(16) YES -" }), "a database made from the dump has both, last in the table");

            Execute("ALTER TABLE prims DROP COLUMN RezzerKey, DROP COLUMN StartString", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 4", schema);
            var result = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(Query(columns), Is.EqualTo(new[] { "StartString varbinary(1024) YES -", "RezzerKey binary(16) YES -" }), "the script adds both, last");

            Execute("INSERT INTO prims (UUID, RezzerKey, StartString) VALUES ('77777777-7777-7777-7777-777777777777', 0x00112233445566778899AABBCCDDEEFF, 0x6162)", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 4", schema);
            Assert.That(RunTool(UpgradeArguments("rdb", schema)).ExitCode, Is.EqualTo(0), "safe to run twice");
            Assert.That(Query("SELECT CONCAT(HEX(RezzerKey), ' ', HEX(StartString)) FROM " + schema + ".prims WHERE UUID = '77777777-7777-7777-7777-777777777777'"), Is.EqualTo(new[] { "00112233445566778899AABBCCDDEEFF 6162" }), "values are not touched");
        }
    }
}

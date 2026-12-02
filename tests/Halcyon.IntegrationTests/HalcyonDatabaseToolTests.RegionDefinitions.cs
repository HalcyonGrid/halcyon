using System.Linq;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Core upgrade 8 (handoff brief 11 stage 2): the <c>region_definitions</c> table, from the dump and from the script, on a server with MySQL's default sql_mode.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private const string RegionDefinitionColumns =
            "id,name,locX,locY,internalAddress,internalPort,externalHost,httpPort,allowAlternatePorts,ownerId,nonphysicalPrimMax,physicalPrimMax,clampPrimSize,objectCapacity,product,access,outsideIp,enabled,created,updated";

        private void AssertTheRegionDefinitionsTable(string schema)
        {
            Assert.That(Query("SELECT GROUP_CONCAT(column_name ORDER BY ordinal_position) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'region_definitions'").Single(),
                Is.EqualTo(RegionDefinitionColumns));
            Assert.That(Query("SELECT DISTINCT CONCAT(character_set_name, '/', collation_name) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'region_definitions' AND data_type IN ('char', 'varchar')"),
                Is.EqualTo(new[] { "utf8mb4/utf8mb4_unicode_520_ci" }), "every text column is utf8mb4 from the start");
            Assert.That(Query("SELECT table_collation FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'region_definitions'"), Is.EqualTo(new[] { "utf8mb4_unicode_520_ci" }));
            Assert.That(Query("SELECT CONCAT(index_name, ':', GROUP_CONCAT(column_name ORDER BY seq_in_index)) FROM information_schema.statistics WHERE table_schema = '" + schema + "' AND table_name = 'region_definitions' AND non_unique = 0 GROUP BY index_name ORDER BY index_name"),
                Is.EqualTo(new[] { "PRIMARY:id", "UQ_endpoint:externalHost,internalPort", "UQ_location:locX,locY", "UQ_name:name" }));
            Assert.That(Query("SELECT CONCAT(column_default, '|', is_nullable) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'region_definitions' AND column_name = 'enabled'"),
                Is.EqualTo(new[] { "1|NO" }), "enabled by default");
        }

        [Test]
        public void AFreshDatabaseHasTheRegionDefinitionsTableEmptyAndRecordsCoreUpgradeEight()
        {
            Assert.That(RunTool(InitArguments("core", "tool_fresh_regions")).ExitCode, Is.EqualTo(0));

            AssertTheRegionDefinitionsTable("tool_fresh_regions");
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM tool_fresh_regions.region_definitions"), Is.EqualTo(new[] { "0" }));
            Assert.That(Query("SELECT CONCAT(series, ' ', version, ' ', name) FROM tool_fresh_regions.schema_version WHERE version = 8"), Is.EqualTo(new[] { "core 8 region-definitions" }));
            Assert.That(RunTool(UpgradeArguments("core", "tool_fresh_regions")).Output, Does.Contain("up to date"));
        }

        [Test]
        public void TheUpgradeCreatesTheRegionDefinitionsTableLikeTheDumpTouchesNothingElseAndIsSafeTwice()
        {
            string schema = "tool_regions_upgrade";
            MakeAnOldDatabase(schema);
            string[] tablesBefore = Query("SELECT table_name FROM information_schema.tables WHERE table_schema = '" + schema + "' ORDER BY 1").ToArray();
            Assert.That(tablesBefore, Does.Not.Contain("region_definitions"));

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 8: region-definitions"));
            AssertTheRegionDefinitionsTable(schema);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".region_definitions"), Is.EqualTo(new[] { "0" }), "no row is written");

            // Every table the old database had is still there, and what appeared is exactly what the later upgrades (4, 6, 7, 8) and the version table make.
            string[] tablesAfter = Query("SELECT table_name FROM information_schema.tables WHERE table_schema = '" + schema + "' ORDER BY 1").ToArray();
            Assert.That(tablesAfter.Except(tablesBefore), Is.EquivalentTo(new[]
            {
                "adminapi_account_scopes", "adminapi_pending_revocations", "adminapi_role_template_scopes", "adminapi_role_templates", "display_names", "friend_offers", "gridsettings", "group_bans", "name_skeletons", "reserved_name_patterns", "notecard_checked", "notecard_embedded", "offlinesenderrate", "region_definitions", "schema_version",
            }));
            Assert.That(tablesBefore.Except(tablesAfter), Is.Empty);

            // By hand again (the tool records a script, so remove its record): the same table, no error.
            Execute("DELETE FROM schema_version WHERE version = 8", schema);
            var again = RunTool(UpgradeArguments("core", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            AssertTheRegionDefinitionsTable(schema);
        }
    }
}

using System.Linq;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Core upgrade 13 (handoff brief 35 stage 4): the <c>gridsettings</c> table, from the dump and from the script.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private void AssertTheGridSettingsTable(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', IFNULL(collation_name, '-'), ' ', is_nullable, ' ', column_key) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'gridsettings' ORDER BY ordinal_position"),
                Is.EqualTo(new[]
                {
                    "name varchar(64) utf8mb4 utf8mb4_unicode_520_ci NO PRI",
                    "value text utf8mb4 utf8mb4_unicode_520_ci NO ",
                    "updated int unsigned - - NO ",
                }), "a name, its text and when it was written, utf8mb4 from the start (rule 5)");
            Assert.That(Query("SELECT table_collation FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'gridsettings'"), Is.EqualTo(new[] { "utf8mb4_unicode_520_ci" }));
        }

        [Test]
        public void AFreshDatabaseHasTheGridSettingsTableWithNoRowsAndRecordsCoreUpgradeThirteen()
        {
            Assert.That(RunTool(InitArguments("core", "tool_fresh_gridsettings")).ExitCode, Is.EqualTo(0));

            AssertTheGridSettingsTable("tool_fresh_gridsettings");
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM tool_fresh_gridsettings.gridsettings"), Is.EqualTo(new[] { "0" }), "no row means the configured values");
            Assert.That(Query("SELECT CONCAT(series, ' ', version, ' ', name) FROM tool_fresh_gridsettings.schema_version WHERE version = 13"), Is.EqualTo(new[] { "core 13 grid-settings" }));
            Assert.That(RunTool(UpgradeArguments("core", "tool_fresh_gridsettings")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheUpgradeCreatesTheGridSettingsTableTouchesNothingElseWritesNoRowAndIsSafeTwice()
        {
            string schema = "tool_gridsettings_upgrade";
            MakeAnOldDatabase(schema);
            string[] tablesBefore = Query("SELECT table_name FROM information_schema.tables WHERE table_schema = '" + schema + "' ORDER BY 1").ToArray();
            Assert.That(tablesBefore, Does.Not.Contain("gridsettings"));

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 13: grid-settings"));
            AssertTheGridSettingsTable(schema);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".gridsettings"), Is.EqualTo(new[] { "0" }));
            Assert.That(Query("SELECT table_name FROM information_schema.tables WHERE table_schema = '" + schema + "' ORDER BY 1").Except(tablesBefore), Does.Contain("gridsettings"));

            // By hand again (the tool records a script, so remove its record): the same table, and a row somebody wrote in the meantime is still there.
            Execute("INSERT INTO gridsettings (name, value, updated) VALUES ('login_level', '100', UNIX_TIMESTAMP())", schema);
            Execute("DELETE FROM schema_version WHERE version = 13", schema);
            var again = RunTool(UpgradeArguments("core", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            AssertTheGridSettingsTable(schema);
            Assert.That(Query("SELECT CONCAT(name, '=', value) FROM " + schema + ".gridsettings"), Is.EqualTo(new[] { "login_level=100" }), "a closed grid is not reopened by an upgrade");
        }
    }
}

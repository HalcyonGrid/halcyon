using System.Linq;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Core upgrade 14 (handoff brief 48): the notecard record's two tables, from the dump and from the script.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private void AssertTheNotecardRecordTables(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', IFNULL(collation_name, '-'), ' ', is_nullable, ' ', column_key) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'notecard_checked' ORDER BY ordinal_position"),
                Is.EqualTo(new[]
                {
                    "notecard_asset char(36) utf8mb4 utf8mb4_unicode_520_ci NO PRI",
                    "saver_id char(36) utf8mb4 utf8mb4_unicode_520_ci NO ",
                    "checked_at int unsigned - - NO ",
                    "embedded_count smallint unsigned - - NO ",
                    "accepted_count smallint unsigned - - NO ",
                }), "a notecard asset that was checked when it was saved, by whom, and what the save saw");
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', is_nullable, ' ', column_key) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'notecard_embedded' ORDER BY ordinal_position"),
                Is.EqualTo(new[]
                {
                    "notecard_asset char(36) utf8mb4 NO PRI",
                    "item_id char(36) utf8mb4 NO PRI",
                    "asset_id char(36) utf8mb4 NO ",
                    "asset_type int - NO ",
                    "inv_type int - NO ",
                    "flags int unsigned - NO ",
                    "name varchar(255) utf8mb4 NO ",
                    "description varchar(255) utf8mb4 NO ",
                    "creator_id varchar(36) utf8mb4 NO ",
                    "saver_id char(36) utf8mb4 NO ",
                    "base_mask int unsigned - NO ",
                    "current_mask int unsigned - NO ",
                    "next_mask int unsigned - NO ",
                    "source tinyint unsigned - NO ",
                    "created int unsigned - NO ",
                }), "one row per accepted item, the stored item's own fields and its three masks, utf8mb4 from the start (rule 5)");
            Assert.That(Query("SELECT CONCAT(table_name, ' ', table_collation) FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name LIKE 'notecard\\_%' ORDER BY 1"),
                Is.EqualTo(new[] { "notecard_checked utf8mb4_unicode_520_ci", "notecard_embedded utf8mb4_unicode_520_ci" }));
        }

        [Test]
        public void AFreshDatabaseHasTheNotecardRecordTablesWithNoRowsAndRecordsCoreUpgradeFourteen()
        {
            Assert.That(RunTool(InitArguments("core", "tool_fresh_notecards")).ExitCode, Is.EqualTo(0));

            AssertTheNotecardRecordTables("tool_fresh_notecards");
            Assert.That(Query("SELECT CAST((SELECT COUNT(*) FROM tool_fresh_notecards.notecard_checked) + (SELECT COUNT(*) FROM tool_fresh_notecards.notecard_embedded) AS CHAR)"), Is.EqualTo(new[] { "0" }));
            Assert.That(Query("SELECT CONCAT(series, ' ', version, ' ', name) FROM tool_fresh_notecards.schema_version WHERE version = 14"), Is.EqualTo(new[] { "core 14 notecard-embedded-items" }));
            Assert.That(RunTool(UpgradeArguments("core", "tool_fresh_notecards")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheUpgradeOfAPopulatedDatabaseCreatesTheTablesTouchesNothingElseWritesNoRowAndIsSafeTwice()
        {
            string schema = "tool_notecards_upgrade";
            MakeAnOldDatabase(schema);

            // A grid that has been in use: an inventory item that is a notecard, which the upgrade must leave exactly as it is.
            Execute("INSERT INTO inventoryitems (assetID, assetType, inventoryName, inventoryDescription, inventoryNextPermissions, inventoryCurrentPermissions, invType, creatorID, inventoryBasePermissions, "
                + "inventoryEveryOnePermissions, creationDate, inventoryID, avatarID, parentFolderID, inventoryGroupPermissions, flags) VALUES ('11111111-1111-1111-1111-111111111111', 7, 'A notecard', '', 581632, 581632, 7, "
                + "'22222222-2222-2222-2222-222222222222', 581632, 0, 1, '33333333-3333-3333-3333-333333333333', '22222222-2222-2222-2222-222222222222', '44444444-4444-4444-4444-444444444444', 0, 0)", schema);
            string[] tablesBefore = Query("SELECT table_name FROM information_schema.tables WHERE table_schema = '" + schema + "' ORDER BY 1").ToArray();
            string[] itemBefore = Query("SELECT CONCAT_WS('|', assetID, assetType, inventoryName, inventoryCurrentPermissions) FROM " + schema + ".inventoryitems").ToArray();
            Assert.That(tablesBefore, Does.Not.Contain("notecard_checked").And.Not.Contain("notecard_embedded"));

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 14: notecard-embedded-items"));
            AssertTheNotecardRecordTables(schema);
            Assert.That(Query("SELECT CAST((SELECT COUNT(*) FROM " + schema + ".notecard_checked) + (SELECT COUNT(*) FROM " + schema + ".notecard_embedded) AS CHAR)"), Is.EqualTo(new[] { "0" }), "no row is written: every notecard is a legacy one until it is saved or first copied from");
            Assert.That(Query("SELECT table_name FROM information_schema.tables WHERE table_schema = '" + schema + "' ORDER BY 1").Except(tablesBefore), Does.Contain("notecard_checked").And.Contain("notecard_embedded"));
            Assert.That(Query("SELECT CONCAT_WS('|', assetID, assetType, inventoryName, inventoryCurrentPermissions) FROM " + schema + ".inventoryitems"), Is.EqualTo(itemBefore), "the inventory is as it was");

            // By hand again (the tool records a script, so remove its record): the same tables, and a row somebody wrote in the meantime is still there.
            Execute("INSERT INTO notecard_checked (notecard_asset, saver_id, checked_at, embedded_count, accepted_count) VALUES ('55555555-5555-5555-5555-555555555555', '22222222-2222-2222-2222-222222222222', 1, 0, 0)", schema);
            Execute("DELETE FROM schema_version WHERE version = 14", schema);
            var again = RunTool(UpgradeArguments("core", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            AssertTheNotecardRecordTables(schema);
            Assert.That(Query("SELECT CAST(notecard_asset AS CHAR) FROM " + schema + ".notecard_checked"), Is.EqualTo(new[] { "55555555-5555-5555-5555-555555555555" }), "a record is not lost by running the script again");
        }
    }
}

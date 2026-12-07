using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Region upgrade 5 (handoff brief 123 item B1b, ADR scripting/0005): the table of the time an item came to its prim, from the dump and from the script, the first script of a minor.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private void AssertThePrimItemAcquiredTable(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', IFNULL(collation_name, '-'), ' ', is_nullable, ' ', column_key, ' ', IFNULL(column_default, '-')) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'primitem_acquired' ORDER BY ordinal_position"),
                Is.EqualTo(new[]
                {
                    "itemID char(36) utf8mb4 utf8mb4_unicode_520_ci NO PRI -",
                    "primID char(36) utf8mb4 utf8mb4_unicode_520_ci NO MUL -",
                    "acquired bigint - - NO  0",
                }), "one row per item that has a time, keyed by the item's id");
            Assert.That(Query("SELECT table_collation FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'primitem_acquired'"), Is.EqualTo(new[] { "utf8mb4_unicode_520_ci" }));
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'primitems'"), Is.EqualTo(new[] { "20" }), "primitems has no new column: it is written a whole row at a time");
        }

        [Test]
        public void AFreshRegionDatabaseHasThePrimItemAcquiredTableWithNoRowAndRecordsRegionUpgradeFive()
        {
            Assert.That(RunTool(InitArguments("rdb", "tool_fresh_acquired")).ExitCode, Is.EqualTo(0));

            AssertThePrimItemAcquiredTable("tool_fresh_acquired");
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM tool_fresh_acquired.primitem_acquired"), Is.EqualTo(new[] { "0" }));
            Assert.That(Query("SELECT CONCAT(version, ' ', name) FROM tool_fresh_acquired.schema_version WHERE series = 'rdb' AND version = 5"), Is.EqualTo(new[] { "5 primitem-acquired" }));
            Assert.That(RunTool(UpgradeArguments("rdb", "tool_fresh_acquired")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheFifthRegionUpgradeOfAGridInUseCreatesTheTableTouchesNothingElseWritesNoRowAndIsSafeTwice()
        {
            string schema = "tool_acquired_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            // A database as 10.0 left it: no table, and an object with an item in it
            Execute("DROP TABLE primitem_acquired", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 5", schema);
            Execute("INSERT INTO primitems (invType, assetType, name, description, creationDate, itemID, primID) VALUES (7, 7, 'a note', '', 1700000000, '66666666-6666-6666-6666-666666666666', '77777777-7777-7777-7777-777777777777')", schema);
            string[] before = Query("SELECT CONCAT_WS('|', itemID, primID, name, creationDate) FROM " + schema + ".primitems").ToArray();

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 5: primitem-acquired"));
            AssertThePrimItemAcquiredTable(schema);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".primitem_acquired"), Is.EqualTo(new[] { "0" }), "no row is written: no row means no time was recorded");
            Assert.That(Query("SELECT CONCAT_WS('|', itemID, primID, name, creationDate) FROM " + schema + ".primitems"), Is.EqualTo(before), "the items are as they were");

            Execute("INSERT INTO primitem_acquired (itemID, primID, acquired) VALUES ('66666666-6666-6666-6666-666666666666', '77777777-7777-7777-7777-777777777777', 1800000000)", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 5", schema);
            var again = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(Query("SELECT CAST(acquired AS CHAR) FROM " + schema + ".primitem_acquired"), Is.EqualTo(new[] { "1800000000" }), "a row is not lost by running the script again");
        }
    }
}

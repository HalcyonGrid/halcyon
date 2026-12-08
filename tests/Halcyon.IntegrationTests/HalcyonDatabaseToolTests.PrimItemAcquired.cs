using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Region upgrade 5 (handoff brief 123 item B1b, ADR scripting/0005): the column of the time an item came to its prim, from the dump and from the script, the first script of a minor.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private void AssertThePrimItemAcquiredColumn(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', is_nullable, ' ', IFNULL(column_default, '-'), ' ', ordinal_position) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'primitems' AND column_name IN ('creationDate', 'acquiredDate') ORDER BY ordinal_position"),
                Is.EqualTo(new[] { "creationDate bigint YES - 5", "acquiredDate bigint YES - 21" }), "nullable like creationDate, no default (NULL means no time was recorded), last in the table");
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'primitems'"), Is.EqualTo(new[] { "21" }), "the twenty it had and one");
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM information_schema.tables WHERE table_schema = '" + schema + "' AND table_name = 'primitem_acquired'"), Is.EqualTo(new[] { "0" }), "no table of its own");
        }

        [Test]
        public void AFreshRegionDatabaseHasThePrimItemAcquiredColumnAndRecordsRegionUpgradeFive()
        {
            Assert.That(RunTool(InitArguments("rdb", "tool_fresh_acquired")).ExitCode, Is.EqualTo(0));

            AssertThePrimItemAcquiredColumn("tool_fresh_acquired");
            Assert.That(Query("SELECT CONCAT(version, ' ', name) FROM tool_fresh_acquired.schema_version WHERE series = 'rdb' AND version = 5"), Is.EqualTo(new[] { "5 primitem-acquired" }));
            Assert.That(RunTool(UpgradeArguments("rdb", "tool_fresh_acquired")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheFifthRegionUpgradeOfAGridInUseAddsTheColumnTouchesNothingElseWritesNoValueAndIsSafeTwice()
        {
            string schema = "tool_acquired_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            // A database as 10.0 left it: no column, and an object with an item in it
            Execute("ALTER TABLE primitems DROP COLUMN acquiredDate", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 5", schema);
            Execute("INSERT INTO primitems (invType, assetType, name, description, creationDate, itemID, primID) VALUES (7, 7, 'a note', '', 1700000000, '66666666-6666-6666-6666-666666666666', '77777777-7777-7777-7777-777777777777')", schema);
            string[] before = Query("SELECT CONCAT_WS('|', itemID, primID, name, creationDate) FROM " + schema + ".primitems").ToArray();

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 5: primitem-acquired"));
            AssertThePrimItemAcquiredColumn(schema);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".primitems WHERE acquiredDate IS NOT NULL"), Is.EqualTo(new[] { "0" }), "no value is written: NULL means no time was recorded");
            Assert.That(Query("SELECT CONCAT_WS('|', itemID, primID, name, creationDate) FROM " + schema + ".primitems"), Is.EqualTo(before), "the items are as they were");

            Execute("UPDATE primitems SET acquiredDate = 1800000000", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 5", schema);
            var again = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(Query("SELECT CAST(acquiredDate AS CHAR) FROM " + schema + ".primitems"), Is.EqualTo(new[] { "1800000000" }), "a value is not lost by running the script again");
        }
    }
}

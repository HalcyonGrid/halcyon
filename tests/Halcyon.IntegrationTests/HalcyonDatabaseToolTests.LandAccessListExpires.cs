using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Region upgrade 7 (handoff brief 123 item L1): the column of the time an entry of a parcel's pass or ban list stops counting, from the dump and from the script, a minor's script that only adds.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private void AssertTheLandAccessListExpiresColumn(string schema)
        {
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type, ' ', is_nullable, ' ', IFNULL(column_default, '-'), ' ', ordinal_position) FROM information_schema.columns "
                    + "WHERE table_schema = '" + schema + "' AND table_name = 'landaccesslist' ORDER BY ordinal_position"),
                Is.EqualTo(new[] { "LandUUID varchar(255) YES - 1", "AccessUUID varchar(255) YES - 2", "Flags int YES - 3", "Expires bigint YES - 4" }), "nullable, no default (NULL means the entry does not expire), last in the table");
        }

        [Test]
        public void AFreshRegionDatabaseHasTheLandAccessListExpiresColumnAndRecordsRegionUpgradeSeven()
        {
            Assert.That(RunTool(InitArguments("rdb", "tool_fresh_expires")).ExitCode, Is.EqualTo(0));

            AssertTheLandAccessListExpiresColumn("tool_fresh_expires");
            Assert.That(Query("SELECT CONCAT(version, ' ', name) FROM tool_fresh_expires.schema_version WHERE series = 'rdb' AND version = 7"), Is.EqualTo(new[] { "7 landaccesslist-expires" }));
            Assert.That(RunTool(UpgradeArguments("rdb", "tool_fresh_expires")).Output, Does.Contain("up to date"), "a database made from the dump is not upgraded again");
        }

        [Test]
        public void TheSeventhRegionUpgradeOfAGridInUseAddsTheColumnTouchesNothingElseWritesNoValueAndIsSafeTwice()
        {
            string schema = "tool_expires_upgrade";
            Assert.That(RunTool(InitArguments("rdb", schema)).ExitCode, Is.EqualTo(0));
            // A database as 10.0 left it: no column, and a parcel with a ban
            Execute("ALTER TABLE landaccesslist DROP COLUMN Expires", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 7", schema);
            Execute("INSERT INTO landaccesslist (LandUUID, AccessUUID, Flags) VALUES ('66666666-6666-6666-6666-666666666666', '77777777-7777-7777-7777-777777777777', 2)", schema);
            string[] before = Query("SELECT CONCAT_WS('|', LandUUID, AccessUUID, Flags) FROM " + schema + ".landaccesslist").ToArray();

            var result = RunTool(UpgradeArguments("rdb", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied rdb upgrade 7: landaccesslist-expires"));
            AssertTheLandAccessListExpiresColumn(schema);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM " + schema + ".landaccesslist WHERE Expires IS NOT NULL"), Is.EqualTo(new[] { "0" }), "no value is written: NULL means the entry does not expire");
            Assert.That(Query("SELECT CONCAT_WS('|', LandUUID, AccessUUID, Flags) FROM " + schema + ".landaccesslist"), Is.EqualTo(before), "the entries are as they were");

            Execute("UPDATE landaccesslist SET Expires = 1800000000", schema);
            Execute("DELETE FROM schema_version WHERE series = 'rdb' AND version = 7", schema);
            var again = RunTool(UpgradeArguments("rdb", schema));
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(Query("SELECT CAST(Expires AS CHAR) FROM " + schema + ".landaccesslist"), Is.EqualTo(new[] { "1800000000" }), "a value is not lost by running the script again");
        }
    }
}

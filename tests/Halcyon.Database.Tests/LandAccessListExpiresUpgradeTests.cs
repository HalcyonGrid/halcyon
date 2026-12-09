using System.Linq;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// Region upgrade 7, <c>landaccesslist-expires</c> (handoff brief 123 item L1): one new column, <c>landaccesslist.Expires</c> (the moment an entry of a parcel's pass or ban list stops counting, seconds since 1970
    /// UTC as <c>bigint</c>, nullable, last in the table, NULL meaning the entry does not expire), added the way ADR 0047 point 2 allows a minor's script to (looked up first, <c>ALGORITHM=INSTANT</c>), and nothing
    /// else. A region of 10.0.x writes the table by naming its three columns and leaves the new one NULL. The script is above the line of 10 in <c>majors.toml</c> (4), so the rules of what a minor's script may do
    /// apply to it (<see cref="AdditiveScriptRules"/>); the base dump says the same column and records the step. The upgrade against a real MySQL is <c>HalcyonDatabaseToolTests</c>.
    /// </summary>
    [TestFixture]
    public class LandAccessListExpiresUpgradeTests
    {
        private static UpgradeScript Script()
        {
            return SchemaUpgrader.Scripts(SchemaKind.Region).Single(s => s.Version == 7);
        }

        [Test]
        public void TheScriptIsTheSeventhRegionStepAndAddsTheOneGuardedNullableColumn()
        {
            UpgradeScript script = Script();
            string text = script.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(script.Name, Is.EqualTo("landaccesslist-expires"));
            Assert.That(statements, Has.Length.EqualTo(5), "the lookup, the choice, and the prepared statement's three steps");
            Assert.That(statements[0], Does.Contain("information_schema.columns").And.Contain("table_name = 'landaccesslist'").And.Contain("column_name = 'Expires'"), "looked up first, so it is safe to run twice");
            Assert.That(statements[1], Does.Contain("ALTER TABLE `landaccesslist` ADD COLUMN `Expires` bigint NULL, ALGORITHM=INSTANT").And.Contain("'DO 0'"));
            Assert.That(text, Does.Not.Contain("CREATE TABLE"), "no table of its own");
            Assert.That(text.Split('\n').Where(l => !l.StartsWith("--")).Any(l => l.Contains("DROP") || l.Contains("DELETE") || l.Contains("TRUNCATE") || l.Contains("UPDATE") || l.Contains("INSERT")), Is.False, "no drop, no row");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
        }

        [Test]
        public void TheScriptIsAboveTheLineOfTenSoTheRulesOfAMinorApplyAndItPassesThem()
        {
            Assert.That(Script().Version, Is.GreaterThan(UpgradeCatalog.Newest().Rdb), "a minor's script: above the line of the newest major");

            ScriptContext context = UpgradeCatalog.ContextFor(SchemaKind.Region, 7, Halcyon.VersionInfo.MajorInterfaceVersion, 10);

            Assert.That(AdditiveScriptRules.Check(Script().Read(), context), Is.Empty);
        }

        [Test]
        public void TheBaseDumpHasTheColumnLastInLandaccesslistNullableWithNoDefaultAndRecordsTheStep()
        {
            string dump = Schemas.Read(SchemaKind.Region);

            Assert.That(dump, Does.Contain("CREATE TABLE `landaccesslist` (\n  `LandUUID` varchar(255) DEFAULT NULL,\n  `AccessUUID` varchar(255) DEFAULT NULL,\n  `Flags` int(11) DEFAULT NULL,\n  `Expires` bigint(20) DEFAULT NULL\n) ENGINE=InnoDB DEFAULT CHARSET=utf8;"));
            Assert.That(dump, Does.Contain("VALUES ('rdb', 7, 'landaccesslist-expires', UTC_TIMESTAMP());"));
        }
    }
}

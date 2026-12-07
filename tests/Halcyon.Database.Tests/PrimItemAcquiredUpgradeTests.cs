using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// Region upgrade 5, <c>primitem-acquired</c> (handoff brief 123 item B1b, ADR scripting/0005): the first script of a minor. One new table, <c>primitem_acquired</c> (the time an item came to its prim, keyed by the
    /// item's id), and nothing else: <c>primitems</c> is written a whole row at a time and gains no column. The script is above the line of 10 in <c>majors.toml</c> (4), so the rules of what a minor's script may do
    /// apply to it (<see cref="AdditiveScriptRules"/>); the base dump says the same table and records the step. The upgrade against a real MySQL is <c>HalcyonDatabaseToolTests</c>.
    /// </summary>
    [TestFixture]
    public class PrimItemAcquiredUpgradeTests
    {
        private static UpgradeScript Script()
        {
            return SchemaUpgrader.Scripts(SchemaKind.Region).Single(s => s.Version == 5);
        }

        [Test]
        public void TheScriptIsTheFifthRegionStepAndCreatesTheOneTable()
        {
            UpgradeScript script = Script();
            string text = script.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(script.Name, Is.EqualTo("primitem-acquired"));
            Assert.That(statements, Has.Length.EqualTo(1));
            Assert.That(statements[0], Does.StartWith("CREATE TABLE IF NOT EXISTS `primitem_acquired`"));
            Assert.That(statements[0], Does.Contain("`itemID` char(36)").And.Contain("`primID` char(36)").And.Contain("`acquired` bigint NOT NULL DEFAULT 0")
                .And.Contain("PRIMARY KEY (`itemID`)").And.Contain("KEY `primitem_acquired_primid` (`primID`)").And.Contain("COLLATE=utf8mb4_unicode_520_ci"));
            Assert.That(text.Split('\n').Where(l => !l.StartsWith("--")).Any(l => l.Contains("ALTER") || l.Contains("DROP") || l.Contains("DELETE") || l.Contains("UPDATE") || l.Contains("INSERT")), Is.False, "no ALTER (primitems gains no column: it is written a whole row at a time), no drop, no row");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
        }

        [Test]
        public void TheScriptIsAboveTheLineOfTenSoTheRulesOfAMinorApplyAndItPassesThem()
        {
            Assert.That(Script().Version, Is.GreaterThan(UpgradeCatalog.Newest().Rdb), "a minor's script: above the line of the newest major");

            ScriptContext context = UpgradeCatalog.ContextFor(SchemaKind.Region, 5, Halcyon.VersionInfo.MajorInterfaceVersion, 10);

            Assert.That(AdditiveScriptRules.Check(Script().Read(), context), Is.Empty);
        }

        [Test]
        public void TheBaseDumpHasTheSameTableAndRecordsTheStepAndPrimitemsIsUnchanged()
        {
            string dump = Schemas.Read(SchemaKind.Region);
            string table = Regex.Match(dump, @"CREATE TABLE `primitem_acquired` \(.*?\n\) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;", RegexOptions.Singleline).Value;
            string created = Regex.Match(Script().Read(), @"CREATE TABLE IF NOT EXISTS `primitem_acquired` \(.*?\n\) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;", RegexOptions.Singleline).Value;

            Assert.That(table, Is.Not.Empty);
            Assert.That(table.Replace("CREATE TABLE `", "CREATE TABLE IF NOT EXISTS `"), Is.EqualTo(created), "the dump and the script say the same table");
            Assert.That(dump, Does.Contain("VALUES ('rdb', 5, 'primitem-acquired', UTC_TIMESTAMP());"));
            Assert.That(dump, Does.Contain("  `canDebitOwner` tinyint(1) NOT NULL DEFAULT '0',\n  PRIMARY KEY (`itemID`),\n  KEY `primitems_primid` (`primID`)\n) ENGINE=InnoDB DEFAULT CHARSET=utf8;"), "primitems is as it was");
        }
    }
}

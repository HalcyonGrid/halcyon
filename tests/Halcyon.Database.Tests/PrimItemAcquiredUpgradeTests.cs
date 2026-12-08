using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// Region upgrade 5, <c>primitem-acquired</c> (handoff brief 123 item B1b, ADR scripting/0005): the first script of a minor. One new column, <c>primitems.acquiredDate</c> (the time an item came to its prim,
    /// <c>bigint</c> like <c>creationDate</c>, nullable, last in the table, NULL meaning no time was recorded), added the way ADR 0047 point 2 allows a minor's script to (looked up first,
    /// <c>ALGORITHM=INSTANT</c>), and nothing else: no table. A region of 10.0.x writes <c>primitems</c> by a named column list and leaves the column as it was. The script is above the line of 10 in
    /// <c>majors.toml</c> (4), so the rules of what a minor's script may do apply to it (<see cref="AdditiveScriptRules"/>); the base dump says the same column and records the step. The upgrade against a real
    /// MySQL is <c>HalcyonDatabaseToolTests</c>.
    /// </summary>
    [TestFixture]
    public class PrimItemAcquiredUpgradeTests
    {
        private static UpgradeScript Script()
        {
            return SchemaUpgrader.Scripts(SchemaKind.Region).Single(s => s.Version == 5);
        }

        [Test]
        public void TheScriptIsTheFifthRegionStepAndAddsTheOneGuardedNullableColumn()
        {
            UpgradeScript script = Script();
            string text = script.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(script.Name, Is.EqualTo("primitem-acquired"));
            Assert.That(statements, Has.Length.EqualTo(5), "the lookup, the choice, and the prepared statement's three steps");
            Assert.That(statements[0], Does.Contain("information_schema.columns").And.Contain("table_name = 'primitems'").And.Contain("column_name = 'acquiredDate'"), "looked up first, so it is safe to run twice");
            Assert.That(statements[1], Does.Contain("ALTER TABLE `primitems` ADD COLUMN `acquiredDate` bigint NULL, ALGORITHM=INSTANT").And.Contain("'DO 0'"));
            Assert.That(statements.Count(s => s.StartsWith("PREPARE ")), Is.EqualTo(1));
            Assert.That(text, Does.Not.Contain("CREATE TABLE"), "no table of its own");
            Assert.That(text.Split('\n').Where(l => !l.StartsWith("--")).Any(l => l.Contains("DROP") || l.Contains("DELETE") || l.Contains("TRUNCATE") || l.Contains("UPDATE") || l.Contains("INSERT")), Is.False, "no drop, no row");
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
        public void TheBaseDumpHasTheColumnLastInPrimitemsNullableWithNoDefaultAndRecordsTheStepAndHasNoTable()
        {
            string dump = Schemas.Read(SchemaKind.Region);

            Assert.That(dump, Does.Contain("  `canDebitOwner` tinyint(1) NOT NULL DEFAULT '0',\n  `acquiredDate` bigint(20) DEFAULT NULL,\n  PRIMARY KEY (`itemID`),\n  KEY `primitems_primid` (`primID`)\n) ENGINE=InnoDB DEFAULT CHARSET=utf8;"));
            Assert.That(dump, Does.Contain("VALUES ('rdb', 5, 'primitem-acquired', UTC_TIMESTAMP());"));
            Assert.That(dump, Does.Not.Contain("primitem_acquired"), "no table of its own");
        }
    }
}

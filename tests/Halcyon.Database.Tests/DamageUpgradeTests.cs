using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// Region upgrade 8, <c>damage-and-health</c> (handoff brief 123 item B6 stages 1 and 2, ADR scripting/0010 point 4): three new columns, <c>prims.Damage</c> (<c>double</c>, what the prim does to what it hits),
    /// <c>prims.DamageType</c> (<c>int</c>) and <c>prims.Health</c> (<c>double</c>), nullable, last in the table, NULL meaning 0, added the way ADR 0047 point 2 allows a minor's script to (looked up first,
    /// <c>ALGORITHM=INSTANT</c>), and one new table, <c>regioncombat</c>, the region's combat settings (stage 2). A region of 10.0.x writes the table by naming its columns and leaves the new ones NULL. The script is above the line of 10 in <c>majors.toml</c> (4), so the
    /// rules of what a minor's script may do apply to it (<see cref="AdditiveScriptRules"/>); the base dump says the same columns and records the step. The upgrade against a real MySQL is
    /// <c>HalcyonDatabaseToolTests</c>.
    /// </summary>
    [TestFixture]
    public class DamageUpgradeTests
    {
        private static UpgradeScript Script()
        {
            return SchemaUpgrader.Scripts(SchemaKind.Region).Single(s => s.Version == 8);
        }

        /// <summary>The lines of the script that are not comments.</summary>
        private static string[] Statements(string text)
        {
            return text.Split('\n').Where(l => !l.StartsWith("--")).ToArray();
        }

        [TestCase("Damage", "double", 0)]
        [TestCase("DamageType", "int", 5)]
        [TestCase("Health", "double", 10)]
        public void EachColumnIsAGuardedAdditiveNullableStatement(string column, string type, int skip)
        {
            string[] statements = SqlScript.Split(Script().Read()).ToArray();

            string[] block = statements.Skip(skip).Take(5).ToArray();
            Assert.That(block[0], Does.Contain("information_schema.columns").And.Contain("table_name = 'prims'").And.Contain("column_name = '" + column + "'"), "looked up first, so it is safe to run twice");
            Assert.That(block[1], Does.Contain("ALTER TABLE `prims` ADD COLUMN `" + column + "` " + type + " NULL, ALGORITHM=INSTANT").And.Contain("'DO 0'"));
            Assert.That(block.Count(s => s.StartsWith("PREPARE ")), Is.EqualTo(1));
        }

        [Test]
        public void TheScriptIsTheEighthRegionStepAndOnlyAddsThoseThreeColumnsAndTheOneTable()
        {
            UpgradeScript script = Script();
            string text = script.Read();

            Assert.That(script.Name, Is.EqualTo("damage-and-health"));
            Assert.That(SqlScript.Split(text).ToArray(), Has.Length.EqualTo(16), "three blocks of the lookup, the choice, and the prepared statement's three steps, then the one table");
            Assert.That(Statements(text).Count(l => l.Contains("CREATE TABLE")), Is.EqualTo(1), "the region's combat settings only: the combat log table comes in a later stage, in this same script");
            Assert.That(text, Does.Not.Contain("ALTER TABLE `regioncombat`"), "a new table, so nothing alters it");
            Assert.That(text.Split('\n').Where(l => !l.StartsWith("--")).Any(l => l.Contains("DROP") || l.Contains("DELETE") || l.Contains("TRUNCATE") || l.Contains("UPDATE") || l.Contains("INSERT")), Is.False, "no drop, no row");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
        }

        [Test]
        public void TheRegionCombatTableIsKeyedByTheRegionAndHasAColumnForEachSetting()
        {
            string statement = SqlScript.Split(Script().Read()).Last();

            Assert.That(statement, Does.StartWith("CREATE TABLE IF NOT EXISTS `regioncombat`"), "safe to run twice, and last, after the three columns");
            Assert.That(statement, Does.Contain("`region_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL")
                .And.Contain("`entire_region_damage` tinyint(1) NOT NULL DEFAULT 0").And.Contain("`allow_damage_adjust` tinyint(1) NOT NULL DEFAULT 1")
                .And.Contain("`restrict_combat_log` tinyint(1) NOT NULL DEFAULT 0").And.Contain("`restore_health` tinyint(1) NOT NULL DEFAULT 1")
                .And.Contain("`invulnerability_time` double NOT NULL DEFAULT 0").And.Contain("`damage_throttle` double NOT NULL DEFAULT 0")
                .And.Contain("`health_regen_rate` double NOT NULL DEFAULT 0.1666666666666667").And.Contain("`death_action` int NOT NULL DEFAULT 0")
                .And.Contain("`damage_limit` double NOT NULL DEFAULT 0")
                .And.Contain("`hal_damage_adjust_floor` double DEFAULT NULL").And.Contain("`hal_damage_adjust_ceiling` double DEFAULT NULL").And.Contain("`hal_heal_throttle` double DEFAULT NULL")
                .And.Contain("`hal_impact_damage` tinyint(1) NOT NULL DEFAULT 1").And.Contain("`updated` int unsigned NOT NULL DEFAULT 0")
                .And.Contain("PRIMARY KEY (`region_id`)").And.Contain("COLLATE=utf8mb4_unicode_520_ci"));
            Assert.That(Statements(Script().Read()).Count(l => l.Contains("INSERT")), Is.EqualTo(0), "no row: no row means the defaults and the switch off");
        }

        [Test]
        public void TheScriptIsAboveTheLineOfTenSoTheRulesOfAMinorApplyAndItPassesThem()
        {
            Assert.That(Script().Version, Is.GreaterThan(UpgradeCatalog.Newest().Rdb), "a minor's script: above the line of the newest major");

            ScriptContext context = UpgradeCatalog.ContextFor(SchemaKind.Region, 8, Halcyon.VersionInfo.MajorInterfaceVersion, 10);

            Assert.That(AdditiveScriptRules.Check(Script().Read(), context), Is.Empty);
        }

        [Test]
        public void TheBaseDumpHasTheThreeColumnsLastInPrimsAfterStartStringNullableWithNoDefaultAndRecordsTheStep()
        {
            string dump = Schemas.Read(SchemaKind.Region);

            Assert.That(dump, Does.Contain("  `StartString` varbinary(1024) DEFAULT NULL,\n  `Damage` double DEFAULT NULL,\n  `DamageType` int(11) DEFAULT NULL,\n  `Health` double DEFAULT NULL,\n  PRIMARY KEY (`UUID`)"));
            Assert.That(dump, Does.Contain("VALUES ('rdb', 8, 'damage-and-health', UTC_TIMESTAMP());"));
        }

        [Test]
        public void TheBaseDumpHasTheSameTableAsTheScript()
        {
            string dump = Schemas.Read(SchemaKind.Region);
            string table = Regex.Match(dump, @"CREATE TABLE `regioncombat` \(.*?\n\) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;", RegexOptions.Singleline).Value;
            string created = Regex.Match(Script().Read(), @"CREATE TABLE IF NOT EXISTS `regioncombat` \(.*?\n\) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;", RegexOptions.Singleline).Value;

            Assert.That(table, Is.Not.Empty);
            Assert.That(table.Replace("CREATE TABLE `", "CREATE TABLE IF NOT EXISTS `"), Is.EqualTo(created), "the dump and the script say the same table");
        }

        [Test]
        public void TheLineOfTheNewestMajorIsUnchangedAndAProcessNeedsEight()
        {
            Assert.That(UpgradeCatalog.Newest().Rdb, Is.EqualTo(4));
            Assert.That(SchemaRequirements.Rdb, Is.EqualTo(8));
        }
    }
}

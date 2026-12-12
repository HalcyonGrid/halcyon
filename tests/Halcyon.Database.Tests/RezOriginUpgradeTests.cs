using System.Linq;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// The two rez origin columns (handoff brief 105 batch S1-4, AGENTS.md rules 5 and 16: every 10.0 region upgrade is unreleased, so they are in region upgrade 4, in place, and no step of their own):
    /// <c>RezzerKey</c> (<c>binary(16)</c>, the key of the object or avatar that rezzed the object) and <c>StartString</c> (<c>varbinary(1024)</c>, the UTF-8 bytes of the start string), both nullable, last in
    /// <c>prims</c>, on the root's row only, added the way ADR 0047 point 2 allows a minor's script to (looked up first, <c>ALGORITHM=INSTANT</c>). Neither is a character column (a key is 16 bytes and a
    /// string is bytes), so neither has a collation or a row in the text-column table. The upgrade against a real MySQL is the controller's, in the integration tests.
    /// </summary>
    [TestFixture]
    public class RezOriginUpgradeTests
    {
        private static UpgradeScript Script()
        {
            return SchemaUpgrader.Scripts(SchemaKind.Region).Single(s => s.Version == 4);
        }

        [TestCase("RezzerKey", "binary(16)", 10)]
        [TestCase("StartString", "varbinary(1024)", 5)]
        public void EachColumnIsAGuardedAdditiveStatementAtTheEndOfRegionUpgradeFour(string column, string type, int fromTheEnd)
        {
            string text = Script().Read();
            string[] statements = SqlScript.Split(text).ToArray();

            string[] block = statements.Skip(statements.Length - fromTheEnd).Take(5).ToArray();
            Assert.That(block[0], Does.Contain("information_schema.columns").And.Contain("table_name = 'prims'").And.Contain("column_name = '" + column + "'"), "looked up first, so it is safe to run twice");
            Assert.That(block[1], Does.Contain("ALTER TABLE `prims` ADD COLUMN `" + column + "` " + type + " NULL, ALGORITHM=INSTANT").And.Contain("'DO 0'"));
            Assert.That(block.Count(s => s.StartsWith("PREPARE ")), Is.EqualTo(1));
            Assert.That(SchemaUpgrader.Scripts(SchemaKind.Region).Max(s => s.Version), Is.EqualTo(8), "the fifth to the eighth are the scripts of a minor (10.1: primitem-acquired, parcel-privacy, landaccesslist-expires, damage-and-health), above the line of 10 and checked by AdditiveUpgradeRulesTests; no step of this change's own");
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE").And.Not.Contain("INSERT"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
        }

        [Test]
        public void TheScriptStillPassesTheRulesOfWhatAMinorMayDo()
        {
            ScriptContext context = UpgradeCatalog.ContextFor(SchemaKind.Region, 4, Halcyon.VersionInfo.MajorInterfaceVersion, 10);

            Assert.That(AdditiveScriptRules.Check(Script().Read(), context), Is.Empty);
        }

        [Test]
        public void TheBaseDumpHasBothColumnsInPrimsAfterLinksetDataNullableWithNoDefaultAndNoStepOfTheirOwn()
        {
            string dump = Schemas.Read(SchemaKind.Region);

            Assert.That(dump, Does.Contain("  `LinksetData` mediumblob,\n  `RezzerKey` binary(16) DEFAULT NULL,\n  `StartString` varbinary(1024) DEFAULT NULL,\n  `Damage` double DEFAULT NULL,\n  `DamageType` int(11) DEFAULT NULL,\n  `Health` double DEFAULT NULL,\n  PRIMARY KEY (`UUID`)"));
            Assert.That(dump, Does.Not.Contain("'rez-origin'"), "no step of its own");
        }

        [Test]
        public void TheLineOfTheNewestMajorIsUnchanged()
        {
            Assert.That(UpgradeCatalog.Newest().Rdb, Is.EqualTo(4));
            Assert.That(SchemaRequirements.Rdb, Is.EqualTo(8), "a 10.1 process needs the minor's scripts (region upgrades 5 to 8), the line of 10 stays 4");
        }
    }
}

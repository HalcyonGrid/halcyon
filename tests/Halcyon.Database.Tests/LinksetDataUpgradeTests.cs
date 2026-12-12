using System.Linq;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// The linkset data column (handoff brief 105 batch S2-1, ADR scripting/0003 point 10, AGENTS.md rule 16: every 10.0 region upgrade is unreleased, so it is in region upgrade 4, in place): one nullable <c>mediumblob</c> column <c>LinksetData</c> (the two columns of batch S1-4 follow it), added the way ADR 0047
    /// point 2 allows a minor's script to (looked up first, <c>ALGORITHM=INSTANT</c>), so that the additive-upgrade test passes whichever side of the freeze it lands, and the base dump says the same.
    /// The upgrade against a real MySQL (twice, and on a database without the column) is the controller's, in the integration tests.
    /// </summary>
    [TestFixture]
    public class LinksetDataUpgradeTests
    {
        private static UpgradeScript Script()
        {
            return SchemaUpgrader.Scripts(SchemaKind.Region).Single(s => s.Version == 4);
        }

        [Test]
        public void TheColumnIsTheLastStatementsOfRegionUpgradeFourAndNoStepOfItsOwn()
        {
            UpgradeScript fourth = Script();
            string text = fourth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(fourth.Name, Is.EqualTo("terrain-pbr-materials"));
            Assert.That(SchemaUpgrader.Scripts(SchemaKind.Region).Max(s => s.Version), Is.EqualTo(8), "the fifth to the eighth are the scripts of a minor (10.1: primitem-acquired, parcel-privacy, landaccesslist-expires, damage-and-health), above the line of 10 and checked by AdditiveUpgradeRulesTests; no step of this change's own");
            Assert.That(statements.Take(statements.Length - 15).Count(s => s.StartsWith("CREATE TABLE IF NOT EXISTS `region_terrain_materials`")), Is.EqualTo(1), "the table first, as before");
            string[] column = statements.Skip(statements.Length - 15).Take(5).ToArray();   // the two columns of batch S1-4 follow (RezOriginUpgradeTests)
            Assert.That(column[0], Does.Contain("information_schema.columns").And.Contain("table_name = 'prims'").And.Contain("column_name = 'LinksetData'"), "looked up first, so it is safe to run twice");
            Assert.That(column[1], Does.Contain("ALTER TABLE `prims` ADD COLUMN `LinksetData` mediumblob NULL, ALGORITHM=INSTANT").And.Contain("'DO 0'"));
            Assert.That(column.Count(s => s.StartsWith("PREPARE ")), Is.EqualTo(1));
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE").And.Not.Contain("INSERT"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
        }

        [Test]
        public void TheScriptPassesTheRulesOfWhatAMinorMayDo()
        {
            ScriptContext context = UpgradeCatalog.ContextFor(SchemaKind.Region, 4, Halcyon.VersionInfo.MajorInterfaceVersion, 10);

            Assert.That(AdditiveScriptRules.Check(Script().Read(), context), Is.Empty);
        }

        [Test]
        public void TheBaseDumpHasTheColumnLastInPrimsAndRecordsTheUpgrade()
        {
            string dump = Schemas.Read(SchemaKind.Region);

            Assert.That(dump, Does.Contain("  `ServerFlags` int(11) NOT NULL DEFAULT '0',\n  `LinksetData` mediumblob,\n  `RezzerKey` binary(16) DEFAULT NULL,\n  `StartString` varbinary(1024) DEFAULT NULL,\n  `Damage` double DEFAULT NULL,\n  `DamageType` int(11) DEFAULT NULL,\n  `Health` double DEFAULT NULL,\n  PRIMARY KEY (`UUID`),\n  KEY `prims_regionuuid`"), "nullable, no default, before the two columns of batch S1-4 that follow it");
            Assert.That(dump, Does.Not.Contain("'linkset-data'"), "no step of its own");
        }

        [Test]
        public void TheLineOfTheNewestMajorIsUnchanged()
        {
            Assert.That(UpgradeCatalog.Newest().Rdb, Is.EqualTo(4));
            Assert.That(SchemaRequirements.Rdb, Is.EqualTo(8), "a 10.1 process needs the minor's scripts (region upgrades 5 to 8), the line of 10 stays 4");
        }
    }
}

using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>The upgrade scripts embedded in the tool: named, numbered and consistent with the base dumps. Running them is in Halcyon.IntegrationTests.</summary>
    [TestFixture]
    public class SchemaUpgraderTests
    {
        [TestCase(SchemaKind.Core)]
        [TestCase(SchemaKind.Region)]
        public void EverySeriesIsNumberedFromOneWithoutGaps(SchemaKind kind)
        {
            int[] versions = SchemaUpgrader.Scripts(kind).Select(s => s.Version).ToArray();

            Assert.That(versions, Is.EqualTo(Enumerable.Range(1, versions.Length).ToArray()));
        }

        [Test]
        public void TheFirstCoreUpgradeIsTheArgon2idColumns()
        {
            UpgradeScript first = SchemaUpgrader.Scripts(SchemaKind.Core).First();

            Assert.That(first.Version, Is.EqualTo(1));
            Assert.That(first.Name, Is.EqualTo("users-argon2id"));
            Assert.That(first.Read(), Does.Contain("passwordHash2").And.Contain("passwordScheme").And.Contain("passwordMarker"));
        }

        [Test]
        public void AScriptSplitsIntoTheStatementsItsWrittenAs()
        {
            // Three columns, each a lookup, a statement built from it, and the three that run it.
            string[] statements = SqlScript.Split(SchemaUpgrader.Scripts(SchemaKind.Core).First().Read()).ToArray();

            Assert.That(statements, Has.Length.EqualTo(15));
            Assert.That(statements.Count(s => s.StartsWith("PREPARE ")), Is.EqualTo(3));
            Assert.That(statements.Count(s => s.StartsWith("EXECUTE ")), Is.EqualTo(3));
            Assert.That(statements.Where(s => s.StartsWith("SET @halcyon_sql")), Has.All.Contain("ALTER TABLE `users` ADD COLUMN"));
        }

        [Test]
        public void TheSecondCoreUpgradeWidensTheOfflineBucketAndDropsNothing()
        {
            UpgradeScript second = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 2);
            string text = second.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(second.Name, Is.EqualTo("offline-bucket-text"));
            // One lookup, the statement built from it, and the three that run it.
            Assert.That(statements, Has.Length.EqualTo(5));
            Assert.That(statements.Count(s => s.StartsWith("PREPARE ")), Is.EqualTo(1));
            Assert.That(statements.Count(s => s.StartsWith("EXECUTE ")), Is.EqualTo(1));
            Assert.That(statements.Single(s => s.StartsWith("SET @halcyon_sql")), Does.Contain("ALTER TABLE `offlines` MODIFY COLUMN `binaryBucket` text NOT NULL"));
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
        }

        [Test]
        public void TheThirdCoreUpgradeAddsTheBotAttachmentColumnsAndDropsNothing()
        {
            UpgradeScript third = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 3);
            string text = third.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(third.Name, Is.EqualTo("bot-outfit-attachment-source"));
            // Two columns, each a lookup, a statement built from it, and the three that run it.
            Assert.That(statements, Has.Length.EqualTo(10));
            Assert.That(statements.Count(s => s.StartsWith("PREPARE ")), Is.EqualTo(2));
            Assert.That(text, Does.Contain("ADD COLUMN `source` tinyint(4) NOT NULL DEFAULT 0").And.Contain("ADD COLUMN `name` varchar(255) NOT NULL DEFAULT "));
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
            Assert.That(Schemas.Read(SchemaKind.Core), Does.Contain("`source` tinyint(4) NOT NULL DEFAULT 0,\n  `name` varchar(255) NOT NULL DEFAULT '',\n  KEY `IDX_ID_OUTFIT`"),
                "botattachments has both columns in the dump");
        }

        [Test]
        public void TheFourthCoreUpgradeAddsOneTableAndTouchesNothingElse()
        {
            UpgradeScript fourth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 4);
            string text = fourth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(fourth.Name, Is.EqualTo("adminapi-pending-revocations"));
            Assert.That(statements, Has.Length.EqualTo(1));
            Assert.That(statements[0], Does.StartWith("CREATE TABLE IF NOT EXISTS `adminapi_pending_revocations`"));
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("ALTER").And.Not.Contain("UPDATE"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
            Assert.That(Schemas.Read(SchemaKind.Core), Does.Contain("CREATE TABLE `adminapi_pending_revocations`"), "the base dump has it too");
        }

        [Test]
        public void TheCoreDumpAlreadyIncludesEveryCoreUpgrade()
        {
            // A database made from the dump must not be "upgraded" again, and one made before must be: the dump
            // records the highest version it includes in schema_version, which has to be the highest script there is.
            string dump = Schemas.Read(SchemaKind.Core);
            int[] recorded = Regex.Matches(dump, @"INSERT INTO `schema_version` \(`series`, `version`, `name`, `applied`\) VALUES \('core', (\d+),")
                .Select(m => int.Parse(m.Groups[1].Value)).ToArray();

            Assert.That(recorded, Is.EqualTo(SchemaUpgrader.Scripts(SchemaKind.Core).Select(s => s.Version).ToArray()));
            Assert.That(dump, Does.Contain("`passwordHash2` varchar(255) DEFAULT NULL").And.Contain("`passwordScheme` tinyint(4) DEFAULT NULL").And.Contain("`passwordMarker` char(32) DEFAULT NULL"));
            Assert.That(dump, Does.Contain("`binaryBucket` text NOT NULL,\n  `parentEstateId`"), "offlines.binaryBucket is text in the dump (core upgrade 2)");
        }

        [Test]
        public void UpgradeIsAnOptionOfTheCommandLine()
        {
            CommandLineOptions options = CommandLineOptions.Parse(new[] { "--upgrade", "--type=core", "--host=h", "--user=u" });

            Assert.That(options.Errors, Is.Empty);
            Assert.That(options.Operation, Is.EqualTo(DatabaseOperation.Upgrade));
        }

        [Test]
        public void UpgradeWithoutATypePrintsUsageAndExitsOne()
        {
            StringWriter output = new StringWriter();
            StringWriter error = new StringWriter();

            Assert.That(Program.Run(new[] { "--upgrade", "--host=h", "--user=u" }, output, error), Is.EqualTo(1));
            Assert.That(output.ToString(), Does.Contain("--upgrade"));
        }

        [Test]
        public void UpgradeWithAnUnknownTypeIsNamed()
        {
            StringWriter error = new StringWriter();

            Assert.That(Program.Run(new[] { "--upgrade", "--type=nope", "--host=h", "--user=u" }, new StringWriter(), error), Is.EqualTo(1));
            Assert.That(error.ToString(), Does.Contain("Unknown database type: nope"));
        }
    }
}

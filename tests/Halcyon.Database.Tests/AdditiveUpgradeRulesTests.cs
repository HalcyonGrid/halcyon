using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Data;
using NUnit.Framework;

namespace Halcyon.Database.Tests
{
    /// <summary>
    /// ADR 0047 point 2, enforced by a test and not by review: every upgrade script above the newest major's line in <c>database/upgrades/majors.toml</c> is a minor's, run on a
    /// live grid, and must match the list of what a minor may do; a major's script says so on its first line. The rules are also run over the scripts at or below the line, which must
    /// be rejected where they were a major's (core 2, 5, 6, 11, 15, 19 and rdb 1), so that a change to the rules that stops catching them fails.
    /// </summary>
    [TestFixture]
    public class AdditiveUpgradeRulesTests
    {
        private static readonly int ProductMajor = Halcyon.VersionInfo.MajorInterfaceVersion;

        private static ScriptContext Context(int newestRecordedMajor = 10, params string[] existingTables)
        {
            return new ScriptContext
            {
                ExistingTables = new HashSet<string>(existingTables.Concat(new[] { "users", "offlines", "regions" }), StringComparer.OrdinalIgnoreCase),
                ExistingViews = new HashSet<string>(new[] { "im_account_state" }, StringComparer.OrdinalIgnoreCase),
                ProductMajor = ProductMajor,
                NewestRecordedMajor = newestRecordedMajor,
            };
        }

        private static string Guarded(string alter)
        {
            return "SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' AND column_name = 'x');\n"
                + "SET @halcyon_sql := IF(@halcyon_exists = 0, '" + alter + "', 'DO 0');\n"
                + "PREPARE halcyon_stmt FROM @halcyon_sql;\nEXECUTE halcyon_stmt;\nDEALLOCATE PREPARE halcyon_stmt;\n";
        }

        private static string NewTable(string name = "brand_new", string options = "ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci")
        {
            return "CREATE TABLE IF NOT EXISTS `" + name + "` (\n  `id` int unsigned NOT NULL AUTO_INCREMENT,\n  `name` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',\n  PRIMARY KEY (`id`),\n  KEY `IDX_name` (`name`)\n) " + options + ";\n";
        }

        // ---- what a minor's script may do ----

        private static List<string> ProblemsAbove(UpgradeCatalog.MajorLine line)
        {
            List<string> problems = new List<string>();

            foreach (SchemaKind kind in new[] { SchemaKind.Core, SchemaKind.Region })
            {
                foreach (UpgradeScript script in SchemaUpgrader.Scripts(kind).Where(s => s.Version > line.Of(kind)))
                {
                    ScriptContext context = UpgradeCatalog.ContextFor(kind, script.Version, ProductMajor, line.Major);
                    foreach (Violation violation in AdditiveScriptRules.Check(script.Read(), context))
                        problems.Add(script.Series + " " + script.Version + " " + script.Name + ": " + violation);
                }
            }

            return problems;
        }

        [Test]
        public void EveryScriptAboveTheNewestMajorsLineIsAdditive()
        {
            Assert.That(ProblemsAbove(UpgradeCatalog.Newest()), Is.Empty,
                "a minor's script may only add (ADR 0047 point 2, docs/database.md); a script of the next major says so on its first line");
        }

        [Test]
        public void TheCheckOverTheScriptsAboveTheLineFailsWhenOneIsNotAdditive()
        {
            // Nothing is above the line of 10 yet, so the test above is quiet. Move the line down to see it speak: every script above core 1 and rdb 0 is checked,
            // and the ones that were a major's are named with the record's number.
            List<string> problems = ProblemsAbove(new UpgradeCatalog.MajorLine(ProductMajor, 1, 0));

            Assert.That(problems, Has.Some.StartWith("core 2 offline-bucket-text").And.Some.Contain("ADR 0047"));
            Assert.That(problems, Has.Some.StartWith("core 19 ").And.Some.StartWith("rdb 1 "));
        }

        [TestCase("a new table", "NEW")]
        [TestCase("a nullable column last, ALGORITHM=INSTANT", "ALTER TABLE `users` ADD COLUMN `nickname` varchar(64) NULL DEFAULT NULL, ALGORITHM=INSTANT")]
        [TestCase("a column with no NOT NULL", "ALTER TABLE `users` ADD COLUMN `flags` int unsigned, ALGORITHM=INSTANT")]
        [TestCase("a defaulted NOT NULL column", "ALTER TABLE `users` ADD COLUMN `tier` tinyint NOT NULL DEFAULT 0, ALGORITHM=INSTANT")]
        [TestCase("two columns in one statement", "ALTER TABLE `users` ADD COLUMN `a` int NULL, ADD COLUMN `b` int NOT NULL DEFAULT 1, ALGORITHM=INSTANT")]
        [TestCase("a non-unique index, online", "ALTER TABLE `users` ADD KEY `IDX_nick` (`nickname`(16)), ALGORITHM=INPLACE, LOCK=NONE")]
        [TestCase("INDEX spelled out", "ALTER TABLE `users` ADD INDEX `IDX_nick` (`nickname`), ALGORITHM=INPLACE, LOCK=NONE")]
        public void AnAllowedFormPasses(string what, string alter)
        {
            string script = alter == "NEW" ? NewTable() : Guarded(alter.Replace("'", "''"));

            Assert.That(AdditiveScriptRules.Check(script, Context()), Is.Empty, what);
        }

        [Test]
        public void ANewViewAndRowsInsertedWithInsertIgnorePass()
        {
            string script = "CREATE OR REPLACE SQL SECURITY DEFINER VIEW `brand_new_view` AS SELECT `UUID` FROM `users`;\n"
                + "INSERT IGNORE INTO `reserved_name_patterns` (`pattern`, `created`) VALUES ('x.*', UNIX_TIMESTAMP()), ('y.*', UNIX_TIMESTAMP());\n"
                + "INSERT IGNORE INTO `adminapi_account_scopes` (`userId`, `scope`) SELECT `UUID`, 'a:b' FROM `users` WHERE `godLevel` >= 250;\n";

            Assert.That(AdditiveScriptRules.Check(script, Context()), Is.Empty);
        }

        [Test]
        public void TheGuardMayChooseTheStatementInEitherBranch()
        {
            string script = "SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' AND column_name = 'x');\n"
                + "SET @halcyon_sql := IF(@halcyon_exists > 0, 'DO 0', 'ALTER TABLE `users` ADD COLUMN `x` int NULL, ALGORITHM=INSTANT');\n"
                + "PREPARE halcyon_stmt FROM @halcyon_sql;\nEXECUTE halcyon_stmt;\nDEALLOCATE PREPARE halcyon_stmt;\n";

            Assert.That(AdditiveScriptRules.Check(script, Context()), Is.Empty);
        }

        // ---- what it may not ----

        [TestCase("MODIFY", "ALTER TABLE `users` MODIFY COLUMN `username` varchar(64) NOT NULL", ViolationKind.ChangesExisting)]
        [TestCase("CHANGE", "ALTER TABLE `users` CHANGE COLUMN `username` `login` varchar(32) NOT NULL", ViolationKind.ChangesExisting)]
        [TestCase("DROP COLUMN", "ALTER TABLE `users` DROP COLUMN `username`", ViolationKind.ChangesExisting)]
        [TestCase("RENAME", "ALTER TABLE `users` RENAME COLUMN `username` TO `login`", ViolationKind.ChangesExisting)]
        [TestCase("a primary key", "ALTER TABLE `users` ADD PRIMARY KEY (`x`)", ViolationKind.ChangesExisting)]
        [TestCase("a unique key", "ALTER TABLE `users` ADD UNIQUE KEY `UQ_x` (`x`), ALGORITHM=INPLACE, LOCK=NONE", ViolationKind.ChangesExisting)]
        [TestCase("a foreign key", "ALTER TABLE `users` ADD FOREIGN KEY (`x`) REFERENCES `regions` (`id`)", ViolationKind.ChangesExisting)]
        [TestCase("a rebuild", "ALTER TABLE `users` ENGINE=InnoDB", ViolationKind.ChangesExisting)]
        [TestCase("a row format", "ALTER TABLE `users` ROW_FORMAT=DYNAMIC", ViolationKind.ChangesExisting)]
        [TestCase("CONVERT TO", "ALTER TABLE `users` CONVERT TO CHARACTER SET utf8mb4", ViolationKind.ChangesExisting)]
        [TestCase("a column in the middle", "ALTER TABLE `users` ADD COLUMN `x` int NULL AFTER `username`, ALGORITHM=INSTANT", ViolationKind.ChangesExisting)]
        [TestCase("a column first", "ALTER TABLE `users` ADD COLUMN `x` int NULL FIRST, ALGORITHM=INSTANT", ViolationKind.ChangesExisting)]
        public void AChangeToWhatExistsIsRefusedWithTheReason(string what, string alter, ViolationKind kind)
        {
            List<Violation> violations = AdditiveScriptRules.Check(Guarded(alter), Context());

            Assert.That(violations.Select(v => v.Kind), Does.Contain(kind), what);
            Assert.That(violations.Select(v => v.Reason), Has.Some.Contain("ADR 0047"), "the failure names the record");
            Assert.That(violations.Select(v => v.Statement), Has.Some.Contain("ALTER TABLE"), "and the statement");
        }

        [TestCase("rows deleted", "DELETE FROM `adminapi_account_scopes` WHERE `scope` = 'x'")]
        [TestCase("rows updated", "UPDATE `users` SET `godLevel` = 0")]
        [TestCase("rows replaced", "REPLACE INTO `gridsettings` (`name`, `value`) VALUES ('a', 'b')")]
        [TestCase("a table dropped", "DROP TABLE `users`")]
        [TestCase("a table truncated", "TRUNCATE TABLE `users`")]
        [TestCase("a trigger", "CREATE TRIGGER t BEFORE INSERT ON `users` FOR EACH ROW SET NEW.x = 1")]
        public void ADirectStatementThatChangesWhatExistsIsRefused(string what, string statement)
        {
            List<Violation> violations = AdditiveScriptRules.Check(statement + ";\n", Context());

            Assert.That(violations, Is.Not.Empty, what);
            Assert.That(violations.Select(v => v.Kind), Does.Contain(ViolationKind.ChangesExisting), what);
        }

        [TestCase("no ALGORITHM stated", "ALTER TABLE `users` ADD COLUMN `x` int NULL")]
        [TestCase("ALGORITHM=COPY", "ALTER TABLE `users` ADD COLUMN `x` int NULL, ALGORITHM=COPY")]
        [TestCase("ALGORITHM=INPLACE for a column", "ALTER TABLE `users` ADD COLUMN `x` int NULL, ALGORITHM=INPLACE, LOCK=NONE")]
        [TestCase("a NOT NULL column with no default", "ALTER TABLE `users` ADD COLUMN `x` int NOT NULL, ALGORITHM=INSTANT")]
        [TestCase("an AUTO_INCREMENT column", "ALTER TABLE `users` ADD COLUMN `x` int NULL AUTO_INCREMENT, ALGORITHM=INSTANT")]
        [TestCase("an index with no online clause", "ALTER TABLE `users` ADD KEY `IDX_x` (`x`)")]
        [TestCase("an index with only the algorithm", "ALTER TABLE `users` ADD KEY `IDX_x` (`x`), ALGORITHM=INPLACE")]
        [TestCase("a column and an index together", "ALTER TABLE `users` ADD COLUMN `x` int NULL, ADD KEY `IDX_x` (`x`), ALGORITHM=INSTANT")]
        [TestCase("a statement that is not an ALTER", "SELECT 1")]
        public void AnAlterOutsideTheAllowedShapeIsRefused(string what, string alter)
        {
            Assert.That(AdditiveScriptRules.Check(Guarded(alter), Context()), Is.Not.Empty, what);
        }

        [Test]
        public void AnAlterThatIsNotBehindAGuardIsRefused()
        {
            // Every script is safe to run again; a bare ALTER fails the second time ("Duplicate column name").
            string script = "ALTER TABLE `users` ADD COLUMN `x` int NULL, ALGORITHM=INSTANT;\n";

            Assert.That(AdditiveScriptRules.Check(script, Context()).Select(v => v.Kind), Does.Contain(ViolationKind.NotAllowed));
        }

        [Test]
        public void DdlBuiltWithConcatIsRefused()
        {
            string script = "SET @halcyon_exists := (SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'users' AND column_name = 'x');\n"
                + "SET @halcyon_sql := IF(@halcyon_exists = 0, CONCAT('ALTER TABLE `users` ADD COLUMN `x` int NULL', ', ALGORITHM=INSTANT'), 'DO 0');\n"
                + "PREPARE halcyon_stmt FROM @halcyon_sql;\nEXECUTE halcyon_stmt;\nDEALLOCATE PREPARE halcyon_stmt;\n";

            List<Violation> violations = AdditiveScriptRules.Check(script, Context());

            Assert.That(violations.Select(v => v.Reason), Has.Some.Contain("CONCAT"));
        }

        [Test]
        public void ATableThatExistsAndAViewThatExistsAreNotNew()
        {
            Assert.That(AdditiveScriptRules.Check(NewTable("users"), Context()).Select(v => v.Reason), Has.Some.Contain("exists"));
            Assert.That(AdditiveScriptRules.Check("CREATE OR REPLACE VIEW `im_account_state` AS SELECT 1;\n", Context()).Select(v => v.Reason), Has.Some.Contain("view im_account_state exists"));
        }

        [Test]
        public void ANewTableIsUtf8mb4AndHasNoForeignKey()
        {
            Assert.That(AdditiveScriptRules.Check(NewTable(options: "ENGINE=InnoDB DEFAULT CHARSET=utf8"), Context()).Select(v => v.Reason), Has.Some.Contain("utf8mb4"));
            Assert.That(AdditiveScriptRules.Check(NewTable(options: "ENGINE=InnoDB"), Context()).Select(v => v.Reason), Has.Some.Contain("utf8mb4"));

            string withForeignKey = "CREATE TABLE IF NOT EXISTS `brand_new` (`id` int NOT NULL, `u` char(36) NOT NULL, FOREIGN KEY (`u`) REFERENCES `users` (`UUID`)) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;\n";
            Assert.That(AdditiveScriptRules.Check(withForeignKey, Context()), Is.Not.Empty);
        }

        [Test]
        public void ATableCreatedWithoutIfNotExistsAndAnInsertWithoutIgnoreAreRefused()
        {
            Assert.That(AdditiveScriptRules.Check("CREATE TABLE `brand_new` (`id` int) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;\n", Context()), Is.Not.Empty);
            Assert.That(AdditiveScriptRules.Check("INSERT INTO `gridsettings` (`name`) VALUES ('x');\n", Context()), Is.Not.Empty);
        }

        [Test]
        public void ADataValueThatSpellsAKeywordIsNotMistakenForDdl()
        {
            string script = "INSERT IGNORE INTO `reserved_name_patterns` (`pattern`, `created`) VALUES ('drop.*', UNIX_TIMESTAMP()), ('delete.*', UNIX_TIMESTAMP());\n";

            Assert.That(AdditiveScriptRules.Check(script, Context()), Is.Empty);
        }

        [Test]
        public void AnythingNobodyThoughtOfFailsBecauseTheRuleIsAListOfWhatIsAllowed()
        {
            // No word of the deny list is in it; it is simply not on the allow list.
            List<Violation> violations = AdditiveScriptRules.Check("ANALYZE TABLE `users`;\n", Context());

            Assert.That(violations.Select(v => v.Kind), Is.EqualTo(new[] { ViolationKind.NotAllowed }));
        }

        // ---- a major's script ----

        [Test]
        public void AMajorsScriptSaysSoOnItsFirstLineAndIsAcceptedOnlyForTheBuildsOwnMajorAboveTheNewestRecorded()
        {
            string marked = "-- halcyon-upgrade: major " + (ProductMajor + 1) + "\n" + Guarded("ALTER TABLE `users` MODIFY COLUMN `username` varchar(64) NOT NULL");

            // The build is the next major, and that major is not in majors.toml yet: its own scripts run with the grid stopped.
            ScriptContext next = new ScriptContext { ProductMajor = ProductMajor + 1, NewestRecordedMajor = ProductMajor };
            Assert.That(AdditiveScriptRules.Check(marked, next), Is.Empty);

            // In this major's build the marker is refused, and the script is then checked like any other: a destructive script cannot land by being marked.
            List<Violation> inThisMajor = AdditiveScriptRules.Check(marked, Context());
            Assert.That(inThisMajor.Select(v => v.Kind), Does.Contain(ViolationKind.BadMarker));
            Assert.That(inThisMajor.Select(v => v.Kind), Does.Contain(ViolationKind.ChangesExisting));
        }

        [Test]
        public void AMarkerForTheMajorAlreadyRecordedIsRefused()
        {
            string marked = "-- halcyon-upgrade: major " + ProductMajor + "\n" + Guarded("ALTER TABLE `users` MODIFY COLUMN `username` varchar(64) NOT NULL");

            List<Violation> violations = AdditiveScriptRules.Check(marked, Context(newestRecordedMajor: ProductMajor));

            Assert.That(violations.Select(v => v.Kind), Does.Contain(ViolationKind.BadMarker));
            Assert.That(violations.Select(v => v.Reason), Has.Some.Contain("not above the newest major"));
        }

        [TestCase("-- halcyon-upgrade: major 11\r\nSELECT 1;", 11)]
        [TestCase("-- halcyon-upgrade: major 11\nSELECT 1;", 11)]
        [TestCase("﻿-- halcyon-upgrade: major 12\nSELECT 1;", 12)]
        [TestCase("-- Core upgrade 22: x\n-- halcyon-upgrade: major 11\n", null)]
        [TestCase("-- halcyon-upgrade: major eleven\n", null)]
        public void TheMarkerIsTheFirstLineOnly(string script, int? expected)
        {
            Assert.That(AdditiveScriptRules.MarkerOf(script), Is.EqualTo(expected));
        }

        // ---- majors.toml ----

        [Test]
        public void MajorsTomlIsReadAndNamesBothSeriesOfEveryMajor()
        {
            IReadOnlyList<UpgradeCatalog.MajorLine> lines = UpgradeCatalog.ParseMajors("[10]\ncore = 21 # c\nrdb = 4\n\n[11]\ncore = 25\nrdb = 6\n");

            Assert.That(lines.Select(l => (l.Major, l.Core, l.Rdb)), Is.EqualTo(new[] { (10, 21, 4), (11, 25, 6) }));
            Assert.Throws<InvalidOperationException>(() => UpgradeCatalog.ParseMajors("[10]\ncore = 21\n"));
            Assert.Throws<InvalidOperationException>(() => UpgradeCatalog.ParseMajors("core = 21\n"));
        }

        [Test]
        public void TheLinesNeverMoveBackwardsAndNeverPassTheScriptsThatExist()
        {
            IReadOnlyList<UpgradeCatalog.MajorLine> lines = UpgradeCatalog.Majors();

            Assert.That(lines, Is.Not.Empty);
            Assert.That(lines.Select(l => l.Major), Is.Ordered.Ascending);
            for (int i = 1; i < lines.Count; i++)
            {
                Assert.That(lines[i].Core, Is.GreaterThanOrEqualTo(lines[i - 1].Core), "core line of " + lines[i].Major);
                Assert.That(lines[i].Rdb, Is.GreaterThanOrEqualTo(lines[i - 1].Rdb), "rdb line of " + lines[i].Major);
            }

            Assert.That(lines.Last().Core, Is.LessThanOrEqualTo(UpgradeCatalog.HighestScript(SchemaKind.Core)), "a line names a script that exists");
            Assert.That(lines.Last().Rdb, Is.LessThanOrEqualTo(UpgradeCatalog.HighestScript(SchemaKind.Region)), "a line names a script that exists");
            Assert.That(lines.Last().Major, Is.LessThanOrEqualTo(ProductMajor), "a build knows no major above its own");
        }

        [Test]
        public void TheNewestMajorIsTheBuildsOwnUntilTheNextMajorIsStarted()
        {
            Assert.That(UpgradeCatalog.Newest().Major, Is.EqualTo(ProductMajor), "majors.toml has a table for the major this build is (its freeze fixes the line)");
        }

        // ---- the rules, over history ----

        // The scripts that were a major's: each changes something that exists, and the rules must say so for that reason.
        private static readonly (SchemaKind Kind, int Version, string Why)[] WereAMajors =
        {
            (SchemaKind.Core, 2, "MODIFY"),
            (SchemaKind.Core, 5, "MODIFY"),
            (SchemaKind.Core, 6, "PRIMARY KEY"),
            (SchemaKind.Core, 11, "MODIFY"),
            (SchemaKind.Core, 15, "DELETE"),
            (SchemaKind.Core, 19, "MODIFY"),
            (SchemaKind.Core, 21, "MODIFY"),   // brief 117 stage 4: the economy statements, in place in the unreleased script (rule 16)
            (SchemaKind.Region, 1, "MODIFY"),
        };

        [Test]
        public void TheRulesRejectTheEightScriptsThatNeededTheGridStoppedEachForItsReason()
        {
            foreach ((SchemaKind kind, int version, string why) in WereAMajors)
            {
                UpgradeScript script = SchemaUpgrader.Scripts(kind).Single(s => s.Version == version);
                List<Violation> violations = AdditiveScriptRules.Check(script.Read(), UpgradeCatalog.ContextFor(kind, version, ProductMajor, ProductMajor));

                Assert.That(violations.Where(v => v.Kind == ViolationKind.ChangesExisting).Select(v => v.Reason), Has.Some.Contain(why),
                    script.Series + " " + version + " " + script.Name + " is rejected as a change to what exists (" + why + ")");
            }
        }

        [Test]
        public void ExactlyTheseOldScriptsAreRejectedAndTheOthersPass()
        {
            // The scripts that changed what existed are the eight above (core 21 became one when brief 117 put the economy columns and trigger in it). Four more are rejected for a lesser reason, which the ADR does not list and which is honest to say:
            // they only ever added, but they predate the rule that an added column states ALGORITHM=INSTANT (core 1, 3, rdb 3), that DDL is not built with CONCAT (core 3) and that a
            // new table is utf8mb4 (core 4, written as utf8 before AGENTS.md rule 5). None of the four is a stop-the-grid script. The rest of the history passes, which shows the
            // rules accept the forms the minors will use.
            string[] rejected = { "core 1", "core 2", "core 3", "core 4", "core 5", "core 6", "core 11", "core 15", "core 19", "core 21", "rdb 1", "rdb 3" };
            string[] changeExisting = { "core 2", "core 5", "core 6", "core 11", "core 15", "core 19", "core 21", "rdb 1" };

            List<string> actualRejected = new List<string>();
            List<string> actualChanging = new List<string>();
            foreach (SchemaKind kind in new[] { SchemaKind.Core, SchemaKind.Region })
            {
                foreach (UpgradeScript script in SchemaUpgrader.Scripts(kind))
                {
                    List<Violation> violations = AdditiveScriptRules.Check(script.Read(), UpgradeCatalog.ContextFor(kind, script.Version, ProductMajor, ProductMajor));
                    if (violations.Count > 0)
                        actualRejected.Add(script.Series + " " + script.Version);
                    if (violations.Any(v => v.Kind == ViolationKind.ChangesExisting))
                        actualChanging.Add(script.Series + " " + script.Version);
                }
            }

            Assert.That(actualRejected, Is.EquivalentTo(rejected));
            Assert.That(actualChanging, Is.EquivalentTo(changeExisting), "the list of the eight is complete and none of the others changes what exists");
        }

        [Test]
        public void TheScriptsAFreshMinorWouldCopyAreTheOnesTheRulesAccept()
        {
            // Core 7 to 10, 12 to 14, 16 to 18 and 20 and rdb 2 and 4 are the shapes (new tables, a view, INSERT IGNORE ... SELECT, seed rows) a minor's script has.
            foreach ((SchemaKind kind, int version) in new[] { (SchemaKind.Core, 7), (SchemaKind.Core, 10), (SchemaKind.Core, 12), (SchemaKind.Core, 20), (SchemaKind.Region, 2), (SchemaKind.Region, 4) })
            {
                UpgradeScript script = SchemaUpgrader.Scripts(kind).Single(s => s.Version == version);

                Assert.That(AdditiveScriptRules.Check(script.Read(), UpgradeCatalog.ContextFor(kind, version, ProductMajor, ProductMajor)), Is.Empty, script.Series + " " + version);
            }
        }
    }
}

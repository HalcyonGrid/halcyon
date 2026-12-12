using System;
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
            Assert.That(Schemas.Read(SchemaKind.Core), Does.Contain("`source` tinyint(4) NOT NULL DEFAULT 0,\n  `name` varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL DEFAULT '',\n  KEY `IDX_ID_OUTFIT`"),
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
        public void TheSixthCoreUpgradeAddsTheOfflineColumnsAndTheRateCounterAndDropsNothing()
        {
            UpgradeScript sixth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 6);
            string text = sixth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(sixth.Name, Is.EqualTo("offline-messages"));
            Assert.That(text, Does.Contain("ADD COLUMN `id` bigint unsigned NOT NULL AUTO_INCREMENT AFTER `offlineVal`, ADD PRIMARY KEY (`id`)"), "the key goes after the last toolkit column");
            Assert.That(text, Does.Contain("ADD COLUMN `expiresAt` int unsigned NULL").And.Contain("ADD KEY `IDX_expiresAt`").And.Contain("ADD COLUMN `claimUntil` int unsigned NULL")
                .And.Contain("ADD COLUMN `attempts` tinyint unsigned NOT NULL DEFAULT 0"));
            Assert.That(text, Does.Contain("ADD COLUMN `claimId` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NULL"), "new text columns say their character set");
            Assert.That(text, Does.Contain("COLLATE utf8mb4_unicode_520_ci NOT NULL')").And.Contain("`fromAgentName` varchar("), "the widening restates the character set and collation");
            Assert.That(statements.Last(), Does.StartWith("CREATE TABLE IF NOT EXISTS `offlinesenderrate`").And.Contain("DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci"));
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE").And.Not.Contain("INSERT"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("`fromAgentName` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,"));
            Assert.That(dump, Does.Contain("`offlineVal` int(1) unsigned NOT NULL,\n  `id` bigint unsigned NOT NULL AUTO_INCREMENT,"));
            Assert.That(dump, Does.Contain("CREATE TABLE `offlinesenderrate`").And.Contain("PRIMARY KEY (`id`),\n  KEY `IDX_toAgentId` (`toAgentId`),\n  KEY `IDX_expiresAt` (`expiresAt`)"));
        }

        [Test]
        public void TheSeventhCoreUpgradeAddsTheAccessTablesAndGrantsTheLiteralListToGodLevel250AndAbove()
        {
            UpgradeScript seventh = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 7);
            string text = seventh.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(seventh.Name, Is.EqualTo("adminapi-access-by-granted-scopes"));
            foreach (string table in new[] { "adminapi_account_scopes", "adminapi_role_templates", "adminapi_role_template_scopes" })
            {
                Assert.That(statements, Has.Some.StartWith("CREATE TABLE IF NOT EXISTS `" + table + "`").And.Some.Contain("DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci"), table + ": safe twice, utf8mb4 from the start");
                Assert.That(Schemas.Read(SchemaKind.Core), Does.Contain("CREATE TABLE `" + table + "`"), table + " is in the base dump too");
            }

            // The literal list of every scope that exists at this release (frozen: a later brief adds its own script, it does not edit this one).
            string[] listed = Regex.Matches(text, @"(?:SELECT|UNION ALL SELECT) '([a-z:]+)'").Select(m => m.Groups[1].Value).ToArray();
            Assert.That(listed, Is.EqualTo(new[] { "auth:login", "console:execute", "console:read", "regions:read", "regions:write", "users:read", "users:write", "tokens:admin", "access:read", "access:write" }));
            Assert.That(text, Does.Contain("WHERE u.`godLevel` >= 250").And.Contain("INSERT IGNORE INTO `adminapi_account_scopes`").And.Contain("'administrator'"));
            Assert.That(text, Does.Contain("'00000000-0000-0000-0000-000000000000'"), "granted by nobody");
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE").And.Not.Contain("ALTER"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
        }

        [Test]
        public void TheEighthCoreUpgradeAddsTheRegionDefinitionsTableAndChangesNothingElse()
        {
            // Handoff brief 11 stage 2 (ADR 0020 point 2): one new table, in utf8mb4 from the start, no data, nothing existing touched.
            UpgradeScript eighth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 8);
            string text = eighth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(eighth.Name, Is.EqualTo("region-definitions"));
            Assert.That(statements, Has.Length.EqualTo(1));
            Assert.That(statements[0], Does.StartWith("CREATE TABLE IF NOT EXISTS `region_definitions`").And.Contain("DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci"), "safe twice, utf8mb4 from the start");
            Assert.That(text, Does.Contain("UNIQUE KEY `UQ_name` (`name`)").And.Contain("UNIQUE KEY `UQ_location` (`locX`,`locY`)").And.Contain("UNIQUE KEY `UQ_endpoint` (`externalHost`,`internalPort`)"));
            Assert.That(text, Does.Contain("`enabled` tinyint(1) NOT NULL DEFAULT 1"));
            Assert.That(text, Does.Not.Contain("`status`"), "enabled is what status was for");
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE").And.Not.Contain("INSERT").And.Not.Contain("ALTER"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("CREATE TABLE `region_definitions`"), "in the base dump too");
            Assert.That(dump, Does.Contain("UNIQUE KEY `UQ_endpoint` (`externalHost`,`internalPort`)"));
        }

        [Test]
        public void TheEleventhCoreUpgradeWidensAgentIpAndChangesNothingElse()
        {
            // Handoff brief 35 stage 2: the user server stores the client address a load balancer forwards, which is up to 45 characters in IPv6.
            UpgradeScript eleventh = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 11);
            string text = eleventh.Read();

            Assert.That(eleventh.Name, Is.EqualTo("agent-ip-width"));
            Assert.That(text, Does.Contain("MODIFY COLUMN `agentIP` varchar(45) CHARACTER SET utf8mb3 COLLATE utf8mb3_general_ci NOT NULL"), "restates the identifier column's character set and collation");
            Assert.That(text, Does.Contain("MODIFY COLUMN `session_ip` varchar(45) CHARACTER SET utf8mb3 COLLATE utf8mb3_unicode_ci NOT NULL").And.Contain("information_schema.columns").And.Contain("'DO 0'"), "looked up first, and a column that is wide enough is left alone");
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE ").And.Not.Contain("INSERT"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");
            Assert.That(Schemas.Read(SchemaKind.Core), Does.Contain("`agentIP` varchar(45) NOT NULL").And.Contain("`session_ip` varchar(45) COLLATE utf8_unicode_ci NOT NULL"), "in the base dump too");
        }

        [Test]
        public void TheThirteenthCoreUpgradeAddsTheGridSettingsTableAndChangesNothingElse()
        {
            // Handoff brief 35 stage 4: the login level and the message of the day, which a closed grid must keep across a restart of anything, so in MySQL and not in the shared store.
            UpgradeScript thirteenth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 13);
            string text = thirteenth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(thirteenth.Name, Is.EqualTo("grid-settings"));
            Assert.That(statements, Has.Length.EqualTo(1));
            Assert.That(statements[0], Does.StartWith("CREATE TABLE IF NOT EXISTS `gridsettings`").And.Contain("DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci"), "safe twice, utf8mb4 from the start");
            Assert.That(text, Does.Contain("`name` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL").And.Contain("`value` text CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL").And.Contain("PRIMARY KEY (`name`)"));
            Assert.That(text, Does.Contain("`updated` int unsigned NOT NULL"));
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE").And.Not.Contain("INSERT").And.Not.Contain("ALTER"), "no row is written: no row means the configuration");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("CREATE TABLE `gridsettings`"), "in the base dump too");
            Assert.That(dump, Does.Not.Contain("INSERT INTO `gridsettings`"), "and with no rows");
        }

        [Test]
        public void TheFourteenthCoreUpgradeAddsTheTwoNotecardRecordTablesAndChangesNothingElse()
        {
            // Handoff brief 48 (ADR inventory/0004 decision 2): the record of the items embedded in notecards, made at save and read at copy.
            UpgradeScript fourteenth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 14);
            string text = fourteenth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(fourteenth.Name, Is.EqualTo("notecard-embedded-items"));
            Assert.That(statements, Has.Length.EqualTo(2));
            Assert.That(statements[0], Does.StartWith("CREATE TABLE IF NOT EXISTS `notecard_checked`").And.Contain("DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci"), "safe twice, utf8mb4 from the start");
            Assert.That(statements[1], Does.StartWith("CREATE TABLE IF NOT EXISTS `notecard_embedded`").And.Contain("DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci"));
            Assert.That(statements[0], Does.Contain("PRIMARY KEY (`notecard_asset`)"));
            Assert.That(statements[1], Does.Contain("PRIMARY KEY (`notecard_asset`, `item_id`)"), "one row per item of a notecard asset, which is how a copy finds it");
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE").And.Not.Contain("INSERT").And.Not.Contain("ALTER"), "no row is written and nothing existing is changed");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("CREATE TABLE `notecard_checked`").And.Contain("CREATE TABLE `notecard_embedded`"), "in the base dump too");
            Assert.That(dump, Does.Not.Contain("INSERT INTO `notecard_"), "and with no rows");
            Assert.That(dump, Does.Contain("VALUES ('core', 14, 'notecard-embedded-items'"), "the dump records the upgrade, so a new database is not upgraded again");
        }

        [Test]
        public void TheFifteenthCoreUpgradeDeletesOnlyTheRowsThatNameTheTwoConsoleScopes()
        {
            // Handoff brief 43 stage 5 (ADR 0037 decision 14): the remote console is gone, and so are its two scopes. Core upgrade 7 (frozen) granted them; this removes the grants and the template rows.
            UpgradeScript fifteenth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 15);
            string text = fifteenth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(fifteenth.Name, Is.EqualTo("remove-console-scopes"));
            Assert.That(statements, Is.EqualTo(new[]
            {
                "DELETE FROM `adminapi_account_scopes` WHERE `scope` IN ('console:execute', 'console:read')",
                "DELETE FROM `adminapi_role_template_scopes` WHERE `scope` IN ('console:execute', 'console:read')",
            }), "two deletes, each limited to the two names, and nothing else; safe twice");
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE").And.Not.Contain("INSERT").And.Not.Contain("ALTER").And.Not.Contain("CREATE"));
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            // Core upgrade 7 is frozen: it still grants them (it ran on every database that has it), and 15 is what takes them away.
            string seventh = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 7).Read();
            Assert.That(seventh, Does.Contain("UNION ALL SELECT 'console:execute'").And.Contain("UNION ALL SELECT 'console:read'"));

            Assert.That(Schemas.Read(SchemaKind.Core), Does.Contain("VALUES ('core', 15, 'remove-console-scopes'"), "the dump records the upgrade, so a new database is not upgraded again");
        }

        [Test]
        public void TheSixteenthCoreUpgradeAddsTheDisplayNamesTableAndChangesNothingElse()
        {
            // Handoff brief 20 item 1 (docs/display-names.md): the display name an account set, beside the users row, which is not changed.
            UpgradeScript sixteenth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 16);
            string text = sixteenth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(sixteenth.Name, Is.EqualTo("display-names"));
            Assert.That(statements, Has.Length.EqualTo(1));
            Assert.That(statements[0], Does.StartWith("CREATE TABLE IF NOT EXISTS `display_names`").And.Contain("DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci"), "safe twice, utf8mb4 from the start");
            Assert.That(statements[0], Does.Contain("PRIMARY KEY (`agent_id`)"), "one row per account");
            Assert.That(statements[0], Does.Contain("`display_name` varchar(64) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci"), "the text a resident writes, written out");
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE `").And.Not.Contain("INSERT INTO").And.Not.Contain("ALTER"), "no row is written and nothing existing is changed");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("CREATE TABLE `display_names`"), "in the base dump too");
            Assert.That(dump, Does.Not.Contain("INSERT INTO `display_names`"), "and with no rows");
            Assert.That(dump, Does.Contain("VALUES ('core', 16, 'display-names'"), "the dump records the upgrade, so a new database is not upgraded again");
        }

        [Test]
        public void TheSeventeenthCoreUpgradeAddsTheFriendOffersTableAndChangesNothingElse()
        {
            // Handoff brief 20 session B item 3 (docs/invitations.md): a friendship needs an offer on record, answered once by the account it was made to.
            UpgradeScript seventeenth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 17);
            string text = seventeenth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(seventeenth.Name, Is.EqualTo("friend-offers"));
            Assert.That(statements, Has.Length.EqualTo(1));
            Assert.That(statements[0], Does.StartWith("CREATE TABLE IF NOT EXISTS `friend_offers`").And.Contain("DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci"), "safe twice, utf8mb4 from the start");
            Assert.That(statements[0], Does.Contain("PRIMARY KEY (`to_agent_id`, `from_agent_id`)"), "one offer from one account to another at a time");
            Assert.That(statements[0], Does.Contain("`to_agent_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci").And.Contain("`from_agent_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci"), "written out");
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE `").And.Not.Contain("INSERT INTO").And.Not.Contain("ALTER"), "no row is written and nothing existing is changed");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("CREATE TABLE `friend_offers`"), "in the base dump too");
            Assert.That(dump, Does.Not.Contain("INSERT INTO `friend_offers`"), "and with no rows");
            Assert.That(dump, Does.Contain("VALUES ('core', 17, 'friend-offers'"), "the dump records the upgrade, so a new database is not upgraded again");
        }

        [Test]
        public void TheEighteenthCoreUpgradeAddsTheGroupBansTableAndChangesNothingElse()
        {
            // Handoff brief 20 session B item 5 (docs/groups.md): the accounts a group has banned, kept by GroupAPIv1.
            UpgradeScript eighteenth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 18);
            string text = eighteenth.Read();
            string[] statements = SqlScript.Split(text).ToArray();

            Assert.That(eighteenth.Name, Is.EqualTo("group-bans"));
            Assert.That(statements, Has.Length.EqualTo(1));
            Assert.That(statements[0], Does.StartWith("CREATE TABLE IF NOT EXISTS `group_bans`").And.Contain("DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci"), "safe twice, utf8mb4 from the start");
            Assert.That(statements[0], Does.Contain("PRIMARY KEY (`group_id`, `agent_id`)"), "an account is banned from a group once");
            Assert.That(statements[0], Does.Contain("`group_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci").And.Contain("`agent_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci"), "written out");
            Assert.That(text, Does.Not.Contain("DROP").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE `").And.Not.Contain("INSERT INTO").And.Not.Contain("ALTER"), "no row is written and nothing existing is changed");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("CREATE TABLE `group_bans`"), "in the base dump too");
            Assert.That(dump, Does.Not.Contain("INSERT INTO `group_bans`"), "and with no rows");
            Assert.That(dump, Does.Contain("VALUES ('core', 18, 'group-bans'"), "the dump records the upgrade, so a new database is not upgraded again");
        }

        [Test]
        public void TheNineteenthCoreUpgradeMovesTheNameColumnsToUtf8mb4AndTouchesNoOtherTable()
        {
            // Handoff brief 62 part A (docs/unicode.md): the account's first and last name, the grid server's region name and the three region-name copies, utf8mb4 with the unicode 520 collation.
            UpgradeScript nineteenth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 19);
            string text = nineteenth.Read();

            Assert.That(nineteenth.Name, Is.EqualTo("utf8mb4-names"));
            foreach (string table in new[] { "users", "regions", "classifieds", "events", "userpicks" })
                Assert.That(text, Does.Contain("CONCAT('ALTER TABLE `" + table + "` ', @halcyon_cols)"), table);
            Assert.That(text, Does.Contain("column_name IN ('username', 'lastname')"));
            Assert.That(text, Does.Contain("column_name IN ('regionName')"));
            Assert.That(text, Does.Contain("CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci"), "both written out");
            Assert.That(Regex.Matches(text, "ALTER TABLE `").Count, Is.EqualTo(10), "five tables, each with its missing-column fallback");
            Assert.That(text, Does.Not.Contain("DROP ").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("INSERT INTO").And.Not.Contain("UPDATE `"), "no row is read or written");
            Assert.That(text, Does.Contain("halcyon_upgrade_supports_only_MySQL_not_MariaDB"), "the guard of core upgrade 5");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("`username` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL"), "in the base dump too");
            Assert.That(dump, Does.Contain("`regionName` varchar(32) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci DEFAULT NULL"));
            Assert.That(dump, Does.Contain("UNIQUE KEY `usernames` (`username`,`lastname`)"), "the unique key stays");
            Assert.That(dump, Does.Contain("VALUES ('core', 19, 'utf8mb4-names'"), "the dump records the upgrade, so a new database is not upgraded again");
        }

        [Test]
        public void TheTwentiethCoreUpgradeAddsTheLookalikeNameTablesAndSeedsTheReservedPatternsAndTouchesNoExistingTable()
        {
            // Handoff brief 62 part B (docs/unicode.md, "Look-alike names"): two new tables, written utf8mb4 with the unicode 520 collation; nothing existing changes (the toolkit's schema canaries guard users).
            UpgradeScript twentieth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 20);
            string text = twentieth.Read();

            Assert.That(twentieth.Name, Is.EqualTo("name-skeletons"));
            Assert.That(text, Does.Contain("CREATE TABLE IF NOT EXISTS `name_skeletons`").And.Contain("CREATE TABLE IF NOT EXISTS `reserved_name_patterns`"));
            Assert.That(text, Does.Contain("PRIMARY KEY (`name_set`, `skeleton_hash`)"), "the race backstop of the uniqueness check");
            Assert.That(text, Does.Contain("UNIQUE KEY `pattern` (`pattern`)"));
            Assert.That(Regex.Matches(text, "CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci").Count, Is.EqualTo(4), "the four character columns, both written out");
            Assert.That(text, Does.Not.Contain("ALTER TABLE").And.Not.Contain("DROP ").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE `").And.Not.Contain("DELETE"), "no existing table or row is changed");
            foreach (string pattern in new[] { "'*halcyon*'", "'*linden*'", "'admin'", "'administrator'", "'staff'", "'operator'", "'moderator'", "'system'", "'support'" })
                Assert.That(text, Does.Contain(pattern), "the default pattern " + pattern);
            Assert.That(text, Does.Contain("INSERT IGNORE INTO `reserved_name_patterns`"), "safe to run twice");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("CREATE TABLE `name_skeletons`").And.Contain("CREATE TABLE `reserved_name_patterns`"));
            Assert.That(dump, Does.Contain("INSERT INTO `reserved_name_patterns`"), "a new database has the default list too");
            Assert.That(dump, Does.Contain("VALUES ('core', 20, 'name-skeletons'"), "the dump records the upgrade, so a new database is not upgraded again");
        }

        [Test]
        public void TheTwentyFirstCoreUpgradeSeedsTheStaffWordsFollowedByAnyLastName()
        {
            // Review of brief 62 part B: the whole-name seeds stop the single name "Admin" but not "Admin Smith", whose canonical name is admin.smith. INSERT IGNORE, and 0020 is not edited.
            // (Brief 117 stage 4 adds the economy statements to this same unreleased script, AGENTS.md rule 16; their test is the next one.)
            UpgradeScript script = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 21);
            string text = script.Read();

            Assert.That(script.Name, Is.EqualTo("reserved-first-name-patterns"));
            foreach (string pattern in new[] { "'admin.*'", "'administrator.*'", "'staff.*'", "'operator.*'", "'moderator.*'", "'system.*'", "'support.*'" })
                Assert.That(text, Does.Contain(pattern), "the seeded pattern " + pattern);
            Assert.That(text, Does.Contain("INSERT IGNORE INTO `reserved_name_patterns`"), "safe to run twice");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            string twentieth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 20).Read();
            Assert.That(twentieth, Does.Not.Contain(".*'"), "the applied script 20 is not where they are seeded");
            foreach (string whole in new[] { "'admin'", "'administrator'", "'staff'", "'operator'", "'moderator'", "'system'", "'support'" })
                Assert.That(twentieth, Does.Contain(whole), "the whole-name seeds stay");

            string dump = Schemas.Read(SchemaKind.Core);
            foreach (string pattern in new[] { "('admin.*',", "('administrator.*',", "('staff.*',", "('operator.*',", "('moderator.*',", "('system.*',", "('support.*'," })
                Assert.That(dump, Does.Contain(pattern), "a new database has " + pattern);
            Assert.That(dump, Does.Contain("VALUES ('core', 21, 'reserved-first-name-patterns'"), "the dump records the upgrade, so a new database is not upgraded again");
        }

        [Test]
        public void TheTwentyFirstCoreUpgradeWidensTheEconomyColumnsMakesTheTotalsTriggerAnUpsertAndBackFillsTheTotals()
        {
            // Brief 117 stage 4 (S1, S2), in place in the unreleased script 21 (AGENTS.md rule 16: no extra version). The order matters: the table is rebuilt first, then the trigger,
            // then the back-fill; each is safe to run again.
            string text = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 21).Read();

            // S2: one ALTER (one rebuild), guarded so that a second run does not rebuild a table that is already wide.
            Assert.That(text, Does.Contain("information_schema.columns").And.Contain("'economy_transaction'"), "looked up first: no ALTER ... IF in MySQL");
            Assert.That(text, Does.Contain("ALTER TABLE `economy_transaction` MODIFY COLUMN `id` bigint NOT NULL AUTO_INCREMENT, MODIFY COLUMN `timeOccurred` bigint NOT NULL"), "one statement, one rebuild");
            Assert.That(text, Does.Not.Contain("bigint(20)"), "no display width (deprecated)");

            // S1: the trigger is replaced by an upsert, and every account with transactions gets a row.
            Assert.That(text, Does.Contain("DROP TRIGGER IF EXISTS `upd_total_on_new_trans`"));
            Assert.That(text, Does.Contain("CREATE TRIGGER `upd_total_on_new_trans`").And.Contain("AFTER INSERT ON `economy_transaction`"));
            Assert.That(text, Does.Contain("ON DUPLICATE KEY UPDATE `total` = `total` + NEW.`transactionAmount`"));
            Assert.That(text, Does.Not.Contain("FROM `economy_totals` WHERE").And.Not.Contain("FROM economy_totals WHERE"), "the count-then-insert of the old trigger is what raced");
            Assert.That(text, Does.Contain("INSERT IGNORE INTO `economy_totals` (`user_id`, `total`)").And.Contain("GROUP BY `destAvatarID`"), "back-fill: an existing row is left alone");
            Assert.That(text, Does.Not.Contain("UPDATE `economy_totals`").And.Not.Contain("REPLACE INTO").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE"), "an existing total is never changed: the tool reports a mismatch instead");

            int alter = text.IndexOf("ALTER TABLE `economy_transaction`", StringComparison.Ordinal);
            int drop = text.IndexOf("DROP TRIGGER IF EXISTS", StringComparison.Ordinal);
            int create = text.IndexOf("CREATE TRIGGER", StringComparison.Ordinal);
            int backfill = text.IndexOf("INSERT IGNORE INTO `economy_totals`", StringComparison.Ordinal);
            Assert.That(new[] { alter, drop, create, backfill }, Is.Ordered.Ascending.And.All.GreaterThan(0), "rebuild, trigger, back-fill");

            // The splitter hands each statement to the server whole.
            Assert.That(SqlScript.Split(text).Count(st => st.StartsWith("CREATE TRIGGER", StringComparison.Ordinal)), Is.EqualTo(1));

            string dump = Schemas.Read(SchemaKind.Core);
            Assert.That(dump, Does.Contain("`id` bigint(20) NOT NULL AUTO_INCREMENT,\n  `sourceAvatarID` varchar(36) NOT NULL,").Or.Contain("`id` bigint(20) NOT NULL AUTO_INCREMENT,\r\n  `sourceAvatarID` varchar(36) NOT NULL,"), "a new database has the wide id");
            Assert.That(dump, Does.Contain("`timeOccurred` bigint(20) NOT NULL,"));
            Assert.That(dump, Does.Contain("ON DUPLICATE KEY UPDATE total = total + NEW.transactionAmount"), "and the upsert trigger");
            Assert.That(dump, Does.Not.Contain("SELECT COUNT(*) FROM economy_totals"), "not the count-then-insert one");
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

        /// <summary>The resident-text columns of the audit (tests/Halcyon.IntegrationTests/TextColumns.tsv): table to its columns, for one schema.</summary>
        private static System.Collections.Generic.Dictionary<string, string[]> AuditedTextColumns(string schema)
        {
            string root = System.AppContext.BaseDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "Halcyon.slnx")))
                root = Path.GetDirectoryName(root);
            Assert.That(root, Is.Not.Null);

            return File.ReadAllLines(Path.Combine(root, "tests", "Halcyon.IntegrationTests", "TextColumns.tsv"))
                .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t'))
                .Where(f => f[0] == schema && f[3] == "text")
                .GroupBy(f => f[1])
                .ToDictionary(g => g.Key, g => g.Select(f => f[2]).ToArray());
        }

        private static void AssertAConversionScript(string text, string schema)
        {
            System.Collections.Generic.Dictionary<string, string[]> audit = AuditedTextColumns(schema);
            string[] statements = SqlScript.Split(text).ToArray();

            // One SET SESSION for the length of a long ALTER, four statements that refuse MariaDB, then six a table: the columns
            // missing, the columns to change, the statement built from them, and the three that run it.
            Assert.That(statements, Has.Length.EqualTo(1 + 4 + 6 * audit.Count));
            Assert.That(statements[0], Is.EqualTo("SET SESSION group_concat_max_len = 65536"));
            Assert.That(statements[1], Does.StartWith("SET @halcyon_guard").And.Contain("MariaDB").And.Contain("`halcyon_upgrade_supports_only_MySQL_not_MariaDB`"));
            Assert.That(statements.Count(s => s.StartsWith("PREPARE ")), Is.EqualTo(audit.Count + 1));
            Assert.That(statements.Count(s => s.StartsWith("EXECUTE ")), Is.EqualTo(audit.Count + 1));
            Assert.That(statements[1], Does.Contain("NO_BACKSLASH_ESCAPES").And.Contain("`halcyon_upgrade_needs_backslash_escapes_not_NO_BACKSLASH_ESCAPES`"),
                "QUOTE() doubles a backslash under NO_BACKSLASH_ESCAPES, so a hand run must stop");
            Assert.That(text, Does.Contain("mariadb --force").Or.Contain("--force"), "the header says a client that ignores errors is not a way around the guard");
            Assert.That(text, Does.Not.Contain("exists in MariaDB"));
            Assert.That(text, Does.Contain("MySQL 8.4 is the database this is tested on").And.Contain("MariaDB is not supported"));
            Assert.That(text, Does.Not.Contain("DROP ").And.Not.Contain("DELETE").And.Not.Contain("TRUNCATE").And.Not.Contain("UPDATE ")
                .And.Not.Contain("INSERT").And.Not.Contain("CONVERT").And.Not.Contain("ADD COLUMN"), "no value is read, rewritten or removed");
            Assert.That(text, Does.Not.Contain("\r"), "LF line endings");

            foreach (string statement in statements.Where(s => s.StartsWith("SET @halcyon_cols")))
            {
                Assert.That(statement, Does.Contain("CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci"));
                Assert.That(statement, Does.Contain("column_type"), "the type is the column's own, read from information_schema, never restated");
                Assert.That(statement, Does.Contain("column_comment"), "a hand-made column comment is restated, not dropped");
            }

            // Exactly the audit's tables and columns, each table named in its own lookup.
            foreach (var table in audit)
            {
                string lookup = statements.Single(s => s.StartsWith("SET @halcyon_cols") && s.Contains("table_name = '" + table.Key + "'"));
                string[] named = Regex.Match(lookup, @"column_name IN \(([^)]*)\)").Groups[1].Value.Split(',').Select(c => c.Trim().Trim('\'')).ToArray();
                Assert.That(named, Is.EquivalentTo(table.Value), table.Key);
                string missing = statements.Single(s => s.StartsWith("SET @halcyon_missing") && s.Contains("table_name = '" + table.Key + "'"));
                foreach (string column in table.Value)
                    Assert.That(missing, Does.Contain("SELECT '" + column + "'").Or.Contain("UNION ALL SELECT '" + column + "'"), table.Key + "." + column + " is looked for, and a missing one fails the upgrade");
                Assert.That(statements.Single(s => s.StartsWith("SET @halcyon_sql") && s.Contains("ALTER TABLE `" + table.Key + "` MODIFY COLUMN")), Is.Not.Null);
            }
            Assert.That(statements.Count(s => s.StartsWith("SET @halcyon_cols")), Is.EqualTo(audit.Count), "no table that is not in the audit");
        }

        [Test]
        public void TheFifthCoreUpgradeConvertsTheAuditedResidentTextColumnsAndNothingElse()
        {
            UpgradeScript fifth = SchemaUpgrader.Scripts(SchemaKind.Core).Single(s => s.Version == 5);

            Assert.That(fifth.Name, Is.EqualTo("utf8mb4-resident-text"));
            Assert.That(AuditedTextColumns("core"), Has.Count.EqualTo(20));
            Assert.That(AuditedTextColumns("core").Values.Sum(c => c.Length), Is.EqualTo(39));
            AssertAConversionScript(fifth.Read(), "core");
        }

        [Test]
        public void TheFirstRegionUpgradeConvertsTheAuditedResidentTextColumnsAndNothingElse()
        {
            UpgradeScript first = SchemaUpgrader.Scripts(SchemaKind.Region).Single(s => s.Version == 1);

            Assert.That(first.Name, Is.EqualTo("utf8mb4-resident-text"));
            Assert.That(AuditedTextColumns("rdb"), Has.Count.EqualTo(4));
            Assert.That(AuditedTextColumns("rdb").Values.Sum(c => c.Length), Is.EqualTo(10));
            AssertAConversionScript(first.Read(), "rdb");
        }

        [Test]
        public void TheRegionDumpHasTheVersionTableAndRecordsEveryRegionUpgrade()
        {
            // Both dumps may be loaded into one schema (--type both), so the region dump makes the table only if it is missing and
            // records its own series with INSERT IGNORE: a region database made from it is up to date.
            string dump = Schemas.Read(SchemaKind.Region);
            int[] recorded = Regex.Matches(dump, @"INSERT IGNORE INTO `schema_version` \(`series`, `version`, `name`, `applied`\) VALUES \('rdb', (\d+),")
                .Select(m => int.Parse(m.Groups[1].Value)).ToArray();

            Assert.That(dump, Does.Contain("CREATE TABLE IF NOT EXISTS `schema_version`"));
            Assert.That(recorded, Is.EqualTo(SchemaUpgrader.Scripts(SchemaKind.Region).Select(s => s.Version).ToArray()));
            Assert.That(recorded, Is.Not.Empty);
        }

        [Test]
        public void BothDumpsWriteTheCharacterSetOfEveryResidentTextColumnOut()
        {
            foreach (var (kind, schema) in new[] { (SchemaKind.Core, "core"), (SchemaKind.Region, "rdb") })
            {
                string dump = Schemas.Read(kind);
                int converted = Regex.Matches(dump, @"CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci").Count;

                // Plus offlines.claimId, an identifier the offline message service's upgrade (core 6) writes utf8mb4 from the start, the eight
                // columns of the admin API's three access tables (core 7: user and grantor ids, scope and template names, a label, a description)
                // the six of region_definitions (core 8: the region's id and owner, its name, its two addresses and its outside address)
                // the two of im_links (core 9: the avatar's id and the handle of its phone account)
                // the two of gridsettings (core 13: a setting's name and its text)
                // the nine of the notecard record (core 14: ids, and an embedded item's name and description)
                // the two of display_names (core 16: the account's id and the display name it set)
                // the two of friend_offers (core 17: the two accounts of an offer)
                // the three of group_bans (core 18: the group, the banned account and who banned it)
                // and the six name columns of core 19 (brief 62: the account's first and last name, the grid server's region name, and the region name of a classified, an event and a pick)
                // and the four of core 20 (brief 62 part B: the skeleton key and its owner, a reserved pattern and who added it)
                // and the eight of core 22 (brief 123 item C1 stage 3: an invitation's id, the hash of its code, who made it, its label and the two names it is for, and the invitation and account of a use)
                // and the eight of core 23 (brief 123 item C1 stage 4: an application's id, the hash of its code, the two names, the two skeleton keys, the note and who decided)
                // and the two of core 24 (brief 123 item C2: the account and the version of an acceptance of the terms)
                // and the nine of core 25 (brief 123 item C5 stage 1: the second factor's account and key id, a recovery code's account and hash, and a remembered computer's id, account, two hashes and viewer name) and the one of core 26 (the key file a recovery code's hash was made under);
                // and the four of core 27 (brief 123 item C3 stage 1: a password reset code's account and hash, the account that made it and the scopes it held);
                // in the region dump the nine of the extended environments (region upgrade 2: ids, and a day cycle's name and LLSD) and the two script_overrides columns of region upgrade 3 and the five of region_terrain_materials (region upgrade 4, brief 61: the region id and the four material ids). (Region upgrade 5, brief 123 item B1b, adds a bigint column to primitems: no text. Region upgrade 6, brief 123 item P1, adds parcel_privacy: the parcel id and the region id. Region upgrade 8, brief 123 item B6 stage 2, adds regioncombat: the region id.)
                int idColumnsWrittenMb4 = schema == "core" ? 1 + 8 + 6 + 2 + 2 + 9 + 2 + 2 + 3 + 6 + 4 + 8 + 8 + 2 + 9 + 1 + 4 : 4 + 5 + 2 + 5 + 2 + 1;

                Assert.That(converted, Is.EqualTo(AuditedTextColumns(schema).Values.Sum(c => c.Length) + idColumnsWrittenMb4), schema + " dump");
            }
        }
    }
}

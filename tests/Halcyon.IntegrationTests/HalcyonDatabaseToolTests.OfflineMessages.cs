using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Halcyon.IntegrationTests.OperatorTooling;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>Core upgrade 6 (brief 37 stage 2): the offline message service's columns on the table the website toolkit's page also uses.</summary>
    public partial class HalcyonDatabaseToolTests
    {
        private static readonly string s_checksumColumns = string.Join(", ", ToolkitOfflineStatements.Columns);

        /// <summary>One checksum per row over the fifteen columns the toolkit names, in a stable order: what "every original column is identical" is measured with.</summary>
        private List<string> OfflineChecksums(string schema)
        {
            return Query("SELECT CONCAT(messageId, ' ', MD5(CONCAT_WS(0x1f, " + s_checksumColumns + "))) FROM " + schema + ".offlines ORDER BY messageId");
        }

        /// <summary>Ten rows as the toolkit's page writes them, for ten recipients, with the kinds of text it meets.</summary>
        private void InsertToolkitRows(string schema)
        {
            string[] texts =
            {
                "plain", "a &lt;b> tag the page escaped", "it''s got a quote", "café üñî", "中文 text", "line one\r\nline two", "a bare & sign",
                "tab\there", "   padded   ", "a longer one " + new string('x', 400),
            };
            for (int i = 0; i < 10; i++)
            {
                string to = "00000000-0000-0000-0000-0000000000" + (10 + i);
                string id = "11111111-0000-0000-0000-0000000000" + (10 + i);
                Execute("INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) " +
                        "VALUES ('" + id + "', 'Sender " + i + "', '" + to + "', " + (i % 4) + ", 'false', '" + texts[i] + "', '" + id + "', '1.5', '2', '3', 'AAAA', 1, '22222222-2222-2222-2222-222222222222', " + (1700000000 + i) + ", 0)", schema);
            }
        }

        [Test]
        public void AnOldDatabaseKeepsEveryOriginalColumnOfTenToolkitRowsAndGivesThemIdsAndNoExpiryOrLease()
        {
            string schema = "tool_old_offline_rows";
            MakeAnOldDatabase(schema);
            InsertToolkitRows(schema);
            List<string> before = OfflineChecksums(schema);
            Assert.That(before, Has.Count.EqualTo(10));
            Assert.That(Query("SELECT column_name FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'offlines' AND column_name IN ('id', 'expiresAt', 'claimId', 'claimUntil', 'attempts')"), Is.Empty, "the premise");

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 6: offline-messages"));
            Assert.That(OfflineChecksums(schema), Is.EqualTo(before), "every original column of every row is identical");
            Assert.That(Query("SELECT CONCAT(COUNT(*), ' ', COUNT(DISTINCT id), ' ', SUM(id IS NULL), ' ', COUNT(expiresAt), ' ', COUNT(claimId), ' ', COUNT(claimUntil), ' ', SUM(attempts)) FROM " + schema + ".offlines"),
                Is.EqualTo(new[] { "10 10 0 0 0 0 0" }), "ten distinct ids, a null expiry, claim and lease, no attempts");
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'offlines' ORDER BY ordinal_position").Skip(15),
                Is.EqualTo(new[] { "id bigint unsigned", "expiresAt int unsigned", "claimId char(36)", "claimUntil int unsigned", "attempts tinyint unsigned" }),
                "the new columns follow the fifteen the toolkit names, so nothing it reads by position moves");

            var second = RunTool(UpgradeArguments("core", schema));
            Assert.That(second.Output, Does.Contain("up to date").And.Not.Contain("Applied"));
            Assert.That(OfflineChecksums(schema), Is.EqualTo(before), "a second run changes nothing");
        }

        [Test]
        public void TheUpgradedOfflinesTableAndTheFreshOneAreIdenticalInTypeCharacterSetCollationPositionNullabilityAndKey()
        {
            MakeAnOldDatabase("tool_old_offline_match");
            Assert.That(RunTool(UpgradeArguments("core", "tool_old_offline_match")).ExitCode, Is.EqualTo(0));
            Assert.That(RunTool(InitArguments("core", "tool_new_offline_match")).ExitCode, Is.EqualTo(0));

            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;", m_container.Hostname, Port);
            string[] upgraded = TablesAndTriggers("tool_old_offline_match", connectionString).Where(l => l.Contains("offline")).ToArray();
            string[] fresh = TablesAndTriggers("tool_new_offline_match", connectionString).Where(l => l.Contains("offline")).ToArray();

            Assert.That(upgraded, Is.EqualTo(fresh));
            Assert.That(fresh, Has.Some.EqualTo("column offlines.fromAgentName varchar(64) utf8mb4 utf8mb4_unicode_520_ci #2 NO"));
            Assert.That(fresh, Has.Some.EqualTo("column offlines.claimId char(36) utf8mb4 utf8mb4_unicode_520_ci #18 YES"));
            Assert.That(fresh, Has.Some.EqualTo("column offlinesenderrate.fromAgentId char(36) utf8mb4 utf8mb4_unicode_520_ci #1 NO"));
            Assert.That(fresh, Has.Some.EqualTo("index offlines.PRIMARY #1 id - 0"));
            Assert.That(fresh, Has.Some.EqualTo("index offlines.IDX_expiresAt #1 expiresAt - 1"));
            Assert.That(fresh, Has.Some.EqualTo("tabledef offlinesenderrate utf8mb4_unicode_520_ci Dynamic"));
        }

        [Test]
        public void AFreshDatabaseIsAlreadyUpgradedAndRecordsCoreUpgradeSix()
        {
            Assert.That(RunTool(InitArguments("core", "tool_fresh_offline")).ExitCode, Is.EqualTo(0));

            Assert.That(Query("SELECT CONCAT(series, ' ', version, ' ', name) FROM tool_fresh_offline.schema_version WHERE version = 6"), Is.EqualTo(new[] { "core 6 offline-messages" }));
            Assert.That(RunTool(UpgradeArguments("core", "tool_fresh_offline")).Output, Does.Contain("up to date"));
        }

        [Test]
        public void TheScriptRunByHandTwiceChangesNothingTheSecondTimeAndKeepsAHandWidenedName()
        {
            string schema = "tool_old_offline_hand";
            MakeAnOldDatabase(schema);
            Execute("ALTER TABLE offlines MODIFY COLUMN fromAgentName varchar(100) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL", schema);   // an operator's own fix
            InsertToolkitRows(schema);
            List<string> before = OfflineChecksums(schema);
            string script = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "database", "upgrades", "core", "0006-offline-messages.sql"));
            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;", m_container.Hostname, Port);

            RunByHand(schema, script);
            string[] afterFirst = TablesAndTriggers(schema, connectionString);
            RunByHand(schema, script);

            Assert.That(TablesAndTriggers(schema, connectionString), Is.EqualTo(afterFirst));
            Assert.That(ColumnType(schema, "offlines", "fromAgentName"), Is.EqualTo("varchar(100)"), "a name already wider than 64 is not narrowed");
            Assert.That(OfflineChecksums(schema), Is.EqualTo(before));
        }

        [Test]
        public void AnInterruptedRunThatAddedOnlyTheKeyIsFinishedByTheNext()
        {
            string schema = "tool_old_offline_partial";
            MakeAnOldDatabase(schema);
            Execute("ALTER TABLE offlines ADD COLUMN id bigint unsigned NOT NULL AUTO_INCREMENT AFTER offlineVal, ADD PRIMARY KEY (id)", schema);
            Execute("ALTER TABLE offlines MODIFY COLUMN fromAgentName varchar(40) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL", schema);
            InsertToolkitRows(schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(ColumnType(schema, "offlines", "fromAgentName"), Is.EqualTo("varchar(64)"));
            Assert.That(Query("SELECT CONCAT(column_name, ' ', column_type) FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'offlines' ORDER BY ordinal_position").Skip(15),
                Is.EqualTo(new[] { "id bigint unsigned", "expiresAt int unsigned", "claimId char(36)", "claimUntil int unsigned", "attempts tinyint unsigned" }));
        }

        [Test]
        public void AnUpgradeThatCannotFindTheOfflinesTableFailsAtCoreSixAndDoesNotRecordIt()
        {
            string schema = "tool_offline_missing_table";
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            Execute("DROP TABLE offlines", schema);
            Execute("DELETE FROM schema_version WHERE version = 6", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.Not.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Upgrade core 6 failed").And.Contain("offlines"));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM " + schema + ".schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(new[] { "core 1", "core 2", "core 3", "core 4", "core 5", "core 7", "core 8", "core 9", "core 10", "core 11", "core 12", "core 13", "core 14", "core 15", "core 16", "core 17", "core 18", "core 19", "core 20", "core 21", "core 22", "core 23", "core 24", "core 25", "core 26", "core 27" }),
                "6 failed and is not recorded; 7 to 20, which a fresh database already had, are");
        }
    }
}

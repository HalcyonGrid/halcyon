using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MySqlConnector;
using NUnit.Framework;
using Testcontainers.MySql;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The real hc-database, started as a process, against a MySQL 8.4 server with its default sql_mode:
    /// the setting the schema dumps do not load under, which the tool clears for its own session. This server
    /// is separate from the one the other tests share, because that one is started with the mode cleared.
    /// </summary>
    [TestFixture]
    public partial class HalcyonDatabaseToolTests
    {
        private MySqlContainer m_container;
        private string m_directory;

        [OneTimeSetUp]
        public async Task StartServer()
        {
            m_container = new MySqlBuilder("mysql:8.4")
                .WithUsername("root")
                .WithPassword("halcyon-tool")
                .WithLabel("halcyon.integration-tests", "mysql-tool")
                .Build();
            await m_container.StartAsync();

            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-hc-database-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            MySqlConnection.ClearAllPools();
            if (m_container != null)
                await m_container.DisposeAsync();
            if (m_directory != null && Directory.Exists(m_directory))
                Directory.Delete(m_directory, true);
        }

        private int Port { get { return m_container.GetMappedPublicPort(3306); } }

        private (int ExitCode, string Output) RunTool(params string[] arguments)
        {
            using (ChildProcess tool = new ChildProcess("Halcyon.Database", "hc-database", m_directory, arguments))
            {
                Assert.That(tool.WaitForExit(TimeSpan.FromMinutes(2)), Is.True, "hc-database did not finish.\n" + tool.OutputTail());
                // The output handlers flush after the exit event.
                System.Threading.Thread.Sleep(200);
                return (tool.ExitCode, tool.Output());
            }
        }

        private string[] InitArguments(string type, string schema)
        {
            return new[]
            {
                "--init", "--type=" + type, "--host=" + m_container.Hostname, "--port=" + Port,
                "--schema=" + schema, "--user=root", "--password=halcyon-tool",
            };
        }

        private List<string> Query(string sql)
        {
            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;Pooling=False;", m_container.Hostname, Port);
            using (MySqlConnection connection = new MySqlConnection(connectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                using (MySqlDataReader reader = command.ExecuteReader())
                {
                    List<string> rows = new List<string>();
                    while (reader.Read())
                        rows.Add(reader.GetString(0));
                    return rows;
                }
            }
        }

        private void Execute(string sql, string database = null)
        {
            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;Pooling=False;", m_container.Hostname, Port);
            if (database != null)
                connectionString += "Database=" + database + ";";
            using (MySqlConnection connection = new MySqlConnection(connectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                    command.ExecuteNonQuery();
            }
        }

        [Test]
        public void TheServerHasMySqlsDefaultSqlMode()
        {
            // The premise of the other tests here: if this were empty they would prove nothing about the caveat.
            Assert.That(Query("SELECT @@global.sql_mode").Single(), Does.Contain("STRICT_TRANS_TABLES"));
        }

        [Test]
        public void InitCreatesTheCoreDatabaseOnAServerWithDefaultSqlMode()
        {
            var result = RunTool(InitArguments("core", "tool_core"));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(Query("SELECT table_name FROM information_schema.tables WHERE table_schema = 'tool_core'").Count, Is.GreaterThanOrEqualTo(40));
            Assert.That(Query("SELECT trigger_name FROM information_schema.triggers WHERE trigger_schema = 'tool_core'"),
                Does.Contain("upd_total_on_new_trans"), "the trigger, which the dump wraps in DELIMITER, must have been created");
            Assert.That(Query("SELECT table_name FROM information_schema.tables WHERE table_schema = 'tool_core'"), Does.Contain("users"));
        }

        [Test]
        public void InitCreatesTheRegionDatabase()
        {
            var result = RunTool(InitArguments("rdb", "tool_rdb"));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(Query("SELECT table_name FROM information_schema.tables WHERE table_schema = 'tool_rdb'"),
                Does.Contain("prims").And.Contain("regionsettings"));
        }

        [Test]
        public void TheToolsDatabaseHasTheSameTablesAndTriggersAsTheOneTheOtherTestsUse()
        {
            RunTool(InitArguments("core", "tool_compare"));

            string[] expected = TablesAndTriggers(HalcyonDatabase.CoreDatabase, HalcyonDatabase.ServerConnectionString);
            string[] actual = TablesAndTriggers("tool_compare", string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;", m_container.Hostname, Port));

            Assert.That(actual, Is.EqualTo(expected));
        }

        private static string[] TablesAndTriggers(string schema, string connectionString)
        {
            using (MySqlConnection connection = new MySqlConnection(connectionString))
            {
                connection.Open();
                List<string> rows = new List<string>();
                foreach (string sql in new[]
                {
                    "SELECT CONCAT('table ', table_name) FROM information_schema.tables WHERE table_schema = @s ORDER BY 1",
                    "SELECT CONCAT('trigger ', trigger_name, ' on ', event_object_table) FROM information_schema.triggers WHERE trigger_schema = @s ORDER BY 1",
                    "SELECT CONCAT('tabledef ', table_name, ' ', IFNULL(table_collation, '-'), ' ', IFNULL(row_format, '-')) FROM information_schema.tables WHERE table_schema = @s ORDER BY 1",
                    "SELECT CONCAT('index ', table_name, '.', index_name, ' #', seq_in_index, ' ', column_name, ' ', IFNULL(sub_part, '-'), ' ', non_unique) FROM information_schema.statistics WHERE table_schema = @s ORDER BY 1",
                    "SELECT CONCAT('column ', table_name, '.', column_name, ' ', column_type, ' ', IFNULL(character_set_name, '-'), ' ', IFNULL(collation_name, '-'), ' #', ordinal_position, ' ', is_nullable) FROM information_schema.columns WHERE table_schema = @s ORDER BY 1",
                })
                {
                    using (MySqlCommand command = new MySqlCommand(sql, connection))
                    {
                        command.Parameters.AddWithValue("@s", schema);
                        using (MySqlDataReader reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                                rows.Add(reader.GetString(0));
                        }
                    }
                }
                return rows.ToArray();
            }
        }

        private string[] UpgradeArguments(string type, string schema)
        {
            return new[]
            {
                "--upgrade", "--type=" + type, "--host=" + m_container.Hostname, "--port=" + Port,
                "--schema=" + schema, "--user=root", "--password=halcyon-tool",
            };
        }

        private static readonly string[] s_argon2idColumns = { "passwordHash2", "passwordMarker", "passwordScheme" };

        /// <summary>
        /// A database as the first release made it: the current dump, less the three columns and the version table,
        /// with offlines.binaryBucket put back to the varchar(45) it had then and botattachments without its source and name.
        /// </summary>
        private void MakeAnOldDatabase(string schema)
        {
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            Execute("ALTER TABLE users DROP COLUMN passwordHash2, DROP COLUMN passwordScheme, DROP COLUMN passwordMarker", schema);
            Execute("ALTER TABLE offlines MODIFY COLUMN binaryBucket varchar(45) NOT NULL", schema);
            Execute("ALTER TABLE botattachments DROP COLUMN source, DROP COLUMN name", schema);
            Execute("DROP TABLE adminapi_pending_revocations", schema);
            Execute("DROP TABLE adminapi_account_scopes, adminapi_role_templates, adminapi_role_template_scopes", schema);   // core upgrade 7 undone
            Execute("DROP TABLE region_definitions", schema);   // core upgrade 8 undone
            Execute("DROP TABLE gridsettings", schema);   // core upgrade 13 undone
            Execute("DROP TABLE notecard_checked, notecard_embedded", schema);   // core upgrade 14 undone
            Execute("DROP TABLE display_names", schema);   // core upgrade 16 undone
            Execute("DROP TABLE friend_offers", schema);   // core upgrade 17 undone
            Execute("DROP TABLE group_bans", schema);   // core upgrade 18 undone
            Execute("DROP TABLE name_skeletons", schema);   // core upgrade 20 undone
            Execute("DROP TABLE reserved_name_patterns", schema);   // and its other table
            UndoCoreUpgrade19(schema);
            UndoCoreUpgrade21Economy(schema);
            Execute("ALTER TABLE agents MODIFY COLUMN agentIP varchar(16) NOT NULL", schema);   // core upgrade 11 undone
            Execute("ALTER TABLE LoginHistory MODIFY COLUMN session_ip varchar(16) CHARACTER SET utf8mb3 COLLATE utf8mb3_unicode_ci NOT NULL", schema);   // and its other half
            MakeTheOfflinesTableAsTheToolkitHadIt(schema);
            Execute("DROP TABLE schema_version", schema);
        }

        /// <summary>Core upgrade 19 undone: the account and region names back to the three-byte utf8 they were (utf8mb3_general_ci, the types and nullability the base dump gave them).</summary>
        private void UndoCoreUpgrade19(string schema)
        {
            Execute("ALTER TABLE users MODIFY COLUMN username varchar(32) CHARACTER SET utf8mb3 COLLATE utf8mb3_general_ci NOT NULL, MODIFY COLUMN lastname varchar(32) CHARACTER SET utf8mb3 COLLATE utf8mb3_general_ci NOT NULL", schema);
            Execute("ALTER TABLE regions MODIFY COLUMN regionName varchar(32) CHARACTER SET utf8mb3 COLLATE utf8mb3_general_ci DEFAULT NULL", schema);
            foreach (string table in new[] { "classifieds", "events", "userpicks" })
                Execute("ALTER TABLE " + table + " MODIFY COLUMN simname varchar(255) CHARACTER SET utf8mb3 COLLATE utf8mb3_general_ci NOT NULL", schema);
        }

        /// <summary>Core upgrade 6 undone: no row id, no expiry or lease columns, the 36-character name (still utf8mb4: core upgrade 5 is not undone), and no rate counter.</summary>
        private void MakeTheOfflinesTableAsTheToolkitHadIt(string schema)
        {
            Execute("DROP TABLE offlinesenderrate", schema);
            Execute("ALTER TABLE offlines DROP COLUMN id, DROP COLUMN expiresAt, DROP COLUMN claimId, DROP COLUMN claimUntil, DROP COLUMN attempts, " +
                "MODIFY COLUMN fromAgentName varchar(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL", schema);
        }

        private static readonly string[] s_bothUpgrades = { "core 1", "core 2", "core 3", "core 4", "core 5", "core 6", "core 7", "core 8", "core 9", "core 10", "core 11", "core 12", "core 13", "core 14", "core 15", "core 16", "core 17", "core 18", "core 19", "core 20", "core 21", "core 22", "core 23", "core 24", "core 25", "core 26", "core 27" };

        private static readonly string[] s_pendingRevocationColumns = { "notBefore bigint", "recorded datetime", "userId char(36)" };

        private List<string> PendingRevocationColumns(string schema)
        {
            return Query("SELECT CONCAT(column_name, ' ', data_type, IF(character_maximum_length IS NULL, '', CONCAT('(', character_maximum_length, ')'))) FROM information_schema.columns "
                + "WHERE table_schema = '" + schema + "' AND table_name = 'adminapi_pending_revocations' ORDER BY column_name");
        }

        [Test]
        public void UpgradeCreatesThePendingRevocationsTableAndTouchesNothingElse()
        {
            // Core upgrade 4 (review F4 of brief 10 stage 3): one additive table; a second run, and a run over a table that is
            // already there with a row in it, keep the row.
            MakeAnOldDatabase("tool_old_pending");
            Assert.That(PendingRevocationColumns("tool_old_pending"), Is.Empty);

            var result = RunTool(UpgradeArguments("core", "tool_old_pending"));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 4: adminapi-pending-revocations"));
            Assert.That(PendingRevocationColumns("tool_old_pending"), Is.EqualTo(s_pendingRevocationColumns));

            Execute("INSERT INTO adminapi_pending_revocations (userId, notBefore, recorded) VALUES ('0b9cbe35-2e1c-4a3d-8a69-5d3b2b9f7c11', 1, UTC_TIMESTAMP())", "tool_old_pending");
            Execute("DELETE FROM schema_version WHERE version = 4", "tool_old_pending");
            Assert.That(RunTool(UpgradeArguments("core", "tool_old_pending")).ExitCode, Is.EqualTo(0));
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM tool_old_pending.adminapi_pending_revocations"), Is.EqualTo(new[] { "1" }), "safe to run again");
        }

        private List<string> UsersPasswordColumns(string schema)
        {
            return Query("SELECT column_name FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'users' AND column_name LIKE 'password%' ORDER BY 1");
        }

        [Test]
        public void AFreshDatabaseHasTheArgon2idColumnsAndIsAlreadyUpgraded()
        {
            Assert.That(RunTool(InitArguments("core", "tool_fresh_upgrade")).ExitCode, Is.EqualTo(0));

            Assert.That(UsersPasswordColumns("tool_fresh_upgrade"), Is.EqualTo(new[] { "passwordHash", "passwordHash2", "passwordMarker", "passwordSalt", "passwordScheme" }));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM tool_fresh_upgrade.schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(s_bothUpgrades));
            Assert.That(ColumnType("tool_fresh_upgrade", "offlines", "binaryBucket"), Is.EqualTo("text"));
            Assert.That(PendingRevocationColumns("tool_fresh_upgrade"), Is.EqualTo(s_pendingRevocationColumns), "core upgrade 4 is in the base dump");

            var result = RunTool(UpgradeArguments("core", "tool_fresh_upgrade"));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("up to date"));
        }

        [Test]
        public void UpgradeAddsTheColumnsToAnOldDatabaseAndKeepsItsUsers()
        {
            MakeAnOldDatabase("tool_old");
            Execute("INSERT INTO users (UUID, username, lastname, passwordHash, passwordSalt, created, lastLogin) " +
                    "VALUES ('0b9cbe35-2e1c-4a3d-8a69-5d3b2b9f7c11', 'Old', 'Timer', '481d54e75f53379df619b4576030a101', '', 1, 1)", "tool_old");
            Assert.That(UsersPasswordColumns("tool_old"), Is.EqualTo(new[] { "passwordHash", "passwordSalt" }));

            var result = RunTool(UpgradeArguments("core", "tool_old"));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 1: users-argon2id"));
            Assert.That(UsersPasswordColumns("tool_old"), Is.EqualTo(new[] { "passwordHash", "passwordHash2", "passwordMarker", "passwordSalt", "passwordScheme" }));
            Assert.That(Query("SELECT CONCAT(passwordHash, '|', IFNULL(passwordHash2, 'null'), '|', IFNULL(passwordMarker, 'null')) FROM tool_old.users"),
                Is.EqualTo(new[] { "481d54e75f53379df619b4576030a101|null|null" }), "the row and its hash are untouched; the new columns are null");
            Assert.That(Query("SELECT CONCAT(series, ' ', version, ' ', name) FROM tool_old.schema_version WHERE series <> 'major' ORDER BY version"),
                Is.EqualTo(new[] { "core 1 users-argon2id", "core 2 offline-bucket-text", "core 3 bot-outfit-attachment-source", "core 4 adminapi-pending-revocations", "core 5 utf8mb4-resident-text", "core 6 offline-messages", "core 7 adminapi-access-by-granted-scopes", "core 8 region-definitions", "core 9 im-links", "core 10 im-account-state", "core 11 agent-ip-width", "core 12 im-friend-presence", "core 13 grid-settings", "core 14 notecard-embedded-items", "core 15 remove-console-scopes", "core 16 display-names", "core 17 friend-offers", "core 18 group-bans", "core 19 utf8mb4-names", "core 20 name-skeletons", "core 21 reserved-first-name-patterns", "core 22 signup-invites", "core 23 signup-applications", "core 24 account-terms", "core 25 account-two-factor", "core 26 recovery-code-key-id", "core 27 password-reset-codes" }));
        }

        [Test]
        public void AnUpgradeThatCannotFindTheOfflinesTableFailsAndDoesNotRecordItself()
        {
            // Review of brief 33, finding 7: the script took a missing table for "nothing to do" and was recorded as applied.
            // Like script 1 on a missing users table, it now fails, so the operator sees the database is not a core one.
            MakeAnOldDatabase("tool_old_no_offlines");
            Execute("DROP TABLE offlines", "tool_old_no_offlines");

            var result = RunTool(UpgradeArguments("core", "tool_old_no_offlines"));

            Assert.That(result.ExitCode, Is.Not.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Upgrade core 2 failed").And.Contain("offlines"));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM tool_old_no_offlines.schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(new[] { "core 1" }),
                "script 1 ran and is recorded; script 2 is not");
        }

        [Test]
        public void UpgradeTwiceDoesNothingTheSecondTime()
        {
            MakeAnOldDatabase("tool_old_twice");

            Assert.That(RunTool(UpgradeArguments("core", "tool_old_twice")).Output, Does.Contain("Applied core upgrade 1"));
            var second = RunTool(UpgradeArguments("core", "tool_old_twice"));

            Assert.That(second.ExitCode, Is.EqualTo(0), second.Output);
            Assert.That(second.Output, Does.Contain("up to date").And.Not.Contain("Applied"));
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM tool_old_twice.schema_version"), Is.EqualTo(new[] { "28" }));
        }

        [Test]
        public void TheScriptIsIdempotentWhenTheTableIsMissingButTheColumnsAreThere()
        {
            // A database whose version table was lost, or whose upgrade stopped between the ALTERs and the record.
            MakeAnOldDatabase("tool_old_partial");
            Execute("ALTER TABLE users ADD COLUMN passwordHash2 varchar(255) DEFAULT NULL", "tool_old_partial");

            var result = RunTool(UpgradeArguments("core", "tool_old_partial"));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(UsersPasswordColumns("tool_old_partial"), Is.EqualTo(new[] { "passwordHash", "passwordHash2", "passwordMarker", "passwordSalt", "passwordScheme" }));
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM tool_old_partial.schema_version WHERE series <> 'major' ORDER BY version"), Is.EqualTo(s_bothUpgrades));
        }

        [Test]
        public void TheUpgradedColumnsMatchTheFreshOnesExactly()
        {
            MakeAnOldDatabase("tool_old_match");
            Assert.That(RunTool(UpgradeArguments("core", "tool_old_match")).ExitCode, Is.EqualTo(0));
            Assert.That(RunTool(InitArguments("core", "tool_new_match")).ExitCode, Is.EqualTo(0));

            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;", m_container.Hostname, Port);
            Assert.That(TablesAndTriggers("tool_old_match", connectionString), Is.EqualTo(TablesAndTriggers("tool_new_match", connectionString)));
        }

        private string ColumnType(string schema, string table, string column)
        {
            return Query("SELECT column_type FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = '" + table + "' AND column_name = '" + column + "'").Single();
        }

        // 48 bytes of a group notice's offline bucket: FF 00 00 00, the notice id, then the start of the IM bucket.
        private const string GroupNoticeBucket64 = "/wAAAH2ZmvCI0EW4rSDw8mFiXVYBFAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

        private void InsertOffline(string schema, string id, int dialog, string bucket)
        {
            // What the toolkit's offline page inserts: every column, the bucket as a quoted string.
            Execute("INSERT INTO offlines (fromAgentId, fromAgentName, toAgentId, dialogVal, fromGroupVal, offlineMessage, messageId, xPos, yPos, zPos, binaryBucket, parentEstateId, regionId, messageTimestamp, offlineVal) " +
                    "VALUES ('" + id + "', 'Sender', '22222222-2222-2222-2222-222222222222', " + dialog + ", 'true', 'Subject|Body', '" + id + "', '1', '2', '3', '" + bucket + "', 1, '44444444-4444-4444-4444-444444444444', 1700000000, 1)", schema);
        }

        private List<string> OfflineRows(string schema)
        {
            return Query("SELECT CONCAT(fromAgentId, '|', dialogVal, '|', binaryBucket) FROM " + schema + ".offlines ORDER BY fromAgentId");
        }

        [Test]
        public void AnOldDatabaseRefusesALongBucketUntilItIsUpgradedAndThenKeepsEveryRowItHad()
        {
            string schema = "tool_old_bucket";
            MakeAnOldDatabase(schema);
            Assert.That(ColumnType(schema, "offlines", "binaryBucket"), Is.EqualTo("varchar(45)"));
            string longBucket = new string('A', 4) + new string('B', 196);

            // The test connection is strict, as a server's default is: the 200-character insert is rejected.
            var refused = Assert.Throws<MySqlException>(() => InsertOffline(schema, "00000000-0000-0000-0000-00000000000f", 32, longBucket));
            Assert.That(refused.Message, Does.Contain("binaryBucket").And.Contain("too long"));

            // Rows as grids have them: an inventory offer (17 bytes, 24 characters), a group invitation (20 bytes, 28
            // characters), a valid 44-character value, the 45-character value a non-strict server kept of a group
            // notice, and a 45-character value of another kind of message.
            InsertOffline(schema, "00000000-0000-0000-0000-000000000001", 4, "AAAAAAAAAAAAAAAAAAAAAAAA");
            InsertOffline(schema, "00000000-0000-0000-0000-000000000002", 3, "AAAAAAAAAAAAAAAAAAAAAAAAAAAA");
            InsertOffline(schema, "00000000-0000-0000-0000-000000000003", 32, GroupNoticeBucket64.Substring(0, 44));
            InsertOffline(schema, "00000000-0000-0000-0000-000000000004", 32, GroupNoticeBucket64.Substring(0, 45));
            InsertOffline(schema, "00000000-0000-0000-0000-000000000005", 9, "QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNkZWZnaGlq".Substring(0, 45));
            List<string> before = OfflineRows(schema);
            Assert.That(before, Has.Count.EqualTo(5));

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 2: offline-bucket-text"));
            Assert.That(ColumnType(schema, "offlines", "binaryBucket"), Is.EqualTo("text"));
            Assert.That(OfflineRows(schema), Is.EqualTo(before), "every row, with its bucket exactly as it was: the script repairs nothing (brief 33, hypothesis 4 is false)");

            InsertOffline(schema, "00000000-0000-0000-0000-00000000000f", 32, longBucket);
            Assert.That(Query("SELECT binaryBucket FROM " + schema + ".offlines WHERE fromAgentId = '00000000-0000-0000-0000-00000000000f'").Single(), Is.EqualTo(longBucket));

            var second = RunTool(UpgradeArguments("core", schema));
            Assert.That(second.Output, Does.Contain("up to date").And.Not.Contain("Applied"));
            Assert.That(OfflineRows(schema), Has.Count.EqualTo(6));
        }

        [Test]
        public void TheScriptRunByHandTwiceChangesNothingTheSecondTimeAndWidensAHandWidenedColumn()
        {
            string schema = "tool_old_bucket_hand";
            MakeAnOldDatabase(schema);
            Execute("ALTER TABLE offlines MODIFY COLUMN binaryBucket varchar(128) NOT NULL", schema);   // an operator's own fix, as the issues suggest
            InsertOffline(schema, "00000000-0000-0000-0000-000000000001", 32, GroupNoticeBucket64);
            string script = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "database", "upgrades", "core", "0002-offline-bucket-text.sql"));

            RunByHand(schema, script);
            Assert.That(ColumnType(schema, "offlines", "binaryBucket"), Is.EqualTo("text"));
            Assert.That(OfflineRows(schema), Is.EqualTo(new[] { "00000000-0000-0000-0000-000000000001|32|" + GroupNoticeBucket64 }));
            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;", m_container.Hostname, Port);
            string[] afterFirst = TablesAndTriggers(schema, connectionString);

            RunByHand(schema, script);

            Assert.That(TablesAndTriggers(schema, connectionString), Is.EqualTo(afterFirst));
            Assert.That(OfflineRows(schema), Has.Count.EqualTo(1));
        }

        private void RunByHand(string schema, string script)
        {
            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;Pooling=False;AllowUserVariables=true;Database={2};", m_container.Hostname, Port, schema);
            using (MySqlConnection connection = new MySqlConnection(connectionString))
            {
                connection.Open();
                foreach (string statement in global::Halcyon.Database.SqlScript.Split(script))
                {
                    using (MySqlCommand command = new MySqlCommand(statement, connection))
                        command.ExecuteNonQuery();
                }
            }
        }

        [Test]
        public void AnOldDatabaseKeepsItsSavedBotAttachmentsAsTheOwnersInventoryItemsWhenUpgraded()
        {
            // Brief 23 item 6: botattachments gains source and name, both with defaults, so the rows a grid already has are
            // read as what they always were (an item of the owner's inventory, no name).
            string schema = "tool_old_bot_attachments";
            MakeAnOldDatabase(schema);
            Assert.That(Query("SELECT column_name FROM information_schema.columns WHERE table_schema = '" + schema + "' AND table_name = 'botattachments' ORDER BY ordinal_position"),
                Is.EqualTo(new[] { "UUID", "outfitName", "attachpoint", "item", "asset" }));
            Execute("INSERT INTO botattachments (UUID, outfitName, attachpoint, item, asset) VALUES ('11111111-1111-1111-1111-111111111111', 'Guard', 6, '22222222-2222-2222-2222-222222222222', '33333333-3333-3333-3333-333333333333')", schema);

            var result = RunTool(UpgradeArguments("core", schema));

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
            Assert.That(result.Output, Does.Contain("Applied core upgrade 3: bot-outfit-attachment-source"));
            Assert.That(Query("SELECT CONCAT(outfitName, '|', attachpoint, '|', item, '|', asset, '|', source, '|[', name, ']') FROM " + schema + ".botattachments"),
                Is.EqualTo(new[] { "Guard|6|22222222-2222-2222-2222-222222222222|33333333-3333-3333-3333-333333333333|0|[]" }));
            Assert.That(ColumnType(schema, "botattachments", "source"), Is.EqualTo("tinyint"));
            Assert.That(ColumnType(schema, "botattachments", "name"), Is.EqualTo("varchar(255)"));
        }

        [Test]
        public void TheBotAttachmentScriptRunByHandTwiceChangesNothingTheSecondTime()
        {
            string schema = "tool_old_bot_attachments_hand";
            MakeAnOldDatabase(schema);
            string script = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "database", "upgrades", "core", "0003-bot-outfit-attachment-source.sql"));
            string connectionString = string.Format("Server={0};Port={1};User ID=root;Password=halcyon-tool;", m_container.Hostname, Port);

            RunByHand(schema, script);
            string[] afterFirst = TablesAndTriggers(schema, connectionString);
            RunByHand(schema, script);

            Assert.That(TablesAndTriggers(schema, connectionString), Is.EqualTo(afterFirst));
        }

        [Test]
        public void TheGroupNoticeTableAlreadyHoldsTheBucketAsText()
        {
            // Brief 33: osgroupnotice.BinaryBucket is not narrow (the issues' "BinaryBitbucket"); nothing to widen, and it is pinned.
            Assert.That(RunTool(InitArguments("core", "tool_notice_column")).ExitCode, Is.EqualTo(0));

            Assert.That(ColumnType("tool_notice_column", "osgroupnotice", "BinaryBucket"), Is.EqualTo("text"));
        }

        [Test]
        public void UpgradeRefusesADatabaseThatDoesNotExist()
        {
            var result = RunTool(UpgradeArguments("core", "tool_nothing_here"));

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.Output, Does.Contain("has no tables"));
        }

        [Test]
        public void TheWindowsSetupGuideSpellingOfTheCommandWorks()
        {
            // hc-database --init --type=core --host=... --schema=... --user=root --password=...   (with the port added for the container)
            var result = RunTool("--init", "--type=core", "--host=" + m_container.Hostname, "--port=" + Port, "--schema=guide_core", "--user=root", "--password=halcyon-tool");

            Assert.That(result.ExitCode, Is.EqualTo(0), result.Output);
        }

        [Test]
        public void AnInitializedDatabaseIsNotInitializedAgain()
        {
            Assert.That(RunTool(InitArguments("core", "tool_twice")).ExitCode, Is.EqualTo(0));
            Execute("INSERT INTO InventoryMigrationStatus (user_id, status) VALUES ('0b9cbe35-2e1c-4a3d-8a69-5d3b2b9f7c11', 1)", "tool_twice");

            var result = RunTool(InitArguments("core", "tool_twice"));

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.Output, Does.Contain("already has"));
            Assert.That(Query("SELECT CAST(user_id AS CHAR) FROM tool_twice.InventoryMigrationStatus"), Is.EqualTo(new[] { "0b9cbe35-2e1c-4a3d-8a69-5d3b2b9f7c11" }), "the data must survive");
        }

        [Test]
        public void IfEmptyLeavesAnInitializedDatabaseAloneAndSucceeds()
        {
            string[] arguments = InitArguments("core", "tool_if_empty").Concat(new[] { "--if-empty" }).ToArray();

            var first = RunTool(arguments);
            Assert.That(first.ExitCode, Is.EqualTo(0), first.Output);
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM information_schema.tables WHERE table_schema = 'tool_if_empty'")[0], Is.Not.EqualTo("0"), "the first run initializes");
            Execute("INSERT INTO InventoryMigrationStatus (user_id, status) VALUES ('0b9cbe35-2e1c-4a3d-8a69-5d3b2b9f7c11', 1)", "tool_if_empty");

            var second = RunTool(arguments);

            Assert.That(second.ExitCode, Is.EqualTo(0), second.Output);
            Assert.That(second.Output, Does.Contain("left as it is"));
            Assert.That(Query("SELECT CAST(user_id AS CHAR) FROM tool_if_empty.InventoryMigrationStatus"), Is.EqualTo(new[] { "0b9cbe35-2e1c-4a3d-8a69-5d3b2b9f7c11" }), "the data must survive");
        }

        [Test]
        public void UpgradeExistingUpgradesAnOldDatabaseAndInitializesAnEmptyOne()
        {
            // The test grids' db-init step: --init --if-empty --upgrade-existing. An empty schema is loaded from the current dump (so it needs no upgrade);
            // one that has tables is brought up to date; a third run changes nothing.
            string[] fresh = InitArguments("core", "tool_auto_fresh").Concat(new[] { "--if-empty", "--upgrade-existing" }).ToArray();
            var created = RunTool(fresh);
            Assert.That(created.ExitCode, Is.EqualTo(0), created.Output);
            Assert.That(created.Output, Does.Contain("Loaded the core schema").And.Not.Contain("upgrading it"));

            MakeAnOldDatabase("tool_auto_old");
            Assert.That(PendingRevocationColumns("tool_auto_old"), Is.Empty);
            string[] old = InitArguments("core", "tool_auto_old").Concat(new[] { "--if-empty", "--upgrade-existing" }).ToArray();

            var upgraded = RunTool(old);

            Assert.That(upgraded.ExitCode, Is.EqualTo(0), upgraded.Output);
            Assert.That(upgraded.Output, Does.Contain("upgrading it").And.Contain("Applied core upgrade 4: adminapi-pending-revocations"));
            Assert.That(PendingRevocationColumns("tool_auto_old"), Is.EqualTo(s_pendingRevocationColumns));

            var again = RunTool(old);
            Assert.That(again.ExitCode, Is.EqualTo(0), again.Output);
            Assert.That(again.Output, Does.Not.Contain("Applied"));
        }

        [Test]
        public void AWrongPasswordIsReportedAndExitsOne()
        {
            var result = RunTool("--init", "--type=core", "--host=" + m_container.Hostname, "--port=" + Port, "--user=root", "--password=wrong");

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.Output, Does.Contain("Unable to connect to the database:"));
        }

        [Test]
        public void ALimitedUserWithTheDocumentedGrantsRunsOnADatabaseAnAdministratorInitialized()
        {
            // The example in docs/database.md: an administrator initializes the database, then a user that can only
            // read and write that database is what the simulator and the grid servers connect as.
            Assert.That(RunTool(InitArguments("core", "limited_core")).ExitCode, Is.EqualTo(0));
            Execute("CREATE USER 'halcyon_limited'@'%' IDENTIFIED BY 'limited-pass'");
            Execute("GRANT SELECT, INSERT, UPDATE, DELETE ON `limited_core`.* TO 'halcyon_limited'@'%'");

            using (MySqlConnection connection = new MySqlConnection(string.Format(
                "Server={0};Port={1};User ID=halcyon_limited;Password=limited-pass;Database=limited_core;Pooling=False;", m_container.Hostname, Port)))
            {
                connection.Open();
                new MySqlCommand("INSERT INTO InventoryMigrationStatus (user_id, status) VALUES ('2f1a6d0e-52c4-4a37-a2f3-0f2f6b1d9a01', 1)", connection).ExecuteNonQuery();
                Assert.That(new MySqlCommand("SELECT COUNT(*) FROM users", connection).ExecuteScalar(), Is.EqualTo(0L));
            }
        }

        [Test]
        public void ALimitedUserCannotInitializeWhileBinaryLoggingIsOnAndTheMessageSaysSo()
        {
            // MySQL 8.4 logs in binary by default, and then only SUPER may create the trigger in the core schema.
            Execute("CREATE USER 'halcyon_nosuper'@'%' IDENTIFIED BY 'nosuper-pass'");
            Execute("GRANT ALL PRIVILEGES ON `nosuper_core`.* TO 'halcyon_nosuper'@'%'");

            var result = RunTool("--init", "--type=core", "--host=" + m_container.Hostname, "--port=" + Port, "--schema=nosuper_core", "--user=halcyon_nosuper", "--password=nosuper-pass");

            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.Output, Does.Contain("SUPER privilege").And.Contain("administrative account"));
        }
    }
}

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
    public class HalcyonDatabaseToolTests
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
                    "SELECT CONCAT('column ', table_name, '.', column_name, ' ', column_type) FROM information_schema.columns WHERE table_schema = @s ORDER BY 1",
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

        /// <summary>A database as the last version made it: the current dump, less the three columns and the version table.</summary>
        private void MakeAnOldDatabase(string schema)
        {
            Assert.That(RunTool(InitArguments("core", schema)).ExitCode, Is.EqualTo(0));
            Execute("ALTER TABLE users DROP COLUMN passwordHash2, DROP COLUMN passwordScheme, DROP COLUMN passwordMarker", schema);
            Execute("DROP TABLE schema_version", schema);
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
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM tool_fresh_upgrade.schema_version"), Is.EqualTo(new[] { "core 1" }));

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
            Assert.That(Query("SELECT CONCAT(series, ' ', version, ' ', name) FROM tool_old.schema_version"), Is.EqualTo(new[] { "core 1 users-argon2id" }));
        }

        [Test]
        public void UpgradeTwiceDoesNothingTheSecondTime()
        {
            MakeAnOldDatabase("tool_old_twice");

            Assert.That(RunTool(UpgradeArguments("core", "tool_old_twice")).Output, Does.Contain("Applied core upgrade 1"));
            var second = RunTool(UpgradeArguments("core", "tool_old_twice"));

            Assert.That(second.ExitCode, Is.EqualTo(0), second.Output);
            Assert.That(second.Output, Does.Contain("up to date").And.Not.Contain("Applied"));
            Assert.That(Query("SELECT CAST(COUNT(*) AS CHAR) FROM tool_old_twice.schema_version"), Is.EqualTo(new[] { "1" }));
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
            Assert.That(Query("SELECT CONCAT(series, ' ', version) FROM tool_old_partial.schema_version"), Is.EqualTo(new[] { "core 1" }));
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

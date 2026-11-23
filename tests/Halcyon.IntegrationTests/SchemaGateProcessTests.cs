using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Database;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The schema gate (ADR 0047 point 8, handoff brief 65 R3) in the real processes, against real databases: a database older than the build needs (or with a hole, or with no
    /// <c>schema_version</c> table, or made by a newer major) stops each process before it listens, with exit code 1 and one line that names the series, the levels and the
    /// <c>hc-database</c> command, never the connection string or the schema's name; a database at the level, above it, or with no <c>major</c> row (10's) is never refused.
    /// The decisions themselves are unit tests (SchemaGateTests); this is that every process asks, and what the operator sees.
    /// </summary>
    [TestFixture]
    public class SchemaGateProcessTests
    {
        private const string Token = "schema-gate-process-test-token";

        private readonly List<IDisposable> m_disposables = new List<IDisposable>();
        private readonly List<string> m_schemas = new List<string>();

        [TearDown]
        public void CleanUp()
        {
            foreach (IDisposable disposable in m_disposables)
                disposable.Dispose();
            m_disposables.Clear();

            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.ServerConnectionString))
            {
                connection.Open();
                foreach (string schema in m_schemas)
                {
                    using (MySqlCommand command = new MySqlCommand("DROP DATABASE IF EXISTS `" + schema + "`", connection))
                        command.ExecuteNonQuery();
                }
            }
            m_schemas.Clear();
        }

        // ---- the databases ----

        /// <summary>A core database of its own, made from the dump, then changed by <paramref name="change"/> (SQL run in it), and its connection string.</summary>
        private string MakeCore(string tag, params string[] change)
        {
            return Make(tag, SchemaKind.Core, change);
        }

        private string Make(string tag, SchemaKind kind, params string[] change)
        {
            string name = "halcyon_gate_" + tag + "_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            m_schemas.Add(name);
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.ServerConnectionString + "AllowUserVariables=true;"))
            {
                connection.Open();
                SchemaInstaller.CreateSchema(connection, name);
                SchemaInstaller.Load(connection, name, kind);
                connection.ChangeDatabase(name);
                foreach (string sql in change)
                {
                    using (MySqlCommand command = new MySqlCommand(sql, connection))
                        command.ExecuteNonQuery();
                }
            }
            return HalcyonDatabase.ServerConnectionString + "Database=" + name + ";";
        }

        private static string[] Below { get { return new[] { "DELETE FROM schema_version WHERE series = 'core' AND version = 21" }; } }

        private static string Schema(string connection)
        {
            return connection.Substring(connection.LastIndexOf("Database=", StringComparison.Ordinal) + "Database=".Length).TrimEnd(';');
        }

        // ---- what the operator sees ----

        private void AssertRefused(ChildProcess process, string connection, string expectedLevel = "upgrade 20", string series = "core")
        {
            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(90)), Is.True, "the process did not stop.\n" + process.OutputTail());
            System.Threading.Thread.Sleep(300);
            string output = process.Output();

            Assert.That(process.ExitCode, Is.EqualTo(1), "exit code 1, the configuration code (a restart does not help), on the service host too: not 3.\n" + output);
            string[] lines = output.Split('\n').Where(l => l.Contains("database schema is at")).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1), "one line.\n" + output);
            Assert.That(lines[0], Does.Contain(series + " database schema is at " + expectedLevel).And.Contain("needs upgrade 21").And.Contain("hc-database --upgrade --type " + series));
            Assert.That(output, Does.Not.Contain(Schema(connection)), "the schema's name is never written");
            Assert.That(output, Does.Not.Contain("halcyon-test"), "the password is never written");
            Assert.That(output, Does.Not.Contain("Password=").And.Not.Contain("Data Source="), "nor the connection string");
        }

        // ---- the offline message service: the service host's path ----

        private ChildProcess StartOffline(string connection, out int port)
        {
            port = ChildProcess.FreeTcpPort();
            string directory = Path.Combine(Path.GetTempPath(), "halcyon-gate-offline-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "offlinemessages.toml"), "[OfflineMessages]\nlisten_address = \"127.0.0.1\"\nport = " + port + "\n");
            Dictionary<string, string> environment = new Dictionary<string, string>
            {
                { "HALCYON__OFFLINEMESSAGES__TOKEN", Token },
                { "HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING", connection },
            };
            ChildProcess process = new ChildProcess("Halcyon.OfflineMessages", "Halcyon.OfflineMessages", directory, new[] { "-config=" + Path.Combine(directory, "offlinemessages.toml") }, environment);
            m_disposables.Add(process);
            m_disposables.Add(new Cleanup(directory));
            return process;
        }

        private sealed class Cleanup : IDisposable
        {
            private readonly string m_directory;

            public Cleanup(string directory)
            {
                m_directory = directory;
            }

            public void Dispose()
            {
                try { Directory.Delete(m_directory, true); } catch (IOException) { }
            }
        }

        [Test]
        public void TheOfflineServiceRefusesADatabaseBelowItsLevel()
        {
            string connection = MakeCore("off_below", Below);

            ChildProcess process = StartOffline(connection, out int port);

            AssertRefused(process, connection);
        }

        [Test]
        public void TheOfflineServiceTreatsAHoleAsNotApplied()
        {
            // Core 12 never ran, though 13 to 21 did: the level is 11.
            string connection = MakeCore("off_hole", "DELETE FROM schema_version WHERE series = 'core' AND version = 12");

            ChildProcess process = StartOffline(connection, out int port);

            AssertRefused(process, connection, "upgrade 11");
        }

        [Test]
        public void TheOfflineServiceRefusesADatabaseWithNoSchemaVersionTable()
        {
            string connection = MakeCore("off_notable", "DROP TABLE schema_version");

            ChildProcess process = StartOffline(connection, out int port);

            AssertRefused(process, connection, "upgrade 0");
        }

        [Test]
        public void TheOfflineServiceRefusesADatabaseOfANewerMajorEvenAtALevelAboveItsOwn()
        {
            string connection = MakeCore("off_major", "INSERT INTO schema_version (series, version, name, applied) VALUES ('core', 22, 'next', UTC_TIMESTAMP()), ('major', 11, 'Halcyon 11.0.0', UTC_TIMESTAMP())");

            ChildProcess process = StartOffline(connection, out int port);

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(90)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(1), process.OutputTail());
            Assert.That(process.Output(), Does.Contain("Halcyon 11").And.Contain("newer major"));
        }

        [Test]
        public async Task TheOfflineServiceStartsOnTheLevelItNeedsAndOnADatabaseWithNoMajorRow()
        {
            // The dump records no major row: a database with schema_version and none counts as 10's.
            string connection = MakeCore("off_equal");

            ChildProcess process = StartOffline(connection, out int port);

            await process.WaitForReady(port, TimeSpan.FromSeconds(90));
            Assert.That(process.HasExited, Is.False);
        }

        [Test]
        public async Task TheOfflineServiceNeverRefusesANewerSchemaOfItsOwnMajor()
        {
            // The rollback: the databases were upgraded by the next minor of this major, and this process is the minor before it.
            string connection = MakeCore("off_newer", "INSERT INTO schema_version (series, version, name, applied) VALUES ('core', 22, 'next', UTC_TIMESTAMP()), ('core', 23, 'next2', UTC_TIMESTAMP()), ('major', 10, 'Halcyon 10.1.0', UTC_TIMESTAMP())");

            ChildProcess process = StartOffline(connection, out int port);

            await process.WaitForReady(port, TimeSpan.FromSeconds(90));
            Assert.That(process.HasExited, Is.False);
        }

        [Test]
        public async Task ADatabaseThatCannotBeReachedIsNotRefusedByTheGateAndTheServiceStartsAsItAlwaysDid()
        {
            // The service opens its database lazily: it listens, and a request that needs the database is the one that fails. The gate adds nothing to that.
            ChildProcess process = StartOffline("Server=127.0.0.1;Port=1;Database=none;User ID=x;Password=never-reachable-secret;Connection Timeout=2;", out int port);

            await process.WaitForReady(port, TimeSpan.FromSeconds(90));
            Assert.That(process.Output(), Does.Contain("could not be checked").And.Contain("MySqlException"));
            Assert.That(process.Output(), Does.Not.Contain("never-reachable-secret"));
        }

        // ---- the others ----

        [Test]
        public void TheGridServerRefusesADatabaseBelowItsLevel()
        {
            string connection = MakeCore("grid", Below);
            TestGrid grid = TestGrid.Unstarted();
            m_disposables.Add(grid);

            ChildProcess process = grid.StartGridServer("Halcyon.GridServer", "GridServer_Config.xml",
                TestGrid.GridServerConfig(grid.Endpoints).Replace(TestGrid.Escape(HalcyonDatabase.CoreConnectionString), TestGrid.Escape(connection)));

            AssertRefused(process, connection);
        }

        [Test]
        public void TheMessagingServerRefusesADatabaseBelowItsLevel()
        {
            string connection = MakeCore("msg", Below);
            TestGrid grid = TestGrid.Unstarted();
            m_disposables.Add(grid);

            ChildProcess process = grid.StartGridServer("Halcyon.MessagingServer", "MessagingServer_Config.xml",
                TestGrid.MessagingServerConfig(grid.Endpoints).Replace(TestGrid.Escape(HalcyonDatabase.CoreConnectionString), TestGrid.Escape(connection)));

            AssertRefused(process, connection);
        }

        [Test]
        public void TheUserServerRefusesADatabaseBelowItsLevel()
        {
            string connection = MakeCore("user", Below);
            TestGrid grid = TestGrid.Unstarted();
            m_disposables.Add(grid);

            ChildProcess process = grid.StartGridServer("Halcyon.UserServer", "UserServer_Config.xml",
                TestGrid.UserServerConfig(grid.Endpoints).Replace(TestGrid.Escape(HalcyonDatabase.CoreConnectionString), TestGrid.Escape(connection)),
                configureToml: toml => toml.Configs["Startup"].Set("core_connection_string", connection));

            AssertRefused(process, connection);
        }

        [Test]
        public void TheInventoryServerRefusesADatabaseBelowItsLevel()
        {
            string connection = MakeCore("inv", Below);
            string directory = Path.Combine(Path.GetTempPath(), "halcyon-gate-inventory-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            m_disposables.Add(new Cleanup(directory));
            TestGrid.CopyDirectory(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventory"), Path.Combine(directory, "inventory"));
            int[] ports = ChildProcess.FreeTcpPorts(2);
            string config = Path.Combine(directory, "inventoryserver.toml");
            File.WriteAllText(config,
                "[InventoryServer]\nlisten_address = \"127.0.0.1\"\nviewer_port = " + ports[0] + "\ninternal_port = " + ports[1] + "\ntoken = \"" + Token + "\"\n" +
                "inventory_connection_string = \"" + connection + "\"\n");

            ChildProcess process = new ChildProcess("Halcyon.InventoryServer", directory, "-config=" + config);
            m_disposables.Add(process);

            AssertRefused(process, connection);
        }

        [Test]
        public void TheSimulatorRefusesACoreDatabaseBelowItsLevelBeforeAnythingLoads()
        {
            string core = MakeCore("sim_core", Below);
            string rdb = Make("sim_rdb", SchemaKind.Region, "DELETE FROM schema_version WHERE series = 'rdb' AND version = 4");
            TestGrid grid = TestGrid.Unstarted();
            m_disposables.Add(grid);
            // Nothing is listening where it would register: the gate stops it first.
            string directory = SimulatorRunDirectory.Create(ChildProcess.FreeTcpPort(), ChildProcess.FreeUdpPort(), null, grid.Endpoints, Guid.NewGuid(), null,
                toml =>
                {
                    toml.Configs["Startup"].Set("core_connection_string", core);
                    toml.Configs["Startup"].Set("estate_connection_string", core);
                    toml.Configs["Startup"].Set("storage_connection_string", rdb);
                });
            m_disposables.Add(new Cleanup(directory));
            ChildProcess process = new ChildProcess("Halcyon", "Halcyon", directory, new[] { "-background=true" });
            m_disposables.Add(process);

            // The core series first: one line, the first refusal.
            AssertRefused(process, core);
        }

        [Test]
        public void TheSimulatorNamesTheRdbSeriesWhenOnlyItIsBehind()
        {
            string core = MakeCore("sim2_core");
            string rdb = Make("sim2_rdb", SchemaKind.Region, "DELETE FROM schema_version WHERE series = 'rdb' AND version = 4");
            TestGrid grid = TestGrid.Unstarted();
            m_disposables.Add(grid);
            string directory = SimulatorRunDirectory.Create(ChildProcess.FreeTcpPort(), ChildProcess.FreeUdpPort(), null, grid.Endpoints, Guid.NewGuid(), null,
                toml =>
                {
                    toml.Configs["Startup"].Set("core_connection_string", core);
                    toml.Configs["Startup"].Set("estate_connection_string", core);
                    toml.Configs["Startup"].Set("storage_connection_string", rdb);
                });
            m_disposables.Add(new Cleanup(directory));
            ChildProcess process = new ChildProcess("Halcyon", "Halcyon", directory, new[] { "-background=true" });
            m_disposables.Add(process);

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(90)), Is.True, process.OutputTail());
            Assert.That(process.ExitCode, Is.EqualTo(1), process.OutputTail());
            Assert.That(process.Output(), Does.Contain("rdb database schema is at upgrade 3").And.Contain("needs upgrade 4").And.Contain("hc-database --upgrade --type rdb"));
        }
    }
}

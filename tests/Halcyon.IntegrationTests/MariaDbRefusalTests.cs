using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// MariaDB is not supported (brief 42): hc-database refuses it for --init and for --upgrade before it creates anything, with
    /// one message. A throwaway MariaDB container, for these tests only; the unit tests cover the detection (UpgradeGuidanceTests).
    /// </summary>
    [TestFixture]
    public class MariaDbRefusalTests
    {
        private const string Image = "mariadb:11.4";
        private const string Password = "maria-refusal-test";

        private IContainer m_container;
        private string m_directory;

        [OneTimeSetUp]
        public async Task StartMariaDb()
        {
            m_container = new ContainerBuilder(Image)
                .WithEnvironment("MARIADB_ROOT_PASSWORD", Password)
                .WithPortBinding(3306, true)
                .WithLabel("halcyon.integration-tests", "mariadb-refusal")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("port: 3306"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_container.StartAsync(timeout.Token);

            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-hc-database-maria-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [OneTimeTearDown]
        public async Task StopMariaDb()
        {
            MySqlConnection.ClearAllPools();
            if (m_container != null)
                await m_container.DisposeAsync();
            if (m_directory != null && Directory.Exists(m_directory))
                Directory.Delete(m_directory, true);
        }

        private int Port { get { return m_container.GetMappedPublicPort(3306); } }

        private (int ExitCode, string Output) RunTool(string operation, string type, string schema)
        {
            string[] arguments = { operation, "--type=" + type, "--host=" + m_container.Hostname, "--port=" + Port, "--schema=" + schema, "--user=root", "--password=" + Password };
            using (ChildProcess tool = new ChildProcess("Halcyon.Database", "hc-database", m_directory, arguments))
            {
                Assert.That(tool.WaitForExit(TimeSpan.FromMinutes(2)), Is.True, tool.OutputTail());
                System.Threading.Thread.Sleep(200);
                return (tool.ExitCode, tool.Output());
            }
        }

        private long Tables(string schema)
        {
            using (MySqlConnection connection = new MySqlConnection(string.Format("Server={0};Port={1};User ID=root;Password={2};Pooling=False;", m_container.Hostname, Port, Password)))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = @s", connection))
                {
                    command.Parameters.AddWithValue("@s", schema);
                    return Convert.ToInt64(command.ExecuteScalar());
                }
            }
        }

        [Test]
        public void InitIsRefusedOnMariaDbAndCreatesNothing()
        {
            var result = RunTool("--init", "core", "refused_init");

            Assert.That(result.ExitCode, Is.EqualTo(1), result.Output);
            Assert.That(result.Output, Does.Contain("This server is MariaDB").And.Contain("MySQL 8.4").And.Contain("not supported"));
            Assert.That(Tables("refused_init"), Is.EqualTo(0), "not even the database's tables");
        }

        [Test]
        public void UpgradeIsRefusedOnMariaDbWithTheSameMessage()
        {
            using (MySqlConnection connection = new MySqlConnection(string.Format("Server={0};Port={1};User ID=root;Password={2};Pooling=False;", m_container.Hostname, Port, Password)))
            {
                connection.Open();
                new MySqlCommand("CREATE DATABASE refused_upgrade", connection).ExecuteNonQuery();
                new MySqlCommand("CREATE TABLE refused_upgrade.t (a int)", connection).ExecuteNonQuery();
            }

            var result = RunTool("--upgrade", "core", "refused_upgrade");

            Assert.That(result.ExitCode, Is.EqualTo(1), result.Output);
            Assert.That(result.Output, Does.Contain("This server is MariaDB").And.Contain("MySQL 8.4").And.Contain("not supported"));
            Assert.That(Tables("refused_upgrade"), Is.EqualTo(1), "no schema_version table was made");
        }
    }
}

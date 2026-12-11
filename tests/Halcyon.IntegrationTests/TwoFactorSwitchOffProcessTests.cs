using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Database;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A user server with <c>[TwoFactor] enabled</c> off over a core database that holds a confirmed two-factor row does not start (the owner's decision of 2026-12-11, ADR 0051 decision 12, brief 123 item C5 stage 2):
    /// the process exits with the configuration code (1) and one sentence that says how many accounts have a second factor and the way out, never which account. The decision is a unit test (TwoFactorSwitchOffTests);
    /// this is that the real process asks, in the real database, and what the operator sees. Each test has a core database of its own, so no other test is affected by the row.
    /// </summary>
    [TestFixture]
    public class TwoFactorSwitchOffProcessTests
    {
        private static readonly string s_key = new string('a', 64);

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

        /// <summary>A core database of its own with <paramref name="confirmed"/> confirmed rows and <paramref name="begun"/> begun ones; returns its connection string and the first confirmed account.</summary>
        private string MakeCore(int confirmed, int begun, out string firstAccount)
        {
            string name = "halcyon_tfsw_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            m_schemas.Add(name);
            firstAccount = null;
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.ServerConnectionString + "AllowUserVariables=true;"))
            {
                connection.Open();
                SchemaInstaller.CreateSchema(connection, name);
                SchemaInstaller.Load(connection, name, SchemaKind.Core);
                connection.ChangeDatabase(name);
                for (int i = 0; i < confirmed + begun; i++)
                {
                    string user = Guid.NewGuid().ToString("D");
                    if (i == 0)
                        firstAccount = user;
                    bool isConfirmed = i < confirmed;
                    using (MySqlCommand command = new MySqlCommand(
                        "INSERT INTO account_two_factor (user_id, secret_cipher, secret_nonce, key_id, created, confirmed, last_step, lock_level, locked_until) VALUES (@u, UNHEX(REPEAT('ab', 40)), UNHEX(REPEAT('cd', 12)), 'k', UNIX_TIMESTAMP(), @c, 0, 0, 0)", connection))
                    {
                        command.Parameters.AddWithValue("@u", user);
                        command.Parameters.AddWithValue("@c", isConfirmed ? 1800000000L : 0L);
                        command.ExecuteNonQuery();
                    }
                }
            }
            return HalcyonDatabase.ServerConnectionString + "Database=" + name + ";";
        }

        private ChildProcess StartUserServer(string connection, IDictionary<string, string> environment)
        {
            TestGrid grid = TestGrid.Unstarted();
            m_disposables.Add(grid);
            return grid.StartGridServer("Halcyon.UserServer", "UserServer_Config.xml",
                TestGrid.UserServerConfig(grid.Endpoints).Replace(TestGrid.Escape(HalcyonDatabase.CoreConnectionString), TestGrid.Escape(connection)),
                configureToml: toml => toml.Configs["Startup"].Set("core_connection_string", connection), environment: environment);
        }

        [Test]
        public void WithTheSwitchOffAndConfirmedRowsTheProcessStopsAndSaysHowManyAndTheWayOutButNotWhich()
        {
            string connection = MakeCore(2, 1, out string account);

            ChildProcess process = StartUserServer(connection, null);

            Assert.That(process.WaitForExit(TimeSpan.FromSeconds(90)), Is.True, "the process did not stop.\n" + process.OutputTail());
            System.Threading.Thread.Sleep(300);
            string output = process.Output();
            Assert.That(process.ExitCode, Is.EqualTo(1), output);
            string[] lines = output.Split('\n').Where(l => l.Contains("reset-all-two-factor")).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1), "one sentence.\n" + output);
            Assert.That(lines[0], Does.Contain("2 accounts").And.Contain("[TwoFactor] enabled").And.Contain("password alone"), "two confirmed, the begun one is not counted");
            Assert.That(output, Does.Not.Contain(account), "which account is never written");
            Assert.That(output, Does.Not.Contain("halcyon-test"), "nor the password");
        }

        [Test]
        public void WithTheSwitchOffAndOnlyABegunKeyTheProcessDoesNotStopForIt()
        {
            string connection = MakeCore(0, 1, out _);

            ChildProcess process = StartUserServer(connection, null);

            process.WaitForExit(TimeSpan.FromSeconds(20));
            Assert.That(process.Output(), Does.Not.Contain("reset-all-two-factor"), "unconfirmed rows do not count");
        }

        [Test]
        public void WithTheSwitchOnAndConfirmedRowsTheProcessDoesNotStopForThem()
        {
            string connection = MakeCore(2, 0, out _);

            ChildProcess process = StartUserServer(connection, new Dictionary<string, string>
            {
                ["HALCYON__TWOFACTOR__ENABLED"] = "true",
                ["HALCYON__TWOFACTOR__SECRET_KEY"] = s_key,
            });

            process.WaitForExit(TimeSpan.FromSeconds(20));
            Assert.That(process.Output(), Does.Not.Contain("reset-all-two-factor"));
        }
    }
}

/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

using System;
using System.IO;
using System.Threading.Tasks;
using Halcyon.Database;
using MySqlConnector;
using NUnit.Framework;
using Testcontainers.MySql;

[assembly: Category("Integration")]

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// One MySQL server for the whole test run, with the two Halcyon schemas loaded by the code
    /// hc-database uses, from the SQL files an operator's copy of the tool embeds: the core
    /// database (users, inventory, grid) and a region database (prims, terrain, parcels, estates).
    ///
    /// Every run creates its own two databases, named with a random suffix, so a run always starts
    /// from the empty schema whatever an earlier run left behind and two runs can share a server.
    /// Setting HALCYON_TEST_REUSE_DB=1 keeps the server running between runs (the databases are
    /// dropped at the end), which saves the container start-up; `mise run test:integration:stop`
    /// removes it.
    /// </summary>
    [SetUpFixture]
    public class HalcyonDatabase
    {
        public static string CoreDatabase { get; private set; }
        public static string RegionDatabase { get; private set; }

        private static MySqlContainer s_container;
        private static bool s_reuse;

        /// <summary>Connection string without a database, as root.</summary>
        public static string ServerConnectionString { get; private set; }

        public static string CoreConnectionString
        {
            get { return ServerConnectionString + "Database=" + CoreDatabase + ";"; }
        }

        public static string RegionConnectionString
        {
            get { return ServerConnectionString + "Database=" + RegionDatabase + ";"; }
        }

        public static string RepositoryRoot { get; private set; }

        [OneTimeSetUp]
        public async Task StartDatabase()
        {
            RepositoryRoot = FindRepositoryRoot();

            string suffix = Guid.NewGuid().ToString("N").Substring(0, 8);
            CoreDatabase = "halcyon_core_" + suffix;
            RegionDatabase = "halcyon_rdb_" + suffix;

            string reuse = Environment.GetEnvironmentVariable("HALCYON_TEST_REUSE_DB");
            s_reuse = reuse == "1" || String.Equals(reuse, "true", StringComparison.OrdinalIgnoreCase);

            // The schema dumps predate strict mode (zero dates, implicit defaults).
            // The rest is for speed (brief 60): a test database is thrown away at the end of the run, so it never needs to survive a crash.
            // No binary log, the redo log flushed once a second instead of at every commit, no doublewrite buffer, and the data directory
            // in memory (tmpfs). Account creation went from 590 to 260 ms and the viewer suite's database-heavy fixtures ran about 23% faster.
            // Nothing the tests assert on depends on durability. The flags are part of a reused container's identity
            // (HALCYON_TEST_REUSE_DB): the first run after this change makes a new container.
            s_container = new MySqlBuilder("mysql:8.4")
                .WithUsername("root")
                .WithPassword("halcyon-test")
                .WithCommand("--sql-mode=", "--skip-log-bin", "--innodb-flush-log-at-trx-commit=2", "--innodb-doublewrite=0")
                .WithTmpfsMount("/var/lib/mysql")
                .WithLabel("halcyon.integration-tests", "mysql")
                .WithReuse(s_reuse)
                .Build();

            await s_container.StartAsync();

            ServerConnectionString = String.Format(
                "Data Source={0};Port={1};User ID=root;Password=halcyon-test;Pooling=True;",
                s_container.Hostname, s_container.GetMappedPublicPort(3306));

            LoadSchema(CoreDatabase, SchemaKind.Core);
            LoadSchema(RegionDatabase, SchemaKind.Region);
        }

        [OneTimeTearDown]
        public async Task StopDatabase()
        {
            MySqlConnection.ClearAllPools();

            if (s_container == null)
                return;

            if (s_reuse)
            {
                // The server stays for the next run; this run's databases do not.
                await s_container.ExecScriptAsync("DROP DATABASE IF EXISTS `" + CoreDatabase + "`;\nDROP DATABASE IF EXISTS `" + RegionDatabase + "`;");
                return;
            }

            await s_container.DisposeAsync();
        }

        private static void LoadSchema(string database, SchemaKind kind)
        {
            // The same code as `hc-database --init`; its own test (HalcyonDatabaseToolTests) runs the tool itself
            // on a server with MySQL's default sql_mode, which this one does not have.
            using (MySqlConnection connection = SchemaInstaller.Connect(s_container.Hostname, s_container.GetMappedPublicPort(3306), "root", "halcyon-test"))
            {
                SchemaInstaller.CreateSchema(connection, database);
                SchemaInstaller.Load(connection, database, kind);
            }
        }

        public static long CountTables(string database)
        {
            using (MySqlConnection connection = new MySqlConnection(ServerConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = @db", connection))
                {
                    command.Parameters.AddWithValue("@db", database);
                    return Convert.ToInt64(command.ExecuteScalar());
                }
            }
        }

        private static string FindRepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;

            if (directory == null)
                throw new InvalidOperationException("Could not find Halcyon.slnx above " + AppContext.BaseDirectory);

            return directory.FullName;
        }
    }
}

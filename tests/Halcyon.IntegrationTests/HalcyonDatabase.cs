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
using MySqlConnector;
using NUnit.Framework;
using Testcontainers.MySql;

[assembly: Category("Integration")]

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// One MySQL server for the whole test run, with the two Halcyon schemas loaded from the
    /// same SQL files an operator would use: the core database (users, inventory, grid) and a
    /// region database (prims, terrain, parcels, estates).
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
            s_container = new MySqlBuilder("mysql:8.4")
                .WithUsername("root")
                .WithPassword("halcyon-test")
                .WithCommand("--sql-mode=")
                .WithLabel("halcyon.integration-tests", "mysql")
                .WithReuse(s_reuse)
                .Build();

            await s_container.StartAsync();

            ServerConnectionString = String.Format(
                "Data Source={0};Port={1};User ID=root;Password=halcyon-test;Pooling=True;",
                s_container.Hostname, s_container.GetMappedPublicPort(3306));

            await LoadSchema(CoreDatabase, Path.Combine(RepositoryRoot, "bin", "halcyon-core-base.sql"));
            await LoadSchema(RegionDatabase, Path.Combine(RepositoryRoot, "bin", "halcyon-rdb-base.sql"));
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

        private static async Task LoadSchema(string database, string sqlFile)
        {
            // The dumps define stored routines with DELIMITER, which only the mysql command
            // line client understands, so they are run with the client inside the container.
            string script = "CREATE DATABASE `" + database + "`;\nUSE `" + database + "`;\n" + await File.ReadAllTextAsync(sqlFile);

            var result = await s_container.ExecScriptAsync(script);

            if (result.ExitCode != 0)
                throw new InvalidOperationException("Loading " + Path.GetFileName(sqlFile) + " failed: " + result.Stderr);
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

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
using System.Net.Http;
using System.Threading.Tasks;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Starts the three grid servers (user, grid, messaging) as child processes against the MySQL
    /// container, then a simulator in grid mode, and checks that the region registered with the
    /// grid server and that the simulator is serving.
    ///
    /// The grid servers read UserServer_Config.xml, GridServer_Config.xml and
    /// MessagingServer_Config.xml from the working directory and ask on the console for anything
    /// missing, so each is given a complete file (ConfigurationMember in OpenSim.Framework).
    /// </summary>
    [TestFixture]
    public class GridModeBootTests
    {
        private readonly System.Collections.Generic.List<ChildProcess> m_processes = new System.Collections.Generic.List<ChildProcess>();
        private readonly System.Collections.Generic.List<string> m_directories = new System.Collections.Generic.List<string>();

        [TearDown]
        public void StopEverything()
        {
            for (int i = m_processes.Count - 1; i >= 0; i--)
                m_processes[i].Dispose();
            m_processes.Clear();

            foreach (string directory in m_directories)
            {
                if (Directory.Exists(directory))
                {
                    try { Directory.Delete(directory, true); } catch (IOException) { }
                }
            }
            m_directories.Clear();
        }

        [Test]
        public async Task SimulatorRegistersWithTheGridServersAndServes()
        {
            GridEndpoints grid = new GridEndpoints
            {
                UserServerPort = ChildProcess.FreeTcpPort(),
                GridServerPort = ChildProcess.FreeTcpPort(),
                MessagingServerPort = ChildProcess.FreeTcpPort(),
            };

            // The grid server and the user server are asked for things by the others as they
            // start, so they come up in this order, each answering HTTP before the next begins.
            ChildProcess userServer = StartGridServer("Halcyon.UserServer", "UserServer_Config.xml", UserServerConfig(grid));
            await userServer.WaitForHttp("http://127.0.0.1:" + grid.UserServerPort + "/", TimeSpan.FromSeconds(60));

            ChildProcess gridServer = StartGridServer("Halcyon.GridServer", "GridServer_Config.xml", GridServerConfig(grid));
            await gridServer.WaitForHttp("http://127.0.0.1:" + grid.GridServerPort + "/", TimeSpan.FromSeconds(60));

            ChildProcess messagingServer = StartGridServer("Halcyon.MessagingServer", "MessagingServer_Config.xml", MessagingServerConfig(grid));
            await messagingServer.WaitForHttp("http://127.0.0.1:" + grid.MessagingServerPort + "/", TimeSpan.FromSeconds(60));

            int simulatorPort = ChildProcess.FreeTcpPort();
            Guid regionId = Guid.NewGuid();
            string runDirectory = SimulatorRunDirectory.Create(simulatorPort, ChildProcess.FreeUdpPort(), null, grid, regionId);
            m_directories.Add(runDirectory);
            ChildProcess simulator = new ChildProcess("Halcyon", runDirectory, "-background=true");
            m_processes.Add(simulator);

            await simulator.WaitForHttp("http://127.0.0.1:" + simulatorPort + "/simstatus/", TimeSpan.FromSeconds(120));

            // The region is created and registered after the HTTP server is up.
            bool registered = await WaitUntil(() => RegionIsInGridDatabase(regionId), TimeSpan.FromSeconds(60), simulator);

            string logs = simulator.OutputTail() + "\n" + userServer.OutputTail() + "\n" + gridServer.OutputTail() + "\n" + messagingServer.OutputTail();
            Assert.That(registered, Is.True, "The region never appeared in the grid server's regions table.\n" + logs);

            // A standalone simulator keeps its region in the same table, so also check that it went
            // through the grid server.
            Assert.That(simulator.Output(), Does.Contain("successfully registered with grid at http://127.0.0.1:" + grid.GridServerPort), logs);

            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                string status = await client.GetStringAsync("http://127.0.0.1:" + simulatorPort + "/simstatus/");
                Assert.That(status, Is.EqualTo("OK"), logs);
            }

            Assert.That(simulator.HasExited, Is.False, "The simulator exited.\n" + logs);
            Assert.That(simulator.Output(), Does.Not.Contain("APPLICATION EXCEPTION DETECTED"), logs);
            foreach (ChildProcess server in new[] { userServer, gridServer, messagingServer })
                Assert.That(server.HasExited, Is.False, server.Name + " exited.\n" + logs);
        }

        private ChildProcess StartGridServer(string project, string configFileName, string configuration)
        {
            string directory = Path.Combine(Path.GetTempPath(), "halcyon-grid-" + project + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            m_directories.Add(directory);

            File.WriteAllText(Path.Combine(directory, configFileName), configuration);

            // The user server also reads the database and inventory settings from Halcyon.ini.
            File.WriteAllText(Path.Combine(directory, "Halcyon.ini"),
                "[Startup]\ncore_connection_string = \"" + HalcyonDatabase.CoreConnectionString + "\"\n\n[Inventory]\n");

            // The user server reads the library description from the working directory.
            CopyDirectory(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventory"), Path.Combine(directory, "inventory"));

            ChildProcess process = new ChildProcess(project, directory, "-background=true");
            m_processes.Add(process);
            return process;
        }

        private static string UserServerConfig(GridEndpoints grid)
        {
            return "<Root>\n  <Config\n" +
                "    default_startup_message=\"Integration test grid\"\n" +
                "    default_grid_server=\"http://127.0.0.1:" + grid.GridServerPort + "/\"\n" +
                "    grid_send_key=\"" + GridEndpoints.Key + "\"\n" +
                "    grid_recv_key=\"" + GridEndpoints.Key + "\"\n" +
                "    default_authentication_server=\"http://127.0.0.1:" + grid.UserServerPort + "/\"\n" +
                "    library_name=\"Library\"\n" +
                "    library_location=\"./inventory/Libraries.xml\"\n" +
                "    database_provider=\"OpenSim.Data.MySQL.dll\"\n" +
                "    database_connect=\"" + Escape(HalcyonDatabase.CoreConnectionString) + "\"\n" +
                "    http_port=\"" + grid.UserServerPort + "\"\n" +
                "    http_ssl=\"False\"\n" +
                "    default_X=\"1000\"\n" +
                "    default_Y=\"1000\"\n" +
                "    map_server_uri=\"\"\n" +
                "    profile_server_uri=\"\"\n" +
                "    enable_hg_login=\"False\"\n" +
                "    default_loginLevel=\"0\"\n" +
                "    currency_symbol=\"\"\n" +
                "    ssl_private_certificate=\"\"\n" +
                "    ssl_public_certificate=\"\"\n" +
                "  />\n</Root>\n";
        }

        private static string GridServerConfig(GridEndpoints grid)
        {
            return "<Root>\n  <Config\n" +
                "    default_asset_server=\"" + Escape(WhipServer.Url) + "\"\n" +
                "    asset_send_key=\"" + GridEndpoints.Key + "\"\n" +
                "    asset_recv_key=\"" + GridEndpoints.Key + "\"\n" +
                "    default_user_server=\"http://127.0.0.1:" + grid.UserServerPort + "/\"\n" +
                "    user_send_key=\"" + GridEndpoints.Key + "\"\n" +
                "    user_recv_key=\"" + GridEndpoints.Key + "\"\n" +
                "    sim_send_key=\"" + GridEndpoints.Key + "\"\n" +
                "    sim_recv_key=\"" + GridEndpoints.Key + "\"\n" +
                "    database_provider=\"OpenSim.Data.MySQL.dll\"\n" +
                "    database_connect=\"" + Escape(HalcyonDatabase.CoreConnectionString) + "\"\n" +
                "    http_port=\"" + grid.GridServerPort + "\"\n" +
                "    allow_forceful_banlines=\"TRUE\"\n" +
                "    allow_region_registration=\"True\"\n" +
                "    ssl_public_certificate=\"\"\n" +
                "  />\n</Root>\n";
        }

        private static string MessagingServerConfig(GridEndpoints grid)
        {
            return "<Root>\n  <Config\n" +
                "    default_user_server=\"http://127.0.0.1:" + grid.UserServerPort + "/\"\n" +
                "    user_send_key=\"" + GridEndpoints.Key + "\"\n" +
                "    user_recv_key=\"" + GridEndpoints.Key + "\"\n" +
                "    default_grid_server=\"http://127.0.0.1:" + grid.GridServerPort + "/\"\n" +
                "    grid_send_key=\"" + GridEndpoints.Key + "\"\n" +
                "    grid_recv_key=\"" + GridEndpoints.Key + "\"\n" +
                "    database_connect=\"" + Escape(HalcyonDatabase.CoreConnectionString) + "\"\n" +
                "    database_provider=\"OpenSim.Data.MySQL.dll\"\n" +
                "    region_comms_provider=\"OpenSim.Region.Communications.OGS1.dll\"\n" +
                "    http_port=\"" + grid.MessagingServerPort + "\"\n" +
                "    http_ssl=\"False\"\n" +
                "    published_ip=\"127.0.0.1\"\n" +
                "    ssl_public_certificate=\"\"\n" +
                "  />\n</Root>\n";
        }

        private static string Escape(string value)
        {
            return System.Security.SecurityElement.Escape(value);
        }

        private static bool RegionIsInGridDatabase(Guid regionId)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT COUNT(*) FROM regions WHERE uuid = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", regionId.ToString());
                    return Convert.ToInt64(command.ExecuteScalar()) > 0;
                }
            }
        }

        private static async Task<bool> WaitUntil(Func<bool> condition, TimeSpan timeout, ChildProcess watched)
        {
            DateTime deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                    return true;
                if (watched.HasExited)
                    return false;
                await Task.Delay(500);
            }

            return condition();
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);

            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);

            foreach (string directory in Directory.GetDirectories(source))
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}

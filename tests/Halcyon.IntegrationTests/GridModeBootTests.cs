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
using System.Diagnostics;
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

        private sealed class Grid
        {
            public GridEndpoints Endpoints;
            public ChildProcess UserServer;
            public ChildProcess GridServer;
            public ChildProcess MessagingServer;
        }

        /// <summary>
        /// Starts the user, grid and messaging servers. The grid server and the user server are asked
        /// for things by the others as they start, so they come up in this order, each ready (its
        /// /health/ready answering 200) before the next begins.
        /// </summary>
        private async Task<Grid> StartGridServers()
        {
            Grid grid = new Grid
            {
                Endpoints = new GridEndpoints
                {
                    UserServerPort = ChildProcess.FreeTcpPort(),
                    GridServerPort = ChildProcess.FreeTcpPort(),
                    MessagingServerPort = ChildProcess.FreeTcpPort(),
                },
            };

            grid.UserServer = StartGridServer("Halcyon.UserServer", "UserServer_Config.xml", UserServerConfig(grid.Endpoints));
            await grid.UserServer.WaitForReady(grid.Endpoints.UserServerPort, TimeSpan.FromSeconds(60));

            grid.GridServer = StartGridServer("Halcyon.GridServer", "GridServer_Config.xml", GridServerConfig(grid.Endpoints));
            await grid.GridServer.WaitForReady(grid.Endpoints.GridServerPort, TimeSpan.FromSeconds(60));

            grid.MessagingServer = StartGridServer("Halcyon.MessagingServer", "MessagingServer_Config.xml", MessagingServerConfig(grid.Endpoints));
            await grid.MessagingServer.WaitForReady(grid.Endpoints.MessagingServerPort, TimeSpan.FromSeconds(60));

            return grid;
        }

        private ChildProcess StartSimulator(Grid grid, int simulatorPort, Guid regionId)
        {
            string runDirectory = SimulatorRunDirectory.Create(simulatorPort, ChildProcess.FreeUdpPort(), null, grid.Endpoints, regionId);
            m_directories.Add(runDirectory);
            ChildProcess simulator = new ChildProcess("Halcyon", runDirectory, "-background=true");
            m_processes.Add(simulator);
            return simulator;
        }

        private static string Logs(ChildProcess simulator, Grid grid)
        {
            return simulator.OutputTail() + "\n" + grid.UserServer.OutputTail() + "\n" + grid.GridServer.OutputTail() + "\n" + grid.MessagingServer.OutputTail();
        }

        [Test]
        public async Task SimulatorRegistersWithTheGridServersAndServes()
        {
            Grid grid = await StartGridServers();
            ChildProcess userServer = grid.UserServer;
            ChildProcess gridServer = grid.GridServer;
            ChildProcess messagingServer = grid.MessagingServer;

            int simulatorPort = ChildProcess.FreeTcpPort();
            Guid regionId = Guid.NewGuid();
            ChildProcess simulator = StartSimulator(grid, simulatorPort, regionId);

            string health = "http://127.0.0.1:" + simulatorPort + "/health/";

            // The HTTP server is up before the region exists: live answers, start-up and readiness do not
            // until the region has been created and has registered with the grid server (and the grid
            // database says so). Sampling start-up first and the database second means a healthy answer
            // can only be followed by a registered region; it must never be the other way round.
            await simulator.WaitForHttp(health + "live", TimeSpan.FromSeconds(120));
            Assert.That(await ChildProcess.TryGetStatus(health + "live"), Is.EqualTo(200), "live is healthy as soon as HTTP answers");

            bool sawUnhealthyBeforeRegistration = false;
            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(120);
            while (true)
            {
                int? startup = await ChildProcess.TryGetStatus(health + "startup");
                int? ready = await ChildProcess.TryGetStatus(health + "ready");
                bool registeredNow = RegionIsInGridDatabase(regionId);

                Assert.That(await ChildProcess.TryGetStatus(health + "live"), Is.EqualTo(200), "live stays healthy while the region starts.\n" + Logs(simulator, grid));

                if (startup == 200)
                {
                    Assert.That(registeredNow, Is.True, "start-up was healthy before the region was in the grid database.\n" + Logs(simulator, grid));
                    break;
                }

                Assert.That(startup, Is.EqualTo(503), Logs(simulator, grid));
                Assert.That(ready, Is.EqualTo(503), "ready must not be healthy before start-up is.\n" + Logs(simulator, grid));
                sawUnhealthyBeforeRegistration |= !registeredNow;

                Assert.That(simulator.HasExited, Is.False, "The simulator exited.\n" + Logs(simulator, grid));
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "The simulator never became healthy.\n" + Logs(simulator, grid));
                await Task.Delay(100);
            }

            Assert.That(sawUnhealthyBeforeRegistration, Is.True, "Start-up was already healthy the first time it was looked at, so the test saw nothing.\n" + Logs(simulator, grid));

            await simulator.WaitForReady(simulatorPort, TimeSpan.FromSeconds(60));
            foreach (string probe in new[] { "live", "startup", "ready" })
                Assert.That(await ChildProcess.TryGetStatus(health + probe), Is.EqualTo(200), probe);

            string logs = Logs(simulator, grid);
            Assert.That(RegionIsInGridDatabase(regionId), Is.True, "The region never appeared in the grid server's regions table.\n" + logs);

            // A standalone simulator keeps its region in the same table, so also check that it went
            // through the grid server.
            Assert.That(simulator.Output(), Does.Contain("successfully registered with grid at http://127.0.0.1:" + grid.Endpoints.GridServerPort), logs);

            // The grid server calls this on regions, so it has to keep answering exactly as before.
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

        /// <summary>
        /// SIGTERM is what docker stop and Kubernetes send. Each process must run its orderly shutdown
        /// (the console's path), turn readiness unhealthy first, and exit 0.
        /// </summary>
        [Test]
        public async Task EveryProcessStopsInAnOrderlyWayOnSigterm()
        {
            if (OperatingSystem.IsWindows())
                Assert.Ignore("SIGTERM is not a Windows signal.");

            Grid grid = await StartGridServers();
            int simulatorPort = ChildProcess.FreeTcpPort();
            Guid regionId = Guid.NewGuid();
            ChildProcess simulator = StartSimulator(grid, simulatorPort, regionId);
            await simulator.WaitForReady(simulatorPort, TimeSpan.FromSeconds(180));

            // The simulator first, as a region goes before the services it talks to.
            string simulatorReady = "http://127.0.0.1:" + simulatorPort + "/health/ready";
            Stopwatch stopwatch = Stopwatch.StartNew();
            simulator.Signal(ChildProcess.SigTerm);

            bool sawNotReady = false;
            while (!simulator.HasExited && stopwatch.Elapsed < TimeSpan.FromSeconds(120))
            {
                sawNotReady |= await ChildProcess.TryGetStatus(simulatorReady) == 503;
                await Task.Delay(50);
            }

            Assert.That(simulator.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, "The simulator did not stop.\n" + simulator.OutputTail());
            TimeSpan simulatorTime = stopwatch.Elapsed;

            Assert.That(simulator.ExitCode, Is.EqualTo(0), simulator.OutputTail());
            Assert.That(simulator.Output(), Does.Contain("SIGTERM received"), simulator.OutputTail());
            Assert.That(simulator.Output(), Does.Contain("Shutdown processing on main thread complete"), simulator.OutputTail());
            Assert.That(sawNotReady, Is.True, "/health/ready never answered 503 while the simulator was shutting down.\n" + simulator.OutputTail());
            TestContext.Out.WriteLine("simulator (one empty region) took {0:0.0} s from SIGTERM to exit", simulatorTime.TotalSeconds);

            // Then the servers, the way a stack is taken down: messaging, grid, user.
            foreach (ChildProcess server in new[] { grid.MessagingServer, grid.GridServer, grid.UserServer })
            {
                stopwatch.Restart();
                server.Signal(ChildProcess.SigTerm);

                Assert.That(server.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, server.Name + " did not stop.\n" + server.OutputTail());
                TimeSpan time = stopwatch.Elapsed;

                Assert.That(server.ExitCode, Is.EqualTo(0), server.OutputTail());
                Assert.That(server.Output(), Does.Contain("SIGTERM received"), server.OutputTail());
                Assert.That(server.Output(), Does.Contain("Shutting down: readiness is now unhealthy"), server.OutputTail());
                Assert.That(server.Output(), Does.Contain("Shutdown processing on main thread complete"), server.OutputTail());
                Assert.That(server.Output().IndexOf("Shutting down: readiness is now unhealthy", StringComparison.Ordinal),
                    Is.LessThan(server.Output().IndexOf("Shutdown processing on main thread complete", StringComparison.Ordinal)),
                    "readiness must turn unhealthy before the shutdown runs");
                TestContext.Out.WriteLine("{0} took {1:0.00} s from SIGTERM to exit", server.Name, time.TotalSeconds);
            }
        }

        /// <summary>
        /// With no terminal there is nobody to answer a prompt: a missing setting is reported, with the
        /// file it was expected in, and the process exits 1 instead of waiting.
        /// </summary>
        [Test]
        public void AMissingSettingEndsAServerWithoutPrompting()
        {
            ChildProcess userServer = StartGridServer("Halcyon.UserServer", "UserServer_Config.xml", "<Root>\n  <Config />\n</Root>\n");

            Assert.That(userServer.WaitForExit(TimeSpan.FromSeconds(60)), Is.True, "The user server did not stop.\n" + userServer.OutputTail());
            Assert.That(userServer.ExitCode, Is.EqualTo(1), userServer.OutputTail());
            Assert.That(userServer.Output(), Does.Contain("is missing from").And.Contain("UserServer_Config.xml").And.Contain("no terminal"), userServer.OutputTail());
        }

        private ChildProcess StartGridServer(string project, string configFileName, string configuration)
        {
            string directory = Path.Combine(Path.GetTempPath(), "halcyon-grid-" + project + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            m_directories.Add(directory);

            File.WriteAllText(Path.Combine(directory, configFileName), configuration);

            // The user server also reads the database and inventory settings from Halcyon.toml.
            Halcyon.Configuration.ConfigSource halcyonConfig = new Halcyon.Configuration.ConfigSource();
            halcyonConfig.AddConfig("Startup").Set("core_connection_string", HalcyonDatabase.CoreConnectionString);
            halcyonConfig.AddConfig("Inventory");
            Halcyon.Configuration.TomlConfigSource.Write(halcyonConfig, Path.Combine(directory, "Halcyon.toml"));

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

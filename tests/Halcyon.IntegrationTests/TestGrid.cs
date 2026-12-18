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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Configuration;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The three grid servers (user, grid, messaging) as child processes against the MySQL container, and the
    /// simulators that register with them, with everything they were given in temporary directories that
    /// <see cref="Dispose"/> removes. Shared by the grid-mode boot tests and the headless viewer tests
    /// (tests/Halcyon.ViewerTests, which compiles this file in).
    ///
    /// The grid servers read UserServer_Config.xml, GridServer_Config.xml and MessagingServer_Config.xml from
    /// the working directory and ask on the console for anything missing, so each is given a complete file
    /// (ConfigurationMember in Halcyon.Framework).
    /// </summary>
    public sealed class TestGrid : IDisposable
    {
        private readonly List<ChildProcess> m_processes = new List<ChildProcess>();
        private readonly List<string> m_directories = new List<string>();
        private readonly Dictionary<ChildProcess, string> m_simulatorDirectories = new Dictionary<ChildProcess, string>();

        public GridEndpoints Endpoints { get; private set; }
        public ChildProcess UserServer { get; private set; }
        public ChildProcess GridServer { get; private set; }
        public ChildProcess MessagingServer { get; private set; }

        /// <summary>The token the grid's Aperture is given as its AdminToken, which a simulator it starts is given as <c>aperture_server_caps_token</c>.</summary>
        public const string ApertureToken = "integration-tests-token";

        /// <summary>The grid's Aperture, once <see cref="StartAperture"/> has started it; null before.</summary>
        public ChildProcess Aperture { get; private set; }

        /// <summary>The port the grid's Aperture listens on (the loopback address), or 0 before <see cref="StartAperture"/>.</summary>
        public int AperturePort { get; private set; }

        /// <summary>A grid with nothing started and free ports chosen, for a test that starts a server itself (one that is meant to refuse to start).</summary>
        public static TestGrid Unstarted()
        {
            int[] ports = ChildProcess.FreeTcpPorts(3);
            return new TestGrid { Endpoints = new GridEndpoints { UserServerPort = ports[0], GridServerPort = ports[1], MessagingServerPort = ports[2] } };
        }

        /// <summary>The login URI a viewer is given: the user server.</summary>
        public string LoginUri { get { return "http://127.0.0.1:" + Endpoints.UserServerPort + "/"; } }

        /// <summary>
        /// Starts the user, grid and messaging servers. The grid server and the user server are asked
        /// for things by the others as they start, so they come up in this order, each ready (its
        /// /health/ready answering 200) before the next begins.
        /// </summary>
        /// <param name="userServerConsole">Run the user server with its console reading standard input (no
        /// -background, TERM=dumb) so that <see cref="CreateUser"/> can type commands into it. Everything else about it is the same.</param>
        /// <param name="userServerEnvironment">Environment variables to add for the user server (<c>HALCYON__SECTION__KEY</c>), for example to switch its admin
        /// API on (a grid server reads that from the environment only), to give it the shared store (<c>HALCYON__SHAREDSTORE__CONNECTION</c>) or <c>HALCYON__USERSERVER__...</c> settings, or null.</param>
        /// <param name="gridServerEnvironment">The same for the grid server, or null.</param>
        /// <param name="messagingServerEnvironment">The same for the messaging server, or null.</param>
        public static async Task<TestGrid> Start(bool userServerConsole = false, IDictionary<string, string> userServerEnvironment = null,
            IDictionary<string, string> gridServerEnvironment = null, IDictionary<string, string> messagingServerEnvironment = null)
        {
            int[] ports = ChildProcess.FreeTcpPorts(3);
            TestGrid grid = new TestGrid
            {
                Endpoints = new GridEndpoints
                {
                    UserServerPort = ports[0],
                    GridServerPort = ports[1],
                    MessagingServerPort = ports[2],
                },
            };

            try
            {
                grid.UserServer = grid.StartGridServer("Halcyon.UserServer", "UserServer_Config.xml", UserServerConfig(grid.Endpoints), userServerConsole, null, userServerEnvironment);
                await grid.UserServer.WaitForReady(grid.Endpoints.UserServerPort, TimeSpan.FromSeconds(60));

                grid.GridServer = grid.StartGridServer("Halcyon.GridServer", "GridServer_Config.xml", GridServerConfig(grid.Endpoints), false, null, gridServerEnvironment);
                await grid.GridServer.WaitForReady(grid.Endpoints.GridServerPort, TimeSpan.FromSeconds(60));

                grid.MessagingServer = grid.StartGridServer("Halcyon.MessagingServer", "MessagingServer_Config.xml", MessagingServerConfig(grid.Endpoints), false, null, messagingServerEnvironment);
                await grid.MessagingServer.WaitForReady(grid.Endpoints.MessagingServerPort, TimeSpan.FromSeconds(60));
            }
            catch
            {
                grid.Dispose();
                throw;
            }

            return grid;
        }

        /// <summary>
        /// Starts the user server alone (nothing in the test needs the grid or messaging server) with environment variables added, so the admin API
        /// (which a grid server reads from the environment only) can be switched on. The grid and messaging servers are not started.
        /// </summary>
        /// <param name="prepareDirectory">Called with the user server's working directory before it starts, to put a file there (<c>trustednetworks.txt</c>, <c>bans.txt</c>), or null.</param>
        /// <param name="console">Run it with its console reading standard input, so that <see cref="CreateUser"/> works.</param>
        public static async Task<TestGrid> StartUserServerOnly(IDictionary<string, string> environment, Action<string> prepareDirectory = null, bool console = false)
        {
            TestGrid grid = new TestGrid
            {
                Endpoints = new GridEndpoints { UserServerPort = ChildProcess.FreeTcpPort(), GridServerPort = ChildProcess.FreeTcpPort(), MessagingServerPort = ChildProcess.FreeTcpPort() },
            };
            try
            {
                grid.UserServer = grid.StartGridServer("Halcyon.UserServer", "UserServer_Config.xml", UserServerConfig(grid.Endpoints), console, null, environment, prepareDirectory);
                await grid.UserServer.WaitForReady(grid.Endpoints.UserServerPort, TimeSpan.FromSeconds(60));
            }
            catch
            {
                grid.Dispose();
                throw;
            }

            return grid;
        }

        /// <summary>
        /// Starts an Aperture instance on a free port, from the sample that ships (bin/aperture.sample.toml) as the operator would edit it, against the WHIP container,
        /// and returns once it answers. Aperture is mandatory (ADR 0027, docs/security.md): a region refuses a session (a login reply of "This grid's asset service is
        /// unavailable") when no Aperture instance acknowledged its capabilities, so a test that logs a viewer in to a simulator of this grid calls this first. Every simulator
        /// <see cref="StartSimulator"/> starts afterwards is given this instance's port and <see cref="ApertureToken"/> (a test's own <c>configure</c> runs after and may change them).
        /// It is stopped with the grid.
        /// </summary>
        public async Task<ChildProcess> StartAperture()
        {
            int port = ChildProcess.FreeTcpPort();
            string directory = NewDirectory("aperture-grid-");
            string text = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "aperture.sample.toml"));
            text = ReplaceLine(text, "AdminToken = \"\"", "AdminToken = \"" + ApertureToken + "\"");
            text = ReplaceLine(text, "#Port = 8000", "Port = " + port);
            text = ReplaceLine(text, "#Servers = \"\"", "Servers = \"AssetWHIP1\"");
            text = ReplaceLine(text, "#Type = \"WHIP\"", "Type = \"WHIP\"");
            text = ReplaceLine(text, "#Host = \"\"", "Host = \"" + WhipServer.Host + "\"");
            text = ReplaceLine(text, "#Port = 32700", "Port = " + WhipServer.MappedPort);
            text = ReplaceLine(text, "#Password = \"changeme\"", "Password = \"" + WhipServer.Password + "\"");
            string configPath = Path.Combine(directory, "aperture.toml");
            File.WriteAllText(configPath, text);

            ChildProcess aperture = Own(new ChildProcess("Halcyon.Aperture", "aperture", directory, new[] { "-config=" + configPath }));
            await aperture.WaitForHttp("http://127.0.0.1:" + port + "/CAPS/HTT/TEST", TimeSpan.FromSeconds(60));
            Aperture = aperture;
            AperturePort = port;
            return aperture;
        }

        private static string ReplaceLine(string text, string from, string to)
        {
            if (!text.Contains(from, StringComparison.Ordinal))
                throw new InvalidOperationException("bin/aperture.sample.toml no longer has the line this fixture edits: " + from);
            return text.Replace(from, to, StringComparison.Ordinal);
        }

        /// <summary>Starts a simulator in grid mode in a run directory of its own. When <see cref="StartAperture"/> has run, the simulator is given that Aperture's port and token.</summary>
        /// <param name="assetServerUrl">A whip:// URL, or null for assets on local disk.</param>
        /// <param name="configure">Changes to the simulator's configuration before it is written, or null.</param>
        /// <param name="environment">When not null, the simulator's database connection strings are left out of its file and put in this
        /// dictionary as HALCYON__SECTION__KEY variables (the way a container is run); the process is given what it holds when this returns,
        /// so a caller that needs more variables adds them before the call (the entries it makes are kept).</param>
        /// <param name="regionPort">The region's UDP port, or 0 for a free one.</param>
        public ChildProcess StartSimulator(int simulatorPort, Guid regionId, string assetServerUrl = null, Action<ConfigSource> configure = null,
            int regionX = 1000, int regionY = 1000, string regionName = "Integration Test Region", IDictionary<string, string> environment = null, int regionPort = 0,
            params string[] arguments)
        {
            string runDirectory = CreateSimulatorRunDirectory(simulatorPort, regionId, assetServerUrl, configure, regionX, regionY, regionName, environment, regionPort);
            ChildProcess simulator = new ChildProcess("Halcyon", "Halcyon", runDirectory, new[] { "-background=true" }.Concat(arguments).ToArray(), environment);
            m_processes.Add(simulator);
            m_simulatorDirectories[simulator] = runDirectory;
            return simulator;
        }

        /// <summary>
        /// Starts the simulator of an earlier release (brief 123 item A9: the crossing harness's neighbours of earlier minors) as a child process in a run directory of its own, against this grid's servers with this checkout's test configuration:
        /// the release's own <c>Halcyon</c> program, from its extracted archive, and the release's own <c>inventory</c> and <c>data</c> folders in the run directory. If the release refuses the configuration, that is the result: nothing is worked round.
        /// </summary>
        /// <param name="releaseDirectory">The folder the release's archive was extracted to (it holds <c>Halcyon</c>, <c>inventory</c> and <c>data</c>).</param>
        /// <param name="label">What the process is called in a failure message (the release's tag).</param>
        public ChildProcess StartReleaseSimulator(string releaseDirectory, string label, int simulatorPort, Guid regionId, string assetServerUrl = null, Action<ConfigSource> configure = null,
            int regionX = 1000, int regionY = 1000, string regionName = "Integration Test Region")
        {
            string runDirectory = CreateSimulatorRunDirectory(simulatorPort, regionId, assetServerUrl, configure, regionX, regionY, regionName, null, 0);
            foreach (string folder in new[] { "inventory", "data" })
            {
                string own = Path.Combine(releaseDirectory, folder);
                if (!Directory.Exists(own))
                    continue;
                Directory.Delete(Path.Combine(runDirectory, folder), true);
                CopyDirectory(own, Path.Combine(runDirectory, folder));
            }

            ChildProcess simulator = ChildProcess.FromExecutable("Halcyon " + label, Path.Combine(releaseDirectory, "Halcyon"), runDirectory, new[] { "-background=true" });
            m_processes.Add(simulator);
            m_simulatorDirectories[simulator] = runDirectory;
            return simulator;
        }

        private string CreateSimulatorRunDirectory(int simulatorPort, Guid regionId, string assetServerUrl, Action<ConfigSource> configure, int regionX, int regionY, string regionName, IDictionary<string, string> environment, int regionPort)
        {
            Action<ConfigSource> withAperture = configure;
            if (Aperture != null)
            {
                withAperture = config =>
                {
                    config.Configs["Startup"].Set("aperture_server_port", AperturePort);
                    config.Configs["Startup"].Set("aperture_server_caps_token", ApertureToken);
                    configure?.Invoke(config);
                };
            }

            string runDirectory = SimulatorRunDirectory.Create(simulatorPort, regionPort == 0 ? ChildProcess.FreeUdpPort() : regionPort, assetServerUrl, Endpoints, regionId,
                environment, withAperture, regionX, regionY, regionName);
            m_directories.Add(runDirectory);
            return runDirectory;
        }

        private static int s_nextRegionX = 3000;

        /// <summary>
        /// A region X no other simulator of this test run has used. The grid server refuses a second region at a location ("Another region already
        /// exists at that location"), and a region it has heard of stays in the regions table after its process stops, so a test that starts a
        /// simulator on a grid of its own, or one after another on the same grid, takes a location of its own. (Y stays 1000.)
        /// </summary>
        public static int UniqueRegionX()
        {
            return System.Threading.Interlocked.Increment(ref s_nextRegionX);
        }

        /// <summary>
        /// The first of <paramref name="count"/> consecutive region X values no other simulator of this test run has used or will use: a test that puts regions next to each other
        /// takes a block, with a margin of unused locations on each side so that no other test's region is a neighbour of its own (a viewer is told about every neighbour).
        /// </summary>
        public static int UniqueRegionXBlock(int count)
        {
            return System.Threading.Interlocked.Add(ref s_nextRegionX, count) - count + 1;
        }

        /// <summary>The run directory of a simulator this grid started (its Halcyon.toml and its Regions folder).</summary>
        public string RunDirectoryOf(ChildProcess simulator)
        {
            return m_simulatorDirectories[simulator];
        }

        /// <summary>Adds a process (Aperture, say) to what this grid stops and cleans up.</summary>
        public ChildProcess Own(ChildProcess process)
        {
            m_processes.Add(process);
            return process;
        }

        /// <summary>Makes a directory that is removed when the grid is.</summary>
        public string NewDirectory(string prefix)
        {
            string directory = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            m_directories.Add(directory);
            return directory;
        }

        /// <summary>The ends of the logs of the simulator and the three servers, for a failure message.</summary>
        public string Logs(ChildProcess simulator)
        {
            return simulator.OutputTail() + "\n" + UserServer.OutputTail() + "\n" + GridServer.OutputTail() + "\n" + MessagingServer.OutputTail();
        }

        /// <summary>
        /// Types `create user` on the user server's console (the way an operator does), which makes the account
        /// and its inventory skeleton, and waits until the account is in the database. The grid has to have been
        /// started with <c>userServerConsole: true</c>.
        /// </summary>
        public async Task<Guid> CreateUser(string first, string last, string password, int regionX = 1000, int regionY = 1000)
        {
            UserServer.WriteLine("create user " + first + " " + last + " " + password + " " + regionX + " " + regionY + " " + first.ToLowerInvariant() + "@example.com");

            DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                Guid? id = FindUser(first, last);
                if (id.HasValue && InventoryFolderCount(id.Value) >= Halcyon.Data.InventorySkeleton.Create(LibreMetaverse.UUID.Zero).Count)
                    return id.Value;

                await Task.Delay(200);
            }

            throw new TimeoutException("The user " + first + " " + last + " was not created.\n" + UserServer.OutputTail());
        }

        private static Guid? FindUser(string first, string last)
        {
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand("SELECT UUID FROM users WHERE username = @first AND lastname = @last", connection))
                {
                    command.Parameters.AddWithValue("@first", first);
                    command.Parameters.AddWithValue("@last", last);
                    object id = command.ExecuteScalar();
                    return id == null ? (Guid?)null : Guid.Parse(Convert.ToString(id));
                }
            }
        }

        private static long InventoryFolderCount(Guid owner)
        {
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand("SELECT COUNT(*) FROM inventoryfolders WHERE agentID = @owner", connection))
                {
                    command.Parameters.AddWithValue("@owner", owner.ToString());
                    return Convert.ToInt64(command.ExecuteScalar());
                }
            }
        }

        /// <summary>
        /// Starts a second copy of the user server on a port of its own, over the same database and with the same grid
        /// and messaging servers, and returns once it answers /health/ready. Its URL is <c>http://127.0.0.1:port/</c>.
        /// </summary>
        /// <param name="configure">Changes to the copy's Halcyon.toml before it is written, or null.</param>
        /// <param name="environment">Environment variables to add for the copy, or null.</param>
        /// <param name="defaultLoginLevel">The copy's <c>default_loginLevel</c>: the login level used while <c>gridsettings</c> has no row.</param>
        public async Task<(ChildProcess Process, int Port)> StartSecondUserServer(Action<ConfigSource> configure = null, IDictionary<string, string> environment = null, int defaultLoginLevel = 0)
        {
            GridEndpoints own = new GridEndpoints
            {
                UserServerPort = ChildProcess.FreeTcpPort(),
                GridServerPort = Endpoints.GridServerPort,
                MessagingServerPort = Endpoints.MessagingServerPort,
            };

            ChildProcess copy = StartGridServer("Halcyon.UserServer", "UserServer_Config.xml", UserServerConfig(own, defaultLoginLevel), false, configure, environment);
            await copy.WaitForReady(own.UserServerPort, TimeSpan.FromSeconds(60));
            return (copy, own.UserServerPort);
        }

        /// <summary>
        /// Starts another grid server on a port of its own, over the same database and user server as the first (the grid server is stateless behind a balancer: two copies are two processes of one
        /// service). The simulators of a test still use the first.
        /// </summary>
        public async Task<(ChildProcess Process, int Port)> StartSecondGridServer(IDictionary<string, string> environment = null)
        {
            GridEndpoints own = new GridEndpoints
            {
                UserServerPort = Endpoints.UserServerPort,
                GridServerPort = ChildProcess.FreeTcpPort(),
                MessagingServerPort = Endpoints.MessagingServerPort,
            };

            ChildProcess copy = StartGridServer("Halcyon.GridServer", "GridServer_Config.xml", GridServerConfig(own), false, null, environment);
            await copy.WaitForReady(own.GridServerPort, TimeSpan.FromSeconds(60));
            return (copy, own.GridServerPort);
        }

        /// <summary>
        /// Starts another messaging server on a port of its own, over the same database and grid server, that registers with the user server at
        /// <paramref name="userServerPort"/> (the first one registered with copy A of the grid's user servers), and returns once it answers /health/ready.
        /// It registers only after the user server has answered, and again every 60 seconds.
        /// </summary>
        public async Task<(ChildProcess Process, int Port)> StartMessagingServer(int userServerPort)
        {
            GridEndpoints own = new GridEndpoints
            {
                UserServerPort = userServerPort,
                GridServerPort = Endpoints.GridServerPort,
                MessagingServerPort = ChildProcess.FreeTcpPort(),
            };

            ChildProcess process = StartGridServer("Halcyon.MessagingServer", "MessagingServer_Config.xml", MessagingServerConfig(own));
            await process.WaitForReady(own.MessagingServerPort, TimeSpan.FromSeconds(60));
            return (process, own.MessagingServerPort);
        }

        /// <summary>Starts one grid server (or the user server) in a directory of its own with the configuration it reads.</summary>
        /// <param name="configureToml">Changes to the Halcyon.toml the process reads, or null.</param>
        /// <param name="environment">Environment variables to add for the process (<c>HALCYON__SECTION__KEY</c>), or null.</param>
        /// <param name="prepareDirectory">Called with the process's working directory before it starts (to write <c>trustednetworks.txt</c> or <c>bans.txt</c>), or null.</param>
        public ChildProcess StartGridServer(string project, string configFileName, string configuration, bool console = false, Action<ConfigSource> configureToml = null,
            IDictionary<string, string> environment = null, Action<string> prepareDirectory = null)
        {
            string directory = NewDirectory("halcyon-grid-" + project + "-");
            prepareDirectory?.Invoke(directory);

            File.WriteAllText(Path.Combine(directory, configFileName), configuration);

            // The user server also reads the database and inventory settings from Halcyon.toml.
            ConfigSource halcyonConfig = new ConfigSource();
            halcyonConfig.AddConfig("Startup").Set("core_connection_string", HalcyonDatabase.CoreConnectionString);
            halcyonConfig.AddConfig("Inventory");
            configureToml?.Invoke(halcyonConfig);
            TomlConfigSource.Write(halcyonConfig, Path.Combine(directory, "Halcyon.toml"));

            // The user server reads the library description from the working directory.
            CopyDirectory(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventory"), Path.Combine(directory, "inventory"));

            ChildProcess process;
            if (console)
            {
                // No -background and a dumb terminal: the console reads the lines this test writes to standard input.
                Dictionary<string, string> variables = new Dictionary<string, string>(environment ?? new Dictionary<string, string>()) { { "TERM", "dumb" } };
                process = new ChildProcess(project, project, directory, new string[0], variables);
            }
            else
            {
                process = new ChildProcess(project, project, directory, new[] { "-background=true" }, environment);
            }

            m_processes.Add(process);
            return process;
        }

        public void Dispose()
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

        public static string UserServerConfig(GridEndpoints grid, int defaultLoginLevel = 0)
        {
            return "<Root>\n  <Config\n" +
                "    default_startup_message=\"Integration test grid\"\n" +
                "    default_grid_server=\"http://127.0.0.1:" + grid.GridServerPort + "/\"\n" +
                "    grid_send_key=\"" + GridEndpoints.Key + "\"\n" +
                "    grid_recv_key=\"" + GridEndpoints.Key + "\"\n" +
                "    default_authentication_server=\"http://127.0.0.1:" + grid.UserServerPort + "/\"\n" +
                "    library_name=\"Library\"\n" +
                "    library_location=\"./inventory/Libraries.xml\"\n" +
                "    database_connect=\"" + Escape(HalcyonDatabase.CoreConnectionString) + "\"\n" +
                "    http_port=\"" + grid.UserServerPort + "\"\n" +
                "    http_ssl=\"False\"\n" +
                "    default_X=\"1000\"\n" +
                "    default_Y=\"1000\"\n" +
                "    map_server_uri=\"\"\n" +
                "    profile_server_uri=\"\"\n" +
                "    enable_hg_login=\"False\"\n" +
                "    default_loginLevel=\"" + defaultLoginLevel + "\"\n" +
                "    currency_symbol=\"hal$\"\n" +
                "  />\n</Root>\n";
        }

        public static string GridServerConfig(GridEndpoints grid)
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
                "    database_connect=\"" + Escape(HalcyonDatabase.CoreConnectionString) + "\"\n" +
                "    http_port=\"" + grid.GridServerPort + "\"\n" +
                "    allow_forceful_banlines=\"TRUE\"\n" +
                "    allow_region_registration=\"True\"\n" +
                "  />\n</Root>\n";
        }

        public static string MessagingServerConfig(GridEndpoints grid)
        {
            return "<Root>\n  <Config\n" +
                "    default_user_server=\"http://127.0.0.1:" + grid.UserServerPort + "/\"\n" +
                "    user_send_key=\"" + GridEndpoints.Key + "\"\n" +
                "    user_recv_key=\"" + GridEndpoints.Key + "\"\n" +
                "    default_grid_server=\"http://127.0.0.1:" + grid.GridServerPort + "/\"\n" +
                "    grid_send_key=\"" + GridEndpoints.Key + "\"\n" +
                "    grid_recv_key=\"" + GridEndpoints.Key + "\"\n" +
                "    database_connect=\"" + Escape(HalcyonDatabase.CoreConnectionString) + "\"\n" +
                "    http_port=\"" + grid.MessagingServerPort + "\"\n" +
                "    http_ssl=\"False\"\n" +
                "    published_ip=\"127.0.0.1\"\n" +
                "  />\n</Root>\n";
        }

        public static string Escape(string value)
        {
            return System.Security.SecurityElement.Escape(value);
        }

        public static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);

            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);

            foreach (string directory in Directory.GetDirectories(source))
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }
}

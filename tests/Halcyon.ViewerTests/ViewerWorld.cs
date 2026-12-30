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
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.Configuration;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Framework;
using SkiaSharp;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// One grid for the whole run of the viewer tests: MySQL and WHIP (the set-up fixtures in the namespace above),
    /// the user, grid and messaging servers, Aperture, the inventory service, and a simulator with one region at 1000,1000, everything
    /// started the way an operator would. Starting it takes about a minute, so the tests share it and make an
    /// account each (<see cref="CreateAccount"/>) instead of a world each.
    ///
    /// The inventory service serves the inventory capabilities the region hands out (ADR inventory/0002), against the same
    /// MySQL database.
    ///
    /// The simulator and Aperture share the WHIP server, so an asset put there with <see cref="Assets"/> is what a
    /// viewer fetches through GetTexture and GetMesh.
    /// </summary>
    [SetUpFixture]
    public class ViewerWorld
    {
        public const string InventoryToken = "viewer-tests-inventory-token";
        public const string OfflineToken = "viewer-tests-offline-token-0123456789";

        /// <summary>The world the tests run in. Set once the whole run starts; null outside a run.</summary>
        public static ViewerWorld Current { get; private set; }

        private TestGrid m_grid;
        private ChildProcess m_aperture;
        private ChildProcess m_inventory;
        private ChildProcess m_inventorySecond;
        private IContainer m_valkey;
        private RoundRobinProxy m_inventoryProxy;
        private ChildProcess[] m_offline = new ChildProcess[2];
        private RoundRobinProxy m_offlineProxy;
        private int m_nextAccount;

        public ChildProcess Simulator { get; private set; }
        public ChildProcess Aperture { get { return m_aperture; } }
        public ChildProcess InventoryServer { get { return m_inventory; } }

        /// <summary>The second copy of the inventory service. Viewers reach both through <see cref="InventoryProxy"/>.</summary>
        public ChildProcess InventoryServerSecond { get { return m_inventorySecond; } }

        /// <summary>The round-robin proxy in front of the two copies; its address is <see cref="InventoryPublicUrl"/>.</summary>
        public RoundRobinProxy InventoryProxy { get { return m_inventoryProxy; } }

        /// <summary>The user server, with its console open: tests type operator commands into it.</summary>
        public ChildProcess UserServer { get { return m_grid.UserServer; } }

        /// <summary>The address the region gives viewers for the inventory service: the proxy in front of both copies.</summary>
        public string InventoryPublicUrl { get; private set; }

        /// <summary>The first copy's internal port: control routes and health. The only address the regions are given (<c>control_url</c>).</summary>
        public string InventoryControlUrl { get; private set; }

        /// <summary>The address the regions are given for the offline message service: a round-robin proxy in front of two copies over the one MySQL (ADR 0032), with a lease of 2 seconds so a test can wait it out.</summary>
        public string OfflineServiceUrl { get; private set; }

        /// <summary>The balancer in front of the offline message service's two copies: its <see cref="RoundRobinProxy.Requests"/> are what the regions sent.</summary>
        public RoundRobinProxy OfflineProxy { get { return m_offlineProxy; } }

        /// <summary>The two copies of the offline message service.</summary>
        public ChildProcess[] OfflineServices { get { return m_offline; } }
        public int SimulatorPort { get; private set; }

        /// <summary>Aperture's port (it listens on the loopback address).</summary>
        public int AperturePort { get { return m_grid.AperturePort; } }
        public Guid RegionId { get; private set; }

        /// <summary>The grid server's address, for a process that calls it as a region does (the instant-message bridge).</summary>
        public string GridServerUrl { get { return "http://127.0.0.1:" + m_grid.Endpoints.GridServerPort + "/"; } }

        /// <summary>The login URI to give a viewer: the user server's.</summary>
        public string LoginUri { get { return m_grid.LoginUri; } }

        /// <summary>The asset store the simulator and Aperture share (WHIP), for putting an asset where a viewer will find it.</summary>
        public AssetStore Assets { get; private set; }

        [OneTimeSetUp]
        public async Task StartWorld()
        {
            Current = this;

            IConfigSource assetSource = new ConfigSource();
            assetSource.AddConfig("Network").Set("asset_server_url", WhipServer.Url);
            Assets = AssetStore.FromConfig(assetSource);

            m_grid = await TestGrid.Start(userServerConsole: true);

            // Aperture, from the sample that ships, as the operator would edit it (TestGrid.StartAperture, shared with the grid tests of the integration project);
            // every simulator this grid starts is given its port and token.
            m_aperture = await m_grid.StartAperture();

            // The inventory service, from its sample (bin/inventoryserver.sample.toml), run where the library files are. Two copies
            // of it, behind a round-robin proxy that sends each request to the next copy: every inventory test of every
            // viewer in this suite runs against a service that is scaled out (ADR 0032, docs/inventory/scaling.md). The
            // region gives viewers the proxy's address and sends every capability to the first copy only: the registrations are in the
            // grid's shared store (ADR 0034), one Valkey that both copies use, so a request that lands on the second copy is a test of the store.
            m_valkey = new ContainerBuilder("valkey/valkey:9.2")
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using (CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                await m_valkey.StartAsync(timeout.Token);
            string storeConnection = m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379);
            ChildProcess[] inventoryCopies = new ChildProcess[2];
            string[] inventoryViewerUrls = new string[2];
            string[] inventoryControlUrls = new string[2];
            for (int copy = 0; copy < 2; copy++)
            {
                int[] inventoryPorts = ChildProcess.FreeTcpPorts(2);
                int inventoryViewerPort = inventoryPorts[0];
                int inventoryInternalPort = inventoryPorts[1];
                string inventoryDirectory = m_grid.NewDirectory("inventory-viewer-");
                TestGrid.CopyDirectory(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventory"), Path.Combine(inventoryDirectory, "inventory"));
                string inventoryText = File.ReadAllText(Path.Combine(HalcyonDatabase.RepositoryRoot, "bin", "inventoryserver.sample.toml"));
                inventoryText = Replace(inventoryText, "#listen_address = \"*\"", "listen_address = \"127.0.0.1\"", "inventoryserver.sample.toml");
                inventoryText = Replace(inventoryText, "#viewer_port = 8004", "viewer_port = " + inventoryViewerPort, "inventoryserver.sample.toml");
                inventoryText = Replace(inventoryText, "#internal_port = 8005", "internal_port = " + inventoryInternalPort, "inventoryserver.sample.toml");
                inventoryText = Replace(inventoryText, "token = \"\"", "token = \"" + InventoryToken + "\"", "inventoryserver.sample.toml");
                inventoryText = Replace(inventoryText, "inventory_connection_string = \"\"",
                    "inventory_connection_string = \"" + HalcyonDatabase.CoreConnectionString + "\"", "inventoryserver.sample.toml");
                string inventoryConfig = Path.Combine(inventoryDirectory, "inventoryserver.toml");
                inventoryText = Replace(inventoryText, "#[SharedStore]", "[SharedStore]", "inventoryserver.sample.toml");
                inventoryText = Replace(inventoryText, "#connection = \"valkey:6379\"", "connection = \"" + storeConnection + "\"", "inventoryserver.sample.toml");
                File.WriteAllText(inventoryConfig, inventoryText);

                inventoryCopies[copy] = m_grid.Own(new ChildProcess("Halcyon.InventoryServer", inventoryDirectory, "-config=" + inventoryConfig));
                await inventoryCopies[copy].WaitForReady(inventoryInternalPort, TimeSpan.FromSeconds(60));
                inventoryViewerUrls[copy] = "http://127.0.0.1:" + inventoryViewerPort;
                inventoryControlUrls[copy] = "http://127.0.0.1:" + inventoryInternalPort;
            }

            m_inventory = inventoryCopies[0];
            m_inventorySecond = inventoryCopies[1];
            m_inventoryProxy = new RoundRobinProxy(ChildProcess.FreeTcpPort(), inventoryViewerUrls);
            InventoryPublicUrl = m_inventoryProxy.Url;
            InventoryControlUrl = inventoryControlUrls[0];

            // The offline message service, two copies behind a round-robin proxy as the inventory service is: every offline test of every viewer runs against a service
            // that is scaled out. Settings from the environment, as a container gets them (the token and the connection string are never in the file). A claim's lease
            // is 2 seconds so that a test of a failed acknowledgement does not wait two minutes.
            string[] offlineUrls = new string[2];
            for (int copy = 0; copy < 2; copy++)
            {
                int offlinePort = ChildProcess.FreeTcpPort();
                string offlineDirectory = m_grid.NewDirectory("offline-viewer-");
                string offlineConfig = Path.Combine(offlineDirectory, "offlinemessages.toml");
                File.WriteAllText(offlineConfig, "[OfflineMessages]\nlisten_address = \"127.0.0.1\"\nport = " + offlinePort + "\n");
                m_offline[copy] = m_grid.Own(new ChildProcess("Halcyon.OfflineMessages", "Halcyon.OfflineMessages", offlineDirectory, new[] { "-config=" + offlineConfig },
                    new Dictionary<string, string>
                    {
                        { "HALCYON__OFFLINEMESSAGES__TOKEN", OfflineToken },
                        { "HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING", HalcyonDatabase.CoreConnectionString },
                        { "HALCYON__OFFLINEMESSAGES__CLAIM_LEASE_SECONDS", "2" },
                        { "HALCYON__OFFLINEMESSAGES__BEHIND_TLS_PROXY", "true" },
                    }));
                await m_offline[copy].WaitForReady(offlinePort, TimeSpan.FromSeconds(60));
                offlineUrls[copy] = "http://127.0.0.1:" + offlinePort;
            }
            m_offlineProxy = new RoundRobinProxy(ChildProcess.FreeTcpPort(), offlineUrls);
            OfflineServiceUrl = m_offlineProxy.Url;

            SimulatorPort = ChildProcess.FreeTcpPort();
            RegionId = Guid.NewGuid();
            Simulator = m_grid.StartSimulator(SimulatorPort, RegionId, WhipServer.Url, ConfigureSimulator);
            await Simulator.WaitForReady(SimulatorPort, TimeSpan.FromSeconds(180));
        }

        /// <summary>What every simulator of this world is given beyond the sample (and beyond the grid's Aperture, which TestGrid gives): the inventory service and the rest.</summary>
        private void ConfigureSimulator(ConfigSource config)
        {
            IConfig inventory = config.Configs["InventoryService"] ?? config.AddConfig("InventoryService");
            inventory.Set("public_url", InventoryPublicUrl);
            inventory.Set("control_url", InventoryControlUrl);
            inventory.Set("token", InventoryToken);

            // The offline message service of this world; the sample's own address is the one the packaged grid uses, which is not where this world's copies listen.
            IConfig messaging = config.Configs["Messaging"] ?? config.AddConfig("Messaging");
            messaging.Set("OfflineMessageService", OfflineServiceUrl);
            messaging.Set("OfflineMessageToken", OfflineToken);

            // What the grid calls itself: the region says so in its simulator features. The sample's own lines are comments.
            IConfig gridInfo = config.Configs["GridInfo"] ?? config.AddConfig("GridInfo");
            gridInfo.Set("gridname", GridName);
            gridInfo.Set("gridnick", GridNick);

            // Where the grid pages would be reached: the region offers <public_url>/destinations as the destination guide. No process listens here;
            // what the harness checks is what the capability says, not what a viewer does with it.
            IConfig pages = config.Configs["GridPages"] ?? config.AddConfig("GridPages");
            pages.Set("public_url", GridPagesPublicUrl);
        }

        /// <summary>The grid's long and short name in this world (<c>[GridInfo]</c> of its region).</summary>
        public const string GridName = "Viewer Test Grid";
        public const string GridNick = "viewertest";

        /// <summary>The <c>[GridPages] public_url</c> every simulator of this world is given.</summary>
        public const string GridPagesPublicUrl = "http://pages.viewer-tests.invalid:8009";

        /// <summary>
        /// Starts a second (or third) simulator in this world, with a region of its own, for a test that needs a setting the
        /// shared one does not have. It costs the minute a simulator takes to start, so a fixture that needs one starts it
        /// once. It is stopped with the world. Log in to it with <c>start: "uri:" + name + "&amp;128&amp;128&amp;30"</c>.
        /// </summary>
        /// <param name="name">The region's name, unique in the grid</param>
        /// <param name="regionX">Its location; the shared simulator's region is at 1000,1000</param>
        /// <param name="configure">Changes to the simulator's configuration, after the world's own</param>
        /// <param name="httpPort">The region's HTTP port, or 0 for a free one (a test that puts a proxy in front needs it beforehand).</param>
        /// <param name="regionY">Its location north; the shared simulator's region is at 1000,1000.</param>
        /// <param name="previousRelease">The extracted archive of an earlier release to run instead of this build (<see cref="PreviousRelease"/>), or null for this build's own simulator. The world's own settings and the test's <paramref name="configure"/> are what it is given, as they are for the build.</param>
        public async Task<ChildProcess> StartRegion(string name, int regionX, Action<ConfigSource> configure, int httpPort = 0, int regionY = 1000, PreviousRelease previousRelease = null)
        {
            int port = httpPort != 0 ? httpPort : ChildProcess.FreeTcpPort();
            Action<ConfigSource> settings = config =>
            {
                ConfigureSimulator(config);
                configure?.Invoke(config);
            };
            ChildProcess simulator = previousRelease == null
                ? m_grid.StartSimulator(port, Guid.NewGuid(), WhipServer.Url, settings, regionX, regionY, name)
                : m_grid.StartReleaseSimulator(previousRelease.Directory, previousRelease.Tag, port, Guid.NewGuid(), WhipServer.Url, settings, regionX, regionY, name);
            await simulator.WaitForReady(port, TimeSpan.FromSeconds(180));
            return simulator;
        }

        /// <summary>The ends of the logs of the world's processes and of the extra simulator, for a failure message.</summary>
        public string Logs(ChildProcess extraSimulator)
        {
            return extraSimulator.OutputTail() + "\n" + Logs();
        }

        [OneTimeTearDown]
        public void StopWorld()
        {
            Current = null;
            m_inventoryProxy?.Dispose();
            m_offlineProxy?.Dispose();
            m_grid?.Dispose();
            m_grid = null;
            m_valkey?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            m_valkey = null;
        }

        /// <summary>The ends of the logs of every process, for a failure message.</summary>
        public string Logs()
        {
            return m_grid.Logs(Simulator) + "\n" + m_aperture.OutputTail() + "\n" + m_inventory.OutputTail() + "\n" + m_inventorySecond.OutputTail() + "\n" + m_offline[0].OutputTail() + "\n" + m_offline[1].OutputTail();
        }

        /// <summary>
        /// A second copy of the user server on a port of its own, over the same database and grid server, with the environment given (a setting the shared copy must not have, such as <c>[Terms] require</c>). It is owned by
        /// the world and stopped with it; the returned address is the login URI to give it.
        /// </summary>
        public async Task<string> StartOtherUserServer(System.Collections.Generic.IDictionary<string, string> environment)
        {
            (ChildProcess _, int port) = await m_grid.StartSecondUserServer(environment: environment);
            return "http://127.0.0.1:" + port + "/";
        }

        /// <summary>
        /// A copy of the grid pages process on <paramref name="port"/>, owned by the world and stopped with it, asking the account service at <paramref name="accountServiceUrl"/>. <paramref name="publicUrl"/> is the address
        /// viewers are given for it. Returns once it answers its health check.
        /// </summary>
        public async Task StartGridPages(int port, string publicUrl, string accountServiceUrl, string accountServiceToken)
        {
            string directory = m_grid.NewDirectory("gridpages-viewer-");
            string content = Path.Combine(directory, "content");
            Directory.CreateDirectory(content);
            string config = Path.Combine(directory, "gridpages.toml");
            File.WriteAllText(config, "[GridPages]\nlisten_address = \"127.0.0.1\"\nport = " + port + "\ngrid_name = \"Viewer Test Grid\"\npublic_url = \"" + publicUrl + "\"\ncontent_dir = \"" + content.Replace("\\", "/")
                + "\"\naccount_service_url = \"" + accountServiceUrl + "\"\n");
            ChildProcess pages = m_grid.Own(new ChildProcess("Halcyon.GridPages", "Halcyon.GridPages", directory, new[] { "-config=" + config },
                new Dictionary<string, string>
                {
                    { "HALCYON__GRIDPAGES__TOKEN", "viewer-tests-grid-pages-token-0123456789" },
                    { "HALCYON__GRIDPAGES__ACCOUNT_SERVICE_TOKEN", accountServiceToken },
                }));
            await pages.WaitForReady(port, TimeSpan.FromSeconds(60));
        }

        /// <summary>Makes an account on the user server's console, with an inventory, ready to log in.</summary>
        public async Task<ViewerAccount> CreateAccount(string first = null, string last = "Tester", string password = "viewer-test-password")
        {
            if (first == null)
                first = "Viewer" + System.Threading.Interlocked.Increment(ref m_nextAccount) + Guid.NewGuid().ToString("N").Substring(0, 6);

            Guid id = await m_grid.CreateUser(first, last, password);
            return new ViewerAccount(first, last, password, new UUID(id));
        }

        /// <summary>
        /// An account that has logged in before. A first login ignores the start location and goes to the default region, so a test that logs in to a region of its own
        /// (<c>uri:Region&amp;x&amp;y&amp;z</c>) makes its account a returning one.
        /// </summary>
        public async Task<ViewerAccount> CreateReturningAccount()
        {
            ViewerAccount account = await CreateAccount();
            using (MySqlConnector.MySqlConnection connection = new MySqlConnector.MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                await connection.OpenAsync();
                using (MySqlConnector.MySqlCommand command = new MySqlConnector.MySqlCommand("UPDATE users SET lastLogin = UNIX_TIMESTAMP() WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", account.Id.ToString());
                    await command.ExecuteNonQueryAsync();
                }
            }

            return account;
        }

        /// <summary>
        /// Puts a small JPEG 2000 image in the asset server as a texture and returns its asset; the ID is random.
        /// </summary>
        public AssetBase AddTexture(string name = "viewer test texture")
        {
            using (SKBitmap bitmap = new SKBitmap(64, 64))
            {
                using (SKCanvas canvas = new SKCanvas(bitmap))
                    canvas.Clear(new SKColor(200, 30, 30));

                AssetBase texture = new AssetBase(UUID.Random(), name);
                texture.Type = (sbyte)AssetType.Texture;
                texture.Data = J2K.Encode(bitmap, true);
                Assets.AddAsset(texture, AssetRequestInfo.InternalRequest());
                return texture;
            }
        }

        /// <summary>
        /// Puts an asset of any type in the asset server, with the given bytes (a random UUID), and returns it. Aperture
        /// checks the type, never the content, so a mesh or an animation need only be recognisable bytes.
        /// </summary>
        public AssetBase AddAsset(AssetType type, byte[] data, string name = "viewer test asset")
        {
            AssetBase asset = new AssetBase(UUID.Random(), name);
            asset.Type = (sbyte)type;
            asset.Data = data;
            Assets.AddAsset(asset, AssetRequestInfo.InternalRequest());
            return asset;
        }

        private static string Replace(string text, string from, string to, string file = "aperture.sample.toml")
        {
            Assert.That(text, Does.Contain(from), file + " no longer has the line this fixture edits: " + from);
            return text.Replace(from, to);
        }
    }

    /// <summary>An account the world made.</summary>
    public sealed class ViewerAccount
    {
        public string First { get; private set; }
        public string Last { get; private set; }
        public string Password { get; private set; }
        public UUID Id { get; private set; }

        public ViewerAccount(string first, string last, string password, UUID id)
        {
            First = first;
            Last = last;
            Password = password;
            Id = id;
        }

        public override string ToString()
        {
            return First + " " + Last;
        }
    }
}

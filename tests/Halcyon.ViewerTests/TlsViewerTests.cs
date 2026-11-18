using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.GridInit;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// A viewer through a TLS-terminating proxy, in the layout of ADR 0030 decision 9 (handoff brief 31 stage 2): the pinned Caddy (<see cref="TestProxy"/>, Testcontainers) in its
    /// <c>tls internal</c> mode on one port, two host names (<c>grid.localhost</c> for the login, Aperture and the inventory service; <c>sim.localhost</c> for the regions) and a route per
    /// region process under its own prefix, rendered by the generator that writes the Compose grid's table. Two regions next door to each other are told their <c>public_url</c>s, the
    /// processes their prefixes. The viewer logs in over https and is handed https addresses everywhere: the login's seed capability, every capability of the seed response, and every
    /// URL on the event queue (the neighbour's seed capability, the teleport's). It fetches its inventory, a texture and a mesh over https.
    ///
    /// The proxy's root certificate is trusted by this fixture's clients only (<see cref="TestTrust"/>, and LibreMetaverse's <c>CaBundlePath</c>): certificate validation is never turned off,
    /// so a client that does not know the root still refuses the proxy.
    ///
    /// The names are <c>*.localhost</c>, which resolves to the loopback address wherever the resolver follows RFC 6761; where it does not, the fixture is skipped, with the reason.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class TlsViewerTests
    {
        private const string GridHost = "grid.localhost";
        private const string RegionHost = "sim.localhost";
        private const string PrefixA = "region-a";
        private const string PrefixB = "region-b";

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private TestProxy m_proxy;
        private ChildProcess m_regionA, m_regionB;
        private string m_nameA, m_nameB;
        private int m_xA;

        private string Grid(string path) { return "https://" + GridHost + ":" + m_proxy.Port + path; }
        private string Regions(string path) { return "https://" + RegionHost + ":" + m_proxy.Port + path; }
        private string LoginUri { get { return Grid(ProxyPrefixes.Login + "/"); } }

        [OneTimeSetUp]
        public async Task StartProxyAndRegions()
        {
            foreach (string name in new[] { GridHost, RegionHost })
            {
                if (!TestProxy.ResolvesToLoopback(name))
                    Assert.Ignore(name + " does not resolve to the loopback address on this machine, and the headless viewer cannot be told where to connect: add it to /etc/hosts or use a resolver that follows RFC 6761.");
            }

            int proxyPort = TestProxy.FreePort();
            int[] regionPorts = ChildProcess.FreeTcpPorts(2);
            m_xA = TestGrid.UniqueRegionX();
            m_nameA = "Tls Region A " + m_xA;
            m_nameB = "Tls Region B " + (m_xA + 1);

            // The processes are told the proxy's addresses (the port is the proxy's, as it is 443 in the Compose layout): each region its own prefix on the regions' host, Aperture and
            // the inventory service theirs on the grid's host, and the grid pages the grid's root. Region B is started first so that A hears of it as it comes up.
            string pages = "https://" + GridHost + ":" + proxyPort;
            Task<ChildProcess> b = World.StartRegion(m_nameB, m_xA + 1, config => Tls(config, proxyPort, PrefixB), regionPorts[1]);
            m_regionB = await b;
            m_regionA = await World.StartRegion(m_nameA, m_xA, config => Tls(config, proxyPort, PrefixA), regionPorts[0]);

            string upstream = "127.0.0.1:";
            m_proxy = await TestProxy.Start(new ProxyTable
            {
                GridHost = GridHost,
                RegionHost = RegionHost,
                Routes = new[]
                {
                    new ProxyRoute { Name = "userserver", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Login, Upstream = upstream + new Uri(World.LoginUri).Port },
                    new ProxyRoute { Name = "gridinfo", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.GridInfo, Upstream = upstream + new Uri(World.LoginUri).Port, StripPrefix = false },
                    new ProxyRoute { Name = "aperture", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Aperture, Upstream = upstream + World.AperturePort },
                    // The harness's balancer in front of the two inventory copies is a stand-in with no health endpoint, and answers only to its own Host.
                    new ProxyRoute { Name = "inventory", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Inventory, Upstream = upstream + new Uri(World.InventoryPublicUrl).Port, HealthCheck = false, UpstreamHostHeader = true },
                    new ProxyRoute { Name = PrefixA, Host = ProxyHost.Regions, Prefix = ProxyPrefixes.Region(PrefixA), Upstream = upstream + regionPorts[0] },
                    new ProxyRoute { Name = PrefixB, Host = ProxyHost.Regions, Prefix = ProxyPrefixes.Region(PrefixB), Upstream = upstream + regionPorts[1] },
                },
            }, proxyPort);
            TestTrust.Add(m_proxy.Root, m_proxy.RootPemPath);
        }

        private static void Tls(ConfigSource config, int proxyPort, string regionPrefix)
        {
            string grid = "https://" + GridHost + ":" + proxyPort;
            (config.Configs["Network"] ?? config.AddConfig("Network")).Set("public_url", "https://" + RegionHost + ":" + proxyPort + "/" + regionPrefix);
            config.Configs["Startup"].Set("aperture_server_url", grid + ProxyPrefixes.Aperture);
            (config.Configs["InventoryService"] ?? config.AddConfig("InventoryService")).Set("public_url", grid + ProxyPrefixes.Inventory);
            (config.Configs["GridPages"] ?? config.AddConfig("GridPages")).Set("public_url", grid);
        }

        [OneTimeTearDown]
        public async Task StopProxy()
        {
            TestTrust.Clear();
            if (m_proxy != null)
                await m_proxy.DisposeAsync();
        }

        private string Logs()
        {
            return "proxy:\n" + m_proxy?.LogsAsync().GetAwaiter().GetResult() + "\nregion A:\n" + m_regionA?.OutputTail() + "\nregion B:\n" + m_regionB?.OutputTail() + "\n" + World.Logs();
        }

        /// <summary>A URL a viewer was handed: https, on one of the proxy's two names and its port, under the prefix of a route; the regions' own addresses only on the regions' host.</summary>
        private void AssertOnTheProxy(string what, string url)
        {
            Uri uri = new Uri(url);
            Assert.That(uri.Scheme, Is.EqualTo("https"), what + " is " + url);
            if (uri.Host == RegionHost)
            {
                Assert.That(uri.Port, Is.EqualTo(m_proxy.Port), what + " is " + url);
                Assert.That(uri.AbsolutePath, Does.StartWith("/" + PrefixA + "/").Or.StartWith("/" + PrefixB + "/"), what + " is " + url);
            }
            else
            {
                Assert.That(uri.Host, Is.EqualTo(GridHost), what + " is " + url + ": on neither of the proxy's two names");
                Assert.That(uri.Port, Is.EqualTo(m_proxy.Port), what + " is " + url);
                Assert.That(uri.AbsolutePath, Does.StartWith(ProxyPrefixes.Aperture + "/").Or.StartWith(ProxyPrefixes.Inventory + "/").Or.EqualTo("/").Or.StartWith("/destinations"),
                    what + " is " + url + ": not under a prefix of the grid's host");
            }
        }

        private static IEnumerable<string> UrlsInLoginResponse(object value)
        {
            if (value is string text && (text.StartsWith("http://", StringComparison.Ordinal) || text.StartsWith("https://", StringComparison.Ordinal)))
                yield return text;
            else if (value is Hashtable table)
            {
                foreach (object item in table.Values)
                    foreach (string url in UrlsInLoginResponse(item))
                        yield return url;
            }
            else if (value is ArrayList list)
            {
                foreach (object item in list)
                    foreach (string url in UrlsInLoginResponse(item))
                        yield return url;
            }
        }

        private async Task<ViewerSession> LogInToA(ViewerAccount account, EventQueueTap[] tap)
        {
            return await ViewerSession.LogIn(World, account, "uri:" + m_nameA + "&128&128&30", client => tap[0] = EventQueueTap.Attach(client, connectNeighbours: true), LoginUri);
        }

        [Test]
        public async Task AViewerLogsInOverHttpsAndEveryAddressItIsHandedIsHttpsOnTheProxyUnderItsPrefix()
        {
            AssetBase texture = World.AddTexture();
            AssetBase mesh = World.AddAsset(AssetType.Mesh, Enumerable.Range(0, 300).Select(i => (byte)(i * 7 + 3)).ToArray(), "tls viewer test mesh");
            ViewerAccount account = await World.CreateReturningAccount();
            EventQueueTap[] tap = new EventQueueTap[1];

            await using (ViewerSession viewer = await LogInToA(account, tap))
            {
                // The login response: the seed capability is the region's public address, which the grid carried from the region to the user server; every other URL in it is on the proxy too.
                Assert.That(viewer.SeedCapability.Scheme, Is.EqualTo("https"), viewer.RawLoginResponse + "\n" + Logs());
                Assert.That(viewer.SeedCapability.Host + ":" + viewer.SeedCapability.Port, Is.EqualTo(RegionHost + ":" + m_proxy.Port), viewer.RawLoginResponse);
                Assert.That(viewer.SeedCapability.AbsolutePath, Does.StartWith("/" + PrefixA + "/CAPS/"));
                foreach (string url in UrlsInLoginResponse(viewer.LoginResponse))
                    AssertOnTheProxy("the login response's " + url, url);

                // Every capability of the seed response (the region answers with all it has whatever the list says).
                IDictionary<string, Uri> caps = await viewer.Capabilities("InventoryAPIv3", "LibraryAPIv3", "FetchInventoryDescendents2", "GetTexture", "ViewerAsset", "GetMesh", "EventQueueGet");
                Assert.That(caps.Count, Is.GreaterThan(10), "the seed answered with its capabilities");
                foreach (KeyValuePair<string, Uri> capability in caps)
                    AssertOnTheProxy("the capability " + capability.Key, capability.Value.ToString());
                Assert.That(caps["GetTexture"].AbsolutePath, Does.StartWith(ProxyPrefixes.Aperture + "/"));
                Assert.That(caps["InventoryAPIv3"].AbsolutePath, Does.StartWith(ProxyPrefixes.Inventory + "/"));
                Assert.That(caps["EventQueueGet"].AbsolutePath, Does.StartWith("/" + PrefixA + "/"));

                // The neighbour: the event queue told the viewer about region B (EnableSimulator, EstablishAgentCommunication with B's seed capability), the viewer's circuit reached it,
                // and B's seed capability is on the proxy under B's own prefix.
                DateTime deadline = DateTime.UtcNow.AddSeconds(40);
                while (viewer.Client.Network.Simulators.Count < 2 && DateTime.UtcNow < deadline)
                    await Task.Delay(100);
                Assert.That(viewer.Client.Network.Simulators.Count, Is.EqualTo(2), "the viewer connected to the neighbour. Messages: " + tap[0].Names() + "\n" + Logs());
                (string Message, string Url)[] urls = tap[0].Urls().ToArray();
                Assert.That(urls.Any(u => u.Message == "EstablishAgentCommunication" && new Uri(u.Url).AbsolutePath.StartsWith("/" + PrefixB + "/CAPS/")), Is.True,
                    "the neighbour's seed capability is under its prefix: " + string.Join(", ", urls.Select(u => u.Url)));
                foreach ((string message, string url) in urls)
                    AssertOnTheProxy("the event queue's " + message, url);
                Assert.That(m_regionA.OutputTail(), Does.Not.Contain("Waiting for viewer connection"), "the neighbour answered the first region at once");

                // The inventory over https, through the proxy and the balancer behind it.
                string folder = (string)((Hashtable)((ArrayList)viewer.LoginResponse["inventory-root"])[0])["folder_id"];
                Uri root = new Uri(caps["InventoryAPIv3"].ToString().TrimEnd('/') + "/category/" + folder + "/children?depth=1");
                LlsdResponse children = await ViewerSession.GetLlsd(root);
                for (int attempt = 0; attempt < 20 && children.Status != HttpStatusCode.OK; attempt++)
                {
                    await Task.Delay(500);   // the region registers the agent's capability with the service as the login completes
                    children = await ViewerSession.GetLlsd(root);
                }
                Assert.That(children.Status, Is.EqualTo(HttpStatusCode.OK), "GET " + root + " -> " + children.Raw + "\n" + Logs());

                // A texture and a mesh over https from Aperture.
                using (HttpClient trusting = new HttpClient(TestTrust.Handler()) { Timeout = TimeSpan.FromSeconds(30) })
                {
                    string getTexture = caps["GetTexture"].ToString().TrimEnd('/') + "/?texture_id=" + texture.FullID;
                    Assert.That(await trusting.GetByteArrayAsync(getTexture), Is.EqualTo(texture.Data));
                    Assert.That(await trusting.GetByteArrayAsync(caps["GetMesh"].ToString().TrimEnd('/') + "/?mesh_id=" + mesh.FullID), Is.EqualTo(mesh.Data));

                    // Validation is on: a client that does not know the proxy's root refuses the proxy.
                    using (HttpClient strict = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                        await Assert.ThrowsAsync<HttpRequestException>(async () => await strict.GetAsync(getTexture), "a client that does not know Caddy's root refuses it");

                    // And a name the certificate is not for is refused though the root is trusted.
                    UriBuilder wrongName = new UriBuilder(getTexture) { Host = "127.0.0.1" };
                    await Assert.ThrowsAsync<HttpRequestException>(async () => await trusting.GetAsync(wrongName.Uri), "the certificate is for the host names, not for an address");
                }
            }
        }

        [Test]
        public async Task ATeleportToTheNeighbourIsToldOnTheProxyAndTheViewerArrives()
        {
            ViewerAccount account = await World.CreateReturningAccount();
            EventQueueTap[] tap = new EventQueueTap[1];

            await using (ViewerSession viewer = await LogInToA(account, tap))
            {
                DateTime deadline = DateTime.UtcNow.AddSeconds(40);
                while (viewer.Client.Network.Simulators.Count < 2 && DateTime.UtcNow < deadline)
                    await Task.Delay(100);
                Simulator neighbour = viewer.Client.Network.Simulators.Single(s => s.Name == m_nameB);

                bool arrived = await viewer.Client.Self.TeleportAsync(neighbour.Handle, new Vector3(100, 100, 30));

                Assert.That(arrived, Is.True, "The teleport failed: " + viewer.Client.Self.TeleportMessage + "\n" + Logs());
                Assert.That(viewer.Client.Network.CurrentSim.Name, Is.EqualTo(m_nameB));
                (string Message, string Url)[] urls = tap[0].Urls().ToArray();
                Assert.That(urls.Any(u => u.Message == "TeleportFinish"), Is.True, "the region sent TeleportFinish: " + tap[0].Names());
                foreach ((string message, string url) in urls)
                    AssertOnTheProxy("the event queue's " + message, url);
                Assert.That(viewer.Client.Network.CurrentSim.Caps, Is.Not.Null, "the viewer fetched the new region's seed over https");
            }
        }
    }
}

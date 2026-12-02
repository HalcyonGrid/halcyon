using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The Compose grid behind its TLS proxy tier (deploy/compose/compose.tls.yaml, ADR 0030 decisions 7, 9 and 10; handoff brief 31 stage 2b), in Caddy's `internal` mode (its
    /// own certificate authority: nothing here goes to a public authority). One proxy on one port, two host names (the grid's and the regions'), a route per region process:
    /// a viewer's HTTP client logs in over https at the grid's name, every address it is handed is https on the proxy under its prefix, the prefix is stripped before a process
    /// sees the request, the regions are on a host of their own, the plain TCP ports are not published, the proxy keeps its certificates in its volume and writes nothing under
    /// /config, the user server sees the viewer's address behind the proxy, and a process that stops answering leaves the rotation. The proxy's root certificate is trusted by this
    /// test's client only: certificate checking is never turned off. The test machine has no DNS for the two names, so the client is told where to connect and still sends the
    /// name it was given (the handshake's SNI and the Host header), which is what the proxy routes on.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Category("Tls")]
    public class TlsComposeTests
    {
        private const string GridName = "grid.halcyon.test";
        private const string RegionName = "sim.halcyon.test";
        private static readonly TimeSpan UpTimeLimit = TimeSpan.FromMinutes(15);

        private string m_composeFile;
        private string m_tlsFile;
        private string m_project;
        private readonly Dictionary<string, string> m_environment = new Dictionary<string, string>();
        private int m_front;
        private string m_proxyIp;
        private X509Certificate2 m_root;

        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private string Grid(string path) => "https://" + GridName + ":" + m_front + path;

        private string Regions(string path) => "https://" + RegionName + ":" + m_front + path;

        [OneTimeSetUp]
        public void BringUpTheGrid()
        {
            m_composeFile = Path.Combine(RepositoryRoot(), "deploy", "compose", "compose.yaml");
            m_tlsFile = Path.Combine(RepositoryRoot(), "deploy", "compose", "compose.tls.yaml");
            Assert.That(File.Exists(m_tlsFile), Is.True, "Not found: " + m_tlsFile);

            m_project = "halcyon-tls-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            m_front = FreePort();

            // A subnet of its own for the proxy and the `net` container, so that a grid beside this one does not clash.
            int third = 100 + Random.Shared.Next(0, 150);
            m_proxyIp = "172.30." + third + ".3";

            m_environment["HALCYON_PUBLIC_HOST"] = GridName;
            m_environment["HALCYON_REGION_HOST"] = RegionName;
            m_environment["HALCYON_REGION_IP"] = "127.0.0.1";
            m_environment["HALCYON_TLS"] = "internal";
            m_environment["HALCYON_TLS_PORT"] = m_front.ToString();
            m_environment["HALCYON_REGION_A_PORT"] = FreePort().ToString();
            m_environment["HALCYON_REGION_B_PORT"] = FreePort().ToString();
            foreach (string number in MapLab.Numbers)
                m_environment[MapLab.PortVariable(number)] = FreePort().ToString();
            m_environment["HALCYON_EDGE_SUBNET"] = "172.30." + third + ".0/28";
            m_environment["HALCYON_EDGE_NET_IP"] = "172.30." + third + ".2";
            m_environment["HALCYON_EDGE_PROXY_IP"] = m_proxyIp;
            foreach (KeyValuePair<string, string> pair in m_environment)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);

            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull");
            Assert.That(up.ExitCode, Is.EqualTo(0), "docker compose up --wait failed with the TLS overlay (are the images built, and the ports free?)\n" + up.Output + "\n" + Logs());

            // The proxy's root certificate, read from its volume: trusted by this test's client only.
            ProcessResult root = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("proxy"), "cat", "/data/caddy/pki/authorities/local/root.crt");
            Assert.That(root.ExitCode, Is.EqualTo(0), root.Output + "\n" + Logs("proxy"));
            m_root = X509Certificate2.CreateFromPem(root.Output);

            WaitForTheProxyToSeeEveryBackend();
        }

        /// <summary>
        /// Caddy probes each backend every couple of seconds and answers 503 for a route whose backend it has not yet seen healthy, so a process that has just become ready is routed to a probe later:
        /// the first request is not the test of the wiring, the probes are (and the last test is the test of a probe that fails).
        /// </summary>
        private void WaitForTheProxyToSeeEveryBackend()
        {
            string[] routes = new[] { Grid("/login/health/ready"), Grid("/aperture/health/ready"), Grid("/status"), Grid("/inventory/") }.Concat(MapLab.AllRegionServices.Select(s => Regions("/" + s + "/health/ready"))).ToArray();
            using (HttpClient client = TrustingClient())
            {
                DateTime until = DateTime.UtcNow.AddSeconds(90);
                foreach (string route in routes)
                {
                    int status = 0;
                    while (DateTime.UtcNow < until)
                    {
                        try
                        {
                            using (HttpResponseMessage response = client.GetAsync(route).GetAwaiter().GetResult())
                                status = (int)response.StatusCode;
                        }
                        catch (HttpRequestException)
                        {
                            status = 0;
                        }
                        if (status != 0 && status != 502 && status != 503)
                            break;
                        Thread.Sleep(1000);
                    }
                    Assert.That(status, Is.Not.EqualTo(503).And.Not.EqualTo(502).And.Not.EqualTo(0), "the proxy never routed to " + route + "\n" + Logs("proxy"));
                }
            }
        }

        [OneTimeTearDown]
        public void TakeDownTheGrid()
        {
            if (m_project != null)
                Compose(TimeSpan.FromMinutes(3), "down", "--volumes", "--remove-orphans");
            foreach (string key in m_environment.Keys)
                Environment.SetEnvironmentVariable(key, null);
            m_root?.Dispose();
        }

        /// <summary>An HTTP client that connects to the proxy's published port whatever the name, trusts the proxy's own root and nothing it did not issue: the system's roots are not consulted and validation stays on.</summary>
        private HttpClient TrustingClient(bool trustTheRoot = true)
        {
            SocketsHttpHandler handler = new SocketsHttpHandler
            {
                ConnectCallback = async (context, token) =>
                {
                    Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, m_front), token);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            };
            if (trustTheRoot)
            {
                handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, chain, errors) =>
                {
                    using (X509Chain own = new X509Chain())
                    {
                        own.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                        own.ChainPolicy.CustomTrustStore.Add(m_root);
                        // The server sends its intermediate in the handshake; it is only a candidate in the chain, not trusted.
                        foreach (X509ChainElement element in chain.ChainElements)
                            own.ChainPolicy.ExtraStore.Add(element.Certificate);
                        own.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                        // Name mismatches and every other problem still fail: only the missing trust in the root is supplied.
                        return (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) == SslPolicyErrors.None
                            && certificate != null && own.Build(new X509Certificate2(certificate));
                    }
                };
            }
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        }

        private static string Member(string name, string value)
        {
            return "<member><name>" + name + "</name><value><string>" + System.Security.SecurityElement.Escape(value) + "</string></value></member>";
        }

        private async Task<string> LoginReply(HttpClient client)
        {
            string hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("password"))).ToLowerInvariant();
            string request = "<?xml version=\"1.0\"?><methodCall><methodName>login_to_simulator</methodName><params><param><value><struct>"
                + Member("first", "Test") + Member("last", "User") + Member("passwd", "$1$" + hash) + Member("start", "last")
                + Member("channel", "tlstest") + Member("version", "1") + Member("platform", "Lin") + Member("mac", "00:00:00:00:00:00")
                + Member("id0", "0") + Member("agree_to_tos", "true") + Member("read_critical", "true")
                + "</struct></value></param></params></methodCall>";
            using (HttpResponseMessage response = await client.PostAsync(Grid("/login"), new StringContent(request, Encoding.UTF8, "text/xml")))
                return await response.Content.ReadAsStringAsync();
        }

        [Test, Order(1)]
        public void TheProxyIsHealthyAndEveryProcessStillIs()
        {
            ProcessResult ps = Compose(TimeSpan.FromSeconds(30), "ps", "-a", "--format", "{{.Service}} {{.Health}}");
            foreach (string name in new[] { "proxy", "userserver", "gridserver", "aperture", "inventoryserver", "gridpages" }.Concat(MapLab.AllRegionServices))
                Assert.That(ps.Output, Does.Match("(?m)^" + Regex.Escape(name) + " healthy$"), name + "\n" + ps.Output + "\n" + Logs(name));
        }

        [Test, Order(2)]
        public async Task ALoginAtTheGridsNameHandsTheViewerOnlyHttpsAddressesUnderTheirPrefixes()
        {
            using (HttpClient client = TrustingClient())
            {
                string body = await LoginReply(client);
                Assert.That(Regex.IsMatch(body, @"<name>login</name>\s*<value>\s*<string>true</string>"), Is.True, "The login over https failed.\n" + body + "\n" + Logs());

                Match seed = Regex.Match(body, @"<name>seed_capability</name>\s*<value>\s*<string>([^<]+)</string>");
                Assert.That(seed.Success, Is.True, body);
                Uri seedUri = new Uri(seed.Groups[1].Value);
                Assert.That(seedUri.Scheme, Is.EqualTo("https"), "the login's seed capability is the region's public address (the grid carries it)\n" + seed.Groups[1].Value);
                Assert.That(seedUri.Host, Is.EqualTo(RegionName), "a region's capabilities are on the regions' host\n" + seed.Groups[1].Value);
                Assert.That(seedUri.AbsolutePath, Does.StartWith("/region-a/").Or.StartWith("/region-b/"), "under the process's name (the login sends a viewer to a test region)\n" + seed.Groups[1].Value);

                // Every capability in the seed response, and every address inside it: https, on one of the two hosts, under the prefix of a route.
                using (HttpResponseMessage caps = await client.PostAsync(seed.Groups[1].Value, new StringContent(
                    "<llsd><array><string>InventoryAPIv3</string><string>FetchInventoryDescendents2</string><string>GetTexture</string><string>UploadBakedTexture</string>"
                    + "<string>NewFileAgentInventory</string><string>UpdateNotecardAgentInventory</string><string>UpdateScriptAgent</string><string>EventQueueGet</string></array></llsd>",
                    Encoding.UTF8, "application/llsd+xml")))
                {
                    string capsBody = await caps.Content.ReadAsStringAsync();
                    List<string> urls = Regex.Matches(capsBody, @"<string>(https?://[^<]+)</string>").Select(m => m.Groups[1].Value).ToList();
                    Assert.That(urls, Is.Not.Empty, capsBody);
                    string region = seedUri.AbsolutePath.StartsWith("/region-a/") ? "/region-a/" : "/region-b/";
                    foreach (string url in urls)
                    {
                        Uri uri = new Uri(url);
                        Assert.That(uri.Scheme, Is.EqualTo("https"), "a capability that is not https: " + url);
                        Assert.That(uri.Port, Is.EqualTo(m_front), "a capability that is not on the proxy's port: " + url);
                        bool onRegions = uri.Host == RegionName && uri.AbsolutePath.StartsWith(region);
                        bool onGrid = uri.Host == GridName && (uri.AbsolutePath.StartsWith("/aperture/") || uri.AbsolutePath.StartsWith("/inventory/"));
                        Assert.That(onRegions || onGrid, Is.True, "a capability that is on neither the regions' prefix nor Aperture's or the inventory's: " + url);
                    }

                    // The inventory over the proxy: the prefix is stripped before the service sees the request.
                    Match ais = Regex.Match(capsBody, @"<key>InventoryAPIv3</key>\s*<string>(https://[^<]+/InventoryAPIv3)</string>");
                    Assert.That(ais.Success, Is.True, capsBody);
                    Assert.That(ais.Groups[1].Value, Does.StartWith(Grid("/inventory/")));
                    using (HttpResponseMessage root = await client.GetAsync(ais.Groups[1].Value + "/category/root"))
                    {
                        string rootBody = await root.Content.ReadAsStringAsync();
                        Assert.That((int)root.StatusCode, Is.EqualTo(200), rootBody + "\n" + Logs("inventoryserver") + "\n" + Logs("proxy"));
                        Assert.That(rootBody, Does.Contain("category_id"));
                    }
                }
            }
        }

        [Test, Order(3)]
        public async Task EachPrefixReachesItsOwnProcessAndTheGridPagesAreTheRootOfTheGridsHost()
        {
            using (HttpClient client = TrustingClient())
            {
                // The prefix is stripped: the health endpoint of each process is at its prefix.
                foreach (string url in new[] { Grid("/login/health/ready"), Grid("/aperture/health/ready") }.Concat(MapLab.AllRegionServices.Select(s => Regions("/" + s + "/health/ready"))))
                    using (HttpResponseMessage response = await client.GetAsync(url))
                    {
                        Assert.That((int)response.StatusCode, Is.EqualTo(200), url + "\n" + Logs("proxy"));
                        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("Healthy"), url);
                    }

                // The pages take the grid host's root; a viewer given only the grid's name asks for /get_grid_info there, which is the user server's.
                using (HttpResponseMessage status = await client.GetAsync(Grid("/status")))
                    Assert.That((int)status.StatusCode, Is.EqualTo(200), Logs("proxy"));
                string info = await client.GetStringAsync(Grid("/get_grid_info"));
                Assert.That(info, Does.Contain("<login>" + Grid("/login/") + "</login>"), info);
                Assert.That(info, Does.Contain(Grid("/")), "the pages' addresses are the proxy's");
            }
        }

        [Test, Order(4)]
        public async Task TheRegionsAreOnAHostOfTheirOwnAndNothingButARegionAnswersThere()
        {
            using (HttpClient client = TrustingClient())
            {
                // Nothing of the grid is on the regions' host (a script can serve HTML from it), and no region is on the grid's.
                foreach (string url in new[] { Regions("/status"), Regions("/login/health/ready"), Regions("/aperture/health/ready"), Regions("/get_grid_info"), Regions("/") })
                    using (HttpResponseMessage response = await client.GetAsync(url))
                        Assert.That((int)response.StatusCode, Is.EqualTo(404), url);
                foreach (string url in new[] { Grid("/region-a/health/ready"), Grid("/region-b/health/ready") })
                    using (HttpResponseMessage response = await client.GetAsync(url))
                        Assert.That((int)response.StatusCode, Is.Not.EqualTo(200), url + ": a region's route is on the regions' host only");
            }
        }

        [Test, Order(5)]
        public async Task ACertificateIsNotTrustedByAnythingButTheProxysOwnRoot()
        {
            // A client that does not know the root refuses the proxy: validation is on, and the certificate is not from a public authority.
            using (HttpClient strict = TrustingClient(trustTheRoot: false))
                await Assert.ThrowsAsync<HttpRequestException>(async () => await strict.GetAsync(Grid("/health/ready")));

            // And a plain HTTP request to the TLS port is not served as HTTP.
            using (HttpClient plain = TrustingClient())
            using (HttpResponseMessage response = await plain.GetAsync("http://" + GridName + ":" + m_front + "/health/ready"))
                Assert.That((int)response.StatusCode, Is.EqualTo(400), "plain HTTP to the TLS port");
        }

        [Test, Order(6)]
        public void OnlyPort443IsPublishedAndTheRegionsUdpIsStillPublished()
        {
            string net = Run(TimeSpan.FromSeconds(30), "docker", "port", ContainerOf("net")).Output;
            Assert.That(net, Does.Not.Contain("/tcp"), "The plain TCP viewer ports must not be published by the grid's network container.\n" + net);
            Assert.That(net, Does.Contain(m_environment["HALCYON_REGION_A_PORT"]).And.Contain("/udp"), "The regions' UDP ports are still published (TLS does not cover them).\n" + net);

            string proxy = Run(TimeSpan.FromSeconds(30), "docker", "port", ContainerOf("proxy")).Output.Trim();
            Assert.That(proxy.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(" -> ")[0]), Is.EqualTo(new[] { "443/tcp" }), "the proxy publishes 443 and nothing else\n" + proxy);
            Assert.That(proxy, Does.Contain(":" + m_front));
        }

        [Test, Order(7)]
        public async Task TheUserServerSeesTheViewersAddressBehindTheProxyAndNotTheProxys()
        {
            using (HttpClient client = TrustingClient())
                await LoginReply(client);

            string ip = Run(TimeSpan.FromSeconds(60), "docker", "compose", "-p", m_project, "-f", m_composeFile, "-f", m_tlsFile, "exec", "-T", "-e", "MYSQL_PWD=halcyon-test-root", "mysql",
                "mysql", "-uroot", "-N", "halcyon", "-e", "SELECT agentIP FROM agents WHERE UUID = '5d8a2c10-0000-4000-8000-000000ac0001'").Output.Trim();
            Assert.That(ip, Is.Not.Empty);
            Assert.That(ip, Is.Not.EqualTo(m_proxyIp), "the user server recorded the proxy's own address: X-Forwarded-For was not believed from it");
            Assert.That(ip, Is.Not.EqualTo("255.255.255.255"), "the unknown address: the proxy sent no usable X-Forwarded-For");
        }

        [Test, Order(8)]
        public void TheProxyKeepsItsCertificatesInItsVolumeAndWritesNothingUnderConfig()
        {
            string data = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("proxy"), "ls", "/data/caddy").Output;
            Assert.That(data, Does.Contain("pki").And.Contain("certificates"), "the certificate store is in the volume\n" + data);

            string config = Run(TimeSpan.FromSeconds(30), "docker", "exec", ContainerOf("proxy"), "find", "/config", "-type", "f").Output.Trim();
            Assert.That(config, Is.Empty, "no file is written under /config (AGENTS.md rule 11)\n" + config);

            string root = Run(TimeSpan.FromSeconds(30), "docker", "inspect", "--format", "{{.HostConfig.ReadonlyRootfs}} {{.HostConfig.CapDrop}}", ContainerOf("proxy")).Output.Trim();
            Assert.That(root, Does.StartWith("true"), "a read-only root file system\n" + root);
            Assert.That(root, Does.Contain("ALL"), root);

            // The proxy's own logs name no capability URL (a bearer secret) and no key.
            string logs = Logs("proxy");
            Assert.That(logs, Does.Not.Contain("/CAPS/"));
            Assert.That(logs, Does.Not.Match("(?i)PRIVATE KEY"));
        }

        [Test, Order(9)]
        public async Task AProcessThatStopsAnsweringLeavesTheRotationAndTheOthersAreUnaffected()
        {
            // The last test: it stops a region process. Caddy probes /health/ready; once the probe fails the route answers 503 (no healthy backend), not a hang and not another region's answer.
            Assert.That(Compose(TimeSpan.FromMinutes(2), "stop", "-t", "10", "region-b").ExitCode, Is.EqualTo(0));

            using (HttpClient client = TrustingClient())
            {
                DateTime until = DateTime.UtcNow.AddSeconds(45);
                int status = 0;
                while (DateTime.UtcNow < until)
                {
                    using (HttpResponseMessage response = await client.GetAsync(Regions("/region-b/health/ready")))
                        status = (int)response.StatusCode;
                    if (status == 503)
                        break;
                    await Task.Delay(1000);
                }
                Assert.That(status, Is.EqualTo(503), "a stopped region process is out of the rotation\n" + Logs("proxy"));

                using (HttpResponseMessage other = await client.GetAsync(Regions("/region-a/health/ready")))
                    Assert.That((int)other.StatusCode, Is.EqualTo(200), "the other region process is unaffected");
                using (HttpResponseMessage pages = await client.GetAsync(Grid("/status")))
                    Assert.That((int)pages.StatusCode, Is.EqualTo(200));
            }
        }

        #region docker compose

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            List<string> all = new List<string> { "compose", "-p", m_project, "-f", m_composeFile, "-f", m_tlsFile };
            all.AddRange(arguments);
            return Run(limit, "docker", all.ToArray());
        }

        private string Logs(string service = null)
        {
            ProcessResult logs = service == null
                ? Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "200")
                : Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "400", service);
            return Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        private string ContainerOf(string service)
        {
            return Compose(TimeSpan.FromSeconds(30), "ps", "-q", service).Output.Trim();
        }

        #endregion
    }
}

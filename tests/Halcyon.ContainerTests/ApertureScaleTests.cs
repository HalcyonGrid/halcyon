using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using static Halcyon.ContainerTests.Processes;

namespace Halcyon.ContainerTests
{
    /// <summary>
    /// The optional Compose overlay with two Aperture instances behind a balancer (deploy/compose/compose.aperture-scale.yaml,
    /// docs/aperture/README.md): the whole test grid under a project name of its own and with every published port moved
    /// (18000 and up, region A on 19000), so that it can run beside a developer's grid. It proves what the design rests on:
    /// the region hands viewers the balancer's address and registers each avatar's capability with both instances; one
    /// capability's requests always reach one instance and others reach the other, whatever the query and whether or not the
    /// viewer puts a slash after the capability; the viewer's Range request works through the balancer; and when an
    /// instance is stopped and started (it forgets everything) the capability is served again once the region's re-sync
    /// (every 3 seconds here) has re-registered it, while the other instance carries it meanwhile.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ApertureScaleTests
    {
        private static readonly TimeSpan UpTimeLimit = TimeSpan.FromMinutes(15);

        // Every published port, moved off the grid's own (8000, 8002, 8004, 9000, 9001) and the overlay's (8007, 8010).
        private const int LoginPort = 18002;
        private const int FirstInstancePort = 18000;
        private const int SecondInstancePort = 18007;
        private const int BalancerPort = 18010;
        private const int InventoryPort = 18004;
        private const int RegionAPort = 19000;
        private const int RegionBPort = 19001;

        private const string Token = "halcyon-test-aperture-token";

        // A default texture the region stores in the asset server on its first start (bin/assets/TexturesAssetSet).
        private const string Texture = "5748decc-f629-461c-9a36-a35a221fe21f";

        private string m_composeFile;
        private string m_overlayFile;
        private string m_envFile;
        private string m_project;

        // What the login in the first test hands the later ones.
        private string m_capabilityUrl;
        private string m_capability;

        private static HttpClient NewClient(TimeSpan timeout)
        {
            // No proxy, no redirects, no connection reuse: a request is routed by the balancer each time.
            return new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.Zero }) { Timeout = timeout };
        }

        [OneTimeSetUp]
        public void BringUpTheGrid()
        {
            string compose = Path.Combine(RepositoryRoot(), "deploy", "compose");
            m_composeFile = Path.Combine(compose, "compose.yaml");
            m_overlayFile = Path.Combine(compose, "compose.aperture-scale.yaml");
            Assert.That(File.Exists(m_composeFile) && File.Exists(m_overlayFile), Is.True, "The compose files were not found under " + compose);

            // A project name that cannot collide with a developer's grid or with ComposeGridTests, and ports that cannot.
            m_project = "halcyon-ct-as-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            StringBuilder env = new StringBuilder();
            env.AppendLine("HALCYON_LOGIN_PORT=" + LoginPort);
            env.AppendLine("HALCYON_APERTURE_PORT=" + FirstInstancePort);
            env.AppendLine("HALCYON_APERTURE_2_PORT=" + SecondInstancePort);
            env.AppendLine("HALCYON_APERTURE_LB_PORT=" + BalancerPort);
            env.AppendLine("HALCYON_INVENTORY_PORT=" + InventoryPort);
            env.AppendLine("HALCYON_REGION_A_PORT=" + RegionAPort);
            env.AppendLine("HALCYON_REGION_B_PORT=" + RegionBPort);
            // The map lab's regions (handoff brief 107) are regions of the grid: their published ports move too, so that the project can run beside a grid that is up.
            foreach (KeyValuePair<string, string> lab in MapLab.MovedPorts(19010))
                env.AppendLine(lab.Key + "=" + lab.Value);
            env.AppendLine("HALCYON_APERTURE_RESYNC_SECONDS=3");
            string tag = Environment.GetEnvironmentVariable("HALCYON_TAG");
            if (!string.IsNullOrEmpty(tag))
                env.AppendLine("HALCYON_TAG=" + tag);
            m_envFile = Path.Combine(Path.GetTempPath(), m_project + ".env");
            File.WriteAllText(m_envFile, env.ToString());

            ProcessResult up = Compose(UpTimeLimit, "up", "--wait", "--quiet-pull");
            Assert.That(up.ExitCode, Is.EqualTo(0),
                "docker compose up --wait failed (are ports 18000, 18007, 18002, 18004, 18010, 19000 and 19001 free on 127.0.0.1, and are the images built with `mise run images:build`?)\n"
                + up.Output + "\n" + Logs());
        }

        [OneTimeTearDown]
        public void TakeDownTheGrid()
        {
            if (m_project == null)
                return;

            Compose(TimeSpan.FromMinutes(3), "down", "--volumes", "--remove-orphans");
            try { File.Delete(m_envFile); } catch (IOException) { }
        }

        [Test, Order(1)]
        public void TheOverlayServicesAreHealthyAndTheBalancerSeesBothInstances()
        {
            Dictionary<string, JsonElement> services = Services();

            foreach (string name in new[] { "aperture", "aperture-2", "aperture-balancer" }.Concat(MapLab.AllRegionServices))
            {
                Assert.That(services.ContainsKey(name), Is.True, name + " is not running.\n" + Logs());
                Assert.That(services[name].GetProperty("Health").GetString(), Is.EqualTo("healthy"), name + "\n" + Logs(name));
            }

            // Each instance answers its own health endpoint on its own port, and the balancer reports itself healthy.
            using (HttpClient client = NewClient(TimeSpan.FromSeconds(10)))
            {
                foreach (int port in new[] { FirstInstancePort, SecondInstancePort })
                    Assert.That(client.GetStringAsync("http://127.0.0.1:" + port + "/health/ready").GetAwaiter().GetResult(), Is.EqualTo("{\"status\":\"Healthy\"}"), port.ToString());

                Assert.That(client.GetAsync("http://127.0.0.1:" + BalancerPort + "/lb-health").GetAwaiter().GetResult().StatusCode, Is.EqualTo(HttpStatusCode.OK));
            }
        }

        [Test, Order(2)]
        public async Task ALoginIsOfferedTheBalancersAddressAndTheCapabilityIsRegisteredOnBothInstances()
        {
            using (HttpClient client = NewClient(TimeSpan.FromSeconds(60)))
            {
                (string seed, int simPort) = await LogIn(client, "Test", "User", "password");
                // The region advertises 9000 and 9001; this grid publishes them at 19000 and 19001.
                string published = new UriBuilder(seed) { Port = simPort == 9001 ? RegionBPort : RegionAPort }.Uri.ToString();

                using (HttpResponseMessage caps = await client.PostAsync(published, new StringContent(
                    "<llsd><array><string>GetTexture</string><string>GetMesh</string><string>ViewerAsset</string></array></llsd>", Encoding.UTF8, "application/llsd+xml")))
                {
                    string body = await caps.Content.ReadAsStringAsync();
                    Match texture = Regex.Match(body, @"<key>GetTexture</key>\s*<string>(http://127\.0\.0\.1:" + BalancerPort + @"/CAPS/HTT/([0-9a-f-]{36}))</string>");
                    Assert.That(texture.Success, Is.True, "GetTexture is not the balancer's address (aperture_server_url).\n" + body + "\n" + Logs("region-a") + Logs("region-b"));
                    Assert.That(body, Does.Contain("<key>ViewerAsset</key>").And.Contain(texture.Groups[1].Value));

                    m_capabilityUrl = texture.Groups[1].Value;
                    m_capability = texture.Groups[2].Value;
                }

                // Registered with both instances (each is asked directly, not through the balancer).
                foreach (int port in new[] { FirstInstancePort, SecondInstancePort })
                {
                    using (HttpResponseMessage direct = await Get(client, "http://127.0.0.1:" + port + "/CAPS/HTT/" + m_capability + "/?texture_id=" + Texture, "bytes=0-9"))
                        Assert.That((int)direct.StatusCode, Is.EqualTo(206), "The instance on " + port + " does not have the capability.\n" + Logs("region-a") + Logs("region-b") + Logs("aperture") + Logs("aperture-2"));
                }
            }
        }

        [Test, Order(3)]
        public async Task OneCapabilityAlwaysReachesOneInstanceAndAnotherCanReachTheOther()
        {
            using (HttpClient client = NewClient(TimeSpan.FromSeconds(30)))
            {
                // Capabilities of no avatar's, registered with both instances the way a region does, so there are enough of
                // them for both instances to be chosen (each is the hash of its own ID).
                Guid[] capabilities = Enumerable.Range(0, 24).Select(_ => Guid.NewGuid()).ToArray();
                foreach (Guid capability in capabilities)
                {
                    foreach (int port in new[] { FirstInstancePort, SecondInstancePort })
                        using (HttpResponseMessage added = await client.GetAsync("http://127.0.0.1:" + port + "/CAPS/HTT/ADDCAP/" + Token + "/" + capability))
                            Assert.That(added.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                }

                HashSet<string> seen = new HashSet<string>();
                foreach (Guid capability in capabilities)
                {
                    // What a viewer sends for one capability: with and without the slash before the query, different assets
                    // and parameters, with and without a Range.
                    string[] paths =
                    {
                        "/CAPS/HTT/" + capability + "/?texture_id=" + Texture,
                        "/CAPS/HTT/" + capability + "?texture_id=" + Texture,
                        "/CAPS/HTT/" + capability + "/?texture_id=" + Guid.NewGuid(),
                        "/CAPS/HTT/" + capability + "/?mesh_id=" + Guid.NewGuid() + "&other=" + Guid.NewGuid(),
                    };

                    HashSet<string> instances = new HashSet<string>();
                    for (int round = 0; round < 3; round++)
                    {
                        foreach (string path in paths)
                        {
                            using (HttpResponseMessage response = await Get(client, "http://127.0.0.1:" + BalancerPort + path, round == 1 ? "bytes=0-99" : null))
                            {
                                Assert.That(response.Headers.TryGetValues("X-Aperture-Instance", out IEnumerable<string> served), Is.True, path);
                                instances.Add(served.Single());
                            }
                        }
                    }

                    Assert.That(instances.Count, Is.EqualTo(1), "capability " + capability + " reached more than one instance: " + string.Join(", ", instances));
                    seen.UnionWith(instances);
                }

                Assert.That(seen, Is.EquivalentTo(new[] { "aperture1", "aperture2" }), "24 capabilities all reached the same instance");

                foreach (Guid capability in capabilities)
                    foreach (int port in new[] { FirstInstancePort, SecondInstancePort })
                        using (await client.GetAsync("http://127.0.0.1:" + port + "/CAPS/HTT/REMCAP/" + Token + "/" + capability)) { }
            }
        }

        [Test, Order(4)]
        public async Task TheViewersRangeRequestWorksThroughTheBalancer()
        {
            Assert.That(m_capabilityUrl, Is.Not.Null, "the login test did not run");
            using (HttpClient client = NewClient(TimeSpan.FromSeconds(30)))
            {
                // Both spellings a viewer uses, as Firestorm (slash) and Cool VL Viewer (none) send them.
                foreach (string url in new[] { m_capabilityUrl + "/?texture_id=" + Texture, m_capabilityUrl + "?texture_id=" + Texture })
                {
                    using (HttpResponseMessage head = await Get(client, url, "bytes=0-99"))
                    {
                        Assert.That((int)head.StatusCode, Is.EqualTo(206), url);
                        Assert.That(head.Content.Headers.ContentRange?.From, Is.EqualTo(0));
                        Assert.That(head.Content.Headers.ContentRange?.To, Is.EqualTo(99));
                        Assert.That(head.Content.Headers.ContentRange?.Length, Is.GreaterThan(100));
                        Assert.That((await head.Content.ReadAsByteArrayAsync()).Length, Is.EqualTo(100));
                        Assert.That(head.Content.Headers.ContentType?.MediaType, Is.EqualTo("image/x-j2c"));
                        Assert.That(head.Headers.AcceptRanges, Does.Contain("bytes"));
                    }

                    using (HttpResponseMessage rest = await Get(client, url, "bytes=100-"))
                    {
                        Assert.That((int)rest.StatusCode, Is.EqualTo(206), url);
                        Assert.That(rest.Content.Headers.ContentRange?.From, Is.EqualTo(100));
                    }

                    using (HttpResponseMessage whole = await Get(client, url, null))
                    {
                        Assert.That((int)whole.StatusCode, Is.EqualTo(200), url);
                        Assert.That((await whole.Content.ReadAsByteArrayAsync()).Length, Is.GreaterThan(100));
                    }
                }

                using (HttpResponseMessage unknown = await Get(client, "http://127.0.0.1:" + BalancerPort + "/CAPS/HTT/" + Guid.NewGuid() + "/?texture_id=" + Texture, null))
                    Assert.That((int)unknown.StatusCode, Is.EqualTo(404), "a capability nobody registered");
            }
        }

        [Test, Order(5)]
        public async Task AnInstanceThatIsStoppedAndStartedAgainIsReRegisteredByTheResyncAndTheOtherCarriesTheCapabilityMeanwhile()
        {
            Assert.That(m_capabilityUrl, Is.Not.Null, "the login test did not run");
            using (HttpClient client = NewClient(TimeSpan.FromSeconds(10)))
            {
                string viaBalancer = m_capabilityUrl + "/?texture_id=" + Texture;
                string owner;
                using (HttpResponseMessage first = await Get(client, viaBalancer, "bytes=0-9"))
                    owner = first.Headers.GetValues("X-Aperture-Instance").Single();

                string service = owner == "aperture1" ? "aperture" : "aperture-2";
                int ownerPort = owner == "aperture1" ? FirstInstancePort : SecondInstancePort;
                string other = owner == "aperture1" ? "aperture2" : "aperture1";
                TestContext.Out.WriteLine("The capability is on {0} ({1}, port {2})", owner, service, ownerPort);

                string startedBefore = StartedAt(service);
                Assert.That(Compose(TimeSpan.FromMinutes(2), "stop", "--timeout", "20", service).ExitCode, Is.EqualTo(0));

                // The balancer notices within a few health checks and sends the capability to the other instance, which has it.
                Assert.That(await Eventually(TimeSpan.FromSeconds(40), async () =>
                {
                    using (HttpResponseMessage failover = await TryGet(client, viaBalancer, "bytes=0-9"))
                        return failover != null && (int)failover.StatusCode == 206 && failover.Headers.GetValues("X-Aperture-Instance").Single() == other;
                }), Is.True, "the other instance did not take the capability over.\n" + Logs("aperture-balancer"));

                Assert.That(Compose(TimeSpan.FromMinutes(2), "start", service).ExitCode, Is.EqualTo(0));
                Assert.That(StartedAt(service), Is.Not.EqualTo(startedBefore), "the instance was not restarted");

                // The instance starts with no capabilities. Within a re-sync interval of the region (3 s here) it has this one
                // again: asked directly, not through the balancer.
                Assert.That(await Eventually(TimeSpan.FromSeconds(90), async () =>
                {
                    using (HttpResponseMessage direct = await TryGet(client, "http://127.0.0.1:" + ownerPort + "/CAPS/HTT/" + m_capability + "/?texture_id=" + Texture, "bytes=0-9"))
                        return direct != null && (int)direct.StatusCode == 206;
                }), Is.True, "the restarted instance was not given the capability again by the re-sync.\n" + Logs("region-a") + Logs("region-b") + Logs(service));

                // And the balancer returns the capability to it (the hash is the same), now answered.
                Assert.That(await Eventually(TimeSpan.FromSeconds(40), async () =>
                {
                    using (HttpResponseMessage back = await TryGet(client, viaBalancer, "bytes=0-9"))
                        return back != null && (int)back.StatusCode == 206 && back.Headers.GetValues("X-Aperture-Instance").Single() == owner;
                }), Is.True, "the balancer did not return the capability to " + owner + ".\n" + Logs("aperture-balancer"));
            }
        }

        #region Helpers

        private static async Task<bool> Eventually(TimeSpan limit, Func<Task<bool>> condition)
        {
            DateTime deadline = DateTime.UtcNow + limit;
            while (DateTime.UtcNow < deadline)
            {
                if (await condition())
                    return true;
                await Task.Delay(500);
            }
            return false;
        }

        private static Task<HttpResponseMessage> Get(HttpClient client, string url, string range)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
            if (range != null)
                request.Headers.TryAddWithoutValidation("Range", range);
            return client.SendAsync(request);
        }

        /// <summary>A request that may fail because an instance is down: null then.</summary>
        private static async Task<HttpResponseMessage> TryGet(HttpClient client, string url, string range)
        {
            try
            {
                return await Get(client, url, range);
            }
            catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException)
            {
                return null;
            }
        }

        private static string Member(string name, string value)
        {
            return "<member><name>" + name + "</name><value><string>" + System.Security.SecurityElement.Escape(value) + "</string></value></member>";
        }

        /// <summary>The login a viewer makes; returns the seed capability and the region's port from the answer.</summary>
        private static async Task<(string seed, int simPort)> LogIn(HttpClient client, string first, string last, string password)
        {
            string hash = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(password))).ToLowerInvariant();
            string request = "<?xml version=\"1.0\"?><methodCall><methodName>login_to_simulator</methodName><params><param><value><struct>"
                + Member("first", first) + Member("last", last) + Member("passwd", "$1$" + hash) + Member("start", "last")
                + Member("channel", "containertest") + Member("version", "1") + Member("platform", "Lin") + Member("mac", "00:00:00:00:00:00")
                + Member("id0", "0") + Member("agree_to_tos", "true") + Member("read_critical", "true")
                + "</struct></value></param></params></methodCall>";

            using (HttpResponseMessage response = await client.PostAsync("http://127.0.0.1:" + LoginPort + "/", new StringContent(request, Encoding.UTF8, "text/xml")))
            {
                string body = await response.Content.ReadAsStringAsync();
                Assert.That(Regex.IsMatch(body, @"<name>login</name>\s*<value>\s*<string>true</string>"), Is.True, "The login was refused.\n" + body);

                Match seed = Regex.Match(body, @"<name>seed_capability</name>\s*<value>\s*<string>([^<]+)</string>");
                Match port = Regex.Match(body, @"<name>sim_port</name>\s*<value>\s*<i4>(\d+)</i4>");
                Assert.That(seed.Success && port.Success, Is.True, "No seed capability or port in the login answer.\n" + body);
                return (seed.Groups[1].Value, int.Parse(port.Groups[1].Value));
            }
        }

        private ProcessResult Compose(TimeSpan limit, params string[] arguments)
        {
            List<string> all = new List<string> { "compose", "--env-file", m_envFile, "-p", m_project, "-f", m_composeFile, "-f", m_overlayFile };
            all.AddRange(arguments);
            return Run(limit, "docker", all.ToArray());
        }

        private string Logs(string service = null)
        {
            ProcessResult logs = service == null
                ? Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "100")
                : Compose(TimeSpan.FromMinutes(1), "logs", "--no-color", "--tail", "60", service);
            return "\n--- " + (service ?? "all services") + " ---\n" + Regex.Replace(logs.Output, "\u001b\\[[0-9;?]*[A-Za-z]", string.Empty);
        }

        private string StartedAt(string service)
        {
            string container = Compose(TimeSpan.FromSeconds(30), "ps", "-q", service).Output.Trim();
            return Run(TimeSpan.FromSeconds(30), "docker", "inspect", "--format", "{{.State.StartedAt}}", container).Output.Trim();
        }

        private Dictionary<string, JsonElement> Services()
        {
            ProcessResult ps = Compose(TimeSpan.FromSeconds(30), "ps", "-a", "--format", "json");
            Dictionary<string, JsonElement> services = new Dictionary<string, JsonElement>();

            foreach (string line in ps.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                JsonElement element = JsonDocument.Parse(line).RootElement.Clone();
                IEnumerable<JsonElement> items = element.ValueKind == JsonValueKind.Array ? element.EnumerateArray() : new[] { element };
                foreach (JsonElement item in items)
                    services[item.GetProperty("Service").GetString()] = item;
            }

            return services;
        }

        #endregion
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.GridInit;
using LibreMetaverse;
using NUnit.Framework;
using SkiaSharp;

namespace Halcyon.IntegrationTests.Viewer
{
    /// <summary>
    /// The measurement ADR 0030 asks for ("Fewer hosts for a viewer"): textures and meshes, and the inventory beside them, fetched through the proxy tier with the grid's two host names
    /// (everything on one host and one port, a prefix per listener) and with a port per listener (one host name, a port for Aperture and another for the inventory service), and with
    /// no proxy at all as the baseline, by a client that limits its connections per host and port (<c>MaxConnectionsPerServer</c>: what .NET's HTTP stack, which LibreMetaverse and
    /// this harness use, limits). **Explicit**: it takes a few minutes and its numbers depend on the machine; run it with
    /// <c>dotnet test tests/Halcyon.ViewerTests --filter FullyQualifiedName~TlsLoadMeasurementTests</c> and the test named in the filter runs.
    ///
    /// What it measures and what it does not. It measures one client stack over loopback, with Caddy in a container on the host's network, TLS 1.3 with Caddy's internal certificates,
    /// small and mid-sized assets, and a viewer-like burst: every request started at once, as a viewer entering a busy region does. It says nothing about Firestorm, whose limits and HTTP
    /// stack are its own (the manual check in <c>docs/viewer-validation.md</c> is for that), nor about a wide-area network, where a connection's handshake and slow start cost more than here.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    [Explicit("A measurement, not a test: it takes minutes and its numbers depend on the machine")]
    public class TlsLoadMeasurementTests
    {
        private const string GridHost = "grid.localhost";
        private const int TextureCount = 12, TexturesRequestedEach = 40, MeshCount = 8, MeshesRequestedEach = 20, InventoryRequests = 100, Runs = 5;
        private static readonly int[] Limits = { 2, 8, 32 };

        private static ViewerWorld World { get { return ViewerWorld.Current; } }

        private TestProxy m_twoHosts, m_portPerListener;
        private ViewerSession m_viewer;
        private int m_aperturePortOnProxy, m_inventoryPortOnProxy;
        private Uri m_directTexture, m_directMesh, m_directInventory;
        private List<AssetBase> m_textures = new List<AssetBase>(), m_meshes = new List<AssetBase>();
        private string m_folder;

        private static SKBitmap Noise(int size, Random random)
        {
            SKBitmap bitmap = new SKBitmap(size, size);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    bitmap.SetPixel(x, y, new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
            return bitmap;
        }

        [OneTimeSetUp]
        public async Task StartProxies()
        {
            Assume.That(TestProxy.ResolvesToLoopback(GridHost), GridHost + " does not resolve to the loopback address on this machine");

            Random random = new Random(31);
            for (int i = 0; i < TextureCount; i++)
            {
                using (SKBitmap bitmap = Noise(16, random))
                {
                    AssetBase texture = new AssetBase(UUID.Random(), "measured texture " + i) { Type = (sbyte)AssetType.Texture, Data = J2K.Encode(bitmap, true) };
                    World.Assets.AddAsset(texture, AssetRequestInfo.InternalRequest());
                    m_textures.Add(texture);
                }
            }
            for (int i = 0; i < MeshCount; i++)
            {
                byte[] data = new byte[2 * 1024];
                random.NextBytes(data);
                m_meshes.Add(World.AddAsset(AssetType.Mesh, data, "measured mesh " + i));
            }

            // The capabilities as the region gives them with no proxy: the URLs the proxies are then put in front of.
            // The viewer stays logged in while the burst runs: its capabilities end with its session.
            ViewerAccount account = await World.CreateAccount();
            m_viewer = await ViewerSession.LogIn(World, account);
            IDictionary<string, Uri> caps = await m_viewer.Capabilities("GetTexture", "GetMesh", "InventoryAPIv3");
            m_directTexture = caps["GetTexture"];
            m_directMesh = caps["GetMesh"];
            m_directInventory = caps["InventoryAPIv3"];
            m_folder = (string)((Hashtable)((ArrayList)m_viewer.LoginResponse["inventory-root"])[0])["folder_id"];

            int apertureUpstream = World.AperturePort;
            int inventoryUpstream = new Uri(World.InventoryPublicUrl).Port;

            // Two hosts: one port, a prefix per listener, rendered by the generator of the Compose grid's table.
            m_twoHosts = await TestProxy.Start(new ProxyTable
            {
                GridHost = GridHost,
                RegionHost = "sim.localhost",
                Routes = new[]
                {
                    new ProxyRoute { Name = "aperture", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Aperture, Upstream = "127.0.0.1:" + apertureUpstream, HealthCheck = false },
                    new ProxyRoute { Name = "inventory", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Inventory, Upstream = "127.0.0.1:" + inventoryUpstream, HealthCheck = false, UpstreamHostHeader = true },
                },
            });

            // A port per listener, the layout ADR 0030 started from: one host name and a port for each listener, no prefix.
            int[] ports = ChildProcess.FreeTcpPorts(2);
            m_aperturePortOnProxy = ports[0];
            m_inventoryPortOnProxy = ports[1];
            StringBuilder caddyfile = new StringBuilder();
            caddyfile.Append("{\n\tadmin off\n\tstorage file_system /data/caddy\n\tservers {\n\t\tprotocols h1 h2\n\t}\n\tauto_https disable_redirects\n}\n");
            caddyfile.Append(GridHost + ":" + m_aperturePortOnProxy + " {\n\ttls internal\n\treverse_proxy 127.0.0.1:" + apertureUpstream + "\n}\n");
            caddyfile.Append(GridHost + ":" + m_inventoryPortOnProxy + " {\n\ttls internal\n\treverse_proxy 127.0.0.1:" + inventoryUpstream + " {\n\t\theader_up Host {upstream_hostport}\n\t}\n}\n");
            m_portPerListener = await TestProxy.StartWithCaddyfile(caddyfile.ToString(), m_aperturePortOnProxy);

            // Each proxy has a certificate authority of its own: the client trusts both roots, and nothing else.
            TestTrust.Add(m_twoHosts.Root, m_twoHosts.RootPemPath);
            TestTrust.Add(m_portPerListener.Root, m_portPerListener.RootPemPath);
        }

        [OneTimeTearDown]
        public async Task StopProxies()
        {
            TestTrust.Clear();
            if (m_viewer != null)
                await m_viewer.DisposeAsync();
            if (m_twoHosts != null)
                await m_twoHosts.DisposeAsync();
            if (m_portPerListener != null)
                await m_portPerListener.DisposeAsync();
        }

        private sealed class Layout
        {
            public string Name;
            public Func<Uri, Uri> Rewrite;
        }

        private IEnumerable<Layout> Layouts()
        {
            yield return new Layout { Name = "no proxy (plain http, direct)", Rewrite = u => u };
            yield return new Layout
            {
                Name = "two hosts, one port (https, a prefix per listener)",
                Rewrite = u => new Uri("https://" + GridHost + ":" + m_twoHosts.Port + (u.Port == World.AperturePort ? ProxyPrefixes.Aperture : ProxyPrefixes.Inventory) + u.PathAndQuery),
            };
            yield return new Layout
            {
                Name = "a port per listener (https, one host, no prefix)",
                Rewrite = u => new Uri("https://" + GridHost + ":" + (u.Port == World.AperturePort ? m_aperturePortOnProxy : m_inventoryPortOnProxy) + u.PathAndQuery),
            };
        }

        private async Task<(double TotalMs, double InventoryMeanMs, double TextureMeanMs, double MeshMeanMs)> Burst(Layout layout, int limit)
        {
            HttpClientHandler handler = TestTrust.Handler();
            handler.MaxConnectionsPerServer = limit;
            using (HttpClient client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(2) })
            {
                Uri texture = layout.Rewrite(m_directTexture), mesh = layout.Rewrite(m_directMesh), inventory = layout.Rewrite(m_directInventory);
                List<(string Kind, string Url, byte[] Expected)> work = new List<(string, string, byte[])>();
                for (int round = 0; round < TexturesRequestedEach; round++)
                    foreach (AssetBase t in m_textures)
                        work.Add(("texture", texture.ToString().TrimEnd('/') + "/?texture_id=" + t.FullID, t.Data));
                for (int round = 0; round < MeshesRequestedEach; round++)
                    foreach (AssetBase m in m_meshes)
                        work.Add(("mesh", mesh.ToString().TrimEnd('/') + "/?mesh_id=" + m.FullID, m.Data));
                for (int i = 0; i < InventoryRequests; i++)
                    work.Add(("inventory", inventory.ToString().TrimEnd('/') + "/category/" + m_folder + "/children?depth=1", null));

                // The kinds interleaved, as a viewer's requests are, and the same order every run.
                Random shuffle = new Random(7);
                for (int i = work.Count - 1; i > 0; i--)
                {
                    int j = shuffle.Next(i + 1);
                    (work[i], work[j]) = (work[j], work[i]);
                }

                Stopwatch whole = Stopwatch.StartNew();
                (string Kind, double Ms)[] timings = await Task.WhenAll(work.Select(async w =>
                {
                    Stopwatch one = Stopwatch.StartNew();
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, w.Url))
                    {
                        request.Headers.TryAddWithoutValidation("Accept", "*/*");
                        using (HttpResponseMessage response = await client.SendAsync(request))
                        {
                            byte[] body = await response.Content.ReadAsByteArrayAsync();
                            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), w.Kind + " " + w.Url);
                            if (w.Expected != null)
                                Assert.That(body, Is.EqualTo(w.Expected), w.Kind + " came back whole");
                        }
                    }

                    return (w.Kind, one.Elapsed.TotalMilliseconds);
                }));
                whole.Stop();
                Progress("    slowest per kind (ms): " + string.Join(", ", timings.GroupBy(t => t.Kind).Select(g => g.Key + " " + g.Max(t => t.Ms).ToString("F0"))));

                return (whole.Elapsed.TotalMilliseconds,
                    timings.Where(t => t.Kind == "inventory").Average(t => t.Ms),
                    timings.Where(t => t.Kind == "texture").Average(t => t.Ms),
                    timings.Where(t => t.Kind == "mesh").Average(t => t.Ms));
            }
        }

        /// <summary>A line of progress, to the file named by HALCYON_TLS_MEASURE_LOG when it is set (the test's own output comes only at the end).</summary>
        private static void Progress(string line)
        {
            string path = Environment.GetEnvironmentVariable("HALCYON_TLS_MEASURE_LOG");
            if (!string.IsNullOrEmpty(path))
                System.IO.File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss") + " " + line + "\n");
        }

        private static double Median(IEnumerable<double> values)
        {
            double[] sorted = values.OrderBy(v => v).ToArray();
            return sorted[sorted.Length / 2];
        }

        [Test]
        public async Task TexturesMeshesAndTheInventoryThroughTwoHostsAndThroughAPortPerListener()
        {
            StringBuilder report = new StringBuilder();
            report.AppendLine("Burst: " + TextureCount * TexturesRequestedEach + " texture requests (" + TextureCount + " textures, ~" + (int)m_textures.Average(t => t.Data.Length) + " bytes each), "
                + MeshCount * MeshesRequestedEach + " mesh requests (" + MeshCount + " meshes of 2 KiB), " + InventoryRequests + " inventory requests, all started at once; median of " + Runs + " runs after one warm-up.");
            report.AppendLine("Client: .NET HttpClient, HTTP/1.1, MaxConnectionsPerServer = the limit (per host and port). Times in milliseconds: whole burst / mean inventory request / mean texture request / mean mesh request.");

            foreach (int limit in Limits)
            {
                report.AppendLine();
                report.AppendLine("Connections per host and port: " + limit);
                foreach (Layout layout in Layouts())
                {
                    Progress("limit " + limit + ", " + layout.Name + ": warm-up");
                    await Burst(layout, limit);   // warm-up: JIT, the first handshakes, Caddy's certificate cache
                    List<(double TotalMs, double InventoryMeanMs, double TextureMeanMs, double MeshMeanMs)> runs = new List<(double, double, double, double)>();
                    for (int run = 0; run < Runs; run++)
                    {
                        runs.Add(await Burst(layout, limit));
                        Progress("  run " + run + ": " + runs[run].TotalMs.ToString("F0") + " ms");
                    }

                    report.AppendLine(string.Format("  {0,-58} {1,7:F0} / {2,6:F0} / {3,6:F0} / {4,6:F0}", layout.Name,
                        Median(runs.Select(r => r.TotalMs)), Median(runs.Select(r => r.InventoryMeanMs)), Median(runs.Select(r => r.TextureMeanMs)), Median(runs.Select(r => r.MeshMeanMs))));
                }
            }

            TestContext.Out.WriteLine(report.ToString());
            Console.WriteLine("TLSMEASURE-BEGIN\n" + report + "TLSMEASURE-END");
        }
    }
}

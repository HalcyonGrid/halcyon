using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.GridPages;
using Halcyon.ServiceHost;
using Halcyon.IntegrationTests.Viewer;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Two copies of the grid pages behind one balancer with no affinity (ADR 0032, brief 39 stage 3 item 3): the in-process round-robin proxy of the headless
    /// viewer tests sends each request to the copies in turn. The copies share one content folder, as two containers share a mount. What a balancer makes of
    /// them is the stated bounds: an edit to a page file is seen from both copies within <c>cache_seconds</c>, and the status each works out agrees, each copy
    /// asking the services once per <c>status_cache_seconds</c> whoever asks.
    /// </summary>
    [TestFixture]
    public class GridPagesTwoCopyTests
    {
        private const int CacheSeconds = 2;
        private const int StatusCacheSeconds = 2;

        private string m_content;
        private ServiceApp m_a;
        private ServiceApp m_b;
        private RoundRobinProxy m_proxy;
        private int m_portA;
        private int m_portB;

        [SetUp]
        public void StartTwoCopiesBehindOneBalancer()
        {
            m_content = Path.Combine(Path.GetTempPath(), "halcyon-gridpages-twocopy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_content);
            File.WriteAllText(Path.Combine(m_content, "splash.html"), "<p>content one</p>");

            int[] ports = ChildProcess.FreeTcpPorts(3);
            m_portA = ports[0];
            m_portB = ports[1];
            m_a = StartCopy(m_portA, m_portB);
            m_b = StartCopy(m_portB, m_portA);
            m_proxy = new RoundRobinProxy(ports[2], "http://127.0.0.1:" + m_portA, "http://127.0.0.1:" + m_portB);
        }

        [TearDown]
        public void StopThem()
        {
            m_proxy?.Dispose();
            m_a?.Dispose();
            m_b?.Dispose();
            try
            {
                Directory.Delete(m_content, true);
            }
            catch (IOException)
            {
            }
        }

        /// <summary>A copy that lists both copies' health as the services of the grid, so each copy's status is about the other and about itself.</summary>
        private ServiceApp StartCopy(int port, int otherPort)
        {
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-two-copy-test-token-01",
                ContentDir = m_content,
                GridName = "Two Copies",
                ListenAddress = "127.0.0.1",
                Port = port,
                CacheSeconds = CacheSeconds,
                StatusCacheSeconds = StatusCacheSeconds,
                StatusServices = new[]
                {
                    new StatusServiceEntry("self", "http://127.0.0.1:" + port + "/health/ready"),
                    new StatusServiceEntry("other", "http://127.0.0.1:" + otherPort + "/health/ready"),
                },
            };
            ServiceApp app = ServiceProgram.CreateApp(GridPagesService.Definition, settings);
            app.Start();
            return app;
        }

        private static async Task<string> Get(string url)
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                return await client.GetStringAsync(url);
        }

        private async Task<List<string>> ThroughTheBalancer(string path, int times)
        {
            List<string> answers = new List<string>();
            for (int i = 0; i < times; i++)
                answers.Add(await Get(m_proxy.Url + path));
            return answers;
        }

        [Test]
        public async Task AnEditToAPageFileIsSeenFromBothCopiesWithinTheCacheBound()
        {
            List<string> before = await ThroughTheBalancer("/splash", 10);
            Assert.That(before, Has.All.Contain("content one"));
            Assert.That(m_proxy.Served, Has.All.GreaterThan(0), "the balancer sent requests to both copies");

            File.WriteAllText(Path.Combine(m_content, "splash.html"), "<p>content two</p>");

            // Inside the bound a copy may still show the old page; after it, none may (the bound, plus a margin for the test's own clock).
            await Task.Delay(TimeSpan.FromSeconds(CacheSeconds + 1.5));
            int[] servedBefore = m_proxy.Served;
            List<string> after = await ThroughTheBalancer("/splash", 12);

            Assert.That(after, Has.All.Contain("content two"), "every answer, from either copy, shows the edit");
            int[] servedAfter = m_proxy.Served;
            Assert.That(servedAfter[0] - servedBefore[0], Is.GreaterThan(0), "copy A answered");
            Assert.That(servedAfter[1] - servedBefore[1], Is.GreaterThan(0), "copy B answered");

            // The two copies name the page by the same version, which is what a later brief records as "accepted version X".
            string versionA = Version(await Get("http://127.0.0.1:" + m_portA + "/gridpages/v1/pages"), "splash");
            string versionB = Version(await Get("http://127.0.0.1:" + m_portB + "/gridpages/v1/pages"), "splash");
            Assert.That(versionA, Is.EqualTo(versionB));
        }

        [Test]
        public async Task BothCopiesWorkOutTheSameStatusAndNoticeAServiceThatGoesAway()
        {
            string a = await Get("http://127.0.0.1:" + m_portA + "/gridpages/v1/status");
            string b = await Get("http://127.0.0.1:" + m_portB + "/gridpages/v1/status");

            Assert.That(StatusOf(a), Is.EqualTo("up"), a);
            Assert.That(StatusOf(b), Is.EqualTo("up"), b);

            // Copy B goes away (a rolling update, a crash): copy A sees it within its own bound.
            m_b.Dispose();
            m_b = null;
            string seen = null;
            DateTime deadline = DateTime.UtcNow.AddSeconds(StatusCacheSeconds + 5);
            while (DateTime.UtcNow < deadline)
            {
                seen = await Get("http://127.0.0.1:" + m_portA + "/gridpages/v1/status");
                if (StatusOf(seen) == "degraded")
                    break;
                await Task.Delay(500);
            }

            Assert.That(StatusOf(seen), Is.EqualTo("degraded"), seen);
            Assert.That(seen, Does.Contain("\"name\":\"other\",\"status\":\"down\""));
            Assert.That(seen, Does.Contain("\"name\":\"self\",\"status\":\"up\""));
        }

        private static string StatusOf(string json)
        {
            using (JsonDocument document = JsonDocument.Parse(json))
                return document.RootElement.GetProperty("status").GetString();
        }

        private static string Version(string pagesJson, string name)
        {
            using (JsonDocument document = JsonDocument.Parse(pagesJson))
                return document.RootElement.GetProperty("pages").EnumerateArray().Single(p => p.GetProperty("name").GetString() == name).GetProperty("version").GetString();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>The status over HTTP: the JSON document and the page, with fake services and a fake database (brief 39 stage 1 item 4).</summary>
    [TestFixture]
    public class GridPagesStatusHttpTests
    {
        private TempFolder m_folder;
        private FakeService m_up;
        private FakeService m_unavailable;
        private ServiceApp m_app;
        private string m_baseUrl;

        [SetUp]
        public void Make()
        {
            m_folder = new TempFolder();
            m_up = new FakeService(FakeBehaviour.Healthy);
            m_unavailable = new FakeService(FakeBehaviour.Unavailable);
        }

        [TearDown]
        public async Task Remove()
        {
            m_app?.Dispose();
            await m_up.DisposeAsync();
            await m_unavailable.DisposeAsync();
            m_folder.Dispose();
        }

        private void Start(IEnumerable<StatusServiceEntry> services, Func<CancellationToken, Task<CoreCounts>> counts = null)
        {
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-status-test-token-01",
                ContentDir = m_folder.Path,
                GridName = "Status Grid",
                ListenAddress = "127.0.0.1",
                Port = 0,
                StatusServices = services.ToList(),
            };
            m_app = ServiceProgram.CreateApp(GridPagesService.CreateDefinition(_ => (null, counts)), settings);
            m_app.Start();
            m_baseUrl = m_app.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');
        }

        private static async Task<string> Fetch(string url)
        {
            using (HttpClient client = new HttpClient())
                return await client.GetStringAsync(url);
        }

        [Test]
        public async Task TheStatusDocumentIsTheGoldenShapeWithServicesCountsAndAMessage()
        {
            m_folder.Write("status-message.txt", "Maintenance at 20:00");
            Start(new[] { new StatusServiceEntry("user", m_up.HealthUrl), new StatusServiceEntry("grid", m_unavailable.HealthUrl) }, _ => Task.FromResult(new CoreCounts(2, 1)));

            string body = await Fetch(m_baseUrl + "/gridpages/v1/status");

            using (JsonDocument json = JsonDocument.Parse(body))
            {
                JsonElement root = json.RootElement;
                Assert.That(root.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "version", "status", "message", "services", "regions", "agents", "checkedAt" }));
                Assert.That(root.GetProperty("status").GetString(), Is.EqualTo("degraded"));
                Assert.That(root.GetProperty("message").GetString(), Is.EqualTo("Maintenance at 20:00"));
                Assert.That(root.GetProperty("services").EnumerateArray().Select(s => s.GetProperty("name").GetString() + "=" + s.GetProperty("status").GetString()), Is.EqualTo(new[] { "user=up", "grid=down" }));
                Assert.That(root.GetProperty("services")[0].EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "name", "status" }), "a name and a status and nothing else");
                Assert.That(root.GetProperty("regions").GetProperty("registered").GetInt64(), Is.EqualTo(2));
                Assert.That(root.GetProperty("agents").GetProperty("online").GetInt64(), Is.EqualTo(1));
                Assert.That(root.GetProperty("checkedAt").GetString(), Does.Match("^\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:\\d\\dZ$"));
            }

            GoldenJson.Assert(body, "status");
        }

        [Test]
        public async Task NoHostNameUrlPortOrErrorTextIsInTheJsonOrThePage()
        {
            Start(new[] { new StatusServiceEntry("user", m_up.HealthUrl), new StatusServiceEntry("grid", m_unavailable.HealthUrl), new StatusServiceEntry("ghost", FakeService.NotListening()) });

            foreach (string text in new[] { await Fetch(m_baseUrl + "/gridpages/v1/status"), await Fetch(m_baseUrl + "/status") })
            {
                Assert.That(text, Does.Not.Contain("127.0.0.1"));
                Assert.That(text, Does.Not.Contain("http"));
                Assert.That(text.ToLowerInvariant(), Does.Not.Contain("refused").And.Not.Contain("exception").And.Not.Contain("503"));
            }
        }

        [Test]
        public async Task TheStatusPageNamesTheServicesLabelsTheCountsAndEscapesTheMessage()
        {
            m_folder.Write("status-message.txt", "<b>Back soon</b> & thanks");
            Start(new[] { new StatusServiceEntry("user", m_up.HealthUrl), new StatusServiceEntry("grid", m_unavailable.HealthUrl) }, _ => Task.FromResult(new CoreCounts(2, 0)));

            string page = await Fetch(m_baseUrl + "/status");

            Assert.That(page, Does.Contain("degraded"));
            Assert.That(page, Does.Contain("user"));
            Assert.That(page, Does.Contain("grid"));
            Assert.That(page, Does.Contain("&lt;b&gt;Back soon&lt;/b&gt; &amp; thanks"));
            Assert.That(page, Does.Not.Contain("<b>Back soon</b>"));
            Assert.That(page, Does.Contain("registered"), "the regions count is labelled: a stopped region is still registered");
            Assert.That(page, Does.Contain("approximate"), "and so is the online count");
            Assert.That(page, Does.Not.Contain("<script"));
        }

        [Test]
        public async Task TheStatusPageLeavesTheCountsOutWhenThereAreNone()
        {
            Start(new StatusServiceEntry[0]);

            string page = await Fetch(m_baseUrl + "/status");

            Assert.That(page, Does.Contain("up"));
            Assert.That(page, Does.Not.Contain("registered"));
            Assert.That(page, Does.Not.Contain("approximate"));
        }

        [Test]
        public async Task TheHealthEndpointsStayHealthyWhileEveryPolledServiceIsDown()
        {
            Start(new[] { new StatusServiceEntry("a", m_unavailable.HealthUrl), new StatusServiceEntry("b", FakeService.NotListening()) });

            Assert.That(await Fetch(m_baseUrl + "/gridpages/v1/status"), Does.Contain("\"status\":\"down\""));

            foreach (string path in new[] { "/health/live", "/health/startup", "/health/ready" })
                Assert.That(await Fetch(m_baseUrl + path), Is.EqualTo("{\"status\":\"Healthy\"}"), path + ": a probe looks inside the process only (AGENTS.md rule 10)");
        }

        [Test]
        public async Task AServiceThatHangsDoesNotMakeTheStatusRouteHangPastTheTimeout()
        {
            await using (FakeService hangs = new FakeService(FakeBehaviour.Hangs))
            {
                Start(new[] { new StatusServiceEntry("hangs", hangs.HealthUrl) });

                System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                string body = await Fetch(m_baseUrl + "/gridpages/v1/status");
                watch.Stop();

                Assert.That(body, Does.Contain("\"status\":\"down\""));
                Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(6)));
            }
        }
    }
}

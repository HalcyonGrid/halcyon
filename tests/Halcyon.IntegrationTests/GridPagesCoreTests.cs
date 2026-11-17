using System;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.GridPages;
using Halcyon.ServiceHost;
using NUnit.Framework;
using static Halcyon.IntegrationTests.OfflineTestSupport;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// What the grid pages process reads from the grid's core database (brief 39 decision 5, stage 1 item 4): the registered regions and the two counts,
    /// over the real MySQL, with the real definition in process on a free port. The database is shared by every test of this project, so the assertions are
    /// about the rows this test made (at least these), not about totals.
    /// </summary>
    [TestFixture]
    public class GridPagesCoreTests
    {
        private string m_regionName;
        private string m_regionId;
        private string m_agentId;
        private ServiceApp m_app;
        private string m_baseUrl;

        [SetUp]
        public void Arrange()
        {
            string tag = Guid.NewGuid().ToString("N").Substring(0, 8);
            m_regionId = Guid.NewGuid().ToString();
            m_regionName = "Aaa Pages " + tag;
            long handle = 1000L * 256 * 4294967296L + Math.Abs(tag.GetHashCode());

            // A region that was registered and has stopped: its row stays (only a region that moved deletes it), and nothing listens at its address.
            Sql("INSERT INTO regions (uuid, regionHandle, regionName, serverIP, serverPort, serverURI, locX, locY) VALUES ('" + m_regionId + "', " + handle + ", '" + m_regionName
                + "', '127.0.0.1', 9, 'http://127.0.0.1:9/', 256000, 256000)");

            // An agent the grid marks online, and one it marks offline.
            m_agentId = Guid.NewGuid().ToString();
            InsertAgent(m_agentId, 1);
            InsertAgent(Guid.NewGuid().ToString(), 0);

            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-core-test-token-01",
                ContentDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halcyon-gridpages-none-" + tag),
                GridName = "Core Grid",
                ListenAddress = "127.0.0.1",
                Port = 0,
                CoreConnectionString = HalcyonDatabase.CoreConnectionString,
            };
            m_app = ServiceProgram.CreateApp(GridPagesService.Definition, settings);
            m_app.Start();
            m_baseUrl = m_app.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');
        }

        [TearDown]
        public void Clean()
        {
            m_app?.Dispose();
            Sql("DELETE FROM regions WHERE uuid = '" + m_regionId + "'");
            Sql("DELETE FROM agents WHERE currentRegion = '" + m_regionId + "'");
        }

        private void InsertAgent(string id, int online)
        {
            Sql("INSERT INTO agents (UUID, sessionID, secureSessionID, agentIP, agentPort, agentOnline, loginTime, logoutTime, currentRegion, currentHandle, currentPos) VALUES ('"
                + id + "', '" + Guid.NewGuid() + "', '" + Guid.NewGuid() + "', '127.0.0.1', 1, " + online + ", 1, 1, '" + m_regionId + "', 1, '<1,1,1>')");
        }

        private async Task<string> Fetch(string path)
        {
            using (HttpClient client = new HttpClient())
                return await client.GetStringAsync(m_baseUrl + path);
        }

        [Test]
        public async Task AStoppedRegionIsStillRegisteredAndCountedAndTheOnlineCountIsTheAgentsMarkedOnline()
        {
            using (JsonDocument json = JsonDocument.Parse(await Fetch("/gridpages/v1/status")))
            {
                long registered = json.RootElement.GetProperty("regions").GetProperty("registered").GetInt64();
                long online = json.RootElement.GetProperty("agents").GetProperty("online").GetInt64();

                Assert.That(registered, Is.GreaterThanOrEqualTo(1), "the row of a region that is not running is still a registered region");
                Assert.That(registered, Is.EqualTo(Number("SELECT COUNT(*) FROM regions")).Within(5), "it is a count of the table");
                Assert.That(online, Is.GreaterThanOrEqualTo(1));
                Assert.That(online, Is.EqualTo(Number("SELECT COUNT(*) FROM agents WHERE agentOnline = 1")).Within(5), "and of the agents marked online, not of every agent");
            }
        }

        [Test]
        public async Task TheStatusPageSaysRegisteredAndApproximateAndTheDestinationListLinksTheRegionWithoutCallingItOpen()
        {
            string status = await Fetch("/status");
            string destinations = await Fetch("/destinations");

            Assert.That(status, Does.Contain("Registered regions"));
            Assert.That(status, Does.Contain("(approximate)"));
            Assert.That(destinations, Does.Contain("Regions in this grid"));
            Assert.That(destinations, Does.Contain("secondlife://" + Uri.EscapeDataString(m_regionName) + "/128/128/25"));
            Assert.That(destinations, Does.Contain("may be offline"));
        }

        [Test]
        public async Task ADatabaseThatCannotBeReadLeavesTheCountsOutAndTheStatusStillAnswers()
        {
            m_app.Dispose();
            GridPagesSettings settings = new GridPagesSettings
            {
                Token = "grid-pages-core-test-token-01",
                ContentDir = System.IO.Path.GetTempPath(),
                ListenAddress = "127.0.0.1",
                Port = 0,
                CoreConnectionString = "Server=127.0.0.1;Port=1;Database=none;User ID=x;Password=never-in-a-log;",
            };
            m_app = ServiceProgram.CreateApp(GridPagesService.Definition, settings);
            m_app.Start();
            m_baseUrl = m_app.Addresses.First().Replace("[::]", "127.0.0.1").TrimEnd('/');

            using (JsonDocument json = JsonDocument.Parse(await Fetch("/gridpages/v1/status")))
            {
                Assert.That(json.RootElement.TryGetProperty("regions", out _), Is.False);
                Assert.That(json.RootElement.TryGetProperty("agents", out _), Is.False);
                Assert.That(json.RootElement.GetProperty("status").GetString(), Is.EqualTo("up"));
            }

            Assert.That(await Fetch("/destinations"), Does.Contain("not available"));
        }
    }
}

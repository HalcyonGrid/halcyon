using System;
using System.Collections;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using LibreMetaverse;
using XmlRpcCore;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// A region's public address through the grid (ADR 0030 point 4, handoff brief 31 stage 2), with the real processes: a region with <c>[Network] public_url</c>
    /// registers it (<c>public_uri</c> in <c>simulator_login</c>), the grid server stores it in <c>regions.serverURI</c> and returns it, and the user server hands the viewer
    /// that address for the seed capability in a grid-mode login; a region with none gives today's <c>http://host:port</c>.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class PublicUriGridTests
    {
        private const string Password = "PublicUriPw1";

        private TestGrid m_grid;
        private readonly HttpClient m_http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        [OneTimeSetUp]
        public async Task StartGrid()
        {
            m_grid = await TestGrid.Start();
            // A region refuses a session without an Aperture instance (it is mandatory): the logins below need one.
            await m_grid.StartAperture();
        }

        [OneTimeTearDown]
        public void StopGrid()
        {
            m_grid?.Dispose();
            m_http.Dispose();
        }

        private async Task<(ChildProcess Simulator, int HttpPort, string RegionName, int RegionX, Guid RegionId)> StartRegion(string publicUrl)
        {
            int httpPort = ChildProcess.FreeTcpPort();
            int regionX = TestGrid.UniqueRegionX();
            string regionName = "Public Uri " + regionX;
            Guid regionId = Guid.NewGuid();
            ChildProcess simulator = m_grid.StartSimulator(httpPort, regionId, null, config =>
            {
                if (publicUrl != null)
                {
                    Halcyon.Configuration.IConfig network = config.Configs["Network"] ?? config.AddConfig("Network");
                    network.Set("public_url", publicUrl);
                }
            }, regionX, 1000, regionName);

            await simulator.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));
            await simulator.WaitForOutput("[LOADREGIONS]: Creating Region", TimeSpan.FromSeconds(60));
            return (simulator, httpPort, regionName, regionX, regionId);
        }

        private async Task<string> SeedOfALoginTo(string regionName, ChildProcess simulator)
        {
            string last = WebsiteAccountTests.UniqueSurname();
            UUID id = WebsiteAccountTests.RegisterLikeTheWebsite("Pub", last, Password, "pub-" + last + "@example.org");
            // A returning user: a first login ignores the start location and goes to the default region.
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("UPDATE users SET lastLogin = UNIX_TIMESTAMP() WHERE UUID = @id", connection))
                {
                    command.Parameters.AddWithValue("@id", id.ToString());
                    command.ExecuteNonQuery();
                }
            }

            Hashtable data = new Hashtable
            {
                { "first", "Pub" }, { "last", last },
                { "passwd", "$1$" + Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(Password))).ToLowerInvariant() },
                { "start", "uri:" + regionName + "&128&128&30" }, { "channel", "PublicUriGridTests" }, { "version", "1.0" }, { "platform", "Linux" },
                { "mac", "00:00:00:00:00:00" }, { "id0", "00000000000000000000000000000000" },
            };
            string body = XmlRpcWire.Serialize(new XmlRpcRequest("login_to_simulator", new ArrayList { data }));

            string reply = string.Empty;
            DateTime deadline = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < deadline)
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, m_grid.LoginUri))
                {
                    request.Content = new StringContent(body, Encoding.UTF8, "text/xml");
                    using (HttpResponseMessage response = await m_http.SendAsync(request))
                        reply = await response.Content.ReadAsStringAsync();
                }

                Match seed = Regex.Match(reply, @"<name>seed_capability</name>\s*<value>\s*<string>([^<]+)</string>");
                if (seed.Success)
                    return seed.Groups[1].Value;

                await Task.Delay(1000);
            }

            Assert.Fail("No seed capability in the login reply:\n" + reply + "\n" + m_grid.UserServer.OutputTail() + "\n--- the grid server ---\n" + m_grid.GridServer.OutputTail() + "\n--- the simulator ---\n" + simulator.OutputTail());
            return null;
        }

        private static string StoredServerUri(string regionName)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT serverURI FROM regions WHERE regionName = @name", connection))
                {
                    command.Parameters.AddWithValue("@name", regionName);
                    object value = command.ExecuteScalar();
                    return value == null || value is DBNull ? null : Convert.ToString(value);
                }
            }
        }

        [Test]
        public async Task ARegionWithAPublicUrlGivesTheViewerThatAddressForTheSeedAndTheGridStoresIt()
        {
            var region = await StartRegion("https://sim.example:9443");

            string seed = await SeedOfALoginTo(region.RegionName, region.Simulator);

            Assert.That(seed, Does.StartWith("https://sim.example:9443/CAPS/"), region.Simulator.OutputTail());
            Assert.That(StoredServerUri(region.RegionName), Is.EqualTo("https://sim.example:9443"), "regions.serverURI, which was in the schema and unused until now");
        }

        [Test]
        public async Task ARegionWithAPublicUrlThatHasAPathPrefixGivesTheViewerTheSeedUnderThePrefix()
        {
            var region = await StartRegion("https://sim.example/east");

            string seed = await SeedOfALoginTo(region.RegionName, region.Simulator);

            Assert.That(seed, Does.StartWith("https://sim.example/east/CAPS/"), region.Simulator.OutputTail());
            Assert.That(StoredServerUri(region.RegionName), Is.EqualTo("https://sim.example/east"));
        }

        /// <summary>
        /// A database migrated from the OpenSim lineage may hold the region's own <c>http://ip:port/</c> in <c>regions.serverURI</c>, which the old code never read. The grid server must not hand
        /// it out as <c>public_uri</c> (the map block and the search return stored regions that never register again).
        /// </summary>
        [Test]
        public async Task AStoredLegacyAddressIsNoneAndARealPublicAddressIsKept()
        {
            var region = await StartRegion(null);
            await region.Simulator.WaitForOutput("successfully registered with grid", TimeSpan.FromSeconds(60));
            string host;
            long port;
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("SELECT serverIP, serverHttpPort FROM regions WHERE regionName = @name", connection))
                {
                    command.Parameters.AddWithValue("@name", region.RegionName);
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        Assert.That(reader.Read(), Is.True);
                        host = reader.GetString(0);
                        port = Convert.ToInt64(reader.GetValue(1));
                    }
                }
            }

            MySQLGridData data = new MySQLGridData();
            data.Initialize(HalcyonDatabase.CoreConnectionString);

            SetStoredServerUri(region.RegionName, "http://" + host + ":" + port + "/");
            Assert.That(data.GetProfileByString(region.RegionName).PublicUri, Is.Null, "the region's own legacy address is not a public one");

            SetStoredServerUri(region.RegionName, "https://sim.example/east");
            Assert.That(data.GetProfileByString(region.RegionName).PublicUri, Is.EqualTo("https://sim.example/east"));

            SetStoredServerUri(region.RegionName, "junk with spaces");
            Assert.That(data.GetProfileByString(region.RegionName).PublicUri, Is.Null);
        }

        private static void SetStoredServerUri(string regionName, string value)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand("UPDATE regions SET serverURI = @value WHERE regionName = @name", connection))
                {
                    command.Parameters.AddWithValue("@value", value);
                    command.Parameters.AddWithValue("@name", regionName);
                    command.ExecuteNonQuery();
                }
            }
        }

        [Test]
        public async Task ARegionWithNoPublicUrlGivesTodaysSeedAndTheGridStoresNothing()
        {
            var region = await StartRegion(null);

            string seed = await SeedOfALoginTo(region.RegionName, region.Simulator);

            Assert.That(seed, Does.StartWith("http://").And.Contain(":" + region.HttpPort + "/CAPS/"), region.Simulator.OutputTail());
            Assert.That(seed, Does.Not.Contain("sim.example"));
            Assert.That(StoredServerUri(region.RegionName), Is.Null);
        }

        [Test]
        public async Task ARegionThatCameBackWithoutAPublicUrlClearsItAndTheLoginGoesBackToHttp()
        {
            var first = await StartRegion("https://sim.example:9443");
            Assert.That(await SeedOfALoginTo(first.RegionName, first.Simulator), Does.StartWith("https://sim.example:9443/CAPS/"));
            first.Simulator.Signal(ChildProcess.SigTerm);
            first.Simulator.WaitForExit(TimeSpan.FromSeconds(60));

            // The same name and place again (the grid keeps a region it has heard of), now with no public address: the row is rewritten with none.
            int httpPort = ChildProcess.FreeTcpPort();
            ChildProcess again = m_grid.StartSimulator(httpPort, first.RegionId, null, null, first.RegionX, 1000, first.RegionName);
            await again.WaitForHttp("http://127.0.0.1:" + httpPort + "/health/live", TimeSpan.FromSeconds(120));

            Assert.That(await SeedOfALoginTo(first.RegionName, first.Simulator), Does.StartWith("http://"));
            Assert.That(StoredServerUri(first.RegionName), Is.Null);
        }
    }
}

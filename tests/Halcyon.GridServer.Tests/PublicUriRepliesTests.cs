using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.Framework;
using Halcyon.Grid.GridServer.Modules;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.GridServer.Tests
{
    /// <summary>
    /// What the grid server says about a region's public address (ADR 0030 point 4, handoff brief 31): it reads <c>public_uri</c> from <c>simulator_login</c> into the profile it stores
    /// (<c>regions.serverURI</c>), and returns it as <c>public_uri</c> wherever it also returns <c>sim_ip</c>: the login reply, both lists of neighbours in it, <c>simulator_data_request</c>
    /// (by handle, by UUID and by name), the map block and the region search. A region with none carries no field, and a value that is not a valid address is dropped. The module is run
    /// against a fake data layer; the processes over MySQL are <c>PublicUriGridTests</c> in the integration tests.
    /// </summary>
    [TestFixture]
    public class PublicUriRepliesTests
    {
        private const string Key = "grid-key";

        private sealed class FakeRegions : IRegionProfileService
        {
            public readonly Dictionary<ulong, RegionProfileData> Regions = new Dictionary<ulong, RegionProfileData>();
            public bool RangeQueryFinds = true;
            public RegionProfileData Stored;

            public RegionProfileData GetRegion(UUID uuid) { return Regions.Values.FirstOrDefault(r => r.UUID == uuid); }
            public RegionProfileData GetRegion(ulong handle) { return Regions.TryGetValue(handle, out RegionProfileData r) ? r : null; }
            public RegionProfileData GetRegion(string name) { return Regions.Values.FirstOrDefault(r => r.regionName.StartsWith(name, StringComparison.OrdinalIgnoreCase)); }
            public List<RegionProfileData> GetRegions(uint xmin, uint ymin, uint xmax, uint ymax)
            {
                return RangeQueryFinds ? Regions.Values.Where(r => r.regionLocX >= xmin && r.regionLocX <= xmax && r.regionLocY >= ymin && r.regionLocY <= ymax).ToList() : new List<RegionProfileData>();
            }
            public List<RegionProfileData> GetRegions(string name, int maxNum) { return Regions.Values.Where(r => r.regionName.StartsWith(name, StringComparison.OrdinalIgnoreCase)).Take(maxNum).ToList(); }
            public DataResponse AddUpdateRegion(RegionProfileData sim, RegionProfileData existingSim)
            {
                Stored = sim;
                Regions[sim.regionHandle] = sim;
                return DataResponse.RESPONSE_OK;
            }
            public DataResponse DeleteRegion(string uuid) { return DataResponse.RESPONSE_OK; }
        }

        private sealed class FakeCore : IGridServiceCore
        {
            private readonly BaseHttpServer m_server = new BaseHttpServer(8999, IPAddress.Loopback);
            public T Get<T>() { throw new NotSupportedException(); }
            public void RegisterInterface<T>(T iface) { }
            public bool TryGet<T>(out T iface) { iface = default(T); return false; }
            public BaseHttpServer GetHttpServer() { return m_server; }
        }

        /// <summary>The module with the contact check (the grid server calls the region back over HTTP) left out.</summary>
        private sealed class Module : GridXmlRpcModule
        {
            protected override void ValidateRegionContactable(RegionProfileData sim) { }
        }

        private string m_directory;
        private FakeRegions m_data;
        private Module m_module;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-grid-replies-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            string file = Path.Combine(m_directory, "GridServer_Config.xml");
            File.WriteAllText(file, "<Root><Config default_asset_server=\"http://127.0.0.1:8003/\" asset_send_key=\"k\" asset_recv_key=\"k\" default_user_server=\"http://127.0.0.1:8002/\" "
                + "user_send_key=\"k\" user_recv_key=\"k\" sim_send_key=\"" + Key + "\" sim_recv_key=\"" + Key + "\" database_connect=\"unused\" http_port=\"8001\" "
                + "allow_forceful_banlines=\"TRUE\" allow_region_registration=\"True\" /></Root>");

            m_data = new FakeRegions();
            m_module = new Module();
            m_module.Initialize(m_data, new FakeCore(), new GridConfig("GRID SERVER", file));
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(m_directory, true);
        }

        private static RegionProfileData Region(uint x, string name, string publicUri)
        {
            RegionProfileData region = RegionProfileData.Create(UUID.Random(), name, x, 1000, "10.0.0." + (x % 200), 9001, 9000, 8895, 13, ProductRulesUse.FullUse, null, publicUri);
            region.originUUID = region.UUID;
            return region;
        }

        private static XmlRpcRequest Request(string method, Hashtable data)
        {
            return new XmlRpcRequest(method, new ArrayList { data });
        }

        private static Hashtable Reply(XmlRpcResponse response)
        {
            Assert.That(response.IsFault, Is.False);
            return (Hashtable)response.Value;
        }

        private Hashtable Login(RegionProfileData region, string publicUri, bool send = true)
        {
            Hashtable data = new Hashtable
            {
                ["UUID"] = region.UUID.ToString(), ["originUUID"] = region.UUID.ToString(), ["authkey"] = Key, ["recvkey"] = Key,
                ["sim_ip"] = region.serverHostName, ["sim_port"] = "9001", ["http_port"] = "9000", ["remoting_port"] = "8895",
                ["region_locx"] = region.regionLocX.ToString(), ["region_locy"] = "1000", ["sim_name"] = region.regionName, ["map-image-id"] = UUID.Zero.ToString(),
                ["master_avatar_uuid"] = UUID.Zero.ToString(), ["major_interface_version"] = VersionInfo.MajorInterfaceVersion.ToString(),
            };
            if (send)
                data["public_uri"] = publicUri;
            return Reply(m_module.XmlRpcSimulatorLoginMethod(Request("simulator_login", data), new IPEndPoint(IPAddress.Loopback, 5555)));
        }

        #region simulator_login: the field in, and in the reply

        [Test]
        public void ARegionThatSendsAPublicUriHasItStoredAndGetsItBackInTheLoginReply()
        {
            RegionProfileData region = Region(1000, "A", null);

            Hashtable reply = Login(region, "https://sim.example/east");

            Assert.That(reply.ContainsKey("error"), Is.False, reply.ContainsKey("error") ? (string)reply["error"] : string.Empty);
            Assert.That(m_data.Stored.PublicUri, Is.EqualTo("https://sim.example/east"), "what is written to regions.serverURI");
            Assert.That(reply["public_uri"], Is.EqualTo("https://sim.example/east"));
        }

        [Test]
        public void ARegionThatSendsNoPublicUriHasNoneStoredAndTheLoginReplyHasNoField()
        {
            RegionProfileData region = Region(1000, "A", null);

            Hashtable reply = Login(region, null, send: false);

            Assert.That(reply.ContainsKey("error"), Is.False);
            Assert.That(m_data.Stored.PublicUri, Is.Null);
            Assert.That(reply.ContainsKey("public_uri"), Is.False, "an old region reads exactly what it always did");
        }

        [TestCase("https://user:pw@sim.example")]
        [TestCase("https://sim.example/east/../west")]
        [TestCase("javascript:alert(1)")]
        public void AHostilePublicUriFromARegionIsDroppedBeforeItIsStored(string hostile)
        {
            Hashtable reply = Login(Region(1000, "A", null), hostile);

            Assert.That(reply.ContainsKey("error"), Is.False);
            Assert.That(m_data.Stored.PublicUri, Is.Null);
            Assert.That(reply.ContainsKey("public_uri"), Is.False);
        }

        [Test]
        public void TheNeighboursInTheLoginReplyCarryTheirPublicUriWhenTheRangeQueryFindsThem()
        {
            RegionProfileData next = Region(1001, "Next", "https://next.example/west");
            RegionProfileData plain = Region(999, "Plain", null);
            m_data.Regions[next.regionHandle] = next;
            m_data.Regions[plain.regionHandle] = plain;

            Hashtable reply = Login(Region(1000, "A", null), null, send: false);

            Hashtable[] neighbours = ((ArrayList)reply["neighbours"]).Cast<Hashtable>().ToArray();
            Assert.That(neighbours, Has.Length.EqualTo(2));
            Assert.That(neighbours.Single(n => (string)n["region_locx"] == "1001")["public_uri"], Is.EqualTo("https://next.example/west"));
            Assert.That(neighbours.Single(n => (string)n["region_locx"] == "999").ContainsKey("public_uri"), Is.False);
        }

        [Test]
        public void TheNeighboursInTheLoginReplyCarryTheirPublicUriWhenTheyAreFoundOneByOne()
        {
            m_data.RangeQueryFinds = false;
            RegionProfileData next = Region(1001, "Next", "https://next.example/west");
            m_data.Regions[next.regionHandle] = next;

            Hashtable reply = Login(Region(1000, "A", null), null, send: false);

            Hashtable[] neighbours = ((ArrayList)reply["neighbours"]).Cast<Hashtable>().ToArray();
            Assert.That(neighbours, Has.Length.EqualTo(1));
            Assert.That(neighbours[0]["public_uri"], Is.EqualTo("https://next.example/west"));
        }

        #endregion

        #region The lookups

        [Test]
        public void SimulatorDataRequestReturnsThePublicUriByHandleByUuidAndByName()
        {
            RegionProfileData region = Region(1001, "Next", "https://next.example:9443");
            m_data.Regions[region.regionHandle] = region;

            foreach (Hashtable ask in new[]
            {
                new Hashtable { ["region_handle"] = region.regionHandle.ToString() },
                new Hashtable { ["region_UUID"] = region.UUID.ToString() },
                new Hashtable { ["region_name_search"] = "Next" },
            })
            {
                ask["authkey"] = Key;
                Hashtable reply = Reply(m_module.XmlRpcSimulatorDataRequestMethod(Request("simulator_data_request", ask), new IPEndPoint(IPAddress.Loopback, 5555)));
                Assert.That(reply["public_uri"], Is.EqualTo("https://next.example:9443"), string.Join(",", ask.Keys.Cast<string>()));
                Assert.That(reply["sim_ip"], Is.EqualTo(region.serverHostName));
            }
        }

        [Test]
        public void SimulatorDataRequestForARegionWithNoPublicUriHasNoField()
        {
            RegionProfileData region = Region(1001, "Next", null);
            m_data.Regions[region.regionHandle] = region;

            Hashtable reply = Reply(m_module.XmlRpcSimulatorDataRequestMethod(Request("simulator_data_request", new Hashtable { ["region_handle"] = region.regionHandle.ToString(), ["authkey"] = Key }), new IPEndPoint(IPAddress.Loopback, 5555)));

            Assert.That(reply.ContainsKey("public_uri"), Is.False);
            Assert.That(reply["sim_ip"], Is.EqualTo(region.serverHostName));
        }

        [Test]
        public void TheMapBlockCarriesThePublicUriOfEachRegionThatHasOne()
        {
            RegionProfileData next = Region(1001, "Next", "https://next.example/west");
            RegionProfileData plain = Region(1002, "Plain", null);
            m_data.Regions[next.regionHandle] = next;
            m_data.Regions[plain.regionHandle] = plain;

            Hashtable reply = Reply(m_module.XmlRpcMapBlockMethod(Request("map_block", new Hashtable { ["xmin"] = 1000, ["ymin"] = 1000, ["xmax"] = 1003, ["ymax"] = 1000 }), new IPEndPoint(IPAddress.Loopback, 5555)));

            Hashtable[] blocks = ((ArrayList)reply["sim-profiles"]).Cast<Hashtable>().ToArray();
            Assert.That(blocks, Has.Length.EqualTo(2));
            Assert.That(blocks.Single(b => (string)b["name"] == "Next")["public_uri"], Is.EqualTo("https://next.example/west"));
            Assert.That(blocks.Single(b => (string)b["name"] == "Plain").ContainsKey("public_uri"), Is.False);
        }

        [TestCase(0, 13)]
        [TestCase(1, 21)]
        [TestCase(2, 42)]
        public void TheMapBlockAccessIsAnIntegerOnTheWireNotAnEmptyValue(int maturity, int expectedAccess)
        {
            // access is the region's maturity rating. It was a byte, which the XML-RPC writer emits as an empty value, so a region read 0 for every map block.
            RegionProfileData region = Region(1001, "Next", null);
            region.maturity = (uint)maturity;
            m_data.Regions[region.regionHandle] = region;
            XmlRpcResponse answer = m_module.XmlRpcMapBlockMethod(Request("map_block", new Hashtable { ["xmin"] = 1000, ["ymin"] = 1000, ["xmax"] = 1003, ["ymax"] = 1000 }), new IPEndPoint(IPAddress.Loopback, 5555));

            // what a region receives: the answer written and read again
            Hashtable reply = (Hashtable)XmlRpcWire.DeserializeResponse(XmlRpcWire.Serialize(answer)).Value;
            Hashtable block = ((ArrayList)reply["sim-profiles"]).Cast<Hashtable>().Single();

            Assert.That(block["access"], Is.EqualTo(expectedAccess));
            Assert.That(block["access"], Is.TypeOf<int>());
        }

        [Test]
        public void TheRegionSearchCarriesThePublicUriOfEachRegionThatHasOne()
        {
            RegionProfileData next = Region(1001, "Nextdoor", "https://next.example/west");
            RegionProfileData plain = Region(1002, "Nextplain", null);
            m_data.Regions[next.regionHandle] = next;
            m_data.Regions[plain.regionHandle] = plain;

            Hashtable reply = Reply(m_module.XmlRpcSearchForRegionMethod(Request("search_for_region_by_name", new Hashtable { ["name"] = "Next", ["maxNumber"] = "5" }), new IPEndPoint(IPAddress.Loopback, 5555)));

            Assert.That(reply["numFound"], Is.EqualTo(2));
            int withField = 0;
            for (int i = 0; i < 2; i++)
            {
                if (reply.ContainsKey("region" + i + ".public_uri"))
                {
                    withField++;
                    Assert.That(reply["region" + i + ".public_uri"], Is.EqualTo("https://next.example/west"));
                    Assert.That(reply["region" + i + ".region_name"], Is.EqualTo("Nextdoor"));
                }
            }

            Assert.That(withField, Is.EqualTo(1));
        }

        #endregion
    }
}

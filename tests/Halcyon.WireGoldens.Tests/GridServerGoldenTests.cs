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

namespace Halcyon.WireGoldens.Tests
{
    /// <summary>
    /// The grid server's XML-RPC methods (Golden/methods/grid-*): a region's requests as <c>Send</c> writes them, the grid server's real handlers over a fake data layer, and its answers as
    /// <c>SerializeToUtf8</c> writes them. The shapes are those of the regions' and the message server's calls (<c>OGS1GridServices</c>, <c>MessageRegionModule</c>).
    /// </summary>
    [TestFixture]
    public class GridServerGoldenTests
    {
        private const string Key = "grid-key";

        private sealed class FakeRegions : IRegionProfileService
        {
            public readonly List<RegionProfileData> Regions = new List<RegionProfileData>();
            public RegionProfileData Stored;
            public string Deleted;

            public RegionProfileData GetRegion(UUID uuid) { return Regions.FirstOrDefault(r => r.UUID == uuid); }
            public RegionProfileData GetRegion(ulong handle) { return Regions.FirstOrDefault(r => r.regionHandle == handle); }
            public RegionProfileData GetRegion(string name) { return Regions.FirstOrDefault(r => r.regionName.StartsWith(name, StringComparison.OrdinalIgnoreCase)); }
            public List<RegionProfileData> GetRegions(uint xmin, uint ymin, uint xmax, uint ymax)
            {
                return Regions.Where(r => r.regionLocX >= xmin && r.regionLocX <= xmax && r.regionLocY >= ymin && r.regionLocY <= ymax).OrderBy(r => r.regionLocX).ToList();
            }
            public List<RegionProfileData> GetRegions(string name, int maxNum)
            {
                return Regions.Where(r => r.regionName.StartsWith(name, StringComparison.OrdinalIgnoreCase)).OrderBy(r => r.regionName).Take(maxNum).ToList();
            }
            public DataResponse AddUpdateRegion(RegionProfileData sim, RegionProfileData existingSim)
            {
                Stored = sim;
                Regions.RemoveAll(r => r.regionHandle == sim.regionHandle);
                Regions.Add(sim);
                return DataResponse.RESPONSE_OK;
            }
            public DataResponse DeleteRegion(string uuid) { Deleted = uuid; return DataResponse.RESPONSE_OK; }
        }

        private sealed class FakeCore : IGridServiceCore
        {
            private readonly BaseHttpServer m_server = new BaseHttpServer(8999, IPAddress.Loopback);
            public T Get<T>() { throw new NotSupportedException(); }
            public void RegisterInterface<T>(T iface) { }
            public bool TryGet<T>(out T iface) { iface = default(T); return false; }
            public BaseHttpServer GetHttpServer() { return m_server; }
        }

        private sealed class Module : GridXmlRpcModule
        {
            protected override void ValidateRegionContactable(RegionProfileData sim) { }
        }

        private string m_directory;
        private FakeRegions m_data;
        private Module m_module;
        private GridMessagingModule m_messaging;

        [SetUp]
        public void SetUp()
        {
            Golden.UseTheProcessCulture();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-grid-golden-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            string file = Path.Combine(m_directory, "GridServer_Config.xml");
            File.WriteAllText(file, "<Root><Config default_asset_server=\"http://127.0.0.1:8003/\" asset_send_key=\"k\" asset_recv_key=\"k\" default_user_server=\"http://127.0.0.1:8002/\" "
                + "user_send_key=\"k\" user_recv_key=\"k\" sim_send_key=\"" + Key + "\" sim_recv_key=\"" + Key + "\" database_connect=\"unused\" http_port=\"8001\" "
                + "allow_forceful_banlines=\"TRUE\" allow_region_registration=\"True\" /></Root>");

            m_data = new FakeRegions();
            FakeCore core = new FakeCore();
            GridConfig config = new GridConfig("GRID SERVER", file);
            m_module = new Module();
            m_module.Initialize(m_data, core, config);
            m_messaging = new GridMessagingModule();
            m_messaging.Initialize(m_data, core, config);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private static RegionProfileData Region(string uuid, uint x, uint y, string name, string publicUri)
        {
            RegionProfileData region = RegionProfileData.Create(new UUID(uuid), name, x, y, "10.0.0.1", 9001, 9000, 8895, 13, ProductRulesUse.FullUse, null, publicUri);
            region.originUUID = region.UUID;
            return region;
        }

        private static Hashtable LoginData(RegionProfileData region)
        {
            return new Hashtable
            {
                ["UUID"] = region.UUID.ToString(), ["originUUID"] = region.UUID.ToString(), ["authkey"] = Key, ["recvkey"] = Key,
                ["sim_ip"] = region.serverHostName, ["sim_port"] = "9001", ["http_port"] = "9000", ["remoting_port"] = "8895",
                ["region_locx"] = region.regionLocX.ToString(), ["region_locy"] = region.regionLocY.ToString(), ["sim_name"] = region.regionName,
                ["map-image-id"] = "11111111-1111-1111-1111-111111111111", ["master_avatar_uuid"] = UUID.Zero.ToString(),
                ["major_interface_version"] = VersionInfo.MajorInterfaceVersion.ToString(), ["public_uri"] = "https://sim.example/east",
            };
        }

        private void Seed()
        {
            m_data.Regions.Add(Region("aaaaaaaa-0000-4000-8000-000000000001", 1001, 1000, "Next Door", "https://next.example/west"));
            m_data.Regions.Add(Region("aaaaaaaa-0000-4000-8000-000000000002", 999, 1000, "Café <West> & Sons", null));
        }

        [Test]
        public void SimulatorLogin()
        {
            Seed();
            RegionProfileData self = Region("bbbbbbbb-0000-4000-8000-000000000001", 1000, 1000, "Home", null);
            MethodWire.Serve("grid-simulator_login", "simulator_login", LoginData(self), m_module.XmlRpcSimulatorLoginMethod);
        }

        [Test]
        public void SimulatorLoginRefused()
        {
            Hashtable data = LoginData(Region("bbbbbbbb-0000-4000-8000-000000000001", 1000, 1000, "Home", null));
            data["authkey"] = "wrong";
            MethodWire.Serve("grid-simulator_login-refused", "simulator_login", data, m_module.XmlRpcSimulatorLoginMethod);
        }

        [Test]
        public void SimulatorDataRequestByHandleUuidAndName()
        {
            Seed();
            RegionProfileData next = m_data.Regions[0];
            MethodWire.Serve("grid-simulator_data_request-by-handle", "simulator_data_request",
                new Hashtable { ["region_handle"] = next.regionHandle.ToString() }, m_module.XmlRpcSimulatorDataRequestMethod);
            MethodWire.Serve("grid-simulator_data_request-by-uuid", "simulator_data_request",
                new Hashtable { ["region_UUID"] = next.UUID.ToString(), ["region_handle"] = next.regionHandle.ToString() }, m_module.XmlRpcSimulatorDataRequestMethod);
            MethodWire.Serve("grid-simulator_data_request-unknown", "simulator_data_request",
                new Hashtable { ["region_UUID"] = "cccccccc-0000-4000-8000-000000000009", ["region_handle"] = "1" }, m_module.XmlRpcSimulatorDataRequestMethod);
        }

        [Test]
        public void SimulatorAfterRegionMoved()
        {
            MethodWire.Serve("grid-simulator_after_region_moved", "simulator_after_region_moved",
                new Hashtable { ["UUID"] = "aaaaaaaa-0000-4000-8000-000000000001" }, m_module.XmlRpcDeleteRegionMethod);
            MethodWire.Serve("grid-simulator_after_region_moved-no-uuid", "simulator_after_region_moved", new Hashtable { ["region_handle"] = "1" }, m_module.XmlRpcDeleteRegionMethod);
        }

        [Test]
        public void MapBlock()
        {
            Seed();
            MethodWire.Serve("grid-map_block", "map_block",
                new Hashtable { ["xmin"] = 990, ["ymin"] = 990, ["xmax"] = 1010, ["ymax"] = 1010 }, m_module.XmlRpcMapBlockMethod);
            MethodWire.Serve("grid-map_block-empty", "map_block",
                new Hashtable { ["xmin"] = 1, ["ymin"] = 1, ["xmax"] = 2, ["ymax"] = 2 }, m_module.XmlRpcMapBlockMethod);
        }

        [Test]
        public void SearchForRegionByName()
        {
            Seed();
            MethodWire.Serve("grid-search_for_region_by_name", "search_for_region_by_name",
                new Hashtable { ["name"] = "Nex", ["maxNumber"] = "10" }, m_module.XmlRpcSearchForRegionMethod);
            MethodWire.Serve("grid-search_for_region_by_name-none", "search_for_region_by_name",
                new Hashtable { ["name"] = "Zzz", ["maxNumber"] = "10" }, m_module.XmlRpcSearchForRegionMethod);
            MethodWire.Serve("grid-search_for_region_by_name-fault", "search_for_region_by_name",
                new Hashtable { ["name"] = "Nex" }, m_module.XmlRpcSearchForRegionMethod);
        }

        [Test]
        public void RegisterAndDeregisterMessageServer()
        {
            Hashtable data = new Hashtable { ["uri"] = "http://127.0.0.1:8006/", ["URI"] = "http://127.0.0.1:8006/", ["sendkey"] = "sk", ["recvkey"] = "rk" };
            MethodWire.Serve("grid-register_messageserver", "register_messageserver", data, m_messaging.XmlRPCRegisterMessageServer);
            MethodWire.Serve("grid-deregister_messageserver", "deregister_messageserver", data, m_messaging.XmlRPCDeRegisterMessageServer);
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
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
    /// A region of another interface version is refused by the grid server with the "interface version" message (handoff brief 65 R1). The interface version is the
    /// product's major, so a 0.9.x region (interface 4) registering with a 10.x grid server meets this message, and not a key check or a half-registration: the
    /// check is exact equality and is made before the grid server reads or writes anything.
    /// </summary>
    [TestFixture]
    public class InterfaceVersionTests
    {
        private const string Key = "grid-key";

        /// <summary>A data layer that counts its calls: a refusal on the interface version comes before every read and write.</summary>
        private sealed class CountingRegions : IRegionProfileService
        {
            public int Calls;
            public RegionProfileData GetRegion(UUID uuid) { Calls++; return null; }
            public RegionProfileData GetRegion(ulong handle) { Calls++; return null; }
            public RegionProfileData GetRegion(string name) { Calls++; return null; }
            public List<RegionProfileData> GetRegions(uint xmin, uint ymin, uint xmax, uint ymax) { Calls++; return new List<RegionProfileData>(); }
            public List<RegionProfileData> GetRegions(string name, int maxNum) { Calls++; return new List<RegionProfileData>(); }
            public DataResponse AddUpdateRegion(RegionProfileData sim, RegionProfileData existingSim) { Calls++; return DataResponse.RESPONSE_OK; }
            public DataResponse DeleteRegion(string uuid) { Calls++; return DataResponse.RESPONSE_OK; }
        }

        private sealed class FakeCore : IGridServiceCore
        {
            private readonly BaseHttpServer m_server = new BaseHttpServer(8998, IPAddress.Loopback);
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
        private CountingRegions m_data;
        private Module m_module;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-interface-version-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            string file = Path.Combine(m_directory, "GridServer_Config.xml");
            File.WriteAllText(file, "<Root><Config default_asset_server=\"http://127.0.0.1:8003/\" asset_send_key=\"k\" asset_recv_key=\"k\" default_user_server=\"http://127.0.0.1:8002/\" "
                + "user_send_key=\"k\" user_recv_key=\"k\" sim_send_key=\"" + Key + "\" sim_recv_key=\"" + Key + "\" database_connect=\"unused\" http_port=\"8001\" "
                + "allow_forceful_banlines=\"TRUE\" allow_region_registration=\"True\" /></Root>");
            m_data = new CountingRegions();
            m_module = new Module();
            m_module.Initialize(m_data, new FakeCore(), new GridConfig("GRID SERVER", file));
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(m_directory, true);
        }

        private string LoginError(string interfaceVersion)
        {
            UUID id = UUID.Random();
            Hashtable data = new Hashtable
            {
                ["UUID"] = id.ToString(), ["originUUID"] = id.ToString(), ["authkey"] = Key, ["recvkey"] = Key,
                ["sim_ip"] = "10.0.0.5", ["sim_port"] = "9001", ["http_port"] = "9000", ["remoting_port"] = "8895",
                ["region_locx"] = "1000", ["region_locy"] = "1000", ["sim_name"] = "Old", ["map-image-id"] = UUID.Zero.ToString(),
                ["master_avatar_uuid"] = UUID.Zero.ToString(),
            };
            if (interfaceVersion != null)
                data["major_interface_version"] = interfaceVersion;
            XmlRpcResponse response = m_module.XmlRpcSimulatorLoginMethod(new XmlRpcRequest("simulator_login", new ArrayList { data }), new IPEndPoint(IPAddress.Loopback, 5555));
            Hashtable reply = (Hashtable)response.Value;
            return reply.ContainsKey("error") ? (string)reply["error"] : null;
        }

        [Test]
        public void ARegionAtTheOldInterfaceVersionIsRefusedWithTheInterfaceVersionMessage()
        {
            string error = LoginError("4");

            Assert.That(error, Is.Not.Null, "a region of the old line must not register");
            Assert.That(error, Does.Contain("interface version 4"));
            Assert.That(error, Does.Contain("interface version " + VersionInfo.MajorInterfaceVersion));
            Assert.That(error, Does.Contain(VersionInfo.ShortVersion), "it names the version to change to");
            Assert.That(m_data.Calls, Is.EqualTo(0), "refused before the grid server read or wrote anything");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not a number")]
        [TestCase("11")]
        [TestCase("9")]
        public void AnyOtherInterfaceVersionIsRefusedTheSameWay(string interfaceVersion)
        {
            string error = LoginError(interfaceVersion);

            Assert.That(error, Does.Contain("interface version"));
            Assert.That(m_data.Calls, Is.EqualTo(0));
        }

        [Test]
        public void TheCurrentInterfaceVersionIsNotRefusedForIt()
        {
            string error = LoginError(VersionInfo.MajorInterfaceVersion.ToString());

            Assert.That(error ?? string.Empty, Does.Not.Contain("interface version"));
            Assert.That(m_data.Calls, Is.GreaterThan(0), "it went past the version check to the data layer");
        }
    }
}

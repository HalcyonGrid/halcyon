using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.Framework;
using Halcyon.Grid.GridServer.Modules;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.GridServer.Tests
{
    /// <summary>
    /// Handoff brief 64 follow-up, item 2: the grid server still serves the old REST registration routes <c>POST /sims/&lt;uuid&gt;</c> and <c>POST /regions/&lt;uuid&gt;</c> (nothing in this repository sends to
    /// them), with no key on the request. <c>GridDBService.CheckReservations</c> decided whether the announced region was stored, and decided it the wrong way round: with no reservation it stored the region
    /// when the key the caller supplied was NOT the grid's, and with a reservation it never looked at the supplied key at all. And <c>GET /sims/&lt;uuid&gt;</c> answered with the region's stored send key,
    /// which is the grid's own sim key (the one that lets a region register through <c>simulator_login</c>).
    /// </summary>
    [TestFixture]
    public class RestRegistrationTests
    {
        private const string SimRecv = "grid-sim-recv-key-9876543210";
        private const string SimSend = "grid-sim-send-key-0123456789";

        private sealed class FakePlugin : IGridDataPlugin
        {
            public ReservationData Reservation;
            public readonly List<RegionProfileData> Added = new List<RegionProfileData>();
            public RegionProfileData Stored;

            public void Initialize(string connect) { }
            public RegionProfileData GetProfileByHandle(ulong regionHandle) { return Stored; }
            public RegionProfileData GetProfileByUUID(UUID uuid) { return Stored != null && Stored.UUID == uuid ? Stored : null; }
            public RegionProfileData GetProfileByString(string regionName) { return Stored; }
            public RegionProfileData[] GetProfilesInRange(uint xmin, uint ymin, uint xmax, uint ymax) { return new RegionProfileData[0]; }
            public List<RegionProfileData> GetRegionsByName(string namePrefix, uint maxNum) { return new List<RegionProfileData>(); }
            public bool AuthenticateSim(UUID uuid, ulong regionHandle, string simrecvkey) { return false; }
            public DataResponse AddProfile(RegionProfileData profile) { Added.Add(profile); return DataResponse.RESPONSE_OK; }
            public DataResponse UpdateProfile(RegionProfileData profile) { Added.Add(profile); return DataResponse.RESPONSE_OK; }
            public DataResponse DeleteProfile(string uuid) { return DataResponse.RESPONSE_OK; }
            public ReservationData GetReservationAtPoint(uint x, uint y) { return Reservation; }
        }

        private sealed class FakeCore : IGridServiceCore
        {
            private readonly BaseHttpServer m_server = new BaseHttpServer(8998, IPAddress.Loopback);
            public T Get<T>() { throw new NotSupportedException(); }
            public void RegisterInterface<T>(T iface) { }
            public bool TryGet<T>(out T iface) { iface = default(T); return false; }
            public BaseHttpServer GetHttpServer() { return m_server; }
        }

        private string m_directory;
        private FakePlugin m_plugin;
        private GridConfig m_config;
        private GridDBService m_service;
        private GridRestModule m_module;

        [SetUp]
        public void SetUp()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-grid-rest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            string file = Path.Combine(m_directory, "GridServer_Config.xml");
            File.WriteAllText(file, "<Root><Config default_asset_server=\"http://127.0.0.1:8003/\" asset_send_key=\"k\" asset_recv_key=\"k\" default_user_server=\"http://127.0.0.1:8002/\" "
                + "user_send_key=\"k\" user_recv_key=\"k\" sim_send_key=\"" + SimSend + "\" sim_recv_key=\"" + SimRecv + "\" database_connect=\"unused\" http_port=\"8001\" "
                + "allow_forceful_banlines=\"TRUE\" allow_region_registration=\"True\" /></Root>");
            m_config = new GridConfig("GRID SERVER", file);
            m_plugin = new FakePlugin();
            m_service = new GridDBService();
            typeof(GridDBService).GetField("_plugins", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(m_service, new List<IGridDataPlugin> { m_plugin });
            m_module = new GridRestModule();
            m_module.Initialize(m_service, new FakeCore(), m_config);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(m_directory, true);
        }

        private static RegionProfileData Region()
        {
            return RegionProfileData.Create(UUID.Random(), "Test", 1000, 1000, "10.0.0.1", 9001, 9000, 8895, 13, ProductRulesUse.FullUse, null, null);
        }

        /// <summary>The key the route compares: what the caller put in the request's <c>authkey</c> element, against the grid's sim receive key.</summary>
        private string Register(string suppliedKey, ReservationData reservation)
        {
            m_plugin.Reservation = reservation;
            RegionProfileData sim = Region();
            sim.regionRecvKey = SimRecv;
            System.Xml.XmlDocument doc = new System.Xml.XmlDocument();
            doc.LoadXml("<Root><authkey>" + suppliedKey + "</authkey></Root>");
            return m_service.CheckReservations(sim, doc.FirstChild.ChildNodes[0]);
        }

        [Test]
        public void ANewRegionWithAWrongKeyIsNotStored()
        {
            string answer = Register("a-key-the-attacker-made-up", null);

            Assert.That(m_plugin.Added, Is.Empty, "a region was stored on a key that is not the grid's");
            Assert.That(answer, Is.Not.EqualTo("OK"));
        }

        [Test]
        public void ANewRegionWithTheGridsKeyIsStored()
        {
            string answer = Register(SimRecv, null);

            Assert.That(answer, Is.EqualTo("OK"));
            Assert.That(m_plugin.Added, Has.Count.EqualTo(1));
        }

        [Test]
        public void AReservedPointWithAWrongKeyIsNotStored()
        {
            string answer = Register("a-key-the-attacker-made-up", new ReservationData { gridRecvKey = SimRecv });

            Assert.That(m_plugin.Added, Is.Empty, "a reserved point was taken with no key");
            Assert.That(answer, Is.Not.EqualTo("OK"));
        }

        [Test]
        public void AReservedPointWithAReservationKeyThatDiffersIsNotStoredEvenWithTheGridsKey()
        {
            string answer = Register(SimRecv, new ReservationData { gridRecvKey = "another-reservations-key" });

            Assert.That(m_plugin.Added, Is.Empty);
            Assert.That(answer, Is.Not.EqualTo("OK"));
        }

        [Test]
        public void AReservedPointWithTheGridsKeyAndTheMatchingReservationIsStored()
        {
            string answer = Register(SimRecv, new ReservationData { gridRecvKey = SimRecv });

            Assert.That(answer, Is.EqualTo("OK"));
            Assert.That(m_plugin.Added, Has.Count.EqualTo(1));
        }

        [Test]
        public void ARefusalNamesNoKey()
        {
            string answer = Register("a-key-the-attacker-made-up", new ReservationData { gridRecvKey = "the-reservations-own-secret" });

            Assert.That(answer, Does.Not.Contain("a-key-the-attacker-made-up").And.Not.Contain("the-reservations-own-secret").And.Not.Contain(SimRecv));
        }

        [Test]
        public void TheRouteStoresNothingWhenTheRequestCarriesAWrongKey()
        {
            string body = "<Root><authkey>wrong</authkey><sim><regionname>Invader</regionname><sim_ip>10.9.9.9</sim_ip><sim_port>9000</sim_port><region_locx>1000</region_locx><region_locy>1000</region_locy></sim></Root>";

            string answer = m_module.RestSetSimMethod(body, "/sims/", Guid.NewGuid().ToString(), null, null);

            Assert.That(m_plugin.Added, Is.Empty);
            Assert.That(answer, Is.Not.EqualTo("OK"));
        }

        [Test]
        public void TheGetRouteNeverReturnsAStoredKey()
        {
            RegionProfileData stored = Region();
            stored.regionSendKey = "the-stored-send-key-of-a-region";
            stored.regionRecvKey = "the-stored-recv-key-of-a-region";
            m_plugin.Stored = stored;

            string answer = m_module.RestGetSimMethod(string.Empty, "/sims/", stored.UUID.ToString(), null, null);

            Assert.That(answer, Does.Contain(stored.regionName), "the route still answers about the region");
            Assert.That(answer, Does.Not.Contain("the-stored-send-key-of-a-region").And.Not.Contain("the-stored-recv-key-of-a-region").And.Not.Contain("authkey"));
        }
    }
}

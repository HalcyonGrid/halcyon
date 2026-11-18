using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Communications.OGS1;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// What a region does with a neighbour's <c>public_uri</c> from the grid server (ADR 0030 point 4, handoff brief 31 stage 2): the lookup a teleport makes, the
    /// map block a crossing's neighbours come from and the name search all read it into the region's viewer-facing address, so the seed capability a viewer
    /// is handed for another region is that region's public one; a reply with none (an old grid server, or a region with no <c>public_url</c>) gives today's
    /// <c>http://host:port</c>, and a hostile value is dropped.
    /// </summary>
    [TestFixture]
    public class OGS1PublicUriTests
    {
        private HttpListener m_listener;
        private string m_url;
        private Func<string, Hashtable> m_answer;
        private OGS1GridServices m_services;
        private BaseHttpServer m_server;

        [SetUp]
        public void StartFakeGrid()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            m_url = "http://127.0.0.1:" + port + "/";
            m_listener = new HttpListener();
            m_listener.Prefixes.Add(m_url);
            m_listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (m_listener.IsListening)
                    {
                        HttpListenerContext context = await m_listener.GetContextAsync();
                        string body;
                        using (StreamReader reader = new StreamReader(context.Request.InputStream))
                            body = reader.ReadToEnd();

                        string method = body.Contains("map_block") ? "map_block" : body.Contains("search_for_region_by_name") ? "search_for_region_by_name" : "simulator_data_request";
                        XmlRpcResponse response = new XmlRpcResponse { Value = m_answer(method) };
                        byte[] bytes = XmlRpcWire.SerializeToUtf8(response);
                        context.Response.ContentType = "text/xml";
                        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                        context.Response.Close();
                    }
                }
                catch (Exception)
                {
                    // closed: the test is over
                }
            });

            m_server = new BaseHttpServer(9199, IPAddress.Loopback);
            m_services = new OGS1GridServices(new NetworkServersInfo { GridURL = m_url, GridSendKey = "k", GridRecvKey = "k" }, m_server);
        }

        [TearDown]
        public void StopFakeGrid()
        {
            m_listener.Close();
        }

        private static Hashtable Region(string publicUri)
        {
            Hashtable region = new Hashtable
            {
                ["sim_ip"] = "127.0.0.1", ["sim_port"] = "9001", ["remoting_port"] = "8895", ["http_port"] = "9000", ["region_locx"] = "1001", ["region_locy"] = "1000",
                ["region_UUID"] = Guid.NewGuid().ToString(), ["region_name"] = "Next Door", ["regionHandle"] = "1", ["product"] = "0",
            };
            if (publicUri != null)
                region["public_uri"] = publicUri;
            return region;
        }

        private ulong Handle(uint x, uint y)
        {
            return Util.UIntsToLong(x * 256, y * 256);
        }

        [Test]
        public void ARegionLookupReadsThePublicAddressAndItsSeedIsThatAddress()
        {
            m_answer = method => Region("https://next.example:9443");

            RegionInfo info = m_services.RequestNeighbourInfo(Handle(1001, 1000));

            Assert.That(info, Is.Not.Null);
            Assert.That(info.PublicURI, Is.EqualTo("https://next.example:9443"));
            Assert.That(info.SeedCapabilityUrl("abc"), Is.EqualTo("https://next.example:9443/CAPS/abc0000/"));
            Assert.That(info.InsecurePublicHTTPServerURI, Is.EqualTo("http://127.0.0.1:9000"), "the call from one region to another is on the private address");
        }

        [Test]
        public void ARegionLookupReadsAPublicAddressWithAPathPrefixAndItsSeedCarriesIt()
        {
            m_answer = method => Region("https://next.example/west");

            RegionInfo info = m_services.RequestNeighbourInfo(Handle(1004, 1000));

            Assert.That(info.PublicURI, Is.EqualTo("https://next.example/west"));
            Assert.That(info.SeedCapabilityUrl("abc"), Is.EqualTo("https://next.example/west/CAPS/abc0000/"));
        }

        [Test]
        public void ARegionLookupWithNoPublicAddressGivesTodaysSeed()
        {
            m_answer = method => Region(null);

            RegionInfo info = m_services.RequestNeighbourInfo(Handle(1002, 1000));

            Assert.That(info.PublicURI, Is.Null);
            Assert.That(info.SeedCapabilityUrl("abc"), Is.EqualTo("http://127.0.0.1:9000/CAPS/abc0000/"));
        }

        [TestCase("https://user:pw@next.example")]
        [TestCase("https://next.example/ev%69l")]
        [TestCase("javascript:alert(1)")]
        public void AHostilePublicAddressInAReplyIsDropped(string hostile)
        {
            m_answer = method => Region(hostile);

            RegionInfo info = m_services.RequestNeighbourInfo(Handle(1003, 1000));

            Assert.That(info.PublicURI, Is.Null);
            Assert.That(info.SeedCapabilityUrl("abc"), Is.EqualTo("http://127.0.0.1:9000/CAPS/abc0000/"));
        }

        [Test]
        public void TheMapBlockNeighboursCarryTheirPublicAddress()
        {
            m_answer = method =>
            {
                Hashtable block = Region("https://next.example:9443");
                block["x"] = "1001"; block["y"] = "1000"; block["uuid"] = Guid.NewGuid().ToString();
                return new Hashtable { ["sim-profiles"] = new ArrayList { block } };
            };

            List<SimpleRegionInfo> neighbours = m_services.RequestNeighbours(1000, 1000);

            Assert.That(neighbours, Has.Count.EqualTo(1));
            Assert.That(neighbours[0].PublicHTTPServerURI, Is.EqualTo("https://next.example:9443"));
        }

        [Test]
        public void TheNameSearchCarriesThePublicAddress()
        {
            m_answer = method =>
            {
                Hashtable result = new Hashtable { ["numFound"] = 1 };
                foreach (DictionaryEntry pair in Region("https://next.example:9443"))
                    result["region0." + pair.Key] = pair.Value;
                result["region0.region_locx"] = "1001"; result["region0.region_locy"] = "1000"; result["region0.map_UUID"] = Guid.NewGuid().ToString();
                return result;
            };

            List<RegionInfo> found = m_services.RequestNamedRegions("Next", 5);

            Assert.That(found, Has.Count.EqualTo(1));
            Assert.That(found[0].PublicHTTPServerURI, Is.EqualTo("https://next.example:9443"));
        }
    }
}

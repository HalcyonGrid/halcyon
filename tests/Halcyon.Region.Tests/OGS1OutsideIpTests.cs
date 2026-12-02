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
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A region's <c>outside_ip</c> at registration (ADR 0030 decision 3): an address is sent as it is; a name is resolved by the region, once for each registration, and the literal is sent,
    /// never the name; a name that does not give exactly one IPv4 address stops the registration before the grid server is asked anything. The resolver is a fake: no DNS is used.
    /// </summary>
    [TestFixture]
    public class OGS1OutsideIpTests
    {
        private HttpListener m_listener;
        private string m_url;
        private readonly List<string> m_requests = new List<string>();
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
            m_requests.Clear();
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
                        lock (m_requests)
                            m_requests.Add(body);

                        XmlRpcResponse response = new XmlRpcResponse { Value = new Hashtable { ["allow_forceful_banlines"] = "TRUE" } };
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

            m_server = new BaseHttpServer(9198, IPAddress.Loopback);
            m_services = new OGS1GridServices(new NetworkServersInfo { GridURL = m_url, GridSendKey = "k", GridRecvKey = "k" }, m_server);
        }

        [TearDown]
        public void StopFakeGrid()
        {
            m_listener.Close();
        }

        private static RegionInfo Region(string outsideIpSetting)
        {
            RegionInfo region = new RegionInfo(1000, 1000, new IPEndPoint(IPAddress.Any, 9100), "10.0.0.5");
            region.RegionID = LibreMetaverse.UUID.Random();
            region.RegionName = "Outside Region";
            region.SetOutsideIpSetting(outsideIpSetting);
            return region;
        }

        private static Func<string, IPAddress[]> Answers(params string[] addresses)
        {
            IPAddress[] parsed = Array.ConvertAll(addresses, IPAddress.Parse);
            return name => parsed;
        }

        private string OutsideIpSent()
        {
            string body;
            lock (m_requests)
                body = m_requests[m_requests.Count - 1];
            const string marker = "<name>outside_ip</name>";
            int at = body.IndexOf(marker, StringComparison.Ordinal);
            if (at < 0)
                return null;
            int start = body.IndexOf("<string>", at, StringComparison.Ordinal) + "<string>".Length;
            return body.Substring(start, body.IndexOf("</string>", start, StringComparison.Ordinal) - start);
        }

        [Test]
        public void AnAddressIsSentAsItIsAndNothingIsLookedUp()
        {
            m_services.OutsideIpLookup = name => throw new AssertionException("nothing is looked up for an address");

            m_services.RegisterRegion(Region("203.0.113.9"));

            Assert.That(OutsideIpSent(), Is.EqualTo("203.0.113.9"));
        }

        [Test]
        public void ANameIsResolvedAtRegistrationAndTheLiteralIsSentNeverTheName()
        {
            string asked = null;
            m_services.OutsideIpLookup = name => { asked = name; return new[] { IPAddress.Parse("198.51.100.7") }; };
            RegionInfo region = Region("region-host.example.org");

            m_services.RegisterRegion(region);

            Assert.That(asked, Is.EqualTo("region-host.example.org"));
            Assert.That(OutsideIpSent(), Is.EqualTo("198.51.100.7"));
            lock (m_requests)
                Assert.That(m_requests[0], Does.Not.Contain("region-host.example.org"), "the name is on no message to the grid server");
            Assert.That(region.OutsideIP, Is.EqualTo("198.51.100.7"));
        }

        [Test]
        public void NoSettingSendsNoOutsideIp()
        {
            m_services.OutsideIpLookup = name => throw new AssertionException("nothing is looked up for no setting");

            m_services.RegisterRegion(Region(null));

            Assert.That(OutsideIpSent(), Is.Null);
        }

        [Test]
        public void ARegionBroughtOnlineAgainResolvesTheNameAgainAndSendsTheNewAddress()
        {
            RegionInfo region = Region("region-host.example.org");
            int lookups = 0;
            string next = "198.51.100.7";
            m_services.OutsideIpLookup = name => { lookups++; return new[] { IPAddress.Parse(next) }; };

            m_services.RegisterRegion(region);
            Assert.That(OutsideIpSent(), Is.EqualTo("198.51.100.7"));
            m_services.DeregisterRegion(region);

            next = "198.51.100.99";
            m_services.RegisterRegion(region);

            Assert.That(OutsideIpSent(), Is.EqualTo("198.51.100.99"));
            Assert.That(lookups, Is.EqualTo(2), "one lookup per registration, none while the region runs");
        }

        [TestCase(new string[0], "no IPv4")]
        [TestCase(new[] { "2001:db8::7" }, "no IPv4")]
        [TestCase(new[] { "198.51.100.7", "198.51.100.8" }, "more than one")]
        public void ANameThatIsNotExactlyOneIPv4AddressStopsTheRegistrationBeforeTheGridServerIsAskedAnything(string[] answers, string why)
        {
            m_services.OutsideIpLookup = Answers(answers);

            OutsideIpException e = Assert.Throws<OutsideIpException>(() => m_services.RegisterRegion(Region("region-host.example.org")));

            Assert.That(e.Message, Does.Contain("outside_ip"));
            Assert.That(e.Message, Does.Contain(why));
            Assert.That(e.Message, Does.Not.Contain("region-host.example.org"));
            lock (m_requests)
                Assert.That(m_requests, Is.Empty, "the grid server is not asked");
        }

        [Test]
        public void AFailedResolutionLeavesTheRegionFreeToRegisterAgain()
        {
            RegionInfo region = Region("region-host.example.org");
            m_services.OutsideIpLookup = Answers();
            Assert.Throws<OutsideIpException>(() => m_services.RegisterRegion(region));

            m_services.OutsideIpLookup = Answers("198.51.100.7");
            m_services.RegisterRegion(region);

            Assert.That(OutsideIpSent(), Is.EqualTo("198.51.100.7"));
        }
    }
}

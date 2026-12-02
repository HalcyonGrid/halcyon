using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests.XmlRpc
{
    /// <summary>
    /// <c>public_uri</c> between the grid server and its callers (ADR 0030 point 4, handoff brief 31 stage 2). A region that has a public address sends it in
    /// <c>simulator_login</c>; the grid server stores it and returns it wherever it returns <c>sim_ip</c>. A missing field means today's
    /// <c>http://host:port</c> in both directions, and a value from a peer is held to the rule of <c>[Network] public_url</c>.
    /// </summary>
    [TestFixture]
    public class PublicUriWireTests
    {
        private static RegionProfileData Profile(string publicUri, string host = "sim.internal")
        {
            return RegionProfileData.Create(UUID.Random(), "Test", 1000, 1000, host, 9001, 9000, 8895, 13, ProductRulesUse.FullUse, null, publicUri);
        }

        #region The profile

        [Test]
        public void WithNoPublicAddressTheViewerSeedBaseIsTodaysHttpHostAndPort()
        {
            RegionProfileData profile = Profile(null);

            Assert.That(profile.PublicUri, Is.Null);
            Assert.That(profile.httpServerURI, Is.EqualTo("http://sim.internal:9000/"), "the server-to-server address is unchanged");
            Assert.That(profile.ViewerHttpServerURI, Is.EqualTo("http://sim.internal:9000/"));
            Assert.That(CapsUtil.GetFullCapsSeedURL(profile.ViewerHttpServerURI, "abc"), Is.EqualTo("http://sim.internal:9000/CAPS/abc0000/"));
        }

        [Test]
        public void WithAPublicAddressTheViewerSeedBaseIsItAndTheServerToServerAddressIsNot()
        {
            RegionProfileData profile = Profile("https://sim.example:9443");

            Assert.That(profile.httpServerURI, Is.EqualTo("http://sim.internal:9000/"));
            Assert.That(profile.ViewerHttpServerURI, Is.EqualTo("https://sim.example:9443"));
            Assert.That(CapsUtil.GetFullCapsSeedURL(profile.ViewerHttpServerURI, "abc"), Is.EqualTo("https://sim.example:9443/CAPS/abc0000/"));
        }

        [Test]
        public void AnAddressWithAPathPrefixIsTheSeedBaseAndTheSeedCarriesIt()
        {
            RegionProfileData profile = Profile("https://sim.example/east/");

            Assert.That(profile.PublicUri, Is.EqualTo("https://sim.example/east"));
            Assert.That(CapsUtil.GetFullCapsSeedURL(profile.ViewerHttpServerURI, "abc"), Is.EqualTo("https://sim.example/east/CAPS/abc0000/"));
        }

        [TestCase("https://user:pw@sim.example")]
        [TestCase("https://sim.example/ev%69l")]
        [TestCase("https://sim.example/east/../west")]
        [TestCase("https://sim.example//east")]
        [TestCase("https://sim.example\nhttps://evil.example")]
        [TestCase("javascript:alert(1)")]
        [TestCase("")]
        public void AHostileOrEmptyPublicAddressIsNone(string hostile)
        {
            RegionProfileData profile = Profile(hostile);

            Assert.That(profile.PublicUri, Is.Null);
            Assert.That(profile.ViewerHttpServerURI, Is.EqualTo("http://sim.internal:9000/"));
        }

        /// <summary>
        /// <c>regions.serverURI</c> was in the schema and unused by this code, but a database migrated from the OpenSim lineage may hold the region's own <c>http://ip:port/</c> there. That is not
        /// a public address (it is what the region is reached at on the private network): read from storage it is none, so the map block and the search do not hand it out as <c>public_uri</c>.
        /// </summary>
        [TestCase("http://10.0.0.5:9000/", "10.0.0.5", 9000u)]
        [TestCase("http://10.0.0.5:9000", "10.0.0.5", 9000u)]
        [TestCase("HTTP://Sim.Internal:9000/", "sim.internal", 9000u)]
        public void AStoredValueThatIsTheRegionsOwnLegacyHttpAddressIsNone(string stored, string host, uint port)
        {
            Assert.That(RegionProfileData.ReadStoredPublicUri(stored, host, port), Is.Null);
        }

        [TestCase("https://sim.example:9443", "10.0.0.5", 9000u, "https://sim.example:9443")]
        [TestCase("https://10.0.0.5:9000/", "10.0.0.5", 9000u, "https://10.0.0.5:9000")]
        [TestCase("http://sim.example/east", "10.0.0.5", 9000u, "http://sim.example/east")]
        [TestCase("http://10.0.0.6:9000/", "10.0.0.5", 9000u, "http://10.0.0.6:9000")]
        [TestCase("http://10.0.0.5:9001/", "10.0.0.5", 9000u, "http://10.0.0.5:9001")]
        public void AStoredPublicAddressThatIsNotTheLegacyFormIsKeptNormalized(string stored, string host, uint port, string expected)
        {
            Assert.That(RegionProfileData.ReadStoredPublicUri(stored, host, port), Is.EqualTo(expected));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not a url")]
        [TestCase("https://user:pw@sim.example")]
        public void NothingOrJunkInStorageIsNone(string stored)
        {
            Assert.That(RegionProfileData.ReadStoredPublicUri(stored, "10.0.0.5", 9000u), Is.Null);
        }

        [Test]
        public void ARegionKeepsItsPublicAddressThroughTheProfileAndBack()
        {
            // An address, not a name: ToRegionInfo resolves the host.
            RegionProfileData profile = Profile("https://sim.example:9443", "127.0.0.1");

            Assert.That(profile.ToRegionInfo().PublicURI, Is.EqualTo("https://sim.example:9443"));
            Assert.That(profile.ToRegionInfo().PublicHTTPServerURI, Is.EqualTo("https://sim.example:9443"));
            Assert.That(Profile(null, "127.0.0.1").ToRegionInfo().PublicHTTPServerURI, Is.EqualTo("http://127.0.0.1:9000"));

            RegionInfo region = profile.ToRegionInfo();
            Assert.That(RegionProfileData.FromRegionInfo(region).PublicUri, Is.EqualTo("https://sim.example:9443"));
        }

        #endregion

        #region simulator_data_request, as the user server asks it

        /// <summary>A grid server that answers <c>simulator_data_request</c> with a canned reply.</summary>
        private sealed class FakeGridServer : IDisposable
        {
            private readonly HttpListener m_listener = new HttpListener();

            public FakeGridServer(Hashtable reply)
            {
                TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                int port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                Url = "http://127.0.0.1:" + port + "/";
                m_listener.Prefixes.Add(Url);
                m_listener.Start();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        while (m_listener.IsListening)
                        {
                            HttpListenerContext context = await m_listener.GetContextAsync();
                            using (StreamReader reader = new StreamReader(context.Request.InputStream))
                                reader.ReadToEnd();
                            XmlRpcResponse response = new XmlRpcResponse();
                            response.Value = reply;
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
            }

            public string Url { get; }

            public void Dispose()
            {
                m_listener.Close();
            }
        }

        private static Hashtable GridReply(Action<Hashtable> more)
        {
            Hashtable reply = new Hashtable
            {
                ["region_locx"] = "1000", ["region_locy"] = "1000", ["sim_ip"] = "sim.internal", ["sim_port"] = "9001", ["http_port"] = "9000",
                ["remoting_port"] = "8895", ["region_UUID"] = Guid.NewGuid().ToString(), ["region_name"] = "Test", ["access"] = "13", ["product"] = "0",
            };
            more?.Invoke(reply);
            return reply;
        }

        private static RegionProfileData Ask(Hashtable reply)
        {
            using (FakeGridServer grid = new FakeGridServer(reply))
            {
                RegionProfileData profile = new RegionProfileServiceProxy().RequestSimProfileData(1000UL << 40 | 1000UL << 8, new Uri(grid.Url), "key", "key");
                Assert.That(profile, Is.Not.Null);
                return profile;
            }
        }

        [Test]
        public void TheGridServersPublicUriIsReadIntoTheProfile()
        {
            RegionProfileData profile = Ask(GridReply(r => r["public_uri"] = "https://sim.example:9443"));

            Assert.That(profile.PublicUri, Is.EqualTo("https://sim.example:9443"));
            Assert.That(profile.ViewerHttpServerURI, Is.EqualTo("https://sim.example:9443"));
            Assert.That(profile.httpServerURI, Is.EqualTo("http://sim.internal:9000/"));
        }

        [Test]
        public void TheGridServersPublicUriWithAPathPrefixIsReadIntoTheProfile()
        {
            RegionProfileData profile = Ask(GridReply(r => r["public_uri"] = "https://sim.example/east"));

            Assert.That(profile.ViewerHttpServerURI, Is.EqualTo("https://sim.example/east"));
        }

        [Test]
        public void AnOldGridServersReplyWithNoPublicUriReadsAsTodays()
        {
            RegionProfileData profile = Ask(GridReply(null));

            Assert.That(profile.PublicUri, Is.Null);
            Assert.That(profile.ViewerHttpServerURI, Is.EqualTo("http://sim.internal:9000/"));
        }

        [TestCase("https://user:pw@sim.example")]
        [TestCase("https://sim.example/evil/../path")]
        [TestCase("https://sim.example\nhttps://evil.example")]
        public void AHostilePublicUriInAReplyIsDropped(string hostile)
        {
            RegionProfileData profile = Ask(GridReply(r => r["public_uri"] = hostile));

            Assert.That(profile.PublicUri, Is.Null);
            Assert.That(profile.ViewerHttpServerURI, Is.EqualTo("http://sim.internal:9000/"));
        }

        #endregion
    }
}

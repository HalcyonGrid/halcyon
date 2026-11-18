using System;
using System.Collections;
using System.IO;
using System.Net;
using Halcyon.Configuration;
using Halcyon.Framework.Communications.Capabilities;
using Halcyon.Framework.Servers.HttpServer;
using LibreMetaverse;
using Caps = Halcyon.Framework.Communications.Capabilities.Caps;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// <c>[Network] public_url</c> (ADR 0030, handoff brief 31): the address a viewer is handed for everything the region serves itself, with TLS
    /// terminated by a proxy in front. Unset is today's address, byte for byte; set it replaces the scheme, host and port of every viewer-facing URL and
    /// of no server-to-server one.
    /// </summary>
    [TestFixture]
    public class PublicUrlTests
    {
        private static IConfigSource Source(string network)
        {
            return TomlConfigSource.Parse("[Network]\n" + network, "test");
        }

        #region Validation

        [TestCase("https://sim.example:9443", "https://sim.example:9443")]
        [TestCase("https://sim.example", "https://sim.example")]
        [TestCase("http://127.0.0.1:9000", "http://127.0.0.1:9000")]
        [TestCase("https://sim.example/", "https://sim.example")]
        [TestCase("  https://sim.example:9443  ", "https://sim.example:9443")]
        [TestCase("HTTPS://sim.example:9443", "https://sim.example:9443")]
        [TestCase("https://[2001:db8::1]:9443", "https://[2001:db8::1]:9443")]
        [TestCase("https://sim-1.grid.example.org:443", "https://sim-1.grid.example.org:443")]
        [TestCase("http://region_a:9000", "http://region_a:9000")]
        [TestCase("https://sim.example/east", "https://sim.example/east")]
        [TestCase("https://sim.example/east/", "https://sim.example/east")]
        [TestCase("https://sim.example:9443/east/west", "https://sim.example:9443/east/west")]
        [TestCase("https://sim.example/a.b_c-d~e/Z9", "https://sim.example/a.b_c-d~e/Z9")]
        [TestCase("https://[2001:db8::1]:9443/east", "https://[2001:db8::1]:9443/east")]
        [TestCase("HTTPS://Sim.Example/East", "https://Sim.Example/East")]
        [TestCase("https://sim.example/CAPS", "https://sim.example/CAPS")]
        [TestCase("https://sim.example/lslhttps", "https://sim.example/lslhttps")]
        public void AnAddressWithASchemeAHostAnOptionalPortAndAnOptionalPathPrefixIsAccepted(string text, string expected)
        {
            Assert.That(PublicUrlSetting.TryNormalize(text, out string url, out string reason), Is.True, reason);
            Assert.That(url, Is.EqualTo(expected));
        }

        [TestCase("", "empty")]
        [TestCase("   ", "empty")]
        [TestCase("sim.example:9443", "http or https")]
        [TestCase("sim.example", "http or https")]
        [TestCase("ftp://sim.example", "http or https")]
        [TestCase("https:sim.example", "http or https")]
        [TestCase("//sim.example", "http or https")]
        [TestCase("https://", "host")]
        [TestCase("https://:9443", "host")]
        [TestCase("https://user:s3cret@sim.example", "user name")]
        [TestCase("https://user@sim.example", "user name")]
        [TestCase("https://sim.example@evil.example", "user name")]
        [TestCase("https://sim.example//", "path")]
        [TestCase("https://sim.example//east", "path")]
        [TestCase("https://sim.example/east//west", "path")]
        [TestCase("https://sim.example/east//", "path")]
        [TestCase("https://sim.example/.", "path")]
        [TestCase("https://sim.example/..", "path")]
        [TestCase("https://sim.example/east/./west", "path")]
        [TestCase("https://sim.example/east/../west", "path")]
        [TestCase("https://sim.example/%2e%2e", "path")]
        [TestCase("https://sim.example/ea%73t", "path")]
        [TestCase("https://sim.example/a%20b", "path")]
        [TestCase("https://sim.example/a;b", "path")]
        [TestCase("https://sim.example/a:b", "path")]
        [TestCase("https://sim.example/a,b", "path")]
        [TestCase("https://sim.example/a*b", "path")]
        [TestCase("https://sim.example/a\\b", "path")]
        [TestCase("https://sim.example/a\"b", "path")]
        [TestCase("https://sim.example/\u00e9ast", "path")]
        [TestCase("https://sim.example?x=1", "query")]
        [TestCase("https://sim.example/?x=1", "query")]
        [TestCase("https://sim.example#top", "fragment")]
        [TestCase("https://sim.example/#top", "fragment")]
        [TestCase("https://sim.example:0", "port")]
        [TestCase("https://sim.example:65536", "port")]
        [TestCase("https://sim.example:abc", "port")]
        [TestCase("https://sim.example:", "port")]
        [TestCase("https://sim.example:9443:1", "port")]
        [TestCase("https://[::1", "host")]
        [TestCase("https://sim example", "space")]
        [TestCase("https://sim.\nexample", "space")]
        [TestCase("https://sim.example\t:9443", "space")]
        [TestCase("https://sïm.example", "host")]
        [TestCase("https://sim.example\\", "host")]
        [TestCase("https://sim.example\"", "host")]
        [TestCase("https://sim.example<", "host")]
        public void AnythingElseIsRefusedWithAReason(string text, string reasonContains)
        {
            Assert.That(PublicUrlSetting.TryNormalize(text, out string url, out string reason), Is.False, "accepted: " + url);
            Assert.That(url, Is.Null);
            Assert.That(reason, Does.Contain(reasonContains));
        }

        [Test]
        public void AnOverlongAddressIsRefused()
        {
            Assert.That(PublicUrlSetting.TryNormalize("https://" + new string('a', 250) + ".example", out string url, out string reason), Is.False);
            Assert.That(reason, Does.Contain("255"));
        }

        [Test]
        public void ThePrefixCountsInTheLimitOf255Characters()
        {
            string host = "https://sim.example/";
            Assert.That(PublicUrlSetting.TryNormalize(host + new string('p', 255 - host.Length), out string url, out string reason), Is.True, reason);
            Assert.That(url.Length, Is.EqualTo(255));
            Assert.That(PublicUrlSetting.TryNormalize(host + new string('p', 256 - host.Length), out url, out reason), Is.False);
            Assert.That(reason, Does.Contain("255"));
        }

        [Test]
        public void ARefusalNamesTheKeyAndNeverEchoesTheValue()
        {
            string problem = PublicUrlSetting.Problem(Source("public_url = \"https://user:s3cret@private-host.test\"\n"));

            Assert.That(problem, Does.Contain("[Network] public_url"));
            Assert.That(problem, Does.Not.Contain("s3cret"), "a password put in the wrong place must not reach the log");
            Assert.That(problem, Does.Not.Contain("private-host.test"));
        }

        [TestCase("sim.example:9443")]
        [TestCase("ftp://sim.example")]
        [TestCase("https://")]
        [TestCase("https://user@sim.example")]
        [TestCase("https://sim.example/a//b")]
        [TestCase("https://sim.example/../b")]
        [TestCase("https://sim.example?x=1")]
        [TestCase("https://sim.example#top")]
        [TestCase("https://sim.example:99999")]
        [TestCase("https://sim example")]
        public void EveryRefusedFormIsAFatalProblemThatNamesTheKey(string value)
        {
            string problem = PublicUrlSetting.Problem(Source("public_url = \"" + value + "\"\n"));

            Assert.That(problem, Does.StartWith("[Network] public_url "));
        }

        [TestCase("")]
        [TestCase("public_url = \"\"\n")]
        [TestCase("public_url = \"   \"\n")]
        [TestCase("http_listener_port = 9000\n")]
        public void UnsetOrEmptyIsNotAProblemAndReadsAsNothing(string network)
        {
            Assert.That(PublicUrlSetting.Problem(Source(network)), Is.Null);
            Assert.That(PublicUrlSetting.Read(Source(network)), Is.Null);
        }

        [Test]
        public void ASourceWithNoNetworkSectionIsUnset()
        {
            IConfigSource source = TomlConfigSource.Parse("[Startup]\na = 1\n", "test");

            Assert.That(PublicUrlSetting.Problem(source), Is.Null);
            Assert.That(PublicUrlSetting.Read(source), Is.Null);
        }

        [Test]
        public void AGoodValueIsReadNormalized()
        {
            Assert.That(PublicUrlSetting.Read(Source("public_url = \"https://sim.example:9443/\"\n")), Is.EqualTo("https://sim.example:9443"));
        }

        [Test]
        public void ANetworkServersInfoTakesTheAddress()
        {
            NetworkServersInfo info = new NetworkServersInfo();
            info.loadFromConfiguration(Source("public_url = \"https://sim.example:9443/\"\n"));

            Assert.That(info.PublicUrl, Is.EqualTo("https://sim.example:9443"));
        }

        [Test]
        public void ANetworkServersInfoWithNoAddressHasNone()
        {
            NetworkServersInfo info = new NetworkServersInfo();
            info.loadFromConfiguration(Source("http_listener_port = 9000\n"));

            Assert.That(info.PublicUrl, Is.Null);
        }

        [Test]
        public void ABadAddressIsAConfigurationErrorThatNamesTheKey()
        {
            NetworkServersInfo info = new NetworkServersInfo();

            ConfigException e = Assert.Throws<ConfigException>(() => info.loadFromConfiguration(Source("public_url = \"sim.example\"\n")));
            Assert.That(e.Message, Does.Contain("[Network] public_url"));
        }

        #endregion

        #region The listener hands out the public base, and keeps its own address for the rest

        private static BaseHttpServer Server(string publicUrl)
        {
            BaseHttpServer server = new BaseHttpServer(9000, IPAddress.Loopback);
            server.HostName = "sim.internal";
            server.PublicUrl = publicUrl;
            return server;
        }

        [Test]
        public void WithNoPublicUrlEveryAddressIsWhatItAlwaysWas()
        {
            BaseHttpServer server = Server(null);

            Assert.That(server.ServerURI, Is.EqualTo("http://sim.internal:9000"));
            Assert.That(server.PublicServerURI, Is.EqualTo("http://sim.internal:9000"));
            Assert.That(server.FullHostName, Is.EqualTo("http://sim.internal"));
        }

        [Test]
        public void WithAPublicUrlTheViewerFacingAddressIsItAndTheListenersOwnIsNot()
        {
            BaseHttpServer server = Server("https://sim.example:9443");

            Assert.That(server.PublicServerURI, Is.EqualTo("https://sim.example:9443"));
            Assert.That(server.ServerURI, Is.EqualTo("http://sim.internal:9000"), "llRequestURL and server-to-server callers keep the listener's own address");
            Assert.That(server.FullHostName, Is.EqualTo("http://sim.internal"));
        }

        [Test]
        public void TheSeedResponseCapabilitiesStartWithThePublicAddress()
        {
            BaseHttpServer server = Server("https://sim.example:9443");
            Caps caps = new Caps(server, "abc", UUID.Random(), "Region");
            caps.RegisterHandler("GetObjectCost", new RestStreamHandler("POST", caps.CapsBase + "/cost", (r, p, q, a, b) => String.Empty));
            caps.RegisterHandler("External", "https://assets.example/CAPS/HTT/xyz");

            Hashtable details = caps.CapsHandlers.GetCapsDetails(false);

            Assert.That(details["GetObjectCost"], Is.EqualTo("https://sim.example:9443/CAPS/abc/cost"));
            Assert.That(details["External"], Is.EqualTo("https://assets.example/CAPS/HTT/xyz"), "an external capability is handed out as it was registered");
        }

        [Test]
        public void UnderAPrefixEveryCapabilityOfTheSeedResponseCarriesItInFrontOfItsPath()
        {
            BaseHttpServer server = Server("https://sim.example/east");
            Caps caps = new Caps(server, "abc", UUID.Random(), "Region");
            caps.RegisterHandler("GetObjectCost", new RestStreamHandler("POST", caps.CapsBase + "/cost", (r, p, q, a, b) => String.Empty));

            Assert.That(server.PublicServerURI, Is.EqualTo("https://sim.example/east"));
            Assert.That(server.ServerURI, Is.EqualTo("http://sim.internal:9000"), "the listener's own address knows nothing of the prefix");
            Assert.That(caps.CapsHandlers.GetCapsDetails(false)["GetObjectCost"], Is.EqualTo("https://sim.example/east/CAPS/abc/cost"));
        }

        [Test]
        public void TheSeedResponseCapabilitiesWithNoPublicUrlArePlainHttpOnTheListenersAddress()
        {
            BaseHttpServer server = Server(null);
            Caps caps = new Caps(server, "abc", UUID.Random(), "Region");
            caps.RegisterHandler("GetObjectCost", new RestStreamHandler("POST", caps.CapsBase + "/cost", (r, p, q, a, b) => String.Empty));

            Assert.That(caps.CapsHandlers.GetCapsDetails(false)["GetObjectCost"], Is.EqualTo("http://sim.internal:9000/CAPS/abc/cost"));
        }

        #endregion

        #region A region's address for a viewer, and for another process

        private static RegionInfo Region(string publicUri)
        {
            RegionInfo region = new RegionInfo(1000, 1000, new IPEndPoint(IPAddress.Loopback, 9000), "sim.internal");
            region.HttpPort = 9000;
            region.PublicURI = publicUri;
            return region;
        }

        [Test]
        public void ARegionWithNoPublicAddressHasTodaysSeedAndTodaysServerToServerAddress()
        {
            RegionInfo region = Region(null);

            Assert.That(region.InsecurePublicHTTPServerURI, Is.EqualTo("http://sim.internal:9000"));
            Assert.That(region.PublicHTTPServerURI, Is.EqualTo("http://sim.internal:9000"));
            Assert.That(region.SeedCapabilityUrl("0123"), Is.EqualTo("http://sim.internal:9000/CAPS/01230000/"));
        }

        [Test]
        public void ARegionWithAPublicAddressHandsViewersThatAndKeepsTheServerToServerAddress()
        {
            RegionInfo region = Region("https://sim.example:9443");

            Assert.That(region.InsecurePublicHTTPServerURI, Is.EqualTo("http://sim.internal:9000"), "regions and grid servers keep calling each other here");
            Assert.That(region.PublicHTTPServerURI, Is.EqualTo("https://sim.example:9443"));
            Assert.That(region.SeedCapabilityUrl("0123"), Is.EqualTo("https://sim.example:9443/CAPS/01230000/"));
        }

        [Test]
        public void UnderAPrefixARegionsSeedAndItsRemotePresencesSeedCarryItInFront()
        {
            RegionInfo region = Region("https://sim.example/east");

            Assert.That(region.PublicHTTPServerURI, Is.EqualTo("https://sim.example/east"));
            Assert.That(region.SeedCapabilityUrl("0123"), Is.EqualTo("https://sim.example/east/CAPS/01230000/"));
            Assert.That(new RemotePresenceInfo { CapsPath = "0123", RegionInfo = region }.FullCapsSeedURL, Is.EqualTo("https://sim.example/east/CAPS/01230000/"));
            Assert.That(region.InsecurePublicHTTPServerURI, Is.EqualTo("http://sim.internal:9000"));
        }

        [Test]
        public void APrefixTravelsInTheSnapshotAndTheOsdMapAndAHostileOneDoesNot()
        {
            SimpleRegionInfoSnapshot snapshot = Region("https://sim.example/east").ToSnapshot();
            Assert.That(new SimpleRegionInfo(RoundTrip(snapshot)).PublicHTTPServerURI, Is.EqualTo("https://sim.example/east"));

            LibreMetaverse.StructuredData.OSDMap packed = Region("https://sim.example/east").PackRegionInfoData();
            RegionInfo unpacked = new RegionInfo();
            unpacked.UnpackRegionInfoData(packed);
            Assert.That(unpacked.PublicURI, Is.EqualTo("https://sim.example/east"));

            foreach (string hostile in new[] { "https://sim.example/east/../west", "https://sim.example//east", "https://sim.example/%2e%2e", "https://sim.example/east?x=1" })
            {
                snapshot.PublicURI = hostile;
                Assert.That(new SimpleRegionInfo(snapshot).PublicHTTPServerURI, Is.EqualTo("http://sim.internal:9000"), hostile);
            }
        }

        [Test]
        public void AnEmptyPublicAddressIsNone()
        {
            Assert.That(Region("").PublicHTTPServerURI, Is.EqualTo("http://sim.internal:9000"));
        }

        [Test]
        public void ARemotePresenceHandsTheViewerTheSeedOnThePublicAddress()
        {
            RemotePresenceInfo presence = new RemotePresenceInfo { CapsPath = "0123", RegionInfo = Region("https://sim.example:9443") };
            Assert.That(presence.FullCapsSeedURL, Is.EqualTo("https://sim.example:9443/CAPS/01230000/"));

            presence = new RemotePresenceInfo { CapsPath = "0123", RegionInfo = Region(null) };
            Assert.That(presence.FullCapsSeedURL, Is.EqualTo("http://sim.internal:9000/CAPS/01230000/"));
        }

        [Test]
        public void ACopyOfARegionKeepsItsPublicAddress()
        {
            SimpleRegionInfo copy = new SimpleRegionInfo(Region("https://sim.example:9443"));

            Assert.That(copy.PublicHTTPServerURI, Is.EqualTo("https://sim.example:9443"));
        }

        [Test]
        public void TheAddressTravelsInTheRemotePresenceSnapshotAndAnOldSnapshotReadsAsNone()
        {
            SimpleRegionInfoSnapshot snapshot = Region("https://sim.example:9443").ToSnapshot();
            Assert.That(snapshot.PublicURI, Is.EqualTo("https://sim.example:9443"));
            Assert.That(new SimpleRegionInfo(RoundTrip(snapshot)).PublicHTTPServerURI, Is.EqualTo("https://sim.example:9443"));

            // A region before this change sends no field 12: the receiver falls back to today's address.
            OldSnapshot old = new OldSnapshot { HttpPort = 9000, ExternalHostName = "sim.internal", IPEndPointAddress = "127.0.0.1", IPEndPointPort = 9000, RegionLocX = 1000, RegionLocY = 1000 };
            MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, old);
            stream.Position = 0;
            SimpleRegionInfoSnapshot read = ProtoBuf.Serializer.Deserialize<SimpleRegionInfoSnapshot>(stream);
            Assert.That(read.PublicURI, Is.Null);
            Assert.That(new SimpleRegionInfo(read).PublicHTTPServerURI, Is.EqualTo("http://sim.internal:9000"));

            // And a region with no public address writes none, so the bytes an old region reads are the old bytes.
            Assert.That(Region(null).ToSnapshot().PublicURI, Is.Null);
        }

        [Test]
        public void ARegionInfoPackedForAnotherRegionCarriesTheAddressOnlyWhenThereIsOne()
        {
            Assert.That(Region(null).PackRegionInfoData().ContainsKey("public_uri"), Is.False, "an old region reads exactly what it always did");

            LibreMetaverse.StructuredData.OSDMap packed = Region("https://sim.example:9443").PackRegionInfoData();
            Assert.That(packed["public_uri"].AsString(), Is.EqualTo("https://sim.example:9443"));

            RegionInfo unpacked = new RegionInfo();
            unpacked.UnpackRegionInfoData(packed);
            Assert.That(unpacked.PublicURI, Is.EqualTo("https://sim.example:9443"));
        }

        /// <summary>
        /// A neighbour's public address arrives from a peer (the grid server's reply, another region's snapshot or OSD map) and ends up in a capability a viewer is
        /// handed, so it is held to the same rule as the setting: anything else is dropped and the region reads as today's <c>http://host:port</c>.
        /// </summary>
        [TestCase("https://user:pw@sim.example")]
        [TestCase("https://sim.example/evil/../path")]
        [TestCase("https://sim.example\nhttps://evil.example")]
        [TestCase("https://sim.example?x=1")]
        [TestCase("javascript:alert(1)")]
        [TestCase("ftp://sim.example")]
        [TestCase("https://sim example")]
        public void AHostilePublicAddressFromAPeerIsDropped(string hostile)
        {
            SimpleRegionInfoSnapshot snapshot = Region(null).ToSnapshot();
            snapshot.PublicURI = hostile;
            SimpleRegionInfo fromSnapshot = new SimpleRegionInfo(snapshot);
            Assert.That(fromSnapshot.PublicHTTPServerURI, Is.EqualTo("http://sim.internal:9000"), "snapshot");

            LibreMetaverse.StructuredData.OSDMap packed = Region(null).PackRegionInfoData();
            packed["public_uri"] = LibreMetaverse.StructuredData.OSD.FromString(hostile);
            RegionInfo unpacked = new RegionInfo();
            unpacked.UnpackRegionInfoData(packed);
            Assert.That(unpacked.PublicURI, Is.Null, "OSD map");

            RegionInfo set = new RegionInfo();
            set.PublicURI = hostile;
            Assert.That(set.PublicURI, Is.Null, "setter");
        }

        [Test]
        public void AGoodPublicAddressFromAPeerIsTakenNormalized()
        {
            SimpleRegionInfoSnapshot snapshot = Region(null).ToSnapshot();
            snapshot.PublicURI = "HTTPS://sim.example:9443/";

            Assert.That(new SimpleRegionInfo(snapshot).PublicHTTPServerURI, Is.EqualTo("https://sim.example:9443"));
        }

        private static SimpleRegionInfoSnapshot RoundTrip(SimpleRegionInfoSnapshot snapshot)
        {
            MemoryStream stream = new MemoryStream();
            ProtoBuf.Serializer.Serialize(stream, snapshot);
            stream.Position = 0;
            return ProtoBuf.Serializer.Deserialize<SimpleRegionInfoSnapshot>(stream);
        }

        [ProtoBuf.ProtoContract]
        private class OldSnapshot
        {
            [ProtoBuf.ProtoMember(1)] public uint HttpPort;
            [ProtoBuf.ProtoMember(3)] public string ExternalHostName;
            [ProtoBuf.ProtoMember(4)] public string IPEndPointAddress;
            [ProtoBuf.ProtoMember(5)] public int IPEndPointPort;
            [ProtoBuf.ProtoMember(6)] public uint? RegionLocX;
            [ProtoBuf.ProtoMember(7)] public uint? RegionLocY;
        }

        #endregion
    }
}

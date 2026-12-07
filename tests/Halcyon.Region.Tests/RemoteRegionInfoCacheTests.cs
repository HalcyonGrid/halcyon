using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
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
    /// Review of brief 64b, item 3: the answers the region keeps of the grid server's region lookups are bounded in size and age, and only an answer is kept: a grid that could not be asked (the connection
    /// dropped, a timeout) is asked again next time, never remembered as "no such region".
    /// </summary>
    [TestFixture]
    public class RemoteRegionInfoCacheTests
    {
        private long _now;
        private RemoteRegionInfoCache _cache;

        [SetUp]
        public void SetUp()
        {
            _now = 1000;
            _cache = new RemoteRegionInfoCache(() => _now);
        }

        private static RegionInfo Region(uint x) { return new RegionInfo { RegionLocX = x, RegionLocY = 1000, RegionName = "Region " + x }; }

        [Test]
        public void AFoundRegionIsKeptForFifteenMinutesAndANotFoundForOne()
        {
            _cache.SetFound(1, Region(1));
            _cache.SetNotFound(2);

            _now += 61_000;
            Assert.That(_cache.TryGet(1, out RegionInfo found), Is.EqualTo(RemoteRegionInfoCache.Answer.Found));
            Assert.That(found, Is.Not.Null);
            Assert.That(_cache.TryGet(2, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.Unknown), "a 'no such region' answer is only remembered briefly");

            _now += 15 * 60_000;
            Assert.That(_cache.TryGet(1, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.Unknown));
        }

        [Test]
        public void ANotFoundAnswerIsRemembered()
        {
            _cache.SetNotFound(2);

            Assert.That(_cache.TryGet(2, out RegionInfo info), Is.EqualTo(RemoteRegionInfoCache.Answer.NotFound));
            Assert.That(info, Is.Null);
        }

        [Test]
        public void AFloodOfDistinctHandlesNeverGrowsTheCacheBeyondItsCapacity()
        {
            for (ulong handle = 1; handle <= RemoteRegionInfoCache.Capacity * 3; handle++)
            {
                _now++;
                _cache.SetNotFound(handle);
            }

            Assert.That(_cache.Count, Is.EqualTo(RemoteRegionInfoCache.Capacity));
        }

        [Test]
        public void WhenFullTheExpiredAnswersGoBeforeTheOldestLiveOne()
        {
            _cache.SetFound(7, Region(7));   // the oldest, but alive for fifteen minutes
            for (ulong handle = 100; handle < 100 + RemoteRegionInfoCache.Capacity - 1; handle++)
                _cache.SetNotFound(handle);
            Assert.That(_cache.Count, Is.EqualTo(RemoteRegionInfoCache.Capacity));

            _now += 61_000;   // every 'not found' has expired; the found one has not
            _cache.SetNotFound(5000);

            Assert.That(_cache.TryGet(7, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.Found), "a live answer is not pushed out while expired ones can go");
            Assert.That(_cache.Count, Is.LessThan(RemoteRegionInfoCache.Capacity));
        }

        [Test]
        public void ARegionIsFoundByNameOnlyWhileItsAnswerLives()
        {
            _cache.SetFound(1, Region(1));
            Assert.That(_cache.FindByName("Region 1"), Is.Not.Null);
            Assert.That(_cache.FindByName("Region 2"), Is.Null);

            _now += 16 * 60_000;
            Assert.That(_cache.FindByName("Region 1"), Is.Null);
        }

        [Test]
        public void ARegionThatSpokeIsForgottenWhetherItWasFoundOrNot()
        {
            _cache.SetFound(1, Region(1));
            _cache.SetNotFound(2);

            Assert.That(_cache.Remove(1), Is.True);
            Assert.That(_cache.Remove(2), Is.True);
            Assert.That(_cache.Remove(3), Is.False, "nothing to forget");

            Assert.That(_cache.TryGet(1, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.Unknown));
            Assert.That(_cache.TryGet(2, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.Unknown));
            Assert.That(_cache.FindByName("Region 1"), Is.Null, "the name no longer finds the old address either");
        }

        private static RegionInfo At(uint x, string host, uint port)
        {
            RegionInfo r = Region(x);
            r.ExternalHostName = host;
            r.HttpPort = port;
            return r;
        }

        [Test]
        public void ARefusalDropsTheRefusedAddressOnlyOnceTheGridGaveItAWhileAgo()
        {
            _cache.SetFound(1, At(1, "old.example", 9000));

            _now += 4_000;
            Assert.That(_cache.RemoveIfRefused(1, "old.example", 9000, TimeSpan.FromSeconds(5)), Is.False, "learned four seconds ago: a refusal is the region being down");
            Assert.That(_cache.TryGet(1, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.Found));

            _now += 2_000;
            Assert.That(_cache.RemoveIfRefused(1, "OLD.example", 9000, TimeSpan.FromSeconds(5)), Is.True, "the host compares without regard to case");
            Assert.That(_cache.TryGet(1, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.Unknown));
            Assert.That(_cache.RemoveIfRefused(1, "old.example", 9000, TimeSpan.FromSeconds(5)), Is.False, "nothing left");
        }

        [Test]
        public void ARefusalNeverDropsAnAddressThatIsNotTheOneRefused()
        {
            _cache.SetFound(1, At(1, "new.example", 9001));
            _now += 60_000;

            Assert.That(_cache.RemoveIfRefused(1, "old.example", 9000, TimeSpan.FromSeconds(5)), Is.False, "another call already moved the cache to the new address");
            Assert.That(_cache.RemoveIfRefused(1, "new.example", 9000, TimeSpan.FromSeconds(5)), Is.False, "the same host on another port is another address");
            Assert.That(_cache.TryGet(1, out RegionInfo kept), Is.EqualTo(RemoteRegionInfoCache.Answer.Found));
            Assert.That(kept.HttpPort, Is.EqualTo(9001u));
        }

        [Test]
        public void ARefusalNeverTouchesANoSuchRegionAnswer()
        {
            _cache.SetNotFound(2);
            _now += 30_000;

            Assert.That(_cache.RemoveIfRefused(2, "old.example", 9000, TimeSpan.FromSeconds(5)), Is.False);
            Assert.That(_cache.TryGet(2, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.NotFound));
        }

        [Test]
        public void RemoveIfNotKeepsTheAddressItWasGivenAndDropsAnyOther()
        {
            _cache.SetFound(1, At(1, "known.example", 9000));

            Assert.That(_cache.RemoveIfNot(1, "KNOWN.example", 9000), Is.False);
            Assert.That(_cache.TryGet(1, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.Found));

            Assert.That(_cache.RemoveIfNot(1, "known.example", 9001), Is.True);
            Assert.That(_cache.TryGet(1, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.Unknown));
        }

        [Test]
        public void RemoveIfNotNeverTouchesANoSuchRegionAnswer()
        {
            _cache.SetNotFound(2);

            Assert.That(_cache.RemoveIfNot(2, "known.example", 9000), Is.False);
            Assert.That(_cache.TryGet(2, out _), Is.EqualTo(RemoteRegionInfoCache.Answer.NotFound));
        }

        // ---- the grid services: a failure to ask is not an answer ----------------------------------------------------------------------

        private HttpListener _listener;
        private int _requests;
        private volatile bool _hangUp;
        private volatile bool _notFound;
        private OGS1GridServices _services;

        private void StartFakeGrid()
        {
            _requests = 0;
            _hangUp = false;
            _notFound = false;
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            string url = "http://127.0.0.1:" + port + "/";
            _listener = new HttpListener();
            _listener.Prefixes.Add(url);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (_listener.IsListening)
                    {
                        HttpListenerContext context = await _listener.GetContextAsync();
                        using (StreamReader reader = new StreamReader(context.Request.InputStream))
                            reader.ReadToEnd();
                        Interlocked.Increment(ref _requests);
                        if (_hangUp)
                        {
                            context.Response.Abort();
                            continue;
                        }

                        Hashtable answer = _notFound
                            ? new Hashtable { ["error"] = "Sim not found" }
                            : new Hashtable
                            {
                                ["sim_ip"] = "127.0.0.1", ["sim_port"] = "9001", ["remoting_port"] = "8895", ["http_port"] = "9000", ["region_locx"] = "1001", ["region_locy"] = "1000",
                                ["region_UUID"] = Guid.NewGuid().ToString(), ["region_name"] = "Next Door", ["regionHandle"] = "1", ["product"] = "0",
                            };
                        byte[] bytes = XmlRpcWire.SerializeToUtf8(new XmlRpcResponse { Value = answer });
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
            _services = new OGS1GridServices(new NetworkServersInfo { GridURL = url, GridSendKey = "k", GridRecvKey = "k" }, new BaseHttpServer(9198, IPAddress.Loopback));
        }

        [TearDown]
        public void StopFakeGrid()
        {
            _listener?.Close();
        }

        [Test]
        public void AGridThatCouldNotBeAskedIsAskedAgainNotRememberedAsNoSuchRegion()
        {
            StartFakeGrid();
            ulong handle = Util.UIntsToLong(1001 * 256, 1000 * 256);

            _hangUp = true;
            Assert.That(_services.RequestNeighbourInfo(handle), Is.Null, "the grid did not answer");
            _hangUp = false;

            Assert.That(_services.RequestNeighbourInfo(handle), Is.Not.Null, "the next question goes to the grid again; the failure was not kept");
            Assert.That(_requests, Is.EqualTo(2));
        }

        [Test]
        public void AnAnswerOfNoSuchRegionIsKeptSoTheGridIsNotAskedAgain()
        {
            StartFakeGrid();
            ulong handle = Util.UIntsToLong(1002 * 256, 1000 * 256);

            _notFound = true;
            Assert.That(_services.RequestNeighbourInfo(handle), Is.Null);
            Assert.That(_services.RequestNeighbourInfo(handle), Is.Null);

            Assert.That(_requests, Is.EqualTo(1), "a real answer is remembered (briefly: see the cache's own tests)");
        }
    }
}

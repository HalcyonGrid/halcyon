using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 64 stage b, item 4: the neighbour messages (heartbeat, up, down) are believed for the region handle only. A handle the grid server has not registered is refused, and what the region
    /// keeps and later sends its grid key to is the grid's record of the neighbour, never the host and ports the message names. Before, a forged message made the region POST its grid key to an address the
    /// caller chose.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class NeighbourRegistrationTests
    {
        private const string Key = "key";

        private Scene _scene;
        private SurroundingRegionManager _manager;
        private int _port;
        private HttpClient _http;
        private readonly List<HttpListener> _listeners = new List<HttpListener>();

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateScene(0, 1000, 1000);
            _port = (int)((BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            _manager = _scene.SurroundingRegions;
            _http = new HttpClient();
        }

        [TearDown]
        public void TearDown()
        {
            _http.Dispose();
            foreach (HttpListener listener in _listeners)
                listener.Close();
            SceneHelper.TearDownScene(_scene);
        }

        private static RegionInfo Region(uint x, uint y, string host, uint port)
        {
            return new RegionInfo
            {
                ExternalHostName = host,
                InternalEndPoint = new IPEndPoint(IPAddress.Loopback, 9001),
                HttpPort = port,
                OutsideIP = host,
                RegionID = UUID.Random(),
                RegionLocX = x,
                RegionLocY = y,
            };
        }

        /// <summary>The grid server's records, as the region's lookup sees them.</summary>
        private List<SimpleRegionInfo> _grid;

        private void GridHas(params RegionInfo[] regions)
        {
            _grid = new List<SimpleRegionInfo>(regions);
            _manager.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo>(_grid));
        }

        private async Task<int> Send(string path, RegionInfo claimed)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + _port + path))
            {
                request.Headers.TryAddWithoutValidation("Authorization", Util.GenerateHttpAuthorization(Key));
                request.Content = new ByteArrayContent(OSDParser.SerializeLLSDBinary(claimed.PackRegionInfoData()));
                using (HttpResponseMessage response = await _http.SendAsync(request))
                    return (int)response.StatusCode;
            }
        }

        [Test]
        public async Task AnUpMessageForARegionTheGridDoesNotKnowIsRefusedAndAddsNothing()
        {
            GridHas();

            int status = await Send("/region2/regionup", Region(1001, 1000, "attacker.invalid", 80));

            Assert.That(status, Is.EqualTo(403));
            Assert.That(_manager.GetKnownNeighborCount(), Is.EqualTo(0));
        }

        [Test]
        public async Task AHeartbeatForARegionTheGridDoesNotKnowIsRefusedAndAddsNothing()
        {
            GridHas();

            int status = await Send("/region2/heartbeat", Region(1001, 1000, "attacker.invalid", 80));

            Assert.That(status, Is.EqualTo(403));
            Assert.That(_manager.GetKnownNeighborCount(), Is.EqualTo(0));
        }

        [Test]
        public async Task ARegisteredRegionIsKeptWithTheGridsHostNotTheOneInTheMessage()
        {
            RegionInfo real = Region(1001, 1000, "real-neighbour.example", 9100);
            GridHas(real);

            int status = await Send("/region2/regionup", Region(1001, 1000, "attacker.invalid", 80));

            Assert.That(status, Is.EqualTo(200));
            SimpleRegionInfo kept = _manager.GetKnownNeighborByHandle(real.RegionHandle);
            Assert.That(kept, Is.Not.Null);
            Assert.That(kept.ExternalHostName, Is.EqualTo("real-neighbour.example"));
            Assert.That(kept.HttpPort, Is.EqualTo(9100u));
        }

        [Test]
        public async Task AHeartbeatNeverMovesAKnownNeighbourToAnotherHost()
        {
            RegionInfo real = Region(1001, 1000, "real-neighbour.example", 9100);
            GridHas(real);
            Assert.That(await Send("/region2/regionup", real), Is.EqualTo(200));

            int status = await Send("/region2/heartbeat", Region(1001, 1000, "attacker.invalid", 80));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(_manager.GetKnownNeighborByHandle(real.RegionHandle).ExternalHostName, Is.EqualTo("real-neighbour.example"));
        }

        [Test]
        public async Task ADownMessageForARegionThatIsNotKnownChangesNothing()
        {
            RegionInfo real = Region(1001, 1000, "real-neighbour.example", 9100);
            GridHas(real);
            Assert.That(await Send("/region2/regionup", real), Is.EqualTo(200));
            int changes = 0;
            _manager.OnNeighborStateChange += (n, c) => changes++;

            Assert.That(await Send("/region2/regiondown", Region(1002, 1000, "attacker.invalid", 80)), Is.EqualTo(200));

            Assert.That(changes, Is.EqualTo(0));
            Assert.That(_manager.GetKnownNeighborCount(), Is.EqualTo(1));
        }

        [Test]
        public async Task AMessageAboutTheRegionItselfIsRefused()
        {
            GridHas(Region(1000, 1000, "self.example", 9000));

            Assert.That(await Send("/region2/regionup", Region(1000, 1000, "self.example", 9000)), Is.EqualTo(403));
        }

        [Test]
        public async Task AMessageAboutTheRegionItselfIsRefusedBeforeTheGridIsAsked()
        {
            int queries = 0;
            _manager.Registered = new RegisteredRegions(() => { queries++; return new List<SimpleRegionInfo> { Region(1000, 1000, "self.example", 9000) }; });
            RegionInfo self = Region(1000, 1000, "self.example", 9000);

            Assert.That(await Send("/region2/regionup", self), Is.EqualTo(403));
            Assert.That(await Send("/region2/heartbeat", self), Is.EqualTo(403));
            Assert.That(queries, Is.EqualTo(0), "the region knows its own handle: no question to the grid server");
        }

        [Test]
        public async Task ADownMessageAboutTheRegionItselfIsRefusedLikeTheOthers()
        {
            Assert.That(await Send("/region2/regiondown", Region(1000, 1000, "self.example", 9000)), Is.EqualTo(403));
        }

        [Test]
        public async Task AnUpMessageAboutAKnownNeighbourIsNotAnsweredWithAFreshQueryEveryTime()
        {
            RegionInfo real = Region(1001, 1000, "real-neighbour.example", 9100);
            int queries = 0;
            _manager.Registered = new RegisteredRegions(() => { queries++; return new List<SimpleRegionInfo> { real }; });
            int ups = 0;
            _manager.OnNeighborStateChange += (n, c) => { if (c == NeighborStateChangeType.NeighborUp) ups++; };

            Assert.That(await Send("/region2/regionup", real), Is.EqualTo(200));
            for (int i = 0; i < 20; i++)
                Assert.That(await Send("/region2/regionup", real), Is.EqualTo(200), "answered, as a heartbeat");

            Assert.That(queries, Is.EqualTo(1), "a forged up message about a registered neighbour is not one grid query and one up event each");
            Assert.That(ups, Is.EqualTo(1));
            Assert.That(_manager.GetKnownNeighborByHandle(real.RegionHandle), Is.Not.Null);
        }

        [Test]
        public async Task ANeighbourThatRegistersAfterTheLastLookupIsStillFoundWhenItAnnouncesItself()
        {
            RegionInfo early = Region(1001, 1000, "early.example", 9100);
            RegionInfo late = Region(999, 1000, "late.example", 9101);
            GridHas(early);
            Assert.That(await Send("/region2/regionup", early), Is.EqualTo(200), "a lookup is made now");

            GridHas(early, late);   // the other neighbour registers, then announces itself

            Assert.That(await Send("/region2/regionup", late), Is.EqualTo(200), "regions come up in any order");
            Assert.That(_manager.GetKnownNeighborCount(), Is.EqualTo(2));
        }

        [Test]
        public async Task AGridThatCannotBeAskedRefusesEveryMessage()
        {
            _manager.Registered = new RegisteredRegions(() => throw new TimeoutException("down"));

            Assert.That(await Send("/region2/regionup", Region(1001, 1000, "real-neighbour.example", 9100)), Is.EqualTo(403));
            Assert.That(_manager.GetKnownNeighborCount(), Is.EqualTo(0));
        }

        private HttpListener Listen(out int port)
        {
            // A port nothing holds: the listener takes one the scene helper finds free.
            for (int attempt = 0; attempt < 20; attempt++)
            {
                port = TestPorts.Free();
                HttpListener listener = new HttpListener();
                listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
                try
                {
                    listener.Start();
                    _listeners.Add(listener);
                    return listener;
                }
                catch (HttpListenerException)
                {
                    listener.Close();
                }
            }
            throw new InvalidOperationException("no free port");
        }

        [Test]
        public async Task AForgedNeighbourNeverReceivesTheGridKeyAndTheRealOneDoes()
        {
            HttpListener attacker = Listen(out int attackerPort);
            HttpListener real = Listen(out int realPort);
            List<string> attackerGot = new List<string>();
            List<string> realGot = new List<string>();
            ManualResetEventSlim realSeen = new ManualResetEventSlim();
            _ = Task.Run(async () => { try { while (true) { HttpListenerContext c = await attacker.GetContextAsync(); attackerGot.Add(c.Request.Headers["Authorization"]); c.Response.Close(); } } catch { } });
            _ = Task.Run(async () => { try { while (true) { HttpListenerContext c = await real.GetContextAsync(); realGot.Add(c.Request.Headers["Authorization"]); realSeen.Set(); c.Response.Close(); } } catch { } });

            GridHas(Region(1001, 1000, "127.0.0.1", (uint)realPort));
            Assert.That(await Send("/region2/regionup", Region(1001, 1000, "127.0.0.1", (uint)attackerPort)), Is.EqualTo(200));
            Assert.That(await Send("/region2/regionup", Region(1002, 1000, "127.0.0.1", (uint)attackerPort)), Is.EqualTo(403), "not registered");

            _manager.SendRegionUpToNeighbors();
            Assert.That(realSeen.Wait(5000), Is.True, "the registered neighbour is told");

            Assert.That(attackerGot, Is.Empty, "the address a forged message named is never called");
            Assert.That(realGot, Has.Count.EqualTo(1));
            Assert.That(realGot[0], Is.EqualTo(Util.GenerateHttpAuthorization(Key)));
        }
    }
}

using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.Communications.OGS1;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Data.Thoosa.Engines;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Region.Framework.Scenes.Serialization;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// A region that moves to another process or port keeps its handle and gets a new address, and a neighbour that remembered the old one (the lookup cache keeps a found region for 15 minutes) called a port nobody
    /// listened on: child agent updates and agent deletes went nowhere, and the region entered kept a ghost child. The cache now forgets a region's address when the region says it is up (up message,
    /// heartbeat) or down, and when a call to the address is refused, and the grid server is asked again.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class RegionMovedAddressTests
    {
        private const uint NeighbourX = 1100;
        private const uint NeighbourY = 1000;
        private static readonly ulong NeighbourHandle = Util.UIntsToLong(NeighbourX * 256, NeighbourY * 256);

        private Scene _scene;
        private ushort _port;
        private long _clock;

        // the grid server: answers the lookup by handle with whatever port the neighbour is "registered" on now
        private HttpListener _gridListener;
        private int _gridQuestions;
        private volatile int _registeredHttpPort;
        private OGS1GridServices _services;

        [SetUp]
        public void SetUp()
        {
            _clock = 1_000_000;
            _gridQuestions = 0;
            _regionCalls = 0;
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _port = (ushort)((BaseHttpServer)_scene.CommsManager.HttpServer).Port;
            _scene.SurroundingRegions.Registered = SurroundingRegionManagerTests.TestGridView(_port);
            StartGrid();
            ((TestCommunicationsManager)_scene.CommsManager).UseGridService(_services);
        }

        [TearDown]
        public void TearDown()
        {
            _gridListener?.Close();
            _region?.Close();
            SceneHelper.TearDownScene(_scene);
        }

        private void StartGrid()
        {
            int gridPort = TestPorts.Free();
            string url = "http://127.0.0.1:" + gridPort + "/";
            _gridListener = new HttpListener();
            _gridListener.Prefixes.Add(url);
            _gridListener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (_gridListener.IsListening)
                    {
                        HttpListenerContext context = await _gridListener.GetContextAsync();
                        using (StreamReader reader = new StreamReader(context.Request.InputStream))
                            reader.ReadToEnd();
                        Interlocked.Increment(ref _gridQuestions);
                        Hashtable answer = new Hashtable
                        {
                            ["sim_ip"] = "127.0.0.1", ["sim_port"] = "9001", ["remoting_port"] = "8895", ["http_port"] = _registeredHttpPort.ToString(),
                            ["region_locx"] = NeighbourX.ToString(), ["region_locy"] = NeighbourY.ToString(),
                            ["region_UUID"] = Guid.NewGuid().ToString(), ["region_name"] = "Next Door", ["regionHandle"] = NeighbourHandle.ToString(), ["product"] = "0",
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
            _services = new OGS1GridServices(new NetworkServersInfo { GridURL = url, GridSendKey = "k", GridRecvKey = "k" }, new BaseHttpServer(9199, IPAddress.Loopback), () => Volatile.Read(ref _clock));
        }

        private uint AddressOfNeighbour()
        {
            RegionInfo info = _services.RequestNeighbourInfo(NeighbourHandle);
            Assert.That(info, Is.Not.Null);
            return info.HttpPort;
        }

        // ---- the announcement: the moved region says it is up (or alive, or gone) ----------------------------------------------------------

        private void Announce(string kind, ushort httpPort)
        {
            RegionInfo info = new RegionInfo
            {
                ExternalHostName = "127.0.0.1",
                InternalEndPoint = new IPEndPoint(IPAddress.Loopback, 9001),
                HttpPort = httpPort,
                OutsideIP = "127.0.0.1",
                RegionID = UUID.Random(),
                RegionLocX = NeighbourX,
                RegionLocY = NeighbourY,
            };
            SurroundingRegionManagerTests.RegisterWithTestGrid(_port, info);

            WebRequest req = WebRequest.Create("http://127.0.0.1:" + _port + "/region2/" + kind);
            req.Headers["authorization"] = Util.GenerateHttpAuthorization("test");
            req.Timeout = 10000;
            req.Method = "POST";
            byte[] body = OSDParser.SerializeLLSDBinary(info.PackRegionInfoData());
            using (Stream stream = req.GetRequestStream())
                stream.Write(body, 0, body.Length);
            using (WebResponse response = req.GetResponse())
            {
            }
        }

        [TestCase("regionup")]
        [TestCase("heartbeat")]
        [TestCase("regiondown")]
        public void ARegionSpeakingDropsTheAddressTheCacheHeld(string kind)
        {
            _registeredHttpPort = 9101;
            Assert.That(AddressOfNeighbour(), Is.EqualTo(9101u));

            _registeredHttpPort = 9102;   // the region moved: it registered again at another port
            Assert.That(AddressOfNeighbour(), Is.EqualTo(9101u), "the cache still holds the old answer (this is what it is for)");

            Announce(kind, 9102);

            Assert.That(AddressOfNeighbour(), Is.EqualTo(9102u), "after the region said so, the grid server was asked again");
        }

        // ---- the refusal: a call to the old address finds nobody there -----------------------------------------------------------------------

        private HttpListener _region;
        private int _regionCalls;

        private ushort ListenAsTheMovedRegion()
        {
            ushort port = TestPorts.Free();
            _region = new HttpListener();
            _region.Prefixes.Add("http://127.0.0.1:" + port + "/");
            _region.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (_region.IsListening)
                    {
                        HttpListenerContext context = await _region.GetContextAsync();
                        using (StreamReader reader = new StreamReader(context.Request.InputStream))
                            reader.ReadToEnd();
                        Interlocked.Increment(ref _regionCalls);
                        byte[] bytes = System.Text.Encoding.UTF8.GetBytes("true");
                        context.Response.ContentType = "text/html";
                        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                        context.Response.Close();
                    }
                }
                catch (Exception)
                {
                    // closed
                }
            });
            return port;
        }

        private RESTInterregionComms NewComms()
        {
            RESTInterregionComms comms = new RESTInterregionComms();
            comms.Initialize_Unittest(_scene);
            return comms;
        }

        private static AgentPosition Position()
        {
            return new AgentPosition { AgentID = UUID.Random(), SessionID = UUID.Random(), RegionHandle = NeighbourHandle };
        }

        [Test]
        public void ARefusedUpdateLooksTheRegionUpAgainAndIsMadeOnceAtTheNewAddress()
        {
            ushort oldPort = TestPorts.Free();   // nothing listens here: the region that was here has gone
            ushort newPort = ListenAsTheMovedRegion();
            _registeredHttpPort = oldPort;
            Assert.That(AddressOfNeighbour(), Is.EqualTo((uint)oldPort));
            Interlocked.Add(ref _clock, 60_000);   // the old answer is a minute old: well past the doubt a refusal needs
            _registeredHttpPort = newPort;         // the region moved while this one was not told

            bool delivered = NewComms().SendChildAgentUpdate(NeighbourHandle, Position());

            Assert.That(delivered, Is.True, "the update reached the region at its new address");
            Assert.That(_regionCalls, Is.EqualTo(1), "made once there");
            Assert.That(AddressOfNeighbour(), Is.EqualTo((uint)newPort), "and the next call uses the fresh address");
        }

        [Test]
        public void ARefusedCloseIsRepeatedAtTheNewAddress()
        {
            ushort oldPort = TestPorts.Free();
            ushort newPort = ListenAsTheMovedRegion();
            _registeredHttpPort = oldPort;
            AddressOfNeighbour();
            Interlocked.Add(ref _clock, 60_000);
            _registeredHttpPort = newPort;

            bool closed = NewComms().SendCloseAgent(NeighbourHandle, UUID.Random());

            Assert.That(closed, Is.True);
            Assert.That(_regionCalls, Is.EqualTo(1));
        }

        [Test]
        public void ARefusedCallToARegionThatDidNotMoveIsAskedOnceAndFailsWithoutLooping()
        {
            ushort deadPort = TestPorts.Free();
            _registeredHttpPort = deadPort;
            AddressOfNeighbour();
            Interlocked.Add(ref _clock, 60_000);
            int before = _gridQuestions;

            bool delivered = NewComms().SendChildAgentUpdate(NeighbourHandle, Position());

            Assert.That(delivered, Is.False);
            Assert.That(_gridQuestions - before, Is.EqualTo(1), "one question to the grid server, then the same address: no second try");
        }

        [Test]
        public void AnAddressTheGridGaveAMomentAgoIsNotDoubtedByARefusal()
        {
            ushort deadPort = TestPorts.Free();
            _registeredHttpPort = deadPort;
            AddressOfNeighbour();   // asked now
            int before = _gridQuestions;

            for (int call = 0; call < 5; call++)
                Assert.That(NewComms().SendChildAgentUpdate(NeighbourHandle, Position()), Is.False);

            Assert.That(_gridQuestions, Is.EqualTo(before), "a region that is simply down costs the grid server nothing per refused call");
        }

        [Test]
        public void AnAnswerThatIsNotARefusalDoesNotDropTheAddress()
        {
            // a region that answers "false" (it holds no such agent) is a region at that address
            ushort port = ListenAsTheMovedRegion();
            _registeredHttpPort = port;
            AddressOfNeighbour();
            Interlocked.Add(ref _clock, 60_000);
            int before = _gridQuestions;

            Assert.That(NewComms().SendChildAgentUpdate(NeighbourHandle, Position()), Is.True);
            AddressOfNeighbour();

            Assert.That(_gridQuestions, Is.EqualTo(before));
        }

        [Test]
        public void ARefusedObjectCrossingIsNotRepeatedButTheOldAddressIsForgotten()
        {
            // a crossing has its own nonce, rollback and timing: it is not made again behind the caller's back. The next one finds the region where it is.
            ushort oldPort = TestPorts.Free();
            ushort newPort = ListenAsTheMovedRegion();
            _registeredHttpPort = oldPort;
            AddressOfNeighbour();
            Interlocked.Add(ref _clock, 60_000);
            _registeredHttpPort = newPort;
            ProviderRegistry.Instance.RegisterInterface<ISerializationEngine>(new SerializationEngine());
            SceneObjectGroup group = new SceneObjectGroup(SceneUtil.RandomSOP("Crossing", 1));

            bool sent = NewComms().SendCreateObject(NeighbourHandle, group, new System.Collections.Generic.List<UUID>(), false, new Vector3(1, 1, 1), false);

            Assert.That(sent, Is.False);
            Assert.That(_regionCalls, Is.EqualTo(0), "nothing was sent to the new address by this call");
            Assert.That(AddressOfNeighbour(), Is.EqualTo((uint)newPort), "the next question is answered by the grid server, not by the old cache");
        }

        // ---- the review's cases: two calls refused together, a create, the order of the checks, the steady state ----------------------------

        private static RegionInfo NeighbourAt(ushort httpPort)
        {
            return RegionInfo.Create(UUID.Random(), "Next Door", NeighbourX, NeighbourY, "127.0.0.1", httpPort, 9001, 8895, null);
        }

        [Test]
        public void TwoCallsRefusedAtTheOldAddressBothReachTheNewOneEvenWhenTheCacheAlreadyHoldsIt()
        {
            // Two calls took the old address from the cache; the first one's refusal made the cache hold the new one; the second is refused afterwards, finds a fresh entry, and must still be repeated
            // at the address the grid gives (a lost agent delete leaves a ghost child). The grid here answers the old address to the first question of each call and the new one to the second.
            ushort oldPort = TestPorts.Free();
            ushort newPort = ListenAsTheMovedRegion();
            int questions = 0;
            FakeGridServices grid = new FakeGridServices { ForgetRefusedAnswer = false, Lookup = handle => NeighbourAt(Interlocked.Increment(ref questions) % 2 == 1 ? oldPort : newPort) };
            ((TestCommunicationsManager)_scene.CommsManager).UseGridService(grid);
            RESTInterregionComms comms = NewComms();

            Assert.That(comms.SendCloseAgent(NeighbourHandle, UUID.Random()), Is.True);
            Assert.That(comms.SendCloseAgent(NeighbourHandle, UUID.Random()), Is.True);

            Assert.That(_regionCalls, Is.EqualTo(2), "both deletes reached the region");
        }

        [Test]
        public void ARefusedChildAgentCreateIsMadeOnceAtTheNewAddress()
        {
            ushort oldPort = TestPorts.Free();
            ushort newPort = ListenAsTheMovedRegion();
            _registeredHttpPort = oldPort;
            AddressOfNeighbour();
            Interlocked.Add(ref _clock, 60_000);
            _registeredHttpPort = newPort;
            AgentCircuitData circuit = new AgentCircuitData { AgentID = UUID.Random(), SessionID = UUID.Random(), SecureSessionID = UUID.Random(), CircuitCode = 77, FirstName = "A", LastName = "B", child = true };

            bool created = NewComms().SendCreateChildAgent(NeighbourHandle, circuit, false, out string reason);

            Assert.That(created, Is.True, reason);
            Assert.That(_regionCalls, Is.EqualTo(1));
        }

        [Test]
        public void AnUpMessageAboutARegionTheGridDoesNotKnowForgetsNothing()
        {
            FakeGridServices grid = new FakeGridServices();
            ((TestCommunicationsManager)_scene.CommsManager).UseGridService(grid);
            RegionInfo unknown = new RegionInfo { ExternalHostName = "127.0.0.1", InternalEndPoint = new IPEndPoint(IPAddress.Loopback, 9001), HttpPort = 9300, RegionID = UUID.Random(), RegionLocX = 1105, RegionLocY = 1000 };

            WebException refused = Assert.Throws<WebException>(() => Post("regionup", unknown));   // 403: the grid has no such region

            Assert.That(((HttpWebResponse)refused.Response).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(grid.Forgotten, Is.Empty, "a refused message costs the cache nothing");
        }

        [Test]
        public void ASteadyStateHeartbeatLeavesTheCachedAddressAlone()
        {
            _registeredHttpPort = 9101;
            Announce("regionup", 9101);
            Assert.That(AddressOfNeighbour(), Is.EqualTo(9101u));
            int before = _gridQuestions;

            Announce("heartbeat", 9101);
            Assert.That(AddressOfNeighbour(), Is.EqualTo(9101u));

            Assert.That(_gridQuestions, Is.EqualTo(before), "the cache was kept: the address is the one the neighbour is known at");
        }

        [Test]
        public void AFailedUpMessageToANeighbourForgetsItsAddress()
        {
            FakeGridServices grid = new FakeGridServices();
            ((TestCommunicationsManager)_scene.CommsManager).UseGridService(grid);
            Announce("regionup", TestPorts.Free());   // known, at a port nobody listens on
            int before = grid.Forgotten.Count;

            _scene.SurroundingRegions.SendRegionUpToNeighbors();

            Assert.That(grid.Forgotten.Count, Is.GreaterThan(before), "the up message was refused, so the address is not trusted");
        }

        [Test]
        public void APrunedNeighbourForgetsItsAddress()
        {
            FakeGridServices grid = new FakeGridServices();
            ((TestCommunicationsManager)_scene.CommsManager).UseGridService(grid);
            Announce("regionup", TestPorts.Free());
            foreach (KnownNeighborRegion neighbour in _scene.SurroundingRegions.GetNeighborsSnapshot())
                neighbour.LastPingReceivedOn = Util.GetLongTickCount() - 20 * 60 * 1000;   // not heard from in twenty minutes
            int before = grid.Forgotten.Count;

            ((Task)typeof(SurroundingRegionManager).GetMethod("DoRegionHeartbeat", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(_scene.SurroundingRegions, new object[] { null })).Wait();

            Assert.That(grid.Forgotten.Count, Is.GreaterThan(before));
            Assert.That(_scene.SurroundingRegions.GetNeighborsSnapshot(), Is.Empty);
        }

        private void Post(string kind, RegionInfo info)
        {
            WebRequest req = WebRequest.Create("http://127.0.0.1:" + _port + "/region2/" + kind);
            req.Headers["authorization"] = Util.GenerateHttpAuthorization("test");
            req.Timeout = 10000;
            req.Method = "POST";
            byte[] body = OSDParser.SerializeLLSDBinary(info.PackRegionInfoData());
            using (Stream stream = req.GetRequestStream())
                stream.Write(body, 0, body.Length);
            using (WebResponse response = req.GetResponse())
            {
            }
        }
    }
}

using System;
using System.Collections;
using System.IO;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Servers;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Plus;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a, items 2 to 4, on a real region's HTTP server and a raw socket: every interregion endpoint answers <c>401</c> from the headers alone when the grid key is missing or
    /// wrong (the test declares a huge body and never sends it: a handler that reads first would hang), <c>413</c> for a body over its bound once the key is right, and a failing handler never returns an
    /// exception's text or a stack trace. The headline of the review, a region on the default key, is covered by the key tests (<c>GridKeySettingsTests</c>, <c>GridKeyStartupTests</c>).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class InterregionAuthenticationTests
    {
        private const string Key = "key";   // what Initialize_Unittest gives the module and the scene helper gives the scene
        private const long Huge = 10L * 1024 * 1024 * 1024;

        private Scene _scene;
        private BaseHttpServer _server;
        private int _port;
        private RESTInterregionComms _comms;

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateScene(0, 1000, 1000);
            _server = (BaseHttpServer)_scene.CommsManager.HttpServer;
            _port = (int)_server.Port;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private static string[] Headers(string key, long length, string contentType = "application/octet-stream")
        {
            string auth = key == null ? null : "Authorization: " + Util.GenerateHttpAuthorization(key);
            string type = "Content-Type: " + contentType;
            string len = "Content-Length: " + length;
            return auth == null ? new[] { type, len } : new[] { auth, type, len };
        }

        private static readonly string Agent = "/agent/" + UUID.Random() + "/1234567890123456789/";
        private static readonly string AgentTwo = "/agent2/" + UUID.Random() + "/1234567890123456789/";
        private static readonly string ObjectOne = "/object/" + UUID.Random() + "/1234567890123456789/";
        private static readonly string ObjectTwo = "/object2/" + UUID.Random() + "/1234567890123456789/";

        // ---- no key, wrong key: 401 before the body ---------------------------------------------------------------------------------------

        [TestCase("POST")]
        [TestCase("PUT")]
        [TestCase("GET")]
        [TestCase("DELETE")]
        public async Task AgentRefusesAMissingKeyBeforeReadingTheBody(string method)
        {
            (int status, _) = await RawHttp.Send(_port, method, Agent, Headers(null, Huge, "application/json"), null);

            Assert.That(status, Is.EqualTo(401));
        }

        [TestCase("POST")]
        [TestCase("PUT")]
        public async Task ObjectRefusesAMissingKeyBeforeReadingTheBody(string method)
        {
            (int status, _) = await RawHttp.Send(_port, method, ObjectOne, Headers(null, Huge, "application/json"), null);

            Assert.That(status, Is.EqualTo(401));
        }

        [TestCase("POST")]
        [TestCase("DELETE")]
        public async Task Object2RefusesAMissingKeyBeforeReadingTheBody(string method)
        {
            (int status, _) = await RawHttp.Send(_port, method, ObjectTwo, Headers(null, Huge), null);

            Assert.That(status, Is.EqualTo(401));
        }

        [TestCase("PUT")]
        [TestCase("GET")]
        public async Task Agent2RefusesAMissingKeyBeforeReadingTheBody(string method)
        {
            (int status, _) = await RawHttp.Send(_port, method, AgentTwo, Headers(null, Huge), null);

            Assert.That(status, Is.EqualTo(401));
        }

        [TestCase("/agent/", "POST")]
        [TestCase("/agent/", "PUT")]
        [TestCase("/object/", "POST")]
        [TestCase("/object2/", "POST")]
        [TestCase("/agent2/", "PUT")]
        public async Task AWrongKeyIsRefusedEverywhere(string prefix, string method)
        {
            (int status, _) = await RawHttp.Send(_port, method, prefix + UUID.Random() + "/1234567890123456789/", Headers("not-the-key", Huge), null);

            Assert.That(status, Is.EqualTo(401));
        }

        [Test]
        public async Task TheNeighbourHandlersRefuseAMissingKeyBeforeReadingTheBody()
        {
            foreach (string path in new[] { "/region2/heartbeat", "/region2/regionup", "/region2/regiondown" })
            {
                (int status, _) = await RawHttp.Send(_port, "POST", path, Headers(null, Huge), null);
                Assert.That(status, Is.EqualTo(401), path);
            }
        }

        [Test]
        public async Task ThePlusHandlersRefuseAMissingKeyBeforeReadingTheBody()
        {
            using (PlusHarness plus = new PlusHarness(_scene, _server))
            {
                foreach (string path in new[] { "/plus/claim_parcel", "/plus/abandon_parcel" })
                {
                    (int status, _) = await RawHttp.Send(_port, "POST", path, Headers(null, Huge, "application/json"), null);
                    Assert.That(status, Is.EqualTo(401), path);
                }
            }
        }

        // ---- the right key, a body over the bound: 413, unread ----------------------------------------------------------------------------

        [TestCase("POST", InterregionBounds.AgentBytes)]
        [TestCase("PUT", InterregionBounds.AgentBytes)]
        public async Task AgentRefusesABodyOverItsBoundUnread(string method, long bound)
        {
            (int status, _) = await RawHttp.Send(_port, method, Agent, Headers(Key, bound + 1, "application/json"), null);

            Assert.That(status, Is.EqualTo(413));
        }

        [Test]
        public async Task ObjectRefusesABodyOverItsBoundUnread()
        {
            (int post, _) = await RawHttp.Send(_port, "POST", ObjectOne, Headers(Key, InterregionBounds.ObjectBytes + 1, "application/json"), null);
            (int put, _) = await RawHttp.Send(_port, "PUT", ObjectOne, Headers(Key, InterregionBounds.ObjectBytes + 1, "application/json"), null);

            Assert.That(post, Is.EqualTo(413));
            Assert.That(put, Is.EqualTo(413));
        }

        [Test]
        public async Task Object2RefusesABodyOverItsBoundUnread()
        {
            (int status, _) = await RawHttp.Send(_port, "POST", ObjectTwo, Headers(Key, InterregionBounds.Object2Bytes + 1), null);

            Assert.That(status, Is.EqualTo(413));
        }

        [Test]
        public async Task Agent2RefusesABodyOverItsBoundUnread()
        {
            (int status, _) = await RawHttp.Send(_port, "PUT", AgentTwo, Headers(Key, InterregionBounds.Agent2Bytes + 1), null);

            Assert.That(status, Is.EqualTo(413));
        }

        [Test]
        public async Task TheNeighbourHandlersRefuseABodyOverTheControlBoundUnread()
        {
            foreach (string path in new[] { "/region2/heartbeat", "/region2/regionup", "/region2/regiondown" })
            {
                (int status, _) = await RawHttp.Send(_port, "POST", path, Headers(Key, InterregionBounds.ControlBytes + 1), null);
                Assert.That(status, Is.EqualTo(413), path);
            }
        }

        [Test]
        public async Task ThePlusHandlersRefuseABodyOverTheControlBoundUnread()
        {
            using (PlusHarness plus = new PlusHarness(_scene, _server))
            {
                foreach (string path in new[] { "/plus/claim_parcel", "/plus/abandon_parcel" })
                {
                    (int status, _) = await RawHttp.Send(_port, "POST", path, Headers(Key, InterregionBounds.ControlBytes + 1, "application/json"), null);
                    Assert.That(status, Is.EqualTo(413), path);
                }
            }
        }

        // ---- the right key still gets through ----------------------------------------------------------------------------------------------

        [Test]
        public async Task TheRightKeyReachesTheAgentHandler()
        {
            // No such region here: a 404 is the handler's own answer, so the guard let the call through.
            (int status, _) = await RawHttp.Send(_port, "GET", Agent, Headers(Key, 0, "application/json"), null);

            Assert.That(status, Is.Not.EqualTo(401));
            Assert.That(status, Is.Not.EqualTo(413));
        }

        [Test]
        public async Task TheRightKeyAndASmallBodyReachTheObjectHandlerWhichRefusesAnInvalidBodyItself()
        {
            byte[] body = Encoding.UTF8.GetBytes("not json");

            (int status, _) = await RawHttp.Send(_port, "POST", ObjectOne, Headers(Key, body.Length, "application/json"), body);

            Assert.That(status, Is.EqualTo(400));
        }

        [Test]
        public void NoRegionAnswersAGetOfAnAgentAnyMoreItsOnlyReaderWasRemoved()
        {
            // GET /agent/<id>/<handle>/ returned a root agent's full data, the caps path of every region it was in (a bearer secret), and turned the root agent into a child. No sender of this
            // repository used it (handoff brief 64 stage b): the handler, the sender and the interface method are gone, and a GET is "not supported" like any other verb the handler does not know.
            Assert.That(typeof(Halcyon.Region.Framework.Interfaces.IInterregionCommsOut).GetMethod("SendRetrieveRootAgent"), Is.Null);
            Assert.That(typeof(Halcyon.Framework.Communications.Clients.RegionClient).GetMethod("DoRetrieveRootAgentCall"), Is.Null);
            Assert.That(typeof(Scene).GetMethod("IncomingRetrieveRootAgent"), Is.Null);
        }

        // ---- no exception text, no stack trace ----------------------------------------------------------------------------------------------

        [Test]
        public async Task AnAuthorisedBodyThatCannotBeReadGivesNoExceptionTextFromObject2()
        {
            byte[] body = new byte[64];
            new Random(1).NextBytes(body);

            (int status, string answer) = await RawHttp.Send(_port, "POST", ObjectTwo, Headers(Key, body.Length), body);

            Assert.That(status, Is.GreaterThanOrEqualTo(400));
            AssertNoLeak(answer);
        }

        [Test]
        public async Task AnAuthorisedBodyThatCannotBeReadGivesNoExceptionTextFromTheNeighbourHandlers()
        {
            byte[] body = new byte[64];
            new Random(2).NextBytes(body);

            foreach (string path in new[] { "/region2/heartbeat", "/region2/regionup", "/region2/regiondown" })
            {
                (int status, string answer) = await RawHttp.Send(_port, "POST", path, Headers(Key, body.Length), body);
                Assert.That(status, Is.GreaterThanOrEqualTo(400), path);
                AssertNoLeak(answer);
            }
        }

        private static void AssertNoLeak(string answer)
        {
            Assert.That(answer, Does.Not.Contain("Exception"));
            Assert.That(answer, Does.Not.Contain(" at "));
            Assert.That(answer, Does.Not.Contain(".cs"));
            Assert.That(answer, Does.Not.Contain("Halcyon."));
            Assert.That(answer, Does.Not.Contain("ProtoBuf"));
        }

        // ---- the XML-RPC handlers of the region ----------------------------------------------------------------------------------------------

        private sealed class Counter
        {
            public int Called;
            public XmlRpcResponse Handle(XmlRpcRequest request, IPEndPoint remote)
            {
                Called++;
                XmlRpcResponse response = new XmlRpcResponse();
                response.Value = new Hashtable { { "ok", "yes" } };
                return response;
            }
        }

        [TestCase("expect_user")]
        [TestCase("grid_instant_message")]
        [TestCase("presence_update_bulk")]
        [TestCase("terminate_friend")]
        [TestCase("land_data")]
        [TestCase("check")]
        public async Task EveryGuardedXmlRpcMethodRefusesAMissingKeyBeforeReadingTheBody(string method)
        {
            Counter counter = new Counter();
            _server.AddStreamHandler(InterregionXmlRpc.Handler(method, counter.Handle, Key));

            (int none, _) = await RawHttp.Send(_port, "POST", Util.XmlRpcRequestPrefix(method), Headers(null, Huge, "text/xml"), null);
            (int wrong, _) = await RawHttp.Send(_port, "POST", Util.XmlRpcRequestPrefix(method), Headers("another-key", Huge, "text/xml"), null);

            Assert.That(none, Is.EqualTo(401));
            Assert.That(wrong, Is.EqualTo(401));
            Assert.That(counter.Called, Is.EqualTo(0));
        }

        [Test]
        public async Task AGuardedXmlRpcMethodRefusesABodyOverTheXmlRpcBoundAndTakesOneWithin()
        {
            Counter counter = new Counter();
            _server.AddStreamHandler(InterregionXmlRpc.Handler("land_data", counter.Handle, Key));

            (int over, _) = await RawHttp.Send(_port, "POST", Util.XmlRpcRequestPrefix("land_data"), Headers(Key, InterregionBounds.XmlRpcControlBytes + 1, "text/xml"), null);
            byte[] body = Encoding.UTF8.GetBytes(XmlRpcWire.Serialize(new XmlRpcRequest("land_data", new ArrayList { new Hashtable { { "a", "b" } } })));
            (int within, string answer) = await RawHttp.Send(_port, "POST", Util.XmlRpcRequestPrefix("land_data"), Headers(Key, body.Length, "text/xml"), body);

            Assert.That(over, Is.EqualTo(413));
            Assert.That(within, Is.EqualTo(200));
            Assert.That(answer, Does.Contain("yes"));
            Assert.That(counter.Called, Is.EqualTo(1));
        }

        [Test]
        public void TheGuardedMethodsAreOnlyEverRegisteredAsGuardedStreamHandlers()
        {
            // The body-dispatched table (a POST to "/", the method named in the body) cannot check a header before the body is read, so a guarded method is not in it.
            Counter counter = new Counter();
            _server.AddStreamHandler(InterregionXmlRpc.Handler("check", counter.Handle, Key));

            Assert.That(_server.GetXmlRPCHandler("check"), Is.Null);
            Assert.That(_server.TryFindStreamHandler("POST", Util.XmlRpcRequestPrefix("check"), out IRequestHandler handler), Is.True);
            Assert.That(handler, Is.InstanceOf<XmlRpcStreamHandler>());
            Assert.That(((XmlRpcStreamHandler)handler).Authorize, Is.Not.Null);
            Assert.That(((XmlRpcStreamHandler)handler).MaxRequestBytes, Is.EqualTo(InterregionBounds.XmlRpcControlBytes));
        }

        [Test]
        public void TheGridServicesRegisterCheckAndLandDataOnlyBehindTheKey()
        {
            Halcyon.Region.Communications.OGS1.OGS1GridServices services = new Halcyon.Region.Communications.OGS1.OGS1GridServices(
                new NetworkServersInfo { GridURL = "http://127.0.0.1:1", GridSendKey = Key, GridRecvKey = Key }, _server);

            foreach (string method in new[] { "check", "land_data" })
            {
                Assert.That(_server.GetXmlRPCHandler(method), Is.Null, method + " must not be reachable without the header");
                Assert.That(_server.TryFindStreamHandler("POST", Util.XmlRpcRequestPrefix(method), out IRequestHandler handler), Is.True, method);
                Assert.That(((XmlRpcStreamHandler)handler).Authorize, Is.Not.Null, method);
                Assert.That(((XmlRpcStreamHandler)handler).MaxRequestBytes, Is.GreaterThan(0), method);
            }
        }

        [Test]
        public void ARegionsHttpServerBoundsTheBodyDispatchedXmlRpcEntry()
        {
            // llRemoteData and the concierge are reached through it, and so is any method name a stranger invents: the region's own server is the one RegionApplicationBase builds
            // (the scene helper builds its own), so this holds the source to the line that sets the bound.
            string source = File.ReadAllText(Path.Combine(Halcyon.Simulator.Tests.Metrics.MetricsCatalog.RepositoryRoot(), "src", "Halcyon.Region", "ClientStack", "RegionApplicationBase.cs"));

            Assert.That(source, Does.Contain("m_httpServer.MaxXmlRpcRequestBytes = Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.XmlRpcControlBytes;"));
            Assert.That(source, Does.Contain("m_httpServer.MaxLlsdRequestBytes = Halcyon.Region.CoreModules.ServiceConnectors.Interregion.InterregionBounds.LlsdBytes;"));
        }

        /// <summary>The Plus module on the scene's server: it finds the server through <see cref="MainServer"/>, by the port the region declares.</summary>
        private sealed class PlusHarness : IDisposable
        {
            private readonly uint _port;

            public PlusHarness(Scene scene, BaseHttpServer server)
            {
                _port = server.Port;
                scene.RegionInfo.HttpPort = _port;
                scene.GridSendKey = Key;
                MainServer.AddHttpServer(server);
                new PlusParcelModule().AddRegion(scene);
            }

            public void Dispose()
            {
                MainServer.RemoveHttpServer(_port);
            }
        }
    }
}

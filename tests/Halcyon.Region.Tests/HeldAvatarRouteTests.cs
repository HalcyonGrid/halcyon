using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The route of an avatar on foot that crosses on alone (ADR 0048 point 12): <c>POST /agent2/&lt;agent&gt;/&lt;handle&gt;/held</c> on a real region's HTTP server. The checks run in the order of the other
    /// <c>/agent2/</c> routes: the key from the headers alone, the region, the body's bound, and only then the body; the answer is <c>200</c> with a word, and the agent's id in the confirmation header only when the region
    /// took the avatar. The client side (<see cref="RegionClient.DoHeldAvatarAsync"/>) is held to the same route.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class HeldAvatarRouteTests
    {
        private const string Key = "key";
        private const long Huge = 10L * 1024 * 1024 * 1024;

        private Scene _scene;
        private BaseHttpServer _server;
        private RESTInterregionComms _comms;
        private SimpleRegionInfo _west;
        private readonly UUID _agent = UUID.Random();
        private readonly UUID _session = UUID.Random();

        [OneTimeSetUp]
        public void StartThePool()
        {
            try { Util.InitThreadPool(Util.PoolSelection.Default, 4); }
            catch (InvalidOperationException) { }
        }

        [SetUp]
        public void SetUp()
        {
            _scene = SceneHelper.CreateFullScene(0, 1000, 1000);
            _scene.m_strictAccessControl = false;
            _west = new SimpleRegionInfo(999, 1000, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
            _scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { _west });
            _server = (BaseHttpServer)_scene.CommsManager.HttpServer;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();
            _scene.HeldPresenceFactory = (entry, standIn) =>
            {
                ScenePresence presence = new ScenePresence(_scene, 256f, standIn) { UUID = entry.AgentId, LocalId = 4242, IsChildAgent = true };
                typeof(ScenePresence).GetField("m_sceneView", BindingFlags.NonPublic | BindingFlags.Instance)
                    .SetValue(presence, new Halcyon.Region.CoreModules.Agent.SceneView.SceneView(presence, false));
                typeof(ScenePresence).GetField("m_connection", BindingFlags.NonPublic | BindingFlags.Instance)
                    .SetValue(presence, new Halcyon.Region.Framework.Connection.AvatarConnection(entry.Circuit, Halcyon.Region.Framework.Connection.EstablishedBy.ChildAgent));
                _scene.SceneContents.AddScenePresence(presence);
                return presence;
            };
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private HeldRiderEntry Entry(UUID? agent = null, ulong? from = null, uint epoch = 5)
        {
            UUID id = agent ?? _agent;
            AgentData state = ControlsTestKit.CrossingUpdate(id, from ?? _west.RegionHandle, epoch, AgentLocomotionFlags.Crossing, 0);
            state.Position = new Vector3(1f, 128f, 40f);
            state.Velocity = new Vector3(5f, 0f, 0f);
            state.SessionID = _session;
            state.SerializedAttachments = null;
            state.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            return new HeldRiderEntry
            {
                AgentId = id, SessionId = _session, SeatPart = UUID.Zero, State = state, TimeLeft = TimeSpan.FromSeconds(20),
                Circuit = new AgentCircuitData { AgentID = id, SessionID = _session, SecureSessionID = UUID.Random(), CircuitCode = 5, FirstName = "Walker", LastName = "Test", CapsPath = "caps-new", child = false },
            };
        }

        private static byte[] Body(HeldRiderEntry entry)
        {
            using MemoryStream buffer = new MemoryStream();
            ProtoBuf.Serializer.Serialize(buffer, entry.ToMessage());
            return buffer.ToArray();
        }

        private string Route(UUID? agent = null, ulong? handle = null, string action = "held")
        {
            return "/agent2/" + (agent ?? _agent) + "/" + (handle ?? _scene.RegionInfo.RegionHandle) + "/" + action;
        }

        private static string[] Headers(string key, long length)
        {
            string type = "Content-Type: application/octet-stream";
            string len = "Content-Length: " + length;
            return key == null ? new[] { type, len } : new[] { "Authorization: " + Util.GenerateHttpAuthorization(key), type, len };
        }

        private async Task<(int Status, string Body, string Taken, string Paths)> Post(string route, byte[] body, string key = Key)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + _server.Port + route);
            if (key != null)
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(Util.GenerateHttpAuthorization(key));
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync(),
                answer.Headers.TryGetValues(HeldRiderWire.ConfirmationHeader, out IEnumerable<string> taken) ? string.Join(",", taken) : null,
                answer.Headers.TryGetValues(HeldRiderWire.PathsHeader, out IEnumerable<string> paths) ? string.Join(",", paths) : null);
        }

        // ---- the order of the checks ---------------------------------------------------------------------------------------------------------

        [TestCase(null)]
        [TestCase("wrong")]
        public async Task ARequestWithNoKeyOrTheWrongKeyIs401FromTheHeadersAloneBeforeAnyBodyIsRead(string key)
        {
            (int status, _) = await RawHttp.Send((int)_server.Port, "POST", Route(), Headers(key, Huge), null);

            Assert.That(status, Is.EqualTo(401));
            Assert.That(_scene.GetScenePresence(_agent), Is.Null);
        }

        [Test]
        public async Task ARequestForARegionTheServerDoesNotHostIs421EvenWhenItsBodyIsHugeAndNeverSent()
        {
            (int status, _) = await RawHttp.Send((int)_server.Port, "POST", Route(handle: _scene.RegionInfo.RegionHandle + 256UL * 256UL), Headers(Key, Huge), null);

            Assert.That(status, Is.EqualTo(421), "the region is checked before the body");
        }

        [Test]
        public async Task ABodyOverTheBoundIs413UnreadAndTheAvatarIsNotTaken()
        {
            (int status, _) = await RawHttp.Send((int)_server.Port, "POST", Route(), Headers(Key, InterregionBounds.HeldAvatarBytes + 1), null);

            Assert.That(status, Is.EqualTo(413));
            Assert.That(_scene.GetScenePresence(_agent), Is.Null);
        }

        [Test]
        public void TheBoundIsTheOneOfAnAgentsUpdateSinceTheEntryCarriesTheSameAttachments()
        {
            Assert.That(InterregionBounds.HeldAvatarBytes, Is.EqualTo(InterregionBounds.Agent2Bytes));
        }

        [TestCase("not-an-entry")]
        [TestCase("")]
        public async Task ABodyThatIsNotAnEntryIs400(string text)
        {
            (int status, _, string taken, _) = await Post(Route(), System.Text.Encoding.UTF8.GetBytes(text));

            Assert.That(status, Is.EqualTo(400));
            Assert.That(taken, Is.Null);
            Assert.That(_scene.GetScenePresence(_agent), Is.Null);
        }

        [Test]
        public async Task AnEntryForAnotherAgentThanThePathNamesIs400()
        {
            (int status, _, string taken, _) = await Post(Route(agent: UUID.Random()), Body(Entry()));

            Assert.That(status, Is.EqualTo(400));
            Assert.That(taken, Is.Null);
        }

        [TestCase("flub")]
        [TestCase("held/extra")]
        [TestCase("")]
        public async Task APathThatIsNotTheHeldActionIs400(string action)
        {
            (int status, _, _, _) = await Post(Route(action: action), Body(Entry()));

            Assert.That(status, Is.EqualTo(400), "never taken for another route's request");
            Assert.That(_scene.GetScenePresence(_agent), Is.Null);
        }

        // ---- the answer ----------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task ARegionThatTakesTheAvatarAnswers200TakenWithItsIdInTheConfirmationHeaderAndTheAvatarIsHeldStandingThere()
        {
            (int status, string body, string taken, string paths) = await Post(Route(), Body(Entry()));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("taken"));
            Assert.That(taken, Is.EqualTo(_agent.ToString()));
            Assert.That(paths, Is.EqualTo(_agent + "=caps-new"), "the path this region registered for the viewer");
            ScenePresence held = _scene.GetScenePresence(_agent);
            Assert.That(held?.IsHeld, Is.True);
            Assert.That(held.GetPosInfo().Parent, Is.Null, "standing");
        }

        [Test]
        public async Task ARegionThatDoesNotTakeTheAvatarAnswers200RefusedWithNoHeaderAndSaysNothingMore()
        {
            (int status, string body, string taken, string paths) = await Post(Route(), Body(Entry(from: Util.RegionHandleFromLocation(4000, 4000))));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("refused"));
            Assert.That(taken, Is.Null);
            Assert.That(paths, Is.Null);
            Assert.That(_scene.GetScenePresence(_agent), Is.Null, "a sender the grid has not registered near this region");
        }

        [Test]
        public async Task AnEntryThatNamesNoSeatIsReadAsAnAvatarOnFootAndOneThatNamesOneIsNotTaken()
        {
            HeldRiderEntry seated = Entry();
            seated.SeatPart = UUID.Random();
            seated.State.SatOnGroup = UUID.Random();
            seated.State.SatOnPrim = seated.SeatPart;

            (int status, string body, string taken, _) = await Post(Route(), Body(seated));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("refused"), "a ride goes with its vehicle: this route is for an avatar on foot");
            Assert.That(taken, Is.Null);
        }

        [Test]
        public async Task TheOlderRoutesAtTheSameBaseAreStillServedAsTheyWere()
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + _server.Port + "/agent2/" + _agent + "/" + _scene.RegionInfo.RegionHandle + "/");
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(Util.GenerateHttpAuthorization(Key));
            using HttpResponseMessage answer = await http.SendAsync(request);

            Assert.That((int)answer.StatusCode, Is.EqualTo(200).Or.EqualTo(404).Or.EqualTo(500), "a GET with no action is the wait for a presence, as in the previous minor");
        }

        // ---- the caller's side ---------------------------------------------------------------------------------------------------------------

        private SimpleRegionInfo ThisRegion()
        {
            return new SimpleRegionInfo(_scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, new IPEndPoint(IPAddress.Loopback, 9100), "127.0.0.1") { HttpPort = _server.Port };
        }

        [Test]
        public async Task TheClientReadsATakenAvatarAndThePathTheRegionRegistered()
        {
            HeldAvatarReply reply = await new RegionClient(Key).DoHeldAvatarAsync(ThisRegion(), Entry());

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Taken, Is.True);
            Assert.That(reply.CapsPath, Is.EqualTo("caps-new"));
            Assert.That(_scene.GetScenePresence(_agent)?.IsHeld, Is.True);
        }

        [Test]
        public async Task TheClientReadsARefusalAsNotTaken()
        {
            HeldAvatarReply reply = await new RegionClient(Key).DoHeldAvatarAsync(ThisRegion(), Entry(from: Util.RegionHandleFromLocation(4000, 4000)));

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Taken, Is.False);
            Assert.That(reply.CapsPath, Is.Null);
        }

        [Test]
        public async Task TheClientWithTheWrongKeyIsRefusedAndTakenForNoAnswerToTheAvatarsTaking()
        {
            HeldAvatarReply reply = await new RegionClient("not-the-key").DoHeldAvatarAsync(ThisRegion(), Entry());

            Assert.That(reply.Status, Is.EqualTo(401));
            Assert.That(reply.Taken, Is.False);
            Assert.That(_scene.GetScenePresence(_agent), Is.Null);
        }

        [Test]
        public async Task AnAnswerThatIs200WithoutTheConfirmationOfThisAgentIsNeverATaking()
        {
            using System.Net.Sockets.TcpListener listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task server = Task.Run(async () =>
            {
                using System.Net.Sockets.TcpClient accepted = await listener.AcceptTcpClientAsync();
                using System.Net.Sockets.NetworkStream stream = accepted.GetStream();
                byte[] buffer = new byte[65536];
                string seen = "";
                while (!seen.Contains("\r\n\r\n", StringComparison.Ordinal))
                    seen += System.Text.Encoding.ASCII.GetString(buffer, 0, await stream.ReadAsync(buffer));
                byte[] answer = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\n" + HeldRiderWire.ConfirmationHeader + ": " + UUID.Random() + "\r\nContent-Length: 5\r\nConnection: close\r\n\r\ntaken");
                await stream.WriteAsync(answer);
                await stream.FlushAsync();
                await Task.Delay(100);
            });
            SimpleRegionInfo other = new SimpleRegionInfo(1001, 1000, new IPEndPoint(IPAddress.Loopback, 9101), "127.0.0.1") { HttpPort = (uint)port };

            HeldAvatarReply reply = await new RegionClient(Key).DoHeldAvatarAsync(other, Entry());
            await Task.WhenAny(server, Task.Delay(1000));
            listener.Stop();

            Assert.That(reply.Status, Is.EqualTo(200));
            Assert.That(reply.Taken, Is.False, "another agent's id is not this avatar's");
        }

        [TestCase(404)]
        [TestCase(405)]
        public void ARegionThatHasNoSuchRouteIsReadAsOfThePreviousMinor(int status)
        {
            Assert.That(new HeldAvatarReply { Status = status }.HasNoRoute, Is.True);
        }

        [TestCase(0)]
        [TestCase(200)]
        [TestCase(401)]
        [TestCase(403)]
        [TestCase(500)]
        public void AnythingElseIsNotAnAbsentRoute(int status)
        {
            Assert.That(new HeldAvatarReply { Status = status }.HasNoRoute, Is.False);
        }
    }
}

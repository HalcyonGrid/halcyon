using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The controls follow the avatar (ADR 0045 points 3, 4 and 8, handoff brief 63c-2): what an avatar in transit keeps of its viewer's updates, and what the region entered takes of the controls the region left
    /// forwards: every check, in the order the ADR gives them, each refused and counted, and that nothing a forwarded message carries can move the avatar.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ControlsFollowTheAvatarTests
    {
        private const string Key = "key";
        private const uint Forward = (uint)AgentManager.ControlFlags.AGENT_CONTROL_AT_POS;
        private const uint Fly = (uint)AgentManager.ControlFlags.AGENT_CONTROL_FLY;

        private Scene _scene;
        private BaseHttpServer _server;
        private RESTInterregionComms _comms;
        private MockClientAPI _client;
        private ScenePresence _presence;
        private ulong _sender;        // the region the avatar crossed out of: registered with the grid
        private ulong _stranger;      // a region the grid does not know
        private ulong _registeredOther;   // a registered region that did not send this avatar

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
            _server = (BaseHttpServer)_scene.CommsManager.HttpServer;
            _comms = new RESTInterregionComms();
            _comms.Initialize_Unittest(_scene);
            _comms.AddHTTPHandlers_Unittest();

            SimpleRegionInfo west = Neighbour(999, 1000);
            SimpleRegionInfo north = Neighbour(1000, 1001);
            _sender = west.RegionHandle;
            _registeredOther = north.RegionHandle;
            _stranger = Neighbour(1002, 1000).RegionHandle;
            _scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { west, north });

            _client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            _presence = ControlsTestKit.Present(_scene, _client, child: true);
            Assert.That(_scene.IncomingChildAgentDataUpdate2(ControlsTestKit.CrossingUpdate(_client.AgentId, _sender, 5)), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_presence.HasOpenIncomingControlsWindow, Is.True, "the crossing was taken with its epoch: the window is open");
        }

        [TearDown]
        public void TearDown()
        {
            SceneHelper.TearDownScene(_scene);
        }

        private static SimpleRegionInfo Neighbour(uint x, uint y)
        {
            return new SimpleRegionInfo(x, y, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1");
        }

        private ControlsForwardMessage Message(uint sequence, uint flags = Forward, uint? epoch = null, ulong? sender = null)
        {
            return new ControlsForwardMessage
            {
                SenderRegion = sender ?? _sender, Epoch = epoch ?? 5, Sequence = sequence, ControlFlags = flags,
                BodyRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.0f), HeadRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.0f),
                CameraCenter = new Vector3(10f, 20f, 30f), CameraAtAxis = Vector3.UnitY, CameraLeftAxis = -Vector3.UnitX, CameraUpAxis = Vector3.UnitZ, Far = 128f, AgeMilliseconds = 12f,
            };
        }

        private ControlsOutcome Send(ControlsForwardMessage message, UUID? agent = null)
        {
            return _scene.IncomingForwardedControls(agent ?? _client.AgentId, message);
        }

        private long Counted(ControlsOutcome outcome)
        {
            return _scene.StatsReporter.Measurements.ControlsTotal(ControlsDirection.Received, outcome);
        }

        // ---- item 2: kept in transit ------------------------------------------------------------------------------------------------------

        [Test]
        public void AnAvatarInTransitKeepsWhatItsViewerSaysWithoutApplyingItAndTheCrossingsUpdateCarriesTheFreshest()
        {
            ScenePresence leaving = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: false);
            leaving.AbsolutePosition = new Vector3(250f, 128f, 30f);
            leaving.AddToPhysicalScene(false);
            Vector3 where = leaving.AbsolutePosition;
            Quaternion turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
            ControlsTestKit.PutInTransit(_scene, leaving.UUID);

            leaving.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.UUID, Forward, turn, new Vector3(1f, 1f, 1f)));
            leaving.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.UUID, Forward | Fly, turn, new Vector3(7f, 8f, 9f)));

            Assert.That(leaving.AgentControlFlags, Is.EqualTo(0u), "not applied: the physics is suspended");
            Assert.That(leaving.AbsolutePosition, Is.EqualTo(where));
            AgentData update = new AgentData();
            leaving.CopyToForRootAgent(update);
            Assert.That(update.ControlFlags, Is.EqualTo(Forward | Fly), "the freshest");
            Assert.That(update.BodyRotation, Is.EqualTo(turn));
            Assert.That(update.HeadRotation, Is.EqualTo(turn));
            Assert.That(update.Center, Is.EqualTo(new Vector3(7f, 8f, 9f)), "and where its camera is");
            Assert.That(update.AtAxis, Is.EqualTo(Vector3.UnitX));
            Assert.That(update.Far, Is.EqualTo(64f));
        }

        [Test]
        public void AnAvatarNotInTransitSendsWhatItHolds()
        {
            ScenePresence standing = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: false);
            standing.AbsolutePosition = new Vector3(100f, 128f, 30f);
            standing.AddToPhysicalScene(false);
            standing.AgentControlFlags = Forward;

            AgentData update = new AgentData();
            standing.CopyToForRootAgent(update);

            Assert.That(update.ControlFlags, Is.EqualTo(Forward));
        }

        [Test]
        public void WhatWasKeptIsReplacedByTheNextUpdateThatIsApplied()
        {
            ScenePresence leaving = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: false);
            leaving.AbsolutePosition = new Vector3(100f, 128f, 30f);
            leaving.AddToPhysicalScene(false);
            ControlsTestKit.PutInTransit(_scene, leaving.UUID);
            leaving.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.UUID, Forward));
            ControlsTestKit.EndTransit(_scene, leaving.UUID);   // the crossing was taken back

            leaving.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.UUID, Fly));

            Assert.That(leaving.AgentControlFlags & Fly, Is.EqualTo(Fly), "applied as ever");
            Assert.That(leaving.KeptControls, Is.Null, "nothing older is kept beside it");
        }

        [Test]
        public void WhatWasKeptBelongsToOneCrossingAndAnAvatarThatReturnsAndCrossesOutAgainCarriesWhatItHoldsNotTheEarlierSnapshot()
        {
            ScenePresence leaving = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: false);
            leaving.AbsolutePosition = new Vector3(250f, 128f, 30f);
            leaving.AddToPhysicalScene(false);
            ControlsTestKit.PutInTransit(_scene, leaving.UUID);
            leaving.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.UUID, Forward | Fly));   // kept in the first crossing
            AgentData first = new AgentData();
            leaving.CopyToForRootAgent(first);
            Assert.That(first.ControlFlags, Is.EqualTo(Forward | Fly));
            ControlsTestKit.EndTransit(_scene, leaving.UUID);

            // the avatar went to the neighbour (a child here now) and came back: the controls the neighbour forwarded were applied to the child (the path that does not clear what was kept)
            leaving.IsChildAgent = true;
            leaving.AgentControlFlags = Fly;
            leaving.MakeRootAgent(new Vector3(250f, 128f, 30f));
            ControlsTestKit.PutInTransit(_scene, leaving.UUID);   // and out again, before one direct update was applied

            AgentData second = new AgentData();
            leaving.CopyToForRootAgent(second);

            Assert.That(second.ControlFlags, Is.EqualTo(Fly), "what the avatar holds now, not the first crossing's snapshot");
            Assert.That(leaving.KeptControls, Is.Null);
        }

        // ---- item 4: what the region entered takes -----------------------------------------------------------------------------------------

        [Test]
        public void AMessageFromTheRegisteredSenderOfTheEpochInsideTheWindowIsAppliedToTheChildAgentAsItsOwnUpdateWouldBe()
        {
            Vector3 where = _presence.AbsolutePosition;
            Vector3 moving = _presence.Velocity;

            Assert.That(Send(Message(1, Forward | Fly)), Is.EqualTo(ControlsOutcome.Delivered));

            Assert.That(_presence.AgentControlFlags, Is.EqualTo(Forward | Fly));
            Assert.That(_presence.CameraAtAxis, Is.EqualTo(Vector3.UnitY));
            Assert.That(_presence.CameraLeftAxis, Is.EqualTo(-Vector3.UnitX));
            Assert.That(_presence.AbsolutePosition, Is.EqualTo(where), "never the position");
            Assert.That(_presence.Velocity, Is.EqualTo(moving), "never the velocity");
            Assert.That(Counted(ControlsOutcome.Delivered), Is.EqualTo(1));
        }

        [Test]
        public void ARootAvatarTakesTheForwardedControlsToo_AndStillNeverMoves()
        {
            _presence.IsChildAgent = false;
            _presence.AbsolutePosition = new Vector3(2f, 128f, 30f);
            _presence.AddToPhysicalScene(false);
            Vector3 where = _presence.AbsolutePosition;

            Assert.That(Send(Message(1, Forward)), Is.EqualTo(ControlsOutcome.Delivered));

            Assert.That(_presence.AgentControlFlags & Forward, Is.EqualTo(Forward));
            Assert.That(_presence.AbsolutePosition, Is.EqualTo(where));
        }

        [Test]
        public void TheWindowIsClosedByTheFirstUpdateTheViewerSendsDirectly()
        {
            Assert.That(Send(Message(1)), Is.EqualTo(ControlsOutcome.Delivered));

            _presence.HandleAgentUpdate(_client, ControlsTestKit.Update(_client.AgentId, 0));

            Assert.That(Send(Message(2, Fly)), Is.EqualTo(ControlsOutcome.Direct), "anything forwarded after it is older");
            Assert.That(_presence.AgentControlFlags & Fly, Is.EqualTo(0u));
            Assert.That(Counted(ControlsOutcome.Direct), Is.EqualTo(1));
            Assert.That(ControlsOutcomes.StatusOf(ControlsOutcome.Direct), Is.EqualTo(409));
            Assert.That(ControlsOutcomes.WordOf(ControlsOutcome.Direct), Is.EqualTo("direct"), "the word the region left stops on");
        }

        [Test]
        public void ARepeatedOrOlderSequenceNumberIsDroppedAsOlder()
        {
            Assert.That(Send(Message(3, Forward)), Is.EqualTo(ControlsOutcome.Delivered));

            Assert.That(Send(Message(3, Fly)), Is.EqualTo(ControlsOutcome.StaleSequence), "repeated");
            Assert.That(Send(Message(2, Fly)), Is.EqualTo(ControlsOutcome.StaleSequence), "older");

            Assert.That(_presence.AgentControlFlags, Is.EqualTo(Forward));
            Assert.That(Counted(ControlsOutcome.StaleSequence), Is.EqualTo(2));
        }

        [Test]
        public void AStaleEpochIsRefusedAndCounted()
        {
            Assert.That(Send(Message(1, epoch: 4)), Is.EqualTo(ControlsOutcome.StaleEpoch));
            Assert.That(_presence.AgentControlFlags, Is.EqualTo(0u));
            Assert.That(Counted(ControlsOutcome.StaleEpoch), Is.EqualTo(1));
        }

        [Test]
        public void AnEpochTheRegionHoldsNothingOfIsNotAnAuthority()
        {
            Assert.That(Send(Message(1, epoch: 6)), Is.EqualTo(ControlsOutcome.NotAuthority), "higher than the one taken: this region has taken no such crossing");
            Assert.That(Send(Message(1, epoch: 0)), Is.EqualTo(ControlsOutcome.NotAuthority), "no epoch at all");
            Assert.That(_presence.AgentControlFlags, Is.EqualTo(0u));
        }

        [Test]
        public void ASenderTheGridDoesNotKnowIsRefusedAndCounted()
        {
            Assert.That(Send(Message(1, sender: _stranger)), Is.EqualTo(ControlsOutcome.UnknownSender));
            Assert.That(Send(Message(1, sender: _scene.RegionInfo.RegionHandle)), Is.EqualTo(ControlsOutcome.UnknownSender), "this region itself is nobody's sender");

            Assert.That(_presence.AgentControlFlags, Is.EqualTo(0u));
            Assert.That(Counted(ControlsOutcome.UnknownSender), Is.EqualTo(2));
        }

        [Test]
        public void ARegisteredRegionThatIsNotTheAvatarsSenderForThatEpochIsRefused()
        {
            Assert.That(Send(Message(1, sender: _registeredOther)), Is.EqualTo(ControlsOutcome.NotAuthority));

            Assert.That(_presence.AgentControlFlags, Is.EqualTo(0u));
            Assert.That(Counted(ControlsOutcome.NotAuthority), Is.EqualTo(1));
        }

        [Test]
        public void AnotherAvatarsIdIsRefused()
        {
            // an avatar this region holds as a child with no crossing taken from that sender, and one it does not hold at all
            ScenePresence bystander = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: true);

            Assert.That(Send(Message(1), bystander.UUID), Is.EqualTo(ControlsOutcome.NotAuthority));
            Assert.That(Send(Message(1), UUID.Random()), Is.EqualTo(ControlsOutcome.NotAuthority));
            Assert.That(bystander.AgentControlFlags, Is.EqualTo(0u));
            Assert.That(Counted(ControlsOutcome.NotAuthority), Is.EqualTo(2));
        }

        [Test]
        public void AfterTheWindowIsOverNothingIsTaken()
        {
            // the crossing was taken more than five seconds ago
            _presence.OpenIncomingControlsWindow(5, Environment.TickCount64 - 5001);

            Assert.That(Send(Message(1)), Is.EqualTo(ControlsOutcome.WindowClosed));
            Assert.That(_presence.AgentControlFlags, Is.EqualTo(0u));
            Assert.That(Counted(ControlsOutcome.WindowClosed), Is.EqualTo(1));
        }

        [Test]
        public void ACrossingThatOpenedNoWindowTakesNoForwardedControls()
        {
            _presence.CloseIncomingControlsWindow();

            Assert.That(Send(Message(1)), Is.EqualTo(ControlsOutcome.WindowClosed));
        }

        [Test]
        public void MoreThanFortyAreTakenInASecondNoMore()
        {
            int taken = 0;
            for (uint i = 1; i <= 100; i++)
                if (Send(Message(i, i % 2 == 0 ? Forward : 0)) == ControlsOutcome.Delivered)
                    taken++;

            Assert.That(taken, Is.LessThanOrEqualTo(ControlsForwardingRules.Burst * 2 + 5), "a burst, and the rate for the few milliseconds the loop took");
            Assert.That(Counted(ControlsOutcome.Dropped), Is.EqualTo(100 - taken), "the rest dropped, counted");
        }

        [Test]
        public void ARegionHoldsAtMostSixtyFourWindowsAndACrossingOverTheCapStillCrossesUnforwarded()
        {
            for (int i = 0; i < ControlsForwardingRules.WindowsPerRegion - 1; i++)
            {
                UUID id = UUID.Random();
                ScenePresence other = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = id, Scene = _scene }, child: true);
                Assert.That(_scene.IncomingChildAgentDataUpdate2(ControlsTestKit.CrossingUpdate(id, _sender, 5)), Is.EqualTo(ChildAgentUpdate2Response.Ok));
                Assert.That(other.HasOpenIncomingControlsWindow, Is.True, "window " + (i + 2));
            }

            UUID over = UUID.Random();
            ScenePresence last = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = over, Scene = _scene }, child: true);
            AgentData crossing = ControlsTestKit.CrossingUpdate(over, _sender, 5);
            Assert.That(_scene.IncomingChildAgentDataUpdate2(crossing), Is.EqualTo(ChildAgentUpdate2Response.Ok), "the crossing is taken");

            Assert.That(last.Authority.Epoch, Is.EqualTo(5u));
            Assert.That(last.HasOpenIncomingControlsWindow, Is.False, "and nothing is forwarded for it");
            Assert.That(crossing.AuthorityEpochTaken, Is.False, "and the epoch is not acknowledged (the answer carries no header), so the region left forwards nothing and does what it does for a region of the previous minor");
            Assert.That(Counted(ControlsOutcome.OverCap), Is.EqualTo(1));
            Assert.That(Send(Message(1), over), Is.EqualTo(ControlsOutcome.WindowClosed));
        }

        [Test]
        public void ANonsenseMessageDoesNotChangeTheAvatar()
        {
            ControlsForwardMessage nan = Message(1);
            nan.CameraAtAxis = new Vector3(float.NaN, 0f, 0f);

            Send(nan);

            Assert.That(_presence.CameraAtAxis, Is.Not.EqualTo(new Vector3(float.NaN, 0f, 0f)));
        }

        // ---- the route, on a real region's HTTP server -------------------------------------------------------------------------------------

        private string Route(UUID? agent = null)
        {
            return "/agent2/" + (agent ?? _client.AgentId) + "/" + _scene.RegionInfo.RegionHandle + "/controls";
        }

        private static byte[] Bytes(ControlsForwardMessage message)
        {
            using MemoryStream body = new MemoryStream();
            ProtoBuf.Serializer.Serialize(body, message);
            return body.ToArray();
        }

        private async Task<(int Status, string Body)> Put(byte[] body, string key = Key, UUID? agent = null)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:" + _server.Port + Route(agent));
            if (key != null)
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(Util.GenerateHttpAuthorization(key));
            request.Content = new ByteArrayContent(body);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }

        [Test]
        public async Task AMessageWithTheRightKeyIsTakenAndAnsweredOkAndTheAvatarSteers()
        {
            (int status, string body) = await Put(Bytes(Message(1, Forward | Fly)));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("OK"));
            Assert.That(_presence.AgentControlFlags, Is.EqualTo(Forward | Fly));
        }

        [TestCase(null)]
        [TestCase("wrong")]
        public async Task AMessageWithNoKeyOrTheWrongKeyIs401AndItsBodyIsNotRead(string key)
        {
            // declares ten gigabytes and sends none: a handler that read before it checked would wait for them
            string[] headers = key == null
                ? new[] { "Content-Type: application/octet-stream", "Content-Length: 10737418240" }
                : new[] { "Authorization: " + Util.GenerateHttpAuthorization(key), "Content-Type: application/octet-stream", "Content-Length: 10737418240" };

            (int status, _) = await RawHttp.Send((int)_server.Port, "PUT", Route(), headers, null);

            Assert.That(status, Is.EqualTo(401));
            Assert.That(_presence.AgentControlFlags, Is.EqualTo(0u));
            Assert.That(Counted(ControlsOutcome.BadKey), Is.EqualTo(1));
        }

        [Test]
        public async Task AMessageOverOneKibibyteIs413UnreadAndCounted()
        {
            string[] headers = { "Authorization: " + Util.GenerateHttpAuthorization(Key), "Content-Type: application/octet-stream", "Content-Length: " + (InterregionBounds.ControlsBytes + 1) };

            (int status, _) = await RawHttp.Send((int)_server.Port, "PUT", Route(), headers, null);

            Assert.That(status, Is.EqualTo(413));
            Assert.That(Counted(ControlsOutcome.TooLarge), Is.EqualTo(1));
            Assert.That(_presence.AgentControlFlags, Is.EqualTo(0u));
        }

        [Test]
        public async Task ABodyThatIsNotAMessageIs400()
        {
            (int status, _) = await Put(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF });

            Assert.That(status, Is.EqualTo(400));
            Assert.That(Counted(ControlsOutcome.Malformed), Is.EqualTo(1));
        }

        [Test]
        public async Task AFailureOfTheRegionInTakingAGoodMessageIs500AndCountedAsItsOwnOutcomeNotAsMalformed()
        {
            // The body reads well; what throws is the presence (here its position record is gone): a bug of this region, which must not be reported as the sender's bad body.
            typeof(EntityBase).GetField("m_posInfo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(_presence, null);

            (int status, string word) = await Put(Bytes(Message(1, Forward)));

            Assert.That(status, Is.EqualTo(500));
            Assert.That(word, Is.EqualTo("Error"), "one fixed word, nothing of the exception");
            Assert.That(Counted(ControlsOutcome.Failed), Is.EqualTo(1));
            Assert.That(Counted(ControlsOutcome.Malformed), Is.EqualTo(0));
        }

        [Test]
        public async Task TheRouteAnswersEachRefusalWithItsStatusAndNeverWithAnythingOfTheMessage()
        {
            Assert.That((await Put(Bytes(Message(1, sender: _stranger)))).Status, Is.EqualTo(403));
            Assert.That((await Put(Bytes(Message(1, sender: _registeredOther)))).Status, Is.EqualTo(403));
            Assert.That((await Put(Bytes(Message(1)), agent: UUID.Random())).Status, Is.EqualTo(403));
            Assert.That((await Put(Bytes(Message(1, epoch: 4)))).Status, Is.EqualTo(409));
            Assert.That((await Put(Bytes(Message(1)))).Status, Is.EqualTo(200));
            (int repeated, string word) = await Put(Bytes(Message(1)));
            Assert.That(repeated, Is.EqualTo(409));
            Assert.That(word, Is.EqualTo("stale"));
        }

        // ---- the sender: a presence that crossed out forwards its viewer's updates ----------------------------------------------------------

        private SimpleRegionInfo Entered(int port)
        {
            return new SimpleRegionInfo(_scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = (uint)port };
        }

        [Test]
        public async Task TheClientSendsToARealRegionAndReadsItsAnswer()
        {
            RegionClient client = new RegionClient(Key);

            (int status, string word) = await client.DoControlsForwardAsync(Entered((int)_server.Port), _client.AgentId, Message(1, Forward));
            (int wrongKey, _) = await new RegionClient("another key").DoControlsForwardAsync(Entered((int)_server.Port), _client.AgentId, Message(2, Fly));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(word, Is.EqualTo("OK"));
            Assert.That(wrongKey, Is.EqualTo(401));
            Assert.That(_presence.AgentControlFlags, Is.EqualTo(Forward));
        }

        [TestCase(404, ControlsOutcome.NotThere)]
        [TestCase(400, ControlsOutcome.NoAnswer)]
        public async Task ARegionOfThePreviousMinorAnswersWithAnErrorStatusAndTheClientReportsExactlyThatAndTheWindowEnds(int answer, ControlsOutcome counted)
        {
            // A 10.0.x /agent2/ handler ignores the action part of the path and reads the body as an AgentPutMessage: the body of a forwarded control does not read as one (see
            // AControlsBodyDoesNotReadAsAnAgentUpdate), so the old region answers 400. 404 is a proxy or a region that routes by path. Neither is "the epoch is unknown", and both end the window.
            using HttpListener old = new HttpListener();
            int port = TestPorts.Free();
            old.Prefixes.Add("http://127.0.0.1:" + port + "/");
            old.Start();
            Task serve = Task.Run(async () =>
            {
                HttpListenerContext context = await old.GetContextAsync();
                context.Response.StatusCode = answer;
                context.Response.Close();
            });

            (int status, _) = await new RegionClient(Key).DoControlsForwardAsync(Entered(port), _client.AgentId, Message(1));
            await serve;

            Assert.That(status, Is.EqualTo(answer));
            Assert.That(ControlsOutcomes.OfAnswer(status, null), Is.EqualTo(counted), "a neighbour that lacks the endpoint, never 'epoch unknown'");
        }

        [Test]
        public void AControlsBodyDoesNotReadAsAnAgentUpdateSoARegionOfThePreviousMinorAnswers400()
        {
            // What a 10.0.x DoAgent2Put does with the body: Deserialize<AgentPutMessage>. Field 1 of the agent update is length-delimited (a Guid); field 1 of the controls message is a varint, so the
            // old reader throws "Invalid wire-type" before it reads anything else, and nothing of the avatar's state in the old region is touched. This holds only while field 1 stays a varint.
            byte[] body = Bytes(Message(1, Forward));

            Assert.That(() => ProtoBuf.Serializer.Deserialize<AgentPutMessage>(new MemoryStream(body)), Throws.Exception);
        }

        [Test]
        public async Task SeveralForwardedMessagesToOneRegionShareOneConnection()
        {
            // A window forwards up to 40 messages a second for 5 s: each must not open a TCP connection (and a TLS handshake behind a proxy tier). The region process has the global certificate callback
            // that the script HTTP module (HttpRequestModule) adds, and an HttpWebRequest made while one is set is not sent through the runtime's shared client: it builds its own, and with it a connection.
            System.Net.Security.RemoteCertificateValidationCallback global = (sender, certificate, chain, errors) => errors == System.Net.Security.SslPolicyErrors.None;
            ServicePointManager.ServerCertificateValidationCallback += global;
            try
            {
                await SeveralForwardsShareOneConnection();
            }
            finally
            {
                ServicePointManager.ServerCertificateValidationCallback -= global;
            }
        }

        private async Task SeveralForwardsShareOneConnection()
        {
            int connections = 0;
            int served = 0;
            using System.Net.Sockets.TcpListener listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Task server = Task.Run(async () =>
            {
                while (true)
                {
                    System.Net.Sockets.TcpClient accepted;
                    try { accepted = await listener.AcceptTcpClientAsync(); }
                    catch (Exception) { return; }
                    Interlocked.Increment(ref connections);
                    _ = Task.Run(async () =>
                    {
                        using (accepted)
                        using (System.Net.Sockets.NetworkStream stream = accepted.GetStream())
                        {
                            byte[] buffer = new byte[4096];
                            string seen = "";
                            while (true)
                            {
                                int read;
                                try { read = await stream.ReadAsync(buffer); } catch (Exception) { return; }
                                if (read == 0)
                                    return;
                                seen += Encoding.ASCII.GetString(buffer, 0, read);
                                int end = seen.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                                if (end < 0)
                                    continue;
                                int length = 0;
                                foreach (string line in seen.Substring(0, end).Split("\r\n"))
                                    if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                                        length = int.Parse(line.Substring(15).Trim());
                                if (seen.Length - (end + 4) < length)
                                    continue;
                                seen = "";
                                Interlocked.Increment(ref served);
                                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nOK"));
                            }
                        }
                    });
                }
            });

            RegionClient client = new RegionClient(Key);
            for (uint i = 1; i <= 6; i++)
            {
                (int status, string word) = await client.DoControlsForwardAsync(Entered(port), _client.AgentId, Message(i));
                Assert.That((status, word), Is.EqualTo((200, "OK")));
            }
            listener.Stop();

            Assert.That(served, Is.EqualTo(6));
            Assert.That(connections, Is.EqualTo(1), "one connection for the six messages");
        }

        [Test]
        public async Task ARedirectIsAnAnswerAndIsNeverFollowedWithTheGridKey()
        {
            using HttpListener elsewhere = new HttpListener();
            int elsewherePort = TestPorts.Free();
            elsewhere.Prefixes.Add("http://127.0.0.1:" + elsewherePort + "/");
            elsewhere.Start();
            Task<HttpListenerContext> followed = elsewhere.GetContextAsync();

            using HttpListener redirecting = new HttpListener();
            int port = TestPorts.Free();
            redirecting.Prefixes.Add("http://127.0.0.1:" + port + "/");
            redirecting.Start();
            Task serve = Task.Run(async () =>
            {
                HttpListenerContext context = await redirecting.GetContextAsync();
                context.Response.StatusCode = 302;
                context.Response.RedirectLocation = "http://127.0.0.1:" + elsewherePort + "/agent2/";
                context.Response.Close();
            });

            (int status, _) = await new RegionClient(Key).DoControlsForwardAsync(Entered(port), _client.AgentId, Message(1));
            await serve;

            Assert.That(status, Is.EqualTo(302), "returned as the answer it is");
            Assert.That(await Task.WhenAny(followed, Task.Delay(300)), Is.Not.SameAs(followed), "and nothing was sent to the address it named");
        }

        [Test]
        public async Task ARegionThatDoesNotAnswerIsReportedAsNoAnswer()
        {
            (int status, _) = await new RegionClient(Key).DoControlsForwardAsync(Entered(TestPorts.Free()), _client.AgentId, Message(1));

            Assert.That(status, Is.EqualTo(0));
        }

        private ScenePresence Crossed(List<ControlsForwardMessage> sent, out SimpleRegionInfo target)
        {
            target = Neighbour(1001, 1000);
            _scene.ForwardedControlsSender = (_, __, message) =>
            {
                lock (sent)
                    sent.Add(message);
                return Task.FromResult((200, "OK"));
            };
            ScenePresence leaving = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: true);
            return leaving;
        }

        private static void WaitFor(Func<bool> condition, string what)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(3);
            while (!condition())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(until), "waited for " + what);
                System.Threading.Thread.Sleep(5);
            }
        }

        [Test]
        public void AChildAgentThatCrossedOutForwardsItsViewersUpdatesToTheRegionEntered()
        {
            List<ControlsForwardMessage> sent = new List<ControlsForwardMessage>();
            ScenePresence leaving = Crossed(sent, out SimpleRegionInfo target);
            Assert.That(leaving.OpenControlsForwarding(target, 7, 0), Is.True);

            leaving.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.UUID, Forward));
            WaitFor(() => { lock (sent) return sent.Count == 1; }, "the forwarded update");

            Assert.That(sent[0].Epoch, Is.EqualTo(7u));
            Assert.That(sent[0].SenderRegion, Is.EqualTo(_scene.RegionInfo.RegionHandle));
            Assert.That(sent[0].ControlFlags, Is.EqualTo(Forward));
            Assert.That(leaving.AgentControlFlags, Is.EqualTo(0u), "and applied nowhere here");
            leaving.StopControlsForwarding();
        }

        [Test]
        public void AChildAgentWithNoWindowForwardsNothing()
        {
            List<ControlsForwardMessage> sent = new List<ControlsForwardMessage>();
            ScenePresence leaving = Crossed(sent, out _);

            leaving.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.UUID, Forward));
            System.Threading.Thread.Sleep(80);

            Assert.That(sent, Is.Empty, "a neighbour's child agent, or a crossing to a region of the previous minor: the update is ignored as it always was");
        }

        [Test]
        public void WhatTheViewerSaidWhileTheUpdateWasOnItsWayIsTheFirstThingForwarded()
        {
            List<ControlsForwardMessage> sent = new List<ControlsForwardMessage>();
            ScenePresence leaving = Crossed(sent, out SimpleRegionInfo target);
            leaving.IsChildAgent = false;
            ControlsTestKit.PutInTransit(_scene, leaving.UUID);
            leaving.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.UUID, Forward));
            AgentData update = new AgentData();
            leaving.CopyToForRootAgent(update);   // the update is written: it carries Forward
            leaving.HandleAgentUpdate(null, ControlsTestKit.Update(leaving.UUID, Fly));   // the viewer says more while the update travels
            leaving.IsChildAgent = true;

            leaving.OpenControlsForwarding(target, 7, update.ControlFlags);
            WaitFor(() => { lock (sent) return sent.Count == 1; }, "the late update");

            Assert.That(update.ControlFlags, Is.EqualTo(Forward));
            Assert.That(sent[0].ControlFlags, Is.EqualTo(Fly), "not lost in the blackout of the hand-off");
            leaving.StopControlsForwarding();
        }

        [Test]
        public void ATakenBackCrossingStopsTheForwarding()
        {
            List<ControlsForwardMessage> sent = new List<ControlsForwardMessage>();
            ScenePresence leaving = Crossed(sent, out SimpleRegionInfo target);
            leaving.OpenControlsForwarding(target, 7, 0);

            leaving.MakeRootAgent(new Vector3(128f, 128f, 30f));

            Assert.That(leaving.IsForwardingControls, Is.False);
        }

        [Test]
        public void ARegionHoldsAtMostSixtyFourForwardingWindowsAndTheCrossingStillCrosses()
        {
            List<ControlsForwardMessage> sent = new List<ControlsForwardMessage>();
            ScenePresence first = Crossed(sent, out SimpleRegionInfo target);
            List<ScenePresence> windows = new List<ScenePresence>();
            for (int i = 0; i < ControlsForwardingRules.WindowsPerRegion; i++)
            {
                ScenePresence one = ControlsTestKit.Present(_scene, new MockClientAPI { AgentId = UUID.Random(), Scene = _scene }, child: true);
                Assert.That(one.OpenControlsForwarding(target, 7, 0), Is.True, "window " + (i + 1));
                windows.Add(one);
            }

            Assert.That(first.OpenControlsForwarding(target, 7, 0), Is.False, "the 65th: unforwarded");
            Assert.That(first.IsForwardingControls, Is.False);
            Assert.That(_scene.StatsReporter.Measurements.ControlsTotal(ControlsDirection.Sent, ControlsOutcome.OverCap), Is.EqualTo(1));
            foreach (ScenePresence one in windows)
                one.StopControlsForwarding();
        }

        [Test]
        public void TheMessageHasNoPositionVelocityOrForceAndIsFarUnderItsBound()
        {
            // The member list is the guarantee that a forwarded message can only steer: ADR 0045 point 8.
            List<string> members = new List<string>();
            foreach (System.Reflection.FieldInfo field in typeof(ControlsForwardMessage).GetFields())
                members.Add(field.Name);
            foreach (string name in members)
                Assert.That(name, Does.Not.Contain("Position").And.Not.Contain("Velocity").And.Not.Contain("Force").And.Not.Contain("Impulse"), name);

            Assert.That(Bytes(Message(1)).Length, Is.LessThan(300), "about 150 bytes; the bound is 1 KiB");
            Assert.That(InterregionBounds.ControlsBytes, Is.EqualTo(1024));
        }
    }
}

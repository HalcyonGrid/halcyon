using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Clients;
using Halcyon.Framework.Communications.Messages;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.ServiceConnectors.Interregion;
using Halcyon.Region.Framework.AvatarTransit;
using Halcyon.Region.Framework.AvatarTransit.SendStates;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.Region.Tests
{
    /// <summary>
    /// The cancel and the query of a crossing (ADR 0045 points 6 and 7, handoff brief 63c-3 items 3 and 4): the two routes on a real region's HTTP server, the client that calls them, and the region left's commit rule,
    /// each branch with a fake region client and a region of the previous minor modelled as 63c-2's tests do (a <c>400</c>, a <c>404</c>).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class CrossingCancelAndQueryTests
    {
        private const string Key = "key";
        private const ulong Chain = ControlsTestKit.Chain;

        private Scene _scene;
        private BaseHttpServer _server;
        private RESTInterregionComms _comms;
        private MockClientAPI _client;
        private ScenePresence _presence;
        private ulong _sender;
        private ulong _otherRegistered;
        private ulong _stranger;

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
            _otherRegistered = north.RegionHandle;
            _stranger = Neighbour(1002, 1000).RegionHandle;
            _scene.SurroundingRegions.Registered = new RegisteredRegions(() => new List<SimpleRegionInfo> { west, north });

            _client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            _presence = ControlsTestKit.Present(_scene, _client, child: true);
            AgentData update = ControlsTestKit.CrossingUpdate(_client.AgentId, _sender, 5);
            update.Position = new Vector3(128f, 100f, (float)_scene.Heightmap[128, 100] + 1.5f);
            update.Appearance = new AvatarAppearance(UUID.Zero, null, null, AvatarAppearance.GetDefaultVisualParams());
            update.SerializedAttachments = null;
            update.AgentDataCreatedOn = _presence.CrossingClock();
            Assert.That(_scene.IncomingChildAgentDataUpdate2(update), Is.EqualTo(ChildAgentUpdate2Response.Ok));
            Assert.That(_presence.IsProvisionalRoot, Is.True);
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

        private SimpleRegionInfo Entered(int port)
        {
            return new SimpleRegionInfo(_scene.RegionInfo.RegionLocX, _scene.RegionInfo.RegionLocY, new IPEndPoint(IPAddress.Loopback, 9001), "127.0.0.1") { HttpPort = (uint)port };
        }

        private long Received(CrossingMessageKind kind, CrossingAnswer answer)
        {
            return _scene.StatsReporter.Measurements.AuthorityMessagesTotal(kind, ControlsDirection.Received, answer);
        }

        private long Sent(CrossingMessageKind kind, CrossingAnswer answer)
        {
            return _scene.StatsReporter.Measurements.AuthorityMessagesTotal(kind, ControlsDirection.Sent, answer);
        }

        // ---- the routes, on a real region's HTTP server ---------------------------------------------------------------------------------

        private string Route(ulong sender, ulong chain, uint epoch, UUID? agent = null, ulong? target = null)
        {
            return "/agent2/" + (agent ?? _client.AgentId) + "/" + (target ?? _scene.RegionInfo.RegionHandle) + "/crossing/" + sender + "/" + chain + "/" + epoch;
        }

        private async Task<(int Status, string Body)> Call(HttpMethod method, string route, string key = Key)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(method, "http://127.0.0.1:" + _server.Port + route);
            if (key != null)
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(Util.GenerateHttpAuthorization(key));
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }

        [Test]
        public async Task ACancelFromTheSenderOfTheEpochIs200RemovedAndTheCharacterIsGone()
        {
            (int status, string body) = await Call(HttpMethod.Delete, Route(_sender, Chain, 5));

            Assert.That(status, Is.EqualTo(200));
            Assert.That(body, Is.EqualTo("removed"));
            Assert.That(_presence.IsProvisionalRoot, Is.False);
            Assert.That(_presence.PhysicsActor, Is.Null);
            Assert.That(Received(CrossingMessageKind.Cancel, CrossingAnswer.Removed), Is.EqualTo(1));
        }

        [Test]
        public async Task ACancelBeforeItsUpdateIs200RecordedAndTheLateUpdateIsRefused()
        {
            (int status, string body) = await Call(HttpMethod.Delete, Route(_sender, Chain, 9, agent: _client.AgentId));
            AgentData late = ControlsTestKit.CrossingUpdate(_client.AgentId, _sender, 9);
            ChildAgentUpdate2Response answer = _scene.IncomingChildAgentDataUpdate2(late);

            Assert.That((status, body), Is.EqualTo((200, "recorded")));
            Assert.That(answer, Is.EqualTo(ChildAgentUpdate2Response.AccessDenied));
        }

        [TestCase(null)]
        [TestCase("wrong")]
        public async Task ACallWithNoKeyOrTheWrongKeyIs401WithNoBodyReadAndNothingChanges(string key)
        {
            string[] headers = key == null
                ? new[] { "Content-Length: 10737418240" }
                : new[] { "Authorization: " + Util.GenerateHttpAuthorization(key), "Content-Length: 10737418240" };

            (int status, _) = await RawHttp.Send((int)_server.Port, "DELETE", Route(_sender, Chain, 5), headers, null);
            (int statusGet, _) = await RawHttp.Send((int)_server.Port, "GET", Route(_sender, Chain, 5), headers, null);

            Assert.That(status, Is.EqualTo(401));
            Assert.That(statusGet, Is.EqualTo(401));
            Assert.That(_presence.IsProvisionalRoot, Is.True, "nothing was cancelled");
            Assert.That(Received(CrossingMessageKind.Cancel, CrossingAnswer.Refused), Is.EqualTo(1));
            Assert.That(Received(CrossingMessageKind.Query, CrossingAnswer.Refused), Is.EqualTo(1));
        }

        [Test]
        public async Task ABodyOverTheBoundIs413UnreadAndNothingChanges()
        {
            string[] headers = { "Authorization: " + Util.GenerateHttpAuthorization(Key), "Content-Length: " + (InterregionBounds.CrossingBytes + 1) };

            (int status, _) = await RawHttp.Send((int)_server.Port, "DELETE", Route(_sender, Chain, 5), headers, null);

            Assert.That(status, Is.EqualTo(413));
            Assert.That(_presence.IsProvisionalRoot, Is.True);
            Assert.That(Received(CrossingMessageKind.Cancel, CrossingAnswer.Refused), Is.EqualTo(1));
        }

        [TestCase("/agent2/{0}/{1}/crossing/{2}/{3}")]
        [TestCase("/agent2/{0}/{1}/crossing/{2}/{3}/5/6")]
        [TestCase("/agent2/{0}/{1}/crossing/{2}/notanumber/5")]
        [TestCase("/agent2/{0}/{1}/crossing/{2}/{3}/-5")]
        [TestCase("/agent2/{0}/{1}/crossing/{2}/{3}/99999999999")]
        public async Task APathThatIsNotTheShapeIs400AndNothingChanges(string shape)
        {
            string route = string.Format(shape, _client.AgentId, _scene.RegionInfo.RegionHandle, _sender, Chain);

            (int cancel, _) = await Call(HttpMethod.Delete, route);
            (int query, _) = await Call(HttpMethod.Get, route);

            Assert.That(cancel, Is.EqualTo(400));
            Assert.That(query, Is.EqualTo(400));
            Assert.That(_presence.IsProvisionalRoot, Is.True);
        }

        [Test]
        public async Task ACancelFromARegionTheGridDoesNotKnowOrThatIsNotTheCrossingsSenderIs403AndRecordsNothing()
        {
            Assert.That((await Call(HttpMethod.Delete, Route(_stranger, Chain, 5))).Status, Is.EqualTo(403));
            Assert.That((await Call(HttpMethod.Delete, Route(_otherRegistered, Chain, 5))).Status, Is.EqualTo(403));
            Assert.That((await Call(HttpMethod.Delete, Route(_scene.RegionInfo.RegionHandle, Chain, 5))).Status, Is.EqualTo(403));
            Assert.That((await Call(HttpMethod.Delete, Route(_sender, 0, 5))).Status, Is.EqualTo(403));

            Assert.That(_presence.IsProvisionalRoot, Is.True);
            Assert.That(_presence.IsCrossingCancelled(Chain, 5, _otherRegistered), Is.False);
            Assert.That(Received(CrossingMessageKind.Cancel, CrossingAnswer.Refused), Is.EqualTo(4));
        }

        [Test]
        public async Task ACallForARegionThatIsNotHereIs421()
        {
            Assert.That((await Call(HttpMethod.Delete, Route(_sender, Chain, 5, target: 1))).Status, Is.EqualTo(421));
            Assert.That((await Call(HttpMethod.Get, Route(_sender, Chain, 5, target: 1))).Status, Is.EqualTo(421));
        }

        [Test]
        public async Task TheQueryAnswersProvisionalThenRootAndUnknownForAnotherEpoch()
        {
            Assert.That(await Call(HttpMethod.Get, Route(_sender, Chain, 5)), Is.EqualTo((200, "provisional")));
            Assert.That(await Call(HttpMethod.Get, Route(_sender, Chain, 6)), Is.EqualTo((200, "unknown")));
            Assert.That((await Call(HttpMethod.Get, Route(_stranger, Chain, 5))).Status, Is.EqualTo(403));

            SceneObjectPart parent = _presence.MakeRootAgent(_presence.AbsolutePosition);
            _presence.PostProcessMakeRootAgent(parent, false);
            Assert.That(await Call(HttpMethod.Get, Route(_sender, Chain, 5)), Is.EqualTo((200, "root")));
            Assert.That(Received(CrossingMessageKind.Query, CrossingAnswer.Provisional), Is.EqualTo(1));
            Assert.That(Received(CrossingMessageKind.Query, CrossingAnswer.Root), Is.EqualTo(1));
        }

        [Test]
        public async Task TheGetOfAnotherActionIsStillTheWaitForAPresenceOfToday()
        {
            (int status, string body) = await Call(HttpMethod.Get, "/agent2/" + _client.AgentId + "/" + _scene.RegionInfo.RegionHandle + "/");

            Assert.That((status, body), Is.EqualTo((200, "True")), "the previous minor's handler is untouched: a present avatar answers at once");
        }

        // ---- the client, against a real region and against the previous minor --------------------------------------------------------------

        [Test]
        public async Task TheClientCancelsAndQueriesARealRegionAndReadsItsAnswer()
        {
            RegionClient client = new RegionClient(Key);

            (int query, string queried) = await client.DoCrossingCallAsync(HttpMethod.Get, Entered((int)_server.Port), _client.AgentId, _sender, Chain, 5);
            (int cancel, string cancelled) = await client.DoCrossingCallAsync(HttpMethod.Delete, Entered((int)_server.Port), _client.AgentId, _sender, Chain, 5);
            (int wrongKey, _) = await new RegionClient("another key").DoCrossingCallAsync(HttpMethod.Delete, Entered((int)_server.Port), _client.AgentId, _sender, Chain, 5);

            Assert.That((query, queried), Is.EqualTo((200, "provisional")));
            Assert.That((cancel, cancelled), Is.EqualTo((200, "removed")));
            Assert.That(wrongKey, Is.EqualTo(401));
            Assert.That(_presence.IsProvisionalRoot, Is.False);
        }

        [TestCase(400)]
        [TestCase(404)]
        public async Task ARegionOfThePreviousMinorAnswers400Or404AndTheSenderReadsNoAnswer(int answer)
        {
            // A 10.0.x region reads a DELETE /agent2/ it has no route for as a 400 or 404, and its GET /agent2/ is the wait for a presence: neither is an answer to a cancel or a query.
            using HttpListener old = new HttpListener();
            int port = TestPorts.Free();
            old.Prefixes.Add("http://127.0.0.1:" + port + "/");
            old.Start();
            Task serve = Task.Run(async () =>
            {
                for (int i = 0; i < 2; i++)
                {
                    HttpListenerContext context = await old.GetContextAsync();
                    context.Response.StatusCode = answer;
                    context.Response.Close();
                }
            });

            (int cancel, string cancelWord) = await new RegionClient(Key).DoCrossingCallAsync(HttpMethod.Delete, Entered(port), _client.AgentId, _sender, Chain, 5);
            (int query, string queryWord) = await new RegionClient(Key).DoCrossingCallAsync(HttpMethod.Get, Entered(port), _client.AgentId, _sender, Chain, 5);
            await serve;

            Assert.That(cancel, Is.EqualTo(answer));
            Assert.That(CrossingAuthorityNames.Read(CrossingMessageKind.Cancel, cancel, cancelWord), Is.EqualTo(CrossingAnswer.Unreachable));
            Assert.That(CrossingAuthorityNames.Read(CrossingMessageKind.Query, query, queryWord), Is.EqualTo(CrossingAnswer.Unreachable));
        }

        [Test]
        public void ThePreviousMinorsWaitForAPresenceAnswersTrueAndThatIsNotAnAnswerToAQuery()
        {
            Assert.That(CrossingAuthorityNames.Read(CrossingMessageKind.Query, 200, "True"), Is.EqualTo(CrossingAnswer.Unreachable));
            Assert.That(CrossingAuthorityNames.Read(CrossingMessageKind.Query, 200, "removed"), Is.EqualTo(CrossingAnswer.Unreachable), "a cancel's word is not a query's answer");
            Assert.That(CrossingAuthorityNames.Read(CrossingMessageKind.Cancel, 200, "unknown"), Is.EqualTo(CrossingAnswer.Unreachable));
            Assert.That(CrossingAuthorityNames.Read(CrossingMessageKind.Query, 0, null), Is.EqualTo(CrossingAnswer.Unreachable));
            Assert.That(CrossingAuthorityNames.Read(CrossingMessageKind.Query, 403, "refused"), Is.EqualTo(CrossingAnswer.Refused));
        }

        [Test]
        public async Task ANoAnswerIsCountedAsSentUnreachable()
        {
            _scene.CrossingMessageSender = (kind, target, agent, sender, chain, epoch) => Task.FromResult((0, (string)null));

            CrossingAnswer answer = await _scene.SendCrossingMessageAsync(CrossingMessageKind.Query, Entered(1), _client.AgentId, Chain, 5);

            Assert.That(answer, Is.EqualTo(CrossingAnswer.Unreachable));
            Assert.That(Sent(CrossingMessageKind.Query, CrossingAnswer.Unreachable), Is.EqualTo(1));
        }

        // ---- the region left's commit rule, with a fake region client ---------------------------------------------------------------------

        private sealed class Calls
        {
            public readonly List<(CrossingMessageKind Kind, UUID Agent, ulong Sender, ulong Chain, uint Epoch, bool StillChild)> Sent = new List<(CrossingMessageKind, UUID, ulong, ulong, uint, bool)>();
            public (int Status, string Word) Answer = (0, null);
            /// <summary>Answers given first, one each; then <see cref="Answer"/> for every call after.</summary>
            public readonly Queue<(int Status, string Word)> Script = new Queue<(int, string)>();
        }

        // The avatar as the region left holds it once it has crossed out: a child, with a transit of its own and a state that has sent the update.
        private (SendAvatarState State, InTransitAvatar Avatar, ScenePresence Left, Calls Calls) Left(TransitType type = TransitType.OutboundCrossing, bool taken = true, int releaseMilliseconds = 50)
        {
            MockClientAPI client = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            ScenePresence left = ControlsTestKit.Present(_scene, client, child: true);
            SimpleRegionInfo destination = Entered(1);
            InTransitAvatar avatar = new InTransitAvatar(null, new TransitArguments { UserId = client.AgentId, Type = type, DestinationRegion = destination }, null)
            {
                ScenePresence = left, ReleaseTimeoutMilliseconds = releaseMilliseconds, QueryIntervalMilliseconds = 5, MaxProvisionalPolls = 3,
            };
            SendAvatarState state = new SendAvatarState(avatar, null);
            state.Answered(7, Chain, taken);
            Calls calls = new Calls();
            _scene.CrossingMessageSender = (kind, target, agent, sender, chain, epoch) =>
            {
                calls.Sent.Add((kind, agent, sender, chain, epoch, left.IsChildAgent));
                return Task.FromResult(calls.Script.Count > 0 ? calls.Script.Dequeue() : calls.Answer);
            };
            return (state, avatar, left, calls);
        }

        private static void RollBack(SendAvatarState state)
        {
            state.Rollback();
        }

        // What else the state undoes (the attachments' scripts started again, the child presence dropped): a mark in the same stack, to see whether it ran.
        private static bool[] OtherUndoes(SendAvatarState state)
        {
            bool[] ran = new bool[1];
            Stack<Action> stack = (Stack<Action>)typeof(TransitStateBase).GetField("RollbackActions", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(state);
            stack.Push(() => ran[0] = true);
            return ran;
        }

        [Test]
        public void AFailureBeforeTheViewerIsToldCancelsAtTheRegionEnteredFirstAndThenMakesTheAvatarARootAgain()
        {
            var (state, _, left, calls) = Left();
            calls.Answer = (200, "removed");
            state.ArmRollback(new Vector3(128f, 128f, 30f));

            RollBack(state);

            Assert.That(calls.Sent.Count, Is.EqualTo(1));
            Assert.That(calls.Sent[0].Kind, Is.EqualTo(CrossingMessageKind.Cancel));
            Assert.That(calls.Sent[0].Agent, Is.EqualTo(left.UUID));
            Assert.That(calls.Sent[0].Sender, Is.EqualTo(_scene.RegionInfo.RegionHandle), "this region is the sender");
            Assert.That((calls.Sent[0].Chain, calls.Sent[0].Epoch), Is.EqualTo((Chain, 7u)), "the chain and the epoch that were sent");
            Assert.That(calls.Sent[0].StillChild, Is.True, "the cancel goes before the avatar is a root here again");
            Assert.That(left.IsChildAgent, Is.False, "and then it is a root");
            Assert.That(Sent(CrossingMessageKind.Cancel, CrossingAnswer.Removed), Is.EqualTo(1));
        }

        [Test]
        public void ACrossingTheRegionEnteredDidNotAcknowledgeSendsNoCancelAndRollsBackAsToday()
        {
            var (state, _, left, calls) = Left(taken: false);
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();

            RollBack(state);

            Assert.That(calls.Sent, Is.Empty, "a region of the previous minor is sent nothing it cannot read");
            Assert.That(left.IsChildAgent, Is.False, "an unacknowledged crossing keeps today's rollback, even after the viewer was told");
        }

        [Test]
        public void ATeleportSendsNoCancel()
        {
            var (state, _, left, calls) = Left(type: TransitType.OutboundTeleport);
            state.ArmRollback(new Vector3(128f, 128f, 30f));

            RollBack(state);

            Assert.That(calls.Sent, Is.Empty);
            Assert.That(left.IsChildAgent, Is.False);
        }

        [Test]
        public async Task AReleaseInTimeAsksNothing()
        {
            var (state, avatar, left, calls) = Left(releaseMilliseconds: 5000);
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();
            Task waiting = state.AwaitRelease();

            avatar.AvatarReleased();
            await waiting;

            Assert.That(calls.Sent, Is.Empty);
            Assert.That(left.IsChildAgent, Is.True);
        }

        [Test]
        public async Task ATimeOutWithTheRegionEnteredSayingRootIsALostReleaseAndTheCrossingIsDone()
        {
            var (state, _, left, calls) = Left();
            calls.Answer = (200, "root");
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();

            await state.AwaitRelease();

            Assert.That(calls.Sent.Count, Is.EqualTo(1));
            Assert.That(calls.Sent[0].Kind, Is.EqualTo(CrossingMessageKind.Query));
            Assert.That(left.IsChildAgent, Is.True, "no rollback: the avatar is a root over there");
            Assert.That(Sent(CrossingMessageKind.Query, CrossingAnswer.Root), Is.EqualTo(1));
        }

        [Test]
        public void ATimeOutWithTheRegionEnteredSayingUnknownRollsBackWithTheCancelFirstAndThenARoot()
        {
            var (state, _, left, calls) = Left();
            calls.Answer = (200, "unknown");
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            bool[] otherUndoes = OtherUndoes(state);
            state.Commit();

            SendAvatarException thrown = Assert.Throws<SendAvatarException>(() => state.AwaitRelease().GetAwaiter().GetResult());
            Assert.That(thrown.Reason, Is.EqualTo(CrossingReason.Timeout));
            calls.Answer = (200, "nothing");
            RollBack(state);

            Assert.That(calls.Sent.ConvertAll(c => c.Kind), Is.EqualTo(new[] { CrossingMessageKind.Query, CrossingMessageKind.Cancel }));
            Assert.That(calls.Sent[1].StillChild, Is.True, "the cancel is before the avatar is a root here again");
            Assert.That(left.IsChildAgent, Is.False, "only an unknown crossing may be taken back");
            Assert.That(otherUndoes[0], Is.True, "and all of it is undone");
        }

        [Test]
        public async Task AProvisionalAnswerIsAskedAgainUntilTheRegionEnteredSaysRootAndTheCrossingIsDone()
        {
            var (state, _, left, calls) = Left();
            calls.Script.Enqueue((200, "provisional"));
            calls.Script.Enqueue((200, "provisional"));
            calls.Answer = (200, "root");
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();

            await state.AwaitRelease();

            Assert.That(calls.Sent.ConvertAll(c => c.Kind), Is.EqualTo(new[] { CrossingMessageKind.Query, CrossingMessageKind.Query, CrossingMessageKind.Query }), "asked again while the viewer was on its way, and never a cancel");
            Assert.That(left.IsChildAgent, Is.True, "no rollback: the avatar is a root over there");
            Assert.That(Sent(CrossingMessageKind.Query, CrossingAnswer.Provisional), Is.EqualTo(2));
            Assert.That(Sent(CrossingMessageKind.Query, CrossingAnswer.Root), Is.EqualTo(1));
        }

        [Test]
        public void AProvisionalAnswerThatBecomesUnknownIsATimeOutAndTheAvatarIsTakenBackWithTheCancelFirst()
        {
            var (state, _, left, calls) = Left();
            calls.Script.Enqueue((200, "provisional"));
            calls.Answer = (200, "unknown");
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();

            SendAvatarException thrown = Assert.Throws<SendAvatarException>(() => state.AwaitRelease().GetAwaiter().GetResult());
            Assert.That(thrown.Reason, Is.EqualTo(CrossingReason.Timeout));
            calls.Answer = (200, "nothing");
            RollBack(state);

            Assert.That(calls.Sent.ConvertAll(c => c.Kind), Is.EqualTo(new[] { CrossingMessageKind.Query, CrossingMessageKind.Query, CrossingMessageKind.Cancel }));
            Assert.That(left.IsChildAgent, Is.False, "the region entered has refused the viewer's late arrival, so this region is the avatar's root");
        }

        [Test]
        public async Task ANoAnswerIsAskedAgainAndAnAnswerAfterItIsTaken()
        {
            var (state, _, left, calls) = Left();
            calls.Script.Enqueue((0, null));
            calls.Script.Enqueue((404, null));
            calls.Answer = (200, "root");
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();

            await state.AwaitRelease();

            Assert.That(calls.Sent.Count, Is.EqualTo(3));
            Assert.That(Sent(CrossingMessageKind.Query, CrossingAnswer.Unreachable), Is.EqualTo(2));
            Assert.That(left.IsChildAgent, Is.True);
        }

        [TestCase(0, null)]
        [TestCase(400, null)]
        [TestCase(404, null)]
        [TestCase(200, "True")]
        [TestCase(500, "Failed")]
        public async Task ARegionEnteredThatNeverAnswersIsAskedACoupleOfTimesAndThenGivenUpOnWithoutARollback(int status, string word)
        {
            var (state, _, left, calls) = Left();
            calls.Answer = (status, word);
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            bool[] otherUndoes = OtherUndoes(state);
            state.Commit();

            HandoffEnd end = await state.AwaitRelease();   // it returns: no exception, so the transit controller runs no rollback; the crossing is ended by CompleteHandoff

            Assert.That(end, Is.EqualTo(HandoffEnd.GaveUp));
            Assert.That(calls.Sent.ConvertAll(c => c.Kind), Is.EqualTo(new[] { CrossingMessageKind.Query, CrossingMessageKind.Query, CrossingMessageKind.Query }), "CommitRules.QueryAttempts tries, never a cancel");
            Assert.That(Sent(CrossingMessageKind.Query, CrossingAnswer.Unreachable), Is.EqualTo(CommitRules.QueryAttempts));
            Assert.That(left.IsChildAgent, Is.True, "never a root again here on its own");
            Assert.That(otherUndoes[0], Is.False, "nothing at the region entered is dropped and no attachment is started again: the avatar may be a root there");
        }

        [Test]
        public void AnUpdateWhoseAnswerWasLostIsCancelledAtTheRegionEnteredWithTheCancelOnlyAndNeverTheQuery()
        {
            var (state, _, left, calls) = Left(taken: false);
            state.Answered(7, Chain, false, ChildAgentUpdate2Response.Error);
            calls.Answer = (400, null);   // a region of the previous minor: harmless

            RollBack(state);

            Assert.That(calls.Sent.ConvertAll(c => c.Kind), Is.EqualTo(new[] { CrossingMessageKind.Cancel }), "the delete, never the get");
            Assert.That((calls.Sent[0].Chain, calls.Sent[0].Epoch), Is.EqualTo((Chain, 7u)));
        }

        /// <summary>What the region left did, in order: the messages it sent and its location stated again (ADR 0048, the review of A8 stage 1).</summary>
        private List<string> Steps((SendAvatarState State, InTransitAvatar Avatar, ScenePresence Left, Calls Calls) left)
        {
            List<string> steps = new List<string>();
            _scene.CrossingMessageSender = (kind, target, agent, sender, chain, epoch) =>
            {
                lock (steps) steps.Add(kind == CrossingMessageKind.Cancel ? "cancel" : "query");
                return Task.FromResult(left.Calls.Script.Count > 0 ? left.Calls.Script.Dequeue() : left.Calls.Answer);
            };
            _scene.EventManager.OnRestateRootAgentScene += (agent, scene) =>
            {
                if (agent == left.Left.UUID && scene == _scene)
                    lock (steps) steps.Add("restate");
            };
            return steps;
        }

        [Test]
        public void ARideTheRegionLeftKeepsAfterItsCancelHasItsLocationStatedAgainAfterTheCancel()
        {
            var left = Left();
            left.Calls.Answer = (200, "removed");
            List<string> steps = Steps(left);
            left.State.ArmRollback(new Vector3(128f, 128f, 30f));

            RollBack(left.State);

            Assert.That(steps, Is.EqualTo(new[] { "cancel", "restate" }), "the region entered reported the avatar there when it held it: the region that keeps it says it is here, after the cancel");
        }

        [Test]
        public void AnUpdateWhoseAnswerWasLostHasTheLocationStatedAgainAfterTheCancel()
        {
            var left = Left(taken: false);
            left.State.Answered(7, Chain, false, ChildAgentUpdate2Response.Error);
            left.Calls.Answer = (200, "removed");
            List<string> steps = Steps(left);

            RollBack(left.State);

            Assert.That(steps, Is.EqualTo(new[] { "cancel", "restate" }), "the region left never became a child, so nothing else reports it here again");
        }

        [Test]
        public void ACrossingThatIsNotTakenBackStatesNothing()
        {
            var left = Left();
            List<string> steps = Steps(left);
            left.State.ArmRollback(new Vector3(128f, 128f, 30f));
            left.State.Commit();   // the viewer was told to cross: the region left keeps nothing

            RollBack(left.State);

            Assert.That(steps, Is.Empty);
        }

        [Test]
        public void ARefusedOrUnavailableUpdateSendsNoCancelBecauseTheRegionEnteredSaidSo()
        {
            var (state, _, _, calls) = Left(taken: false);
            state.Answered(7, Chain, false, ChildAgentUpdate2Response.AccessDenied);
            state.Answered(8, Chain, false, ChildAgentUpdate2Response.MethodNotAvailalble);

            RollBack(state);

            Assert.That(calls.Sent, Is.Empty);
        }

        [Test]
        public void ATeleportWhoseAnswerWasLostSendsNoCancel()
        {
            var (state, _, _, calls) = Left(type: TransitType.OutboundTeleport, taken: false);
            state.Answered(7, Chain, false, ChildAgentUpdate2Response.Error);

            RollBack(state);

            Assert.That(calls.Sent, Is.Empty);
        }

        [Test]
        public async Task ARegionEnteredThatKeepsSayingProvisionalIsAskedTheBoundedNumberOfTimesAndThenGivenUpOn()
        {
            var (state, avatar, _, calls) = Left();
            calls.Answer = (200, "provisional");
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();

            HandoffEnd end = await state.AwaitRelease();

            Assert.That(end, Is.EqualTo(HandoffEnd.GaveUp));
            Assert.That(calls.Sent.Count, Is.EqualTo(1 + avatar.MaxProvisionalPolls));
        }

        [Test]
        public void TheRegionEnteredsTimeOutIsLongerThanTheRegionLeftsWholeDecisionWindow()
        {
            // While the region left is still deciding (the release wait, then the query and its retries), the region entered answers provisional or root and never unknown because its own timer ran out first.
            Assert.That(ProvisionalRules.Timeout, Is.GreaterThan(CommitRules.DecisionWindow), "the order the two durations must keep");
            Assert.That(ProvisionalRules.Timeout - CommitRules.DecisionWindow, Is.GreaterThanOrEqualTo(TimeSpan.FromSeconds(5)), "with room for the time between the acceptance and the queueing of the event");
            Assert.That(CommitRules.DecisionWindow, Is.EqualTo(CommitRules.ReleaseWait + CommitRules.QueryAttempts * CommitRules.QueryCallBound + (CommitRules.QueryAttempts - 1) * CommitRules.QueryInterval));
            InTransitAvatar fresh = new InTransitAvatar(null, new TransitArguments { UserId = UUID.Random(), Type = TransitType.OutboundTeleport }, null);
            Assert.That(fresh.ReleaseTimeoutMilliseconds, Is.EqualTo((int)CommitRules.ReleaseWait.TotalMilliseconds), "the wait the avatar really makes is the named one");
            Assert.That(CommitRules.MaxProvisionalPolls * CommitRules.QueryInterval, Is.GreaterThan(ProvisionalRules.Timeout), "and the asking outlasts the region entered's time-out, so that it ends in an answer");
        }

        // ---- giving up leaves nothing of the avatar behind, and closes the viewer's circuit -------------------------------------------------

        private SceneObjectGroup Worn(ScenePresence wearer)
        {
            PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
            shape.State = 1;
            SceneObjectPart root = new SceneObjectPart(wearer.UUID, shape, new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Hat", OwnerID = wearer.UUID };
            SceneObjectGroup group = new SceneObjectGroup(root);
            _scene.AddNewSceneObject(group, false);
            wearer.AddAttachment(group);
            return group;
        }

        private (SendAvatarState State, ScenePresence Left, MockClientAPI Viewer, MockClientAPI Watcher, SceneObjectGroup Hat, SceneObjectPart Seat, Calls Calls) Departed(bool seated = false)
        {
            MockClientAPI viewer = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            ScenePresence left = ControlsTestKit.Present(_scene, viewer, child: true);
            SceneObjectGroup hat = Worn(left);
            SceneObjectPart seat = null;
            if (seated)
            {
                PrimitiveBaseShape shape = PrimitiveBaseShape.CreateBox();
                SceneObjectPart root = new SceneObjectPart(left.UUID, shape, new Vector3(100, 100, 40), Quaternion.Identity, Vector3.Zero, false) { Name = "Seat", OwnerID = left.UUID };
                SceneObjectGroup chair = new SceneObjectGroup(root);
                _scene.AddNewSceneObject(chair, false);
                seat = chair.RootPart;
                seat.AddSeatedAvatar(left, false);
            }

            // another viewer here whose draw distance does not reach the region entered: it is the one sent the kill
            MockClientAPI watcherClient = new MockClientAPI { AgentId = UUID.Random(), Scene = _scene };
            ScenePresence watcher = ControlsTestKit.Present(_scene, watcherClient, child: false);
            typeof(ScenePresence).GetField("m_DrawDistance", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(watcher, 0f);

            InTransitAvatar avatar = new InTransitAvatar(null, new TransitArguments { UserId = viewer.AgentId, Type = TransitType.OutboundCrossing, DestinationRegion = Neighbour(999, 1000), RideOnPart = seat }, _scene.StatsReporter.Measurements)
            {
                ScenePresence = left, ReleaseTimeoutMilliseconds = 20, QueryIntervalMilliseconds = 5, MaxProvisionalPolls = 3,
            };
            SendAvatarState state = new SendAvatarState(avatar, null);
            state.Answered(7, Chain, true);
            Calls calls = new Calls();
            _scene.CrossingMessageSender = (kind, target, agent, sender, chain, epoch) =>
            {
                calls.Sent.Add((kind, agent, sender, chain, epoch, left.IsChildAgent));
                return Task.FromResult(calls.Script.Count > 0 ? calls.Script.Dequeue() : calls.Answer);
            };
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();
            return (state, left, viewer, watcherClient, hat, seat, calls);
        }

        private static async Task<bool> Eventually(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++)
                await Task.Delay(25);
            return condition();
        }

        [Test]
        public async Task GivingUpOnARegionEnteredThatCannotBeAskedLeavesNothingOfTheAvatarInThisRegionAndClosesItsCircuit()
        {
            var (state, left, viewer, watcher, hat, seat, calls) = Departed(seated: true);
            calls.Answer = (0, null);
            Assert.That(seat.NumAvatarsSeated, Is.EqualTo(1));

            await state.CompleteHandoff();

            Assert.That(left.GetAttachments(), Is.Empty, "no attachment is left in the avatar's list");
            Assert.That(_scene.GetSceneObjectPart(hat.RootPart.UUID), Is.Null, "and none in this region's scene");
            Assert.That(seat.NumAvatarsSeated, Is.EqualTo(0), "no seat is held");
            Assert.That(watcher.KillsSent, Is.GreaterThan(0), "the viewers here are told to forget the avatar");
            Assert.That(await Eventually(() => viewer.KickedEvenIfChildWith != null), Is.True, "the viewer's circuit here is closed with a message, so that the resident logs in again and does not stand frozen");
            Assert.That(viewer.KickedEvenIfChildWith, Does.Contain("log in"));
        }

        [Test]
        public async Task GivingUpIsCountedRolledBackUnreachableAndNotCompleted()
        {
            var (state, _, _, _, _, _, calls) = Departed();
            calls.Answer = (0, null);
            using var crossings = new Microsoft.Extensions.Diagnostics.Metrics.Testing.MetricCollector<long>(null, RegionMetrics.MeterName, "halcyon.region.crossings");

            await state.CompleteHandoff();

            var mine = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(crossings.GetMeasurementSnapshot(), m => (string)m.Tags["halcyon.region.id"] == _scene.RegionInfo.RegionID.ToString()));
            Assert.That(mine.Count, Is.EqualTo(1));
            Assert.That(mine[0].Tags["halcyon.outcome"], Is.EqualTo("rolled_back"));
            Assert.That(mine[0].Tags["halcyon.crossing.reason"], Is.EqualTo("unreachable"));
        }

        [Test]
        public async Task ARegionEnteredThatSaysRootRunsTheSameTailAndDoesNotCloseTheCircuit()
        {
            var (state, left, viewer, watcher, hat, _, calls) = Departed();
            calls.Answer = (200, "root");

            await state.CompleteHandoff();

            Assert.That(left.GetAttachments(), Is.Empty);
            Assert.That(watcher.KillsSent, Is.GreaterThan(0));
            await Task.Delay(100);
            Assert.That(viewer.KickedEvenIfChildWith, Is.Null, "a crossing that is done leaves the circuit to the region left as the neighbour it is");
        }

        [Test]
        public void ARegionEnteredThatSaysUnknownLeavesTheTailUnrunAndTheAttachmentsHere()
        {
            var (state, left, viewer, watcher, hat, _, calls) = Departed();
            calls.Answer = (200, "unknown");

            Assert.Throws<SendAvatarException>(() => state.CompleteHandoff().GetAwaiter().GetResult());

            Assert.That(left.GetAttachments(), Is.Not.Empty);
            Assert.That(watcher.KillsSent, Is.EqualTo(0));
            Assert.That(viewer.KickedEvenIfChildWith, Is.Null);
        }

        [Test]
        public void ATimeOutOfACrossingTheRegionEnteredDidNotAcknowledgeIsTodaysTimeoutAndAsksNothing()
        {
            var (state, _, left, calls) = Left(taken: false);
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();

            SendAvatarException thrown = Assert.Throws<SendAvatarException>(() => state.AwaitRelease().GetAwaiter().GetResult());
            RollBack(state);

            Assert.That(thrown.Reason, Is.EqualTo(CrossingReason.Timeout));
            Assert.That(calls.Sent, Is.Empty);
            Assert.That(left.IsChildAgent, Is.False, "as in 10.0.x: the rollback makes the avatar a root again");
        }

        // ---- a crossing the region entered took and the avatar has moved on from (review of 63c-3, round 2, item 1) --------------------------

        [Test]
        public async Task ASupersededAnswerIsACrossingThatIsDoneAndIsNeverRolledBack()
        {
            var (state, _, left, calls) = Left();
            calls.Answer = (200, "superseded");
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();

            HandoffEnd end = await state.AwaitRelease();

            Assert.That(end, Is.EqualTo(HandoffEnd.Released), "treated as root: the region entered took the crossing and the avatar became a root there");
            Assert.That(calls.Sent.ConvertAll(c => c.Kind), Is.EqualTo(new[] { CrossingMessageKind.Query }), "one question, never a cancel");
            Assert.That(left.IsChildAgent, Is.True);
            Assert.That(Sent(CrossingMessageKind.Query, CrossingAnswer.Superseded), Is.EqualTo(1));
            Assert.That(CrossingAuthorityNames.Read(CrossingMessageKind.Query, 200, "superseded"), Is.EqualTo(CrossingAnswer.Superseded));
            Assert.That(CrossingAuthorityNames.Read(CrossingMessageKind.Cancel, 200, "superseded"), Is.EqualTo(CrossingAnswer.Unreachable), "a cancel has no such answer");
        }

        [Test]
        public async Task ASupersededCrossingRunsTheTailAndNeverClosesTheCircuit()
        {
            var (state, left, viewer, watcher, hat, _, calls) = Departed();
            calls.Answer = (200, "superseded");

            await state.CompleteHandoff();

            Assert.That(left.GetAttachments(), Is.Empty);
            Assert.That(watcher.KillsSent, Is.GreaterThan(0));
            await Task.Delay(100);
            Assert.That(viewer.KickedEvenIfChildWith, Is.Null);
        }

        // The avatar crossed to the region entered, and came back here by a later crossing of the same chain (this region took the epoch above the one it sent) while the release was lost.
        private void ComeBackHere(ScenePresence left, bool asRoot)
        {
            Assert.That(left.Authority.TryAccept(8, Chain, _sender), Is.EqualTo(EpochDecision.Accepted));
            left.IsChildAgent = !asRoot;
        }

        [Test]
        public async Task ASupersededCrossingOfAnAvatarThatCameBackHereReleasesOnlyTheOldCopiesAndLeavesTheReturnedAvatarAlone()
        {
            var (state, left, viewer, watcher, hat, _, calls) = Departed();
            hat.StartTransit();   // the copy the first crossing left, its scripts stopped
            SceneObjectGroup returnedHat = Worn(left);   // the one the avatar brought back
            ComeBackHere(left, asRoot: true);
            uint localId = left.LocalId;
            calls.Answer = (200, "superseded");

            await state.CompleteHandoff();

            Assert.That(_scene.GetSceneObjectPart(hat.RootPart.UUID), Is.Null, "the old copy is released and gone");
            Assert.That(left.GetAttachments(), Is.EquivalentTo(new[] { returnedHat }), "what the avatar brought back is not touched");
            Assert.That(_scene.GetSceneObjectPart(returnedHat.RootPart.UUID), Is.Not.Null);
            Assert.That(watcher.KillsSent, Is.EqualTo(0), "no kill of the avatar the viewers here see again");
            Assert.That(left.LocalId, Is.EqualTo(localId));
            await Task.Delay(100);
            Assert.That(viewer.KickedEvenIfChildWith, Is.Null);
        }

        [Test]
        public async Task AnAvatarThatCameBackHereIsNotGivenUpOnWhenTheRegionEnteredCannotBeAsked()
        {
            var (state, left, viewer, _, _, _, calls) = Departed();
            ComeBackHere(left, asRoot: true);
            calls.Answer = (0, null);

            await state.CompleteHandoff();

            await Task.Delay(100);
            Assert.That(viewer.KickedEvenIfChildWith, Is.Null, "the avatar stands in this region: logging it out would be the harm the give-up is there to prevent");
        }

        [Test]
        public async Task AnAvatarThatCameBackHereThroughARegionOfThePreviousMinorIsNotGivenUpOn()
        {
            // The way back crossed a region of the previous minor: its crossing carries epoch 0, which ends the chain here (no record to compare), but the presence here is a root again.
            var (state, left, viewer, _, _, _, calls) = Departed();
            Assert.That(left.Authority.TryAccept(0, 0, _sender), Is.EqualTo(EpochDecision.Unversioned));
            left.IsChildAgent = false;
            calls.Answer = (0, null);

            await state.CompleteHandoff();

            await Task.Delay(100);
            Assert.That(viewer.KickedEvenIfChildWith, Is.Null, "the avatar stands in this region: logging it out would be the harm the give-up is there to prevent");
        }

        [Test]
        public void ARollbackNeverMakesAnAvatarThatCameBackHereARootAgainAndIsCounted()
        {
            var (state, _, left, calls) = Left();
            calls.Answer = (200, "unknown");   // a region entered that restarted lost its records
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();
            Assert.Throws<SendAvatarException>(() => state.AwaitRelease().GetAwaiter().GetResult());
            ComeBackHere(left, asRoot: false);   // the returning crossing's provisional avatar: still a child here, a viewer on its way
            long skipped = _scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.RollbackSkipped);

            RollBack(state);

            Assert.That(left.IsChildAgent, Is.True, "the later crossing is this avatar's authority");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.RollbackSkipped), Is.EqualTo(skipped + 1));
        }

        [Test]
        public void ARollbackOfAPresenceThatIsAlreadyARootDoesNotSwapItsLocalIdOrMoveIt()
        {
            var (state, _, left, calls) = Left();
            calls.Answer = (200, "unknown");
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();
            Assert.Throws<SendAvatarException>(() => state.AwaitRelease().GetAwaiter().GetResult());
            ComeBackHere(left, asRoot: true);
            uint localId = left.LocalId;
            Vector3 where = left.AbsolutePosition;

            RollBack(state);

            Assert.That(left.LocalId, Is.EqualTo(localId), "MakeRootAgent on a root swaps the local id");
            Assert.That(left.AbsolutePosition, Is.EqualTo(where), "and snaps it to the old border position");
            Assert.That(_scene.StatsReporter.Measurements.ProvisionalTotal(ProvisionalOutcome.RollbackSkipped), Is.GreaterThan(0));
        }

        [Test]
        public void TheUndoesOfThisCrossingsOwnDoingAreSkippedForAnAvatarThatCameBackHereAndRunOtherwise()
        {
            var (state, _, left, calls) = Left();
            bool[] ran = new bool[1];
            state.PushRollback(() => ran[0] = true);   // the attachments' scripts started again, the other region's presence dropped

            RollBack(state);
            Assert.That(ran[0], Is.True, "an avatar that did not come back: today's rollback");

            ran[0] = false;
            ComeBackHere(left, asRoot: true);
            RollBack(state);
            Assert.That(ran[0], Is.False, "a copy of the old attachments is in transit and must not be restarted beside the returned avatar's, and the other region's presence is the avatar's own now");
        }

        [Test]
        public void ARollbackAfterTheViewerWasToldNeverMakesAnAcknowledgedAvatarARootOnItsOwn()
        {
            // any other failure after the commit point: the guard on the root, whatever threw
            var (state, _, left, calls) = Left();
            state.ArmRollback(new Vector3(128f, 128f, 30f));
            state.Commit();

            RollBack(state);

            Assert.That(left.IsChildAgent, Is.True);
            Assert.That(calls.Sent, Is.Empty, "and no cancel: the viewer is on its way to a character that is waiting for it");
        }
    }
}

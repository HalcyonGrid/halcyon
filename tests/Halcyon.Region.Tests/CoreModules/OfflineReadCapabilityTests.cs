using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Xml;
using NSubstitute;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Framework;
using Halcyon.Testing;
using LibreMetaverse;
using LibreMetaverse.StructuredData;
using NUnit.Framework;
using Halcyon.Region.CoreModules.Avatar.InstantMessage;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// <c>ReadOfflineMsgs</c> (handoff brief 20 session B item 4, <c>docs/offline-messages/viewer-capability.md</c>), the region's side: the capability claims the agent's messages from the built-in offline
    /// message service, answers with the ones a viewer can be told in one answer, hands the others to the scene as the UDP path does, and acknowledges <b>only what was delivered</b>: the messages the
    /// answer carried go back to the service as delivered only when the answer was written, and as released when it was not. The HTTP stack is a stub handler, the scene a real one.
    /// </summary>
    [TestFixture]
    public class OfflineReadCapabilityTests
    {
        private const string Token = "region-offline-token-0123456789";
        private const string ServiceUrl = "http://offline.example.test:8008";

        private sealed class FakeTransfer : IMessageTransferModule
        {
            public event UndeliveredMessage OnUndeliveredMessage;
            public void SendInstantMessage(GridInstantMessage im, MessageResultNotification result) { }
            public void Undelivered(GridInstantMessage im) { OnUndeliveredMessage?.Invoke(im); }
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            public List<(string Path, string Body)> Seen = new List<(string, string)>();
            public Func<string, string, (HttpStatusCode Status, string Body)> Respond = (path, body) => (HttpStatusCode.OK, "{}");
            /// <summary>How long a claim takes to be answered (it honours the caller's cancellation, as a real call does).</summary>
            public TimeSpan ClaimDelay = TimeSpan.Zero;

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            {
                string body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                lock (Seen)
                    Seen.Add((request.RequestUri.AbsolutePath, body));
                if (ClaimDelay > TimeSpan.Zero && request.RequestUri.AbsolutePath == "/offline/v1/claim")
                    await Task.Delay(ClaimDelay, cancellationToken);
                var answer = Respond(request.RequestUri.AbsolutePath, body);
                return new HttpResponseMessage(answer.Status) { Content = new StringContent(answer.Body, Encoding.UTF8, "application/json") };
            }

            public (string Path, string Body)[] Calls { get { lock (Seen) return Seen.ToArray(); } }

            public JsonElement[] Acks { get { return Calls.Where(c => c.Path == "/offline/v1/ack").Select(c => JsonDocument.Parse(c.Body).RootElement.Clone()).ToArray(); } }

            public int Claims { get { return Calls.Count(c => c.Path == "/offline/v1/claim"); } }
        }

        private Scene m_scene;
        private FakeTransfer m_transfer;
        private StubHandler m_http;
        private MockClientAPI m_client;
        private OfflineMessageModule m_module;
        private bool m_here;
        private List<GridInstantMessage> m_handedToTheScene;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9211, 1000, 1000);
            m_transfer = new FakeTransfer();
            m_scene.RegisterModuleInterface<IMessageTransferModule>(m_transfer);
            m_handedToTheScene = new List<GridInstantMessage>();
            m_scene.EventManager.OnIncomingInstantMessage += im => { lock (m_handedToTheScene) m_handedToTheScene.Add(im); };
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [SetUp]
        public void SetUp()
        {
            m_http = new StubHandler();
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_here = true;
            m_handedToTheScene.Clear();

            m_module = new OfflineMessageModule
            {
                HttpHandler = m_http,
                RootSceneFinder = agent => m_here && agent == m_client.AgentId ? m_scene : null,
                RootClientFinder = agent => m_here && agent == m_client.AgentId ? m_client : null,
            };
            ConfigSource config = new ConfigSource();
            IConfig messaging = config.AddConfig("Messaging");
            messaging.Set("OfflineMessageModule", "OfflineMessageModule");
            messaging.Set("OfflineMessageService", ServiceUrl);
            messaging.Set("OfflineMessageToken", Token);
            m_module.Initialize(m_scene, config);
            m_module.PostInitialize();
        }

        [TearDown]
        public void TearDown()
        {
            m_module.Close();
        }

        private static string Message(long id, UUID agent, string text, int dialog = (int)InstantMessageDialog.MessageFromAgent, bool fromGroup = false, UUID? from = null, UUID? session = null, string bucket = "")
        {
            return JsonSerializer.Serialize(new
            {
                id,
                fromAgentId = (from ?? UUID.Random()).ToString(),
                fromAgentName = "Sender Name",
                toAgentId = agent.ToString(),
                dialog,
                fromGroup,
                message = text,
                imSessionId = (session ?? UUID.Random()).ToString(),
                offline = 0,
                position = new { x = 1.5, y = 2.5, z = 3.5 },
                binaryBucket = bucket,
                parentEstateId = 1,
                regionId = UUID.Random().ToString(),
                timestamp = 1700000000,
            });
        }

        private void Claims(params string[][] batches)
        {
            int call = 0;
            m_http.Respond = (path, body) =>
            {
                if (path == "/offline/v1/claim")
                {
                    string[] batch = call < batches.Length ? batches[call] : new string[0];
                    call++;
                    return (HttpStatusCode.OK, "{\"claimId\":\"claim-" + call + "\",\"messages\":[" + string.Join(",", batch) + "]}");
                }
                return (HttpStatusCode.OK, "{\"deleted\":0,\"released\":0}");
            };
        }

        private static long[] Ids(JsonElement ack, string name)
        {
            return ack.GetProperty(name).EnumerateArray().Select(e => e.GetInt64()).ToArray();
        }

        // ---- what the viewer reads ----

        [Test]
        public async Task TheAnswerIsTheMapOfMessagesTheViewerReadsWithItsOwnFieldNames()
        {
            // Firestorm LLIMProcessing::requestOfflineMessagesCoro: { messages: [ { from_agent_id, to_agent_id, from_group, offline, dialog, transaction-id, timestamp, from_agent_name,
            // message, parent_estate_id, region_id, position, binary_bucket } ] }.
            UUID from = UUID.Random(), session = UUID.Random();
            Claims(new[] { Message(11, m_client.AgentId, "hello & goodbye", from: from, session: session, bucket: Convert.ToBase64String(new byte[] { 9, 8, 7 })) });

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            Assert.That(read.Status, Is.EqualTo(200));
            OSDArray messages = (OSDArray)read.Body["messages"];
            Assert.That(messages, Has.Count.EqualTo(1));
            OSDMap m = (OSDMap)messages[0];
            Assert.That(m["from_agent_id"].AsUUID(), Is.EqualTo(from));
            Assert.That(m["to_agent_id"].AsUUID(), Is.EqualTo(m_client.AgentId));
            Assert.That(m["from_group"].Type, Is.EqualTo(OSDType.Integer));
            Assert.That(m["from_group"].AsInteger(), Is.EqualTo(0));
            Assert.That(m["offline"].AsInteger(), Is.EqualTo(1), "IM_OFFLINE: it was read from the store, whatever the sender put in the byte");
            Assert.That(m["dialog"].AsInteger(), Is.EqualTo((int)InstantMessageDialog.MessageFromAgent));
            Assert.That(m["transaction-id"].AsUUID(), Is.EqualTo(session));
            Assert.That(m["timestamp"].AsInteger(), Is.EqualTo(1700000000));
            Assert.That(m["from_agent_name"].AsString(), Is.EqualTo("Sender Name"));
            Assert.That(m["message"].AsString(), Is.EqualTo("hello & goodbye"));
            Assert.That(m["parent_estate_id"].AsInteger(), Is.EqualTo(1));
            Assert.That(m["region_id"].Type, Is.EqualTo(OSDType.UUID));
            OSDArray position = (OSDArray)m["position"];
            Assert.That(new[] { position[0].AsReal(), position[1].AsReal(), position[2].AsReal() }, Is.EqualTo(new[] { 1.5, 2.5, 3.5 }));
            Assert.That(m["binary_bucket"].Type, Is.EqualTo(OSDType.Binary));
            Assert.That(m["binary_bucket"].AsBinary(), Is.EqualTo(new byte[] { 9, 8, 7 }));
        }

        [Test]
        public async Task AFriendshipOfferAndAGroupInvitationCarryNoTransactionIdSoTheViewerAnswersThemByCapability()
        {
            // The viewer answers a friendship offer, and a group invitation whose transaction id is null, by AcceptFriendship and AcceptGroupInvite (llimprocessing.cpp: use_offline_cap).
            Claims(new[]
            {
                Message(1, m_client.AgentId, "be my friend", (int)InstantMessageDialog.FriendshipOffered),
                Message(2, m_client.AgentId, "join us", (int)InstantMessageDialog.GroupInvitation, fromGroup: true),
                Message(3, m_client.AgentId, "plain"),
            });

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            OSDArray messages = (OSDArray)read.Body["messages"];
            Assert.That(messages, Has.Count.EqualTo(3));
            Assert.That(((OSDMap)messages[0]).ContainsKey("transaction-id"), Is.False);
            Assert.That(((OSDMap)messages[1]).ContainsKey("transaction-id"), Is.False);
            Assert.That(((OSDMap)messages[1])["from_group"].AsInteger(), Is.EqualTo(1));
            Assert.That(((OSDMap)messages[2]).ContainsKey("transaction-id"), Is.True);
        }

        [Test]
        public async Task OnlyTheMessagesThatNeedNoModuleAreCarriedAndTheRestAreHandedToTheSceneAsTheUdpPathDoes()
        {
            // An inventory offer and a group notice, a friendship acceptance and the others are the modules' to deliver (calling cards, pending notice items, transfer state).
            UUID offer = UUID.Random();
            Claims(new[]
            {
                Message(1, m_client.AgentId, "text"),
                Message(2, m_client.AgentId, "gift", (int)InstantMessageDialog.InventoryOffered, session: offer),
                Message(3, m_client.AgentId, "accepted", (int)InstantMessageDialog.FriendshipAccepted),
            });

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            Assert.That((OSDArray)read.Body["messages"], Has.Count.EqualTo(1), "only the text is in the answer");
            Assert.That(m_handedToTheScene.Select(i => i.dialog), Is.EquivalentTo(new[] { (byte)InstantMessageDialog.InventoryOffered, (byte)InstantMessageDialog.FriendshipAccepted }));
            JsonElement[] acks = m_http.Acks;
            Assert.That(acks, Has.Length.EqualTo(1), "the scene's two are acknowledged now");
            Assert.That(Ids(acks[0], "delivered"), Is.EquivalentTo(new[] { 2L, 3L }));
            Assert.That(Ids(acks[0], "failed"), Is.Empty);
        }

        // ---- acknowledge only what was delivered ----

        [Test]
        public async Task WhatTheAnswerCarriedIsDeliveredOnlyWhenTheAnswerWasWritten()
        {
            Claims(new[] { Message(1, m_client.AgentId, "one"), Message(2, m_client.AgentId, "two") });
            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);
            Assert.That(m_http.Acks, Is.Empty, "nothing is acknowledged before the answer is written");

            await m_module.FinishReadAsync(read, written: true);

            JsonElement ack = m_http.Acks.Single();
            Assert.That(ack.GetProperty("claimId").GetString(), Is.EqualTo("claim-1"));
            Assert.That(ack.GetProperty("agentId").GetString(), Is.EqualTo(m_client.AgentId.ToString()));
            Assert.That(Ids(ack, "delivered"), Is.EquivalentTo(new[] { 1L, 2L }));
            Assert.That(Ids(ack, "failed"), Is.Empty);
        }

        [Test]
        public async Task AViewerThatDroppedBeforeTheAnswerWasWrittenLosesNothing()
        {
            Claims(new[] { Message(1, m_client.AgentId, "one"), Message(2, m_client.AgentId, "two") });
            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            await m_module.FinishReadAsync(read, written: false);

            JsonElement ack = m_http.Acks.Single();
            Assert.That(Ids(ack, "delivered"), Is.Empty, "nothing is deleted");
            Assert.That(Ids(ack, "failed"), Is.EquivalentTo(new[] { 1L, 2L }), "the messages are released to be delivered again");
        }

        [Test]
        public async Task AMessageThatCannotBeReadIsReleasedAndOneForAnotherAgentOrOffTheListIsDeleted()
        {
            UUID other = UUID.Random();
            Claims(new[]
            {
                "{\"id\":1,\"fromAgentId\":\"not-a-uuid\"}",                                                                           // unreadable: released (the service spends it)
                Message(2, other, "for someone else"),                                                                                  // not this agent's: never shown, deleted
                Message(3, m_client.AgentId, "a lure", (int)InstantMessageDialog.RequestTeleport),                                     // not on the list: deleted
                Message(4, m_client.AgentId, "fine"),
            });

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);
            await m_module.FinishReadAsync(read, written: true);

            OSDArray messages = (OSDArray)read.Body["messages"];
            Assert.That(messages.Select(m => ((OSDMap)m)["message"].AsString()), Is.EqualTo(new[] { "fine" }), "nothing for another agent reaches this viewer");
            Assert.That(m_handedToTheScene, Is.Empty, "and nothing for another agent reaches the scene");
            long[] delivered = m_http.Acks.SelectMany(a => Ids(a, "delivered")).ToArray();
            long[] failed = m_http.Acks.SelectMany(a => Ids(a, "failed")).ToArray();
            Assert.That(delivered, Is.EquivalentTo(new[] { 2L, 3L, 4L }));
            Assert.That(failed, Is.EquivalentTo(new[] { 1L }));
        }

        [Test]
        public async Task AnAgentWhoLeftWhileTheirMessagesWereBeingHandedToTheSceneHasThemReleased()
        {
            Claims(new[] { Message(1, m_client.AgentId, "gift", (int)InstantMessageDialog.InventoryOffered) });
            OfflineRead first = await m_module.ReadAsync(m_client.AgentId);
            await m_module.FinishReadAsync(first, written: true);
            m_http.Seen.Clear();
            m_handedToTheScene.Clear();

            // The scene finds nobody for the message: it is released, not stored again, not deleted.
            m_scene.EventManager.OnIncomingInstantMessage += Undeliver;
            try
            {
                Claims(new[] { Message(2, m_client.AgentId, "gift", (int)InstantMessageDialog.InventoryOffered) });
                OfflineRead read = await m_module.ReadAsync(m_client.AgentId);
                await m_module.FinishReadAsync(read, written: true);
            }
            finally
            {
                m_scene.EventManager.OnIncomingInstantMessage -= Undeliver;
            }

            Assert.That(m_http.Acks.SelectMany(a => Ids(a, "delivered")), Is.Empty);
            Assert.That(m_http.Acks.SelectMany(a => Ids(a, "failed")), Is.EquivalentTo(new[] { 2L }));
        }

        private void Undeliver(GridInstantMessage im)
        {
            m_transfer.Undelivered(im);   // what the message transfer module does when the scene finds nobody
        }

        // ---- who may read, and how often ----

        [Test]
        public async Task AnAgentWhoIsNotARootAgentHereClaimsNothingAndIsToldToTryAgainTheOtherWay()
        {
            m_here = false;
            Claims(new[] { Message(1, m_client.AgentId, "one") });

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            Assert.That(read.Status, Is.EqualTo(503), "the viewer falls back to RetrieveInstantMessages, which waits for the agent to arrive");
            Assert.That(m_http.Claims, Is.EqualTo(0), "nothing is leased to an agent who is not here");
        }

        [Test]
        public async Task ASecondReadWhileOneIsInFlightIsRefusedAndClaimsNothing()
        {
            Claims(new[] { Message(1, m_client.AgentId, "one") });
            OfflineRead first = await m_module.ReadAsync(m_client.AgentId);
            int claims = m_http.Claims;

            OfflineRead second = await m_module.ReadAsync(m_client.AgentId);

            Assert.That(second.Status, Is.EqualTo(429));
            Assert.That(m_http.Claims, Is.EqualTo(claims));

            await m_module.FinishReadAsync(first, written: true);
            Claims(new[] { Message(2, m_client.AgentId, "two") });
            Assert.That((await m_module.ReadAsync(m_client.AgentId)).Status, Is.EqualTo(200), "when the first is finished a new read is allowed");
        }

        [Test]
        public async Task ARepeatedFinishAcknowledgesOnce()
        {
            Claims(new[] { Message(1, m_client.AgentId, "one") });
            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            await m_module.FinishReadAsync(read, written: true);
            await m_module.FinishReadAsync(read, written: false);

            Assert.That(m_http.Acks, Has.Length.EqualTo(1));
            Assert.That(Ids(m_http.Acks[0], "delivered"), Is.EquivalentTo(new[] { 1L }), "the first word stands: a message once delivered is not released");
        }

        // ---- the claims are bounded ----

        [Test]
        public async Task AClaimThatReturnedMessagesIsFollowedByAnotherUntilOneIsEmptyAndTheTotalIsBounded()
        {
            string[] full1 = Enumerable.Range(1, 100).Select(i => Message(i, m_client.AgentId, "m" + i)).ToArray();
            string[] full2 = Enumerable.Range(101, 100).Select(i => Message(i, m_client.AgentId, "m" + i)).ToArray();
            string[] short3 = Enumerable.Range(201, 7).Select(i => Message(i, m_client.AgentId, "m" + i)).ToArray();
            Claims(full1, full2, short3);

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            Assert.That((OSDArray)read.Body["messages"], Has.Count.EqualTo(207));
            Assert.That(m_http.Claims, Is.EqualTo(4), "a claim that returns nothing is the last: the region does not know the service's batch size, so a short claim is not taken for the end");
            Assert.That(read.Truncated, Is.False);

            await m_module.FinishReadAsync(read, written: true);
            Assert.That(m_http.Acks.Select(a => Ids(a, "delivered").Length).Sum(), Is.EqualTo(207), "each claim is acknowledged under its own claim id");
            Assert.That(m_http.Acks.Select(a => a.GetProperty("claimId").GetString()).Distinct().Count(), Is.EqualTo(3), "the empty claim has nothing to acknowledge");
        }

        [Test]
        public async Task AMailboxThatNeverEmptiesStopsAtTheBoundAndSaysThereIsMore()
        {
            string[] Full(int start) { return Enumerable.Range(start, 100).Select(i => Message(i, m_client.AgentId, "m" + i)).ToArray(); }
            Claims(Full(1), Full(101), Full(201), Full(301), Full(401), Full(501), Full(601));

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            Assert.That(m_http.Claims, Is.EqualTo(OfflineMessageModule.MaxClaimsPerRead));
            Assert.That(((OSDArray)read.Body["messages"]).Count, Is.EqualTo(OfflineMessageModule.MaxClaimsPerRead * 100));
            Assert.That(read.Truncated, Is.True, "the rest waits for the next claim");
        }

        [Test]
        public async Task ALostClaimAfterSomeMessagesWereGatheredStillAnswersWithThemAndAClaimLostFirstIs503()
        {
            string[] full = Enumerable.Range(1, 100).Select(i => Message(i, m_client.AgentId, "m" + i)).ToArray();
            int claim = 0;
            m_http.Respond = (path, body) =>
            {
                if (path == "/offline/v1/claim" && ++claim == 1)
                    return (HttpStatusCode.OK, "{\"claimId\":\"c1\",\"messages\":[" + string.Join(",", full) + "]}");
                return (HttpStatusCode.InternalServerError, "{}");
            };

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);
            Assert.That(read.Status, Is.EqualTo(200));
            Assert.That(((OSDArray)read.Body["messages"]).Count, Is.EqualTo(100), "what was claimed is delivered, not thrown away with the failure that came after it");
            await m_module.FinishReadAsync(read, written: true);

            m_http.Respond = (path, body) => (HttpStatusCode.InternalServerError, "{}");
            OfflineRead none = await m_module.ReadAsync(m_client.AgentId);
            Assert.That(none.Status, Is.EqualTo(503), "the viewer falls back to the UDP request");
        }

        [Test]
        public async Task TheServiceBeingAwayLeaksNothingOfTheAddressOrTheToken()
        {
            m_http.Respond = (path, body) => throw new HttpRequestException("connect failed to " + ServiceUrl + " with " + Token);

            using (Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture())
            {
                OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

                Assert.That(read.Status, Is.EqualTo(503));
                Assert.That(OSDParser.SerializeLLSDXmlString(read.Body), Does.Not.Contain(Token).And.Not.Contain("offline.example"));
                Assert.That(log.Text(), Does.Not.Contain(Token).And.Not.Contain("offline.example"));
            }
        }

        // ---- text the answer's XML cannot carry (review of brief 20 session B, finding 1) ----

        private static string WithText(string json, string marker, string escaped)
        {
            return json.Replace(marker, escaped);
        }

        private static void AssertWellFormed(string xml)
        {
            using (XmlReader reader = XmlReader.Create(new System.IO.StringReader(xml)))
                while (reader.Read()) { }
        }

        [Test]
        public void AMessageWithANonCharacterOrALoneSurrogateStillSerialisesAsXml()
        {
            // A message stored before the service stripped U+FFFE and U+FFFF (or one the service cannot clean) must not make the answer for the others invalid.
            GridInstantMessage im = new GridInstantMessage
            {
                fromAgentID = Guid.NewGuid(), toAgentID = Guid.NewGuid(), fromAgentName = "Fr￿ed", dialog = (byte)InstantMessageDialog.MessageFromAgent,
                message = "a￿b￾c﷐d\uD800e\u0001f", imSessionID = Guid.NewGuid(), RegionID = Guid.NewGuid(),
            };

            OSDMap map = OfflineMessageLlsd.ToLlsd(im);
            string xml = OSDParser.SerializeLLSDXmlString(new OSDMap { ["messages"] = new OSDArray { map } });

            AssertWellFormed(xml);
            Assert.That(map["message"].AsString(), Is.EqualTo("abcd�ef"), "the characters that cannot be written are gone, a lone surrogate is U+FFFD");
            Assert.That(map["from_agent_name"].AsString(), Is.EqualTo("Fred"));
        }

        [Test]
        public async Task OneMessageWithANonCharacterOrALoneSurrogateInABatchDoesNotBreakTheAnswerForTheOthers()
        {
            string nonChar = WithText(Message(2, m_client.AgentId, "MARK"), "MARK", "a\\uffffb");
            string lone = WithText(Message(3, m_client.AgentId, "MARK"), "MARK", "a\\ud800b");
            Claims(new[] { Message(1, m_client.AgentId, "first"), nonChar, lone, Message(4, m_client.AgentId, "last") });

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);
            Assert.That(read.Status, Is.EqualTo(200));

            ReadOfflineMessagesHandler handler = new ReadOfflineMessagesHandler("/cap/x", m_client.AgentId, m_module, new AgentRateLimiter());
            byte[] bytes = handler.Serializer(read.Body);
            string xml = Encoding.UTF8.GetString(bytes);

            AssertWellFormed(xml);
            string[] texts = ((OSDArray)read.Body["messages"]).Select(m => ((OSDMap)m)["message"].AsString()).ToArray();
            Assert.That(texts, Does.Contain("first"));
            Assert.That(texts, Does.Contain("last"));
            Assert.That(texts, Does.Contain("ab"), "the message with U+FFFF arrives without it");
        }

        // ---- the handler: every path ends by releasing the guard and the claim (finding 2, and item 8) ----

        private (IHttpServer Server, List<(int Status, byte[] Body, OSHttpResponse Response)> Sent) FakeServer()
        {
            IHttpServer server = Substitute.For<IHttpServer>();
            List<(int Status, byte[] Body, OSHttpResponse Response)> sent = new List<(int Status, byte[] Body, OSHttpResponse Response)>();
            server.When(s => s.SendResponse(Arg.Any<OSHttpRequest>(), Arg.Any<OSHttpResponse>(), Arg.Any<IRequestHandler>(), Arg.Any<byte[]>()))
                .Do(call => { OSHttpResponse r = call.Arg<OSHttpResponse>(); lock (sent) sent.Add((r.StatusCode, call.Arg<byte[]>(), r)); });
            return (server, sent);
        }

        private sealed class RecordingResponse : OSHttpResponse
        {
            private int m_status;
            private string m_type;
            public override int StatusCode { get { return m_status; } set { m_status = value; } }
            public override string ContentType { get { return m_type; } set { m_type = value; } }
        }

        private async Task Handle(ReadOfflineMessagesHandler handler, IHttpServer server, OSHttpResponse response)
        {
            handler.Handle(server, "/cap/x", new OSHttpRequest(), response);
            await m_module.WhenIdle();
        }

        [Test]
        public async Task AFailureToSerialiseAnswers500WithAnEmptyBodyFreesTheGuardAndGivesTheMessagesBack()
        {
            Claims(new[] { Message(1, m_client.AgentId, "one"), Message(2, m_client.AgentId, "two") });
            (IHttpServer server, var sent) = FakeServer();
            ReadOfflineMessagesHandler handler = new ReadOfflineMessagesHandler("/cap/x", m_client.AgentId, m_module, new AgentRateLimiter())
            {
                Serializer = body => throw new InvalidOperationException("the serialiser failed"),
            };

            await Handle(handler, server, new RecordingResponse());

            Assert.That(sent, Has.Count.EqualTo(1), "an answer is sent");
            Assert.That(sent[0].Status, Is.EqualTo(500));
            Assert.That(sent[0].Body, Is.Empty, "an empty body");
            JsonElement ack = m_http.Acks.Single();
            Assert.That(Ids(ack, "delivered"), Is.Empty, "nothing is deleted");
            Assert.That(Ids(ack, "failed"), Is.EquivalentTo(new[] { 1L, 2L }), "the claim is released");

            // The guard is free: a second read works (it would be 429 if the guard were still held).
            Claims(new[] { Message(3, m_client.AgentId, "three") });
            OfflineRead again = await m_module.ReadAsync(m_client.AgentId);
            Assert.That(again.Status, Is.EqualTo(200));
        }

        [Test]
        public async Task AThrowFromSendResponseReleasesTheClaimAndTheGuardToo()
        {
            Claims(new[] { Message(1, m_client.AgentId, "one") });
            IHttpServer server = Substitute.For<IHttpServer>();
            server.When(s => s.SendResponse(Arg.Any<OSHttpRequest>(), Arg.Any<OSHttpResponse>(), Arg.Any<IRequestHandler>(), Arg.Any<byte[]>()))
                .Do(_ => throw new System.IO.IOException("the connection broke"));
            ReadOfflineMessagesHandler handler = new ReadOfflineMessagesHandler("/cap/x", m_client.AgentId, m_module, new AgentRateLimiter());

            await Handle(handler, server, new RecordingResponse());

            JsonElement ack = m_http.Acks.Single();
            Assert.That(Ids(ack, "delivered"), Is.Empty);
            Assert.That(Ids(ack, "failed"), Is.EquivalentTo(new[] { 1L }));
            Claims(new[] { Message(2, m_client.AgentId, "two") });
            Assert.That((await m_module.ReadAsync(m_client.AgentId)).Status, Is.EqualTo(200), "the guard is free");
        }

        [Test]
        public async Task WhenTheServerSaysTheAnswerWasNotWrittenTheHandlerReleasesTheMessages()
        {
            Claims(new[] { Message(1, m_client.AgentId, "one"), Message(2, m_client.AgentId, "two") });
            (IHttpServer server, var sent) = FakeServer();
            ReadOfflineMessagesHandler handler = new ReadOfflineMessagesHandler("/cap/x", m_client.AgentId, m_module, new AgentRateLimiter());

            await Handle(handler, server, new RecordingResponse());
            Assert.That(sent.Single().Status, Is.EqualTo(200));
            Assert.That(m_http.Acks, Is.Empty, "nothing is acknowledged before the server reports the write");

            sent.Single().Response.Completed(false);   // what BaseHttpServer does when the write failed
            await m_module.WhenIdle();

            JsonElement ack = m_http.Acks.Single();
            Assert.That(Ids(ack, "delivered"), Is.Empty);
            Assert.That(Ids(ack, "failed"), Is.EquivalentTo(new[] { 1L, 2L }));
            Claims(new[] { Message(3, m_client.AgentId, "three") });
            Assert.That((await m_module.ReadAsync(m_client.AgentId)).Status, Is.EqualTo(200), "the guard is free after the release");
        }

        [Test]
        public async Task WhenTheServerSaysTheAnswerWasWrittenTheHandlerDeletesTheMessages()
        {
            Claims(new[] { Message(1, m_client.AgentId, "one") });
            (IHttpServer server, var sent) = FakeServer();
            ReadOfflineMessagesHandler handler = new ReadOfflineMessagesHandler("/cap/x", m_client.AgentId, m_module, new AgentRateLimiter());

            await Handle(handler, server, new RecordingResponse());
            sent.Single().Response.Completed(true);
            await m_module.WhenIdle();

            Assert.That(Ids(m_http.Acks.Single(), "delivered"), Is.EquivalentTo(new[] { 1L }));
        }

        [Test]
        public async Task AnAnswerThatCameLaterThanTheViewerWaitsIsNotWrittenAndTheMessagesAreReleased()
        {
            // HttpListener gives a handler no sign that the client has gone, so the one thing known is the viewer's own timeout (30 s, HTTP_REQUEST_TIMEOUT_DEFAULT): past it nobody is listening.
            Claims(new[] { Message(1, m_client.AgentId, "one") });
            (IHttpServer server, var sent) = FakeServer();
            ReadOfflineMessagesHandler handler = new ReadOfflineMessagesHandler("/cap/x", m_client.AgentId, m_module, new AgentRateLimiter()) { ViewerTimeout = TimeSpan.Zero };

            await Handle(handler, server, new RecordingResponse());

            Assert.That(sent.Single().Status, Is.EqualTo(503), "no body with messages is sent to a closed connection");
            Assert.That(sent.Single().Body, Is.Empty);
            JsonElement ack = m_http.Acks.Single();
            Assert.That(Ids(ack, "delivered"), Is.Empty);
            Assert.That(Ids(ack, "failed"), Is.EquivalentTo(new[] { 1L }));
        }

        // ---- the claims share one budget (finding 3) ----

        [Test]
        public void TheReadBudgetIsASettingFromTwoToThirtySecondsEightByDefault()
        {
            Assert.That(m_module.ReadBudget, Is.EqualTo(TimeSpan.FromSeconds(8)));

            foreach ((string value, int seconds) in new[] { ("0", 2), ("1", 2), ("5", 5), ("30", 30), ("500", 30), ("-3", 2) })
            {
                OfflineMessageModule module = new OfflineMessageModule { HttpHandler = m_http };
                ConfigSource config = new ConfigSource();
                IConfig messaging = config.AddConfig("Messaging");
                messaging.Set("OfflineMessageModule", "OfflineMessageModule");
                messaging.Set("OfflineMessageService", ServiceUrl);
                messaging.Set("OfflineMessageToken", Token);
                messaging.Set("OfflineMessageReadBudgetSeconds", value);
                module.Initialize(m_scene, config);
                Assert.That(module.ReadBudget, Is.EqualTo(TimeSpan.FromSeconds(seconds)), value);
                module.Close();
            }
        }

        [Test]
        public async Task AClaimThatTakesLongerThanTheBudgetIsGivenUpAtTheBudgetNotAtTheClaimTimeout()
        {
            m_module.ReadBudget = TimeSpan.FromMilliseconds(300);
            m_http.ClaimDelay = TimeSpan.FromSeconds(30);   // the service hangs
            Claims(new[] { Message(1, m_client.AgentId, "one") });

            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(5)), "the 20 s claim timeout does not apply when the budget is shorter");
            Assert.That(read.Status, Is.EqualTo(503), "a claim lost first: the viewer asks the old way");
            await m_module.FinishReadAsync(read, written: false);
            m_http.ClaimDelay = TimeSpan.Zero;
            Claims(new[] { Message(2, m_client.AgentId, "two") });
            Assert.That((await m_module.ReadAsync(m_client.AgentId)).Status, Is.EqualTo(200));
        }

        [Test]
        public async Task TheClaimsOfOneReadTogetherStopAtTheBudgetAndTheRestIsDeliveredTheUdpWay()
        {
            m_module.ReadBudget = TimeSpan.FromMilliseconds(500);
            m_http.ClaimDelay = TimeSpan.FromMilliseconds(220);
            string[] Full(int start) { return Enumerable.Range(start, 100).Select(i => Message(i, m_client.AgentId, "m" + i)).ToArray(); }
            Claims(Full(1), Full(101), Full(201), Full(301), Full(401));

            OfflineRead read = await m_module.ReadAsync(m_client.AgentId);

            Assert.That(read.Status, Is.EqualTo(200));
            Assert.That(m_http.Claims, Is.LessThan(OfflineMessageModule.MaxClaimsPerRead), "the budget ended the loop before the claim bound");
            Assert.That(m_http.Claims, Is.GreaterThanOrEqualTo(1));
            Assert.That(read.Truncated, Is.True, "there may be more: they are delivered after the answer");
        }

        [Test]
        public void TheCapabilityIsOnlyForTheBuiltInService()
        {
            Assert.That(m_module.OffersReadOfflineMessages, Is.True);

            OfflineMessageModule legacy = new OfflineMessageModule();
            ConfigSource config = new ConfigSource();
            IConfig messaging = config.AddConfig("Messaging");
            messaging.Set("OfflineMessageModule", "OfflineMessageModule");
            messaging.Set("OfflineMessageURL", "http://toolkit.example.test/offline.aspx");
            legacy.Initialize(m_scene, config);
            Assert.That(legacy.Mode, Is.EqualTo("legacy"));
            Assert.That(legacy.OffersReadOfflineMessages, Is.False, "a grid on the website toolkit's page (or the IM bridge) answers the old request, so the capability is not offered");
            legacy.Close();
        }
    }
}

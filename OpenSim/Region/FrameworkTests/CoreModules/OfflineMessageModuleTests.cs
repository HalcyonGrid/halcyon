using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.ServiceHost.Tests.Contract;
using InWorldz.Testing;
using LibreMetaverse;
using log4net.Core;
using NUnit.Framework;
using OpenSim.Framework;
using OpenSim.Region.CoreModules.Avatar.InstantMessage;
using OpenSim.Region.Framework.Interfaces;
using OpenSim.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The region's side of offline messages (brief 37 stage 3): the start-up matrix of <c>[Messaging] OfflineMessageService</c> and
    /// <c>OfflineMessageURL</c>, the store, claim and acknowledge calls to the built-in service (JSON, a bearer token, never the token in a URL), the wait for the
    /// root agent before anything is claimed, and the legacy XML protocol of the website toolkit's page as a canary. The HTTP stack is a stub handler; the scene is a
    /// real one; the viewer's client is <see cref="MockClientAPI"/>; whether an agent is a root agent is a test's say (a seam of the module).
    /// </summary>
    [TestFixture]
    public class OfflineMessageModuleTests
    {
        private const string Token = "region-offline-token-0123456789";
        private const string ServiceUrl = "http://offline.example.test:8008";

        private sealed class FakeTransfer : IMessageTransferModule
        {
            public event UndeliveredMessage OnUndeliveredMessage;
            public void SendInstantMessage(GridInstantMessage im, MessageResultNotification result) { }
            public void Undelivered(GridInstantMessage im) { OnUndeliveredMessage?.Invoke(im); }
        }

        /// <summary>A stand-in for the network: records every request and answers from a function.</summary>
        private sealed class StubHandler : HttpMessageHandler
        {
            public sealed class Seen
            {
                public HttpMethod Method;
                public Uri Uri;
                public string Authorization;
                public string ContentType;
                public string Body;
            }

            public List<Seen> Requests { get; } = new List<Seen>();
            public Func<Seen, (HttpStatusCode Status, string Body)> Respond = _ => (HttpStatusCode.OK, "{}");

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
            {
                Seen seen = new Seen
                {
                    Method = request.Method,
                    Uri = request.RequestUri,
                    Authorization = request.Headers.Authorization?.ToString(),
                    ContentType = request.Content?.Headers.ContentType?.MediaType,
                    Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken),
                };
                lock (Requests)
                    Requests.Add(seen);

                var answer = Respond(seen);
                return new HttpResponseMessage(answer.Status) { Content = new StringContent(answer.Body, Encoding.UTF8, "application/json") };
            }

            public Seen[] Calls { get { lock (Requests) return Requests.ToArray(); } }
        }

        private Scene m_scene;
        private FakeTransfer m_transfer;
        private StubHandler m_http;
        private MockClientAPI m_client;
        private OfflineMessageModule m_module;
        private HashSet<UUID> m_root;
        private List<GridInstantMessage> m_delivered;
        private Func<GridInstantMessage, bool> m_deliveryThrows;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            m_scene = SceneHelper.CreateFullScene(9210, 1000, 1000);
            m_transfer = new FakeTransfer();
            m_scene.RegisterModuleInterface<IMessageTransferModule>(m_transfer);
            m_delivered = new List<GridInstantMessage>();
            m_scene.EventManager.OnIncomingInstantMessage += im =>
            {
                if (m_deliveryThrows != null && m_deliveryThrows(im))
                    throw new InvalidOperationException("the handler failed");
                lock (m_delivered)
                    m_delivered.Add(im);
            };
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            SceneHelper.TearDownScene(m_scene);
        }

        [TearDown]
        public void TearDown()
        {
            m_module?.Close();   // detaches from the shared scene and the transfer module
            m_module = null;
        }

        [SetUp]
        public void SetUp()
        {
            m_http = new StubHandler();
            m_client = new MockClientAPI { AgentId = UUID.Random() };
            m_root = new HashSet<UUID>();
            m_delivered.Clear();
            m_deliveryThrows = null;
        }

        private static ConfigSource Config(params (string Key, string Value)[] messaging)
        {
            ConfigSource config = new ConfigSource();
            IConfig section = config.AddConfig("Messaging");
            section.Set("OfflineMessageModule", "OfflineMessageModule");
            foreach ((string key, string value) in messaging)
                section.Set(key, value);
            return config;
        }

        /// <summary>A module configured as given, with the stub network and the test's own idea of who is a root agent, started the way the simulator starts it.</summary>
        private OfflineMessageModule Start(params (string Key, string Value)[] messaging)
        {
            m_module = new OfflineMessageModule
            {
                HttpHandler = m_http,
                SecondClaimDelay = TimeSpan.FromMilliseconds(50),
                RootWait = TimeSpan.FromMilliseconds(300),
                RootSceneFinder = agent => m_root.Contains(agent) ? m_scene : null,
                RootClientFinder = agent => agent == m_client.AgentId ? m_client : null,
            };
            m_module.Initialize(m_scene, Config(messaging));
            m_module.PostInitialize();
            m_scene.EventManager.TriggerOnNewClient(m_client);   // the viewer's client arrives: the module listens for its request
            return m_module;
        }

        private OfflineMessageModule StartService(params (string Key, string Value)[] more)
        {
            return Start(new[] { ("OfflineMessageService", ServiceUrl), ("OfflineMessageToken", Token) }.Concat(more).ToArray());
        }

        private static GridInstantMessage Im(UUID from, UUID to, string text, byte dialog = (byte)InstantMessageDialog.MessageFromAgent, bool fromGroup = false)
        {
            return new GridInstantMessage(null, from, "Sender Name", to, dialog, fromGroup, text, UUID.Random(), false, new Vector3(1, 2, 3), new byte[] { 1, 2, 3 });
        }

        private async Task Quiet()
        {
            await m_module.WhenIdle();
        }

        // ---- the start-up matrix (decision 20) ----

        [Test]
        public void TheModuleNotSelectedIsOffAndSaysNothing()
        {
            using (LogCapture log = new LogCapture())
            {
                m_module = new OfflineMessageModule();
                ConfigSource config = new ConfigSource();
                config.AddConfig("Messaging").Set("OfflineMessageService", ServiceUrl);
                m_module.Initialize(m_scene, config);

                Assert.That(m_module.Mode, Is.EqualTo("off"));
                Assert.That(log.Lines(Level.Warn).Concat(log.Lines(Level.Error)), Is.Empty);
            }
        }

        [Test]
        public void BothKeysSetIsOffAndOneErrorNamesTheTwoKeysThatConflict()
        {
            using (LogCapture log = new LogCapture())
            {
                Start(("OfflineMessageService", ServiceUrl), ("OfflineMessageToken", Token), ("OfflineMessageURL", "http://toolkit.example.test/offline.aspx"));

                Assert.That(m_module.Mode, Is.EqualTo("off"));
                string error = log.Lines(Level.Error).Single();
                Assert.That(error, Does.Contain("OfflineMessageService").And.Contain("OfflineMessageURL"));
                Assert.That(log.Text(), Does.Not.Contain(Token));
            }
        }

        [Test]
        public void NeitherKeyIsOffAndOneWarningNamesBoth()
        {
            using (LogCapture log = new LogCapture())
            {
                Start();

                Assert.That(m_module.Mode, Is.EqualTo("off"));
                Assert.That(log.Lines(Level.Error), Is.Empty, "a hand-written configuration with neither is a warning, not an error");
                Assert.That(log.Lines(Level.Warn).Single(), Does.Contain("OfflineMessageService").And.Contain("OfflineMessageURL"));
            }
        }

        [Test]
        public void AServiceWithNoTokenIsOffAndOneErrorNamesTheTokenKey()
        {
            using (LogCapture log = new LogCapture())
            {
                Start(("OfflineMessageService", ServiceUrl));

                Assert.That(m_module.Mode, Is.EqualTo("off"));
                Assert.That(log.Lines(Level.Error).Single(), Does.Contain("OfflineMessageToken"));
            }
        }

        [Test]
        public void AServiceAddressThatIsNotAnHttpUrlIsOffAndTheErrorNamesTheKeyNotTheValue()
        {
            using (LogCapture log = new LogCapture())
            {
                Start(("OfflineMessageService", "not a url with secret-words"), ("OfflineMessageToken", Token));

                Assert.That(m_module.Mode, Is.EqualTo("off"));
                Assert.That(log.Lines(Level.Error).Single(), Does.Contain("OfflineMessageService"));
                Assert.That(log.Text(), Does.Not.Contain("secret-words"));
            }
        }

        [Test]
        public void TheServiceAloneOrTheUrlAloneSelectsItsMode()
        {
            StartService();
            Assert.That(m_module.Mode, Is.EqualTo("service"));

            m_module.Close();
            Start(("OfflineMessageURL", "http://toolkit.example.test/offline.aspx"));
            Assert.That(m_module.Mode, Is.EqualTo("legacy"));
        }

        // ---- store ----

        [Test]
        public async Task AnUndeliveredMessageIsPostedAsJsonWithTheBearerTokenAndNeverTheTokenInTheUrl()
        {
            StartService();
            m_http.Respond = _ => (HttpStatusCode.OK, "{\"stored\":true,\"id\":7}");
            string text = "A & B <b> \"q\" 'a' &amp; &lt; \r\n \U0001F600";
            UUID from = UUID.Random(), to = UUID.Random();

            m_transfer.Undelivered(Im(from, to, text));
            await Quiet();

            StubHandler.Seen call = m_http.Calls.Single();
            Assert.That(call.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(call.Uri.ToString(), Is.EqualTo(ServiceUrl + "/offline/v1/store"));
            Assert.That(call.Uri.ToString(), Does.Not.Contain(Token));
            Assert.That(call.Authorization, Is.EqualTo("Bearer " + Token));
            Assert.That(call.ContentType, Is.EqualTo("application/json"));
            using (JsonDocument body = JsonDocument.Parse(call.Body))
            {
                JsonElement root = body.RootElement;
                Assert.That(root.GetProperty("fromAgentId").GetString(), Is.EqualTo(from.ToString()));
                Assert.That(root.GetProperty("toAgentId").GetString(), Is.EqualTo(to.ToString()));
                Assert.That(root.GetProperty("message").GetString(), Is.EqualTo(text), "text goes as it is: the serialiser escapes, nothing else does");
                Assert.That(root.GetProperty("dialog").GetInt32(), Is.EqualTo((int)InstantMessageDialog.MessageFromAgent));
                Assert.That(root.GetProperty("binaryBucket").GetString(), Is.EqualTo(Convert.ToBase64String(new byte[] { 1, 2, 3 })));
                Assert.That(root.GetProperty("position").GetProperty("y").GetDouble(), Is.EqualTo(2.0));
            }
        }

        [Test]
        public async Task ALoneSurrogateInTheTextIsReplacedBeforeTheSerialiserSeesItSoTheMessageIsStillSent()
        {
            StartService();
            m_http.Respond = _ => (HttpStatusCode.OK, "{\"stored\":true,\"id\":1}");

            m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "a\uD800b"));
            await Quiet();

            using (JsonDocument body = JsonDocument.Parse(m_http.Calls.Single().Body))
                Assert.That(body.RootElement.GetProperty("message").GetString(), Is.EqualTo("a�b"));
        }

        [TestCase("{\"stored\":true,\"id\":3}", "User is not logged in. Message saved.")]
        [TestCase("{\"stored\":false,\"reason\":\"mailbox_full\"}", "User is not logged in. Message not saved: their mailbox is full.")]
        [TestCase("{\"stored\":false,\"reason\":\"rate_limited\"}", "User is not logged in. Message not saved: too many messages sent, try later.")]
        [TestCase("{\"stored\":false,\"reason\":\"too_large\"}", "User is not logged in. Message not saved")]
        [TestCase("{\"stored\":false,\"reason\":\"unknown_recipient\"}", "User is not logged in. Message not saved")]
        [TestCase("{\"stored\":false,\"reason\":\"not_allowed\"}", "User is not logged in. Message not saved")]
        public async Task EveryAnswerGivesTheSenderTheRightLine(string reply, string expected)
        {
            StartService();
            m_http.Respond = _ => (HttpStatusCode.OK, reply);

            m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "hello"));
            await Quiet();

            Assert.That(m_client.InstantMessages.Single().message, Is.EqualTo(expected));
        }

        [Test]
        public async Task AFailedCallIsOneWarningWithTheAgentAndTheTypeNeverTheUrlOrTheTokenAndTheSenderIsToldNotSaved()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_http.Respond = _ => throw new HttpRequestException("connect failed to http://offline.example.test:8008 with " + Token);

                m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "hello"));
                await Quiet();

                string warning = log.Lines(Level.Warn).Single();
                Assert.That(warning, Does.Contain(m_client.AgentId.ToString()).And.Contain("HttpRequestException"));
                Assert.That(log.Text(), Does.Not.Contain(Token).And.Not.Contain("offline.example.test"));
                Assert.That(m_client.InstantMessages.Single().message, Is.EqualTo("User is not logged in. Message not saved"));
                Assert.That(m_http.Calls, Has.Length.EqualTo(1), "a store is not retried: it is not idempotent");
            }
        }

        [TestCase(InstantMessageDialog.StartTyping, false)]
        [TestCase(InstantMessageDialog.StopTyping, false)]
        [TestCase(InstantMessageDialog.RequestTeleport, false)]
        [TestCase(InstantMessageDialog.RequestLure, false)]
        [TestCase(InstantMessageDialog.MessageFromAgent, true)]
        [TestCase(InstantMessageDialog.BusyAutoResponse, false)]
        public async Task TheListIsAppliedOnTheRegionSoNothingIsCalledForWhatTheServiceWouldRefuse(InstantMessageDialog dialog, bool fromGroup)
        {
            StartService();

            m_transfer.Undelivered(Im(UUID.Random(), UUID.Random(), "x", (byte)dialog, fromGroup));
            await Quiet();

            Assert.That(m_http.Calls, Is.Empty);
        }

        [TestCase(InstantMessageDialog.MessageFromObject, false)]
        [TestCase(InstantMessageDialog.FriendshipOffered, false)]
        [TestCase(InstantMessageDialog.InventoryOffered, false)]
        [TestCase(InstantMessageDialog.TaskInventoryOffered, false)]
        [TestCase(InstantMessageDialog.GroupInvitation, true)]
        [TestCase(InstantMessageDialog.GroupNotice, true)]
        public async Task TheDialogsTheServiceKeepsAreSent(InstantMessageDialog dialog, bool fromGroup)
        {
            StartService();
            m_http.Respond = _ => (HttpStatusCode.OK, "{\"stored\":true,\"id\":1}");

            m_transfer.Undelivered(Im(UUID.Random(), UUID.Random(), "x", (byte)dialog, fromGroup));
            await Quiet();

            Assert.That(m_http.Calls, Has.Length.EqualTo(1));
        }

        // ---- delivery: claim after the root agent, acknowledge what was handed over ----

        private static string Claim(string claimId, params (long Id, string Text)[] messages)
        {
            return JsonSerializer.Serialize(new
            {
                claimId,
                messages = messages.Select(m => new
                {
                    id = m.Id, fromAgentId = Guid.NewGuid().ToString(), fromAgentName = "Sender", toAgentId = Guid.NewGuid().ToString(), dialog = 0, fromGroup = false,
                    message = m.Text, imSessionId = Guid.NewGuid().ToString(), offline = 1, position = new { x = 1.5, y = 2.5, z = 3.5 }, binaryBucket = "AQID",
                    parentEstateId = 1, regionId = Guid.NewGuid().ToString(), timestamp = 1700000000,
                }).ToArray(),
            });
        }

        [Test]
        public async Task NothingIsClaimedUntilTheAgentIsARootAgentThenTheClaimIsMadeAndAcknowledged()
        {
            StartService();
            m_module.RootWait = TimeSpan.FromSeconds(20);
            int claims = 0;
            m_http.Respond = call => call.Uri.AbsolutePath.EndsWith("/claim")
                ? (HttpStatusCode.OK, claims++ == 0 ? Claim("11111111-1111-1111-1111-111111111111", (5, "hello"), (6, "world")) : Claim("22222222-2222-2222-2222-222222222222"))
                : (HttpStatusCode.OK, "{\"deleted\":2,\"released\":0}");

            m_client.RaiseRetrieveInstantMessages();
            await Task.Delay(300);
            Assert.That(m_http.Calls, Is.Empty, "the agent is a child agent: nothing is claimed, so nothing is leased");

            m_root.Add(m_client.AgentId);
            m_module.RootAgentArrived(m_client.AgentId);
            await Quiet();

            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "hello", "world" }), "in order");
            StubHandler.Seen ack = m_http.Calls.Single(c => c.Uri.AbsolutePath.EndsWith("/ack"));
            using (JsonDocument body = JsonDocument.Parse(ack.Body))
            {
                Assert.That(body.RootElement.GetProperty("claimId").GetString(), Is.EqualTo("11111111-1111-1111-1111-111111111111"));
                Assert.That(body.RootElement.GetProperty("agentId").GetString(), Is.EqualTo(m_client.AgentId.ToString()));
                Assert.That(body.RootElement.GetProperty("delivered").EnumerateArray().Select(e => e.GetInt64()), Is.EqualTo(new long[] { 5, 6 }));
                Assert.That(body.RootElement.GetProperty("failed").GetArrayLength(), Is.EqualTo(0));
            }
            Assert.That(m_http.Calls.All(c => c.Authorization == "Bearer " + Token));
        }

        [Test]
        public async Task AnAgentThatIsAlreadyARootAgentIsClaimedForAtOnce()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            m_http.Respond = call => (HttpStatusCode.OK, call.Uri.AbsolutePath.EndsWith("/claim") ? Claim("33333333-3333-3333-3333-333333333333") : "{}");

            m_client.RaiseRetrieveInstantMessages();
            await Quiet();

            Assert.That(m_http.Calls.Any(c => c.Uri.AbsolutePath.EndsWith("/claim")), Is.True);
        }

        [Test]
        public async Task AClientThatClosesBeforeItIsARootAgentIsNeverClaimedForAndNoRequestIsMade()
        {
            // The twelve-second case: the old module fetched, then gave up, and what it fetched was gone.
            StartService();
            m_module.RootWait = TimeSpan.FromSeconds(20);

            m_client.RaiseRetrieveInstantMessages();
            m_client.Close();
            await Quiet();

            Assert.That(m_http.Calls, Is.Empty);
        }

        [Test]
        public async Task NoRootAgentWithinTheWaitIsNoClaimAtAll()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_module.RootWait = TimeSpan.FromMilliseconds(100);

                m_client.RaiseRetrieveInstantMessages();
                await Quiet();

                Assert.That(m_http.Calls, Is.Empty);
                Assert.That(log.Lines(Level.Warn).Single(), Does.Contain(m_client.AgentId.ToString()));
            }
        }

        [Test]
        public async Task AHandlerThatThrowsIsReportedFailedAndTheOthersDeliveredAllInOrder()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            m_deliveryThrows = im => im.message == "boom";
            int claims = 0;
            m_http.Respond = call => call.Uri.AbsolutePath.EndsWith("/claim")
                ? (HttpStatusCode.OK, claims++ == 0 ? Claim("44444444-4444-4444-4444-444444444444", (1, "one"), (2, "boom"), (3, "three")) : Claim("55555555-5555-5555-5555-555555555555"))
                : (HttpStatusCode.OK, "{\"deleted\":2,\"released\":1}");

            m_client.RaiseRetrieveInstantMessages();
            await Quiet();

            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "one", "three" }));
            using (JsonDocument body = JsonDocument.Parse(m_http.Calls.First(c => c.Uri.AbsolutePath.EndsWith("/ack")).Body))
            {
                Assert.That(body.RootElement.GetProperty("delivered").EnumerateArray().Select(e => e.GetInt64()), Is.EqualTo(new long[] { 1, 3 }));
                Assert.That(body.RootElement.GetProperty("failed").EnumerateArray().Select(e => e.GetInt64()), Is.EqualTo(new long[] { 2 }));
            }
        }

        [Test]
        public async Task ClaimsContinueUntilOneComesBackEmptyAndAMessageThatCameBackAfterAFailureIsReleasedNotDeliveredTwice()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            m_deliveryThrows = im => im.message == "boom";
            int claims = 0;
            m_http.Respond = call =>
            {
                if (!call.Uri.AbsolutePath.EndsWith("/claim"))
                    return (HttpStatusCode.OK, "{\"deleted\":1,\"released\":1}");
                switch (claims++)
                {
                    case 0: return (HttpStatusCode.OK, Claim("66666666-6666-6666-6666-666666666666", (1, "boom"), (2, "two")));
                    case 1: return (HttpStatusCode.OK, Claim("77777777-7777-7777-7777-777777777777", (1, "boom"), (3, "three")));   // the failed one is claimed again with a new one
                    case 2: return (HttpStatusCode.OK, Claim("88888888-8888-8888-8888-888888888888", (1, "boom")));                  // and again: nothing new, so the loop ends
                    default: return (HttpStatusCode.OK, Claim("99999999-9999-9999-9999-999999999999"));
                }
            };

            m_client.RaiseRetrieveInstantMessages();
            await Quiet();

            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "two", "three" }), "the poison message is tried once in this login, the rest all arrive");
            StubHandler.Seen[] acks = m_http.Calls.Where(c => c.Uri.AbsolutePath.EndsWith("/ack")).ToArray();
            Assert.That(acks, Has.Length.GreaterThanOrEqualTo(3));
            using (JsonDocument last = JsonDocument.Parse(acks.First(a => a.Body.Contains("88888888")).Body))
                Assert.That(last.RootElement.GetProperty("failed").EnumerateArray().Select(e => e.GetInt64()), Is.EqualTo(new long[] { 1 }), "released, not delivered again");
        }

        [Test]
        public async Task AFreshClaimIsMadeOnceMoreAfterTheDelayForAMessageStoredWhileTheFirstWasRunning()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            int claims = 0;
            m_http.Respond = call =>
            {
                if (!call.Uri.AbsolutePath.EndsWith("/claim"))
                    return (HttpStatusCode.OK, "{}");
                switch (claims++)
                {
                    case 0: return (HttpStatusCode.OK, Claim("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", (1, "first")));
                    case 1: return (HttpStatusCode.OK, Claim("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"));
                    case 2: return (HttpStatusCode.OK, Claim("cccccccc-cccc-cccc-cccc-cccccccccccc", (2, "late")));      // after the delay
                    default: return (HttpStatusCode.OK, Claim("dddddddd-dddd-dddd-dddd-dddddddddddd"));
                }
            };

            m_client.RaiseRetrieveInstantMessages();
            await Quiet();

            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "first", "late" }));
        }

        [Test]
        public async Task AFailedAcknowledgementIsOneWarningAndNothingIsDeliveredTwiceAtThisLogin()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_root.Add(m_client.AgentId);
                int claims = 0;
                m_http.Respond = call =>
                {
                    if (call.Uri.AbsolutePath.EndsWith("/ack"))
                        return (HttpStatusCode.BadGateway, "bad gateway");
                    return (HttpStatusCode.OK, claims++ == 0 ? Claim("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee", (1, "once")) : Claim("ffffffff-ffff-ffff-ffff-ffffffffffff", (1, "once")));
                };

                m_client.RaiseRetrieveInstantMessages();
                await Quiet();

                Assert.That(m_delivered.Count(m => m.message == "once"), Is.EqualTo(1), "the row comes back at the next login (the honest repeat), not twice in this one");
                Assert.That(log.Lines(Level.Warn).Any(l => l.Contains("Acknowledging")), Is.True);
            }
        }

        [Test]
        public async Task AFailedClaimIsOneWarningAndDeliversNothing()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_root.Add(m_client.AgentId);
                m_http.Respond = _ => (HttpStatusCode.ServiceUnavailable, "{\"error\":\"store_unavailable\"}");

                m_client.RaiseRetrieveInstantMessages();
                await Quiet();

                Assert.That(m_delivered, Is.Empty);
                Assert.That(log.Lines(Level.Warn), Has.Count.GreaterThanOrEqualTo(1));
                Assert.That(log.Text(), Does.Not.Contain(Token).And.Not.Contain("offline.example.test"));
            }
        }

        // ---- the legacy protocol of the website toolkit's page, kept (decision 23) ----

        private const string LegacyUrl = "http://toolkit.example.test/offline.aspx";

        private static string LegacyReply(string text)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?><ArrayOfGridInstantMessage xmlns:xsi=\"https://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"https://www.w3.org/2001/XMLSchema\">"
                + "<GridInstantMessage xmlns:xsd=\"https://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"https://www.w3.org/2001/XMLSchema-instance\">"
                + "<fromAgentID>11111111-1111-1111-1111-111111111111</fromAgentID><fromAgentName>A B</fromAgentName>"
                + "<toAgentID>22222222-2222-2222-2222-222222222222</toAgentID><dialog>0</dialog><fromGroup>false</fromGroup>"
                + "<message>" + text + "</message><imSessionID>33333333-3333-3333-3333-333333333333</imSessionID><offline>1</offline>"
                + "<Position><X>1</X><Y>2</Y><Z>3</Z></Position><binaryBucket></binaryBucket>"
                + "<ParentEstateID>1</ParentEstateID><RegionID>44444444-4444-4444-4444-444444444444</RegionID><timestamp>1700000000</timestamp>"
                + "</GridInstantMessage></ArrayOfGridInstantMessage>";
        }

        [Test]
        public async Task TheLegacyStorePostsTheXmlTheToolkitsPageExpectsToSaveMessageAndReadsItsBooleanReply()
        {
            Start(("OfflineMessageURL", LegacyUrl));
            m_http.Respond = _ => (HttpStatusCode.OK, "<?xml version=\"1.0\" encoding=\"utf-8\"?><boolean>true</boolean>");

            m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "a & b <c>"));
            await Quiet();

            StubHandler.Seen call = m_http.Calls.Single();
            Assert.That(call.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(call.Uri.ToString(), Is.EqualTo(LegacyUrl + "/SaveMessage/"));
            Assert.That(call.ContentType, Is.EqualTo("text/xml"));
            Assert.That(call.Authorization, Is.Null, "the page has no credentials");
            System.Xml.Linq.XDocument xml = System.Xml.Linq.XDocument.Parse(call.Body);
            Assert.That(xml.Root.Name.LocalName, Is.EqualTo("GridInstantMessage"));
            Assert.That(xml.Root.Element("message").Value, Is.EqualTo("a & b <c>"), "XmlSerializer escapes: the text is the same when read as XML");
            Assert.That(m_client.InstantMessages.Single().message, Is.EqualTo("User is not logged in. Message saved."));
        }

        [Test]
        public async Task TheToolkitCompatibilityModePostsAnAmpersandAsAmpAmpSemicolonSoThePageStoresAndReturnsTextThatReadsBackAsAnAmpersand()
        {
            Start(("OfflineMessageURL", LegacyUrl), ("OfflineMessageURLCompat", "toolkit"));
            m_http.Respond = _ => (HttpStatusCode.OK, "<boolean>true</boolean>");

            m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "Tom & Jerry"));
            await Quiet();

            Assert.That(System.Xml.Linq.XDocument.Parse(m_http.Calls.Single().Body).Root.Element("message").Value, Is.EqualTo("Tom &amp; Jerry"));
        }

        [Test]
        public async Task TheLegacyRetrievePostsTheAgentIdAsXmlOnlyOnceTheAgentIsARootAgentAndDeliversWhatItReads()
        {
            Start(("OfflineMessageURL", LegacyUrl));
            m_module.RootWait = TimeSpan.FromSeconds(20);
            m_http.Respond = _ => (HttpStatusCode.OK, LegacyReply("fine &amp; well &lt;b>"));

            m_client.RaiseRetrieveInstantMessages();
            await Task.Delay(300);
            Assert.That(m_http.Calls, Is.Empty, "the twelve-second loss path: the page deletes what it returns, so it is asked only when the region can deliver");

            m_root.Add(m_client.AgentId);
            m_module.RootAgentArrived(m_client.AgentId);
            await Quiet();

            StubHandler.Seen call = m_http.Calls.Single();
            Assert.That(call.Uri.ToString(), Is.EqualTo(LegacyUrl + "/RetrieveMessages/"));
            Assert.That(call.ContentType, Is.EqualTo("text/xml"));
            System.Xml.Linq.XDocument xml = System.Xml.Linq.XDocument.Parse(call.Body);
            Assert.That(xml.Root.Name.LocalName, Is.EqualTo("UUID"));
            Assert.That(xml.Root.Element("Guid").Value, Is.EqualTo(m_client.AgentId.ToString()));
            Assert.That(m_delivered.Single().message, Is.EqualTo("fine & well <b>"));
        }

        [Test]
        public async Task ALegacyReplyThatCannotBeReadDeliversNothingAndTheLogSaysThePageMayHaveDeletedTheQueue()
        {
            using (LogCapture log = new LogCapture())
            {
                Start(("OfflineMessageURL", LegacyUrl));
                m_root.Add(m_client.AgentId);
                m_http.Respond = _ => (HttpStatusCode.OK, LegacyReply("a bare & sign"));

                m_client.RaiseRetrieveInstantMessages();
                await Quiet();

                Assert.That(m_delivered, Is.Empty);
                Assert.That(log.Lines(Level.Error).Concat(log.Lines(Level.Warn)).Single(), Does.Contain("deleted").And.Contain(m_client.AgentId.ToString()));
            }
        }

        [Test]
        public void TheLegacyCallsHaveATimeoutOfFifteenSecondsAndTheServiceCallsFive()
        {
            Assert.That(new OfflineMessageModule().LegacyTimeout, Is.EqualTo(TimeSpan.FromSeconds(15)));
            Assert.That(new OfflineMessageModule().ServiceTimeout, Is.EqualTo(TimeSpan.FromSeconds(5)));
        }
    }
}

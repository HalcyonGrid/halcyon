using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.ServiceHost.Tests.Contract;
using Halcyon.Testing;
using LibreMetaverse;
using log4net.Core;
using NUnit.Framework;
using Halcyon.Framework;
using Halcyon.Region.CoreModules.Avatar.InstantMessage;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;

namespace Halcyon.Region.Tests.CoreModules
{
    /// <summary>
    /// The region's side of offline messages: the start-up matrix of <c>[Messaging] OfflineMessageService</c> and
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
            /// <summary>When set it answers instead of <see cref="Respond"/>, and may take its time (it is given the request's cancellation).</summary>
            public Func<Seen, System.Threading.CancellationToken, Task<(HttpStatusCode Status, string Body)>> RespondAsync;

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

                var answer = RespondAsync != null ? await RespondAsync(seen, cancellationToken) : Respond(seen);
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
        private Func<GridInstantMessage, bool> m_incomingHook;   // true: the hook took the message (nobody got it)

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
                if (m_incomingHook != null && m_incomingHook(im))
                    return;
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
            m_incomingHook = null;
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
                LeaseWait = TimeSpan.FromMilliseconds(150),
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

        [Test]
        public async Task TheNonCharactersAreRemovedFromTheTextBeforeItIsSentToTheService()
        {
            StartService();
            m_http.Respond = _ => (HttpStatusCode.OK, "{\"stored\":true,\"id\":1}");

            m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "a￿b￾c﷐d"));
            await Quiet();

            using (JsonDocument body = JsonDocument.Parse(m_http.Calls.Single().Body))
                Assert.That(body.RootElement.GetProperty("message").GetString(), Is.EqualTo("abcd"), "U+FFFE and U+FFFF end an XML writer, which the answer of ReadOfflineMsgs is written with");
        }

        [Test]
        public async Task TheLegacyPostCleansWhatAnXmlWriterCannotWriteSoTheMessageIsStillSent()
        {
            Start(("OfflineMessageURL", LegacyUrl));
            m_http.Respond = _ => (HttpStatusCode.OK, "<?xml version=\"1.0\" encoding=\"utf-8\"?><boolean>true</boolean>");

            m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "a￿b\uD800c"));
            await Quiet();

            System.Xml.Linq.XDocument xml = System.Xml.Linq.XDocument.Parse(m_http.Calls.Single().Body);
            Assert.That(xml.Root.Element("message").Value, Is.EqualTo("ab�c"));
            Assert.That(m_client.InstantMessages.Single().message, Is.EqualTo("User is not logged in. Message saved."));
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

        /// <summary>A region's own message has no sender to tell that it was not kept: the log says so, with the recipient and the reason. A person is told, and the log says nothing.</summary>
        [Test]
        public async Task ARegionsOwnMessageThatIsNotKeptIsLogged([Values] bool fromAPerson)
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_http.Respond = _ => (HttpStatusCode.OK, "{\"stored\":false,\"reason\":\"rate_limited\"}");
                UUID owner = UUID.Random();

                m_transfer.Undelivered(Im(fromAPerson ? m_client.AgentId : UUID.Zero, owner, "Your object Chair was returned", (byte)InstantMessageDialog.MessageFromObject));
                await Quiet();

                string[] lines = log.Lines(Level.Info).Where(l => l.Contains("was not kept")).ToArray();
                Assert.That(lines, Has.Length.EqualTo(fromAPerson ? 0 : 1));
                if (!fromAPerson)
                    Assert.That(lines[0], Does.Contain(owner.ToString()).And.Contain("rate_limited").And.Not.Contain("Chair"));
            }
        }

        /// <summary>The region sends its last notices as it stops, and closes its modules right after.</summary>
        [Test]
        public void AMessageBeingStoredWhenTheModuleClosesIsStored()
        {
            StartService();
            bool answered = false;
            m_http.RespondAsync = async (seen, cancel) =>
            {
                await Task.Delay(300, cancel);
                answered = true;
                return (HttpStatusCode.OK, "{\"stored\":true,\"id\":3}");
            };

            m_transfer.Undelivered(Im(UUID.Zero, UUID.Random(), "Your object Chair was returned", (byte)InstantMessageDialog.MessageFromObject));
            m_module.Close();

            Assert.That(answered, Is.True);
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
                Assert.That(m_client.InstantMessages.Single().message, Is.EqualTo("User is not logged in. Message may not have been saved"), "no answer from the service: it may have stored it");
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

        // ---- the messages a held avatar's session ended with (ADR 0048 point 2) ----

        [Test]
        public async Task AMessageAHeldAvatarsSessionEndedWithIsStoredThroughTheServiceLikeAnyOtherAndTheSenderIsToldNothing()
        {
            StartService();
            m_http.Respond = _ => (HttpStatusCode.OK, "{\"stored\":true,\"id\":7}");
            UUID to = UUID.Random();

            m_scene.EventManager.TriggerOnHeldAvatarMessageToStore(Im(m_client.AgentId, to, "kept while you rode"));
            await Quiet();

            StubHandler.Seen call = m_http.Calls.Single();
            Assert.That(call.Uri.ToString(), Is.EqualTo(ServiceUrl + "/offline/v1/store"));
            using (JsonDocument body = JsonDocument.Parse(call.Body))
            {
                Assert.That(body.RootElement.GetProperty("toAgentId").GetString(), Is.EqualTo(to.ToString()));
                Assert.That(body.RootElement.GetProperty("message").GetString(), Is.EqualTo("kept while you rode"));
            }
            Assert.That(m_client.InstantMessages, Is.Empty, "the sender was told when it sent that the message was delivered: it is not told \"User is not logged in\" afterwards");
        }

        [Test]
        public async Task AHeldAvatarsInventoryOfferAndTheOtherDialogsTheServiceKeepsAreStoredAndWhatItRefusesIsNot()
        {
            StartService();
            m_http.Respond = _ => (HttpStatusCode.OK, "{\"stored\":true,\"id\":1}");

            m_scene.EventManager.TriggerOnHeldAvatarMessageToStore(Im(UUID.Random(), UUID.Random(), "an offer", (byte)InstantMessageDialog.InventoryOffered));
            m_scene.EventManager.TriggerOnHeldAvatarMessageToStore(Im(UUID.Random(), UUID.Random(), "typing", (byte)InstantMessageDialog.StartTyping));
            await Quiet();

            Assert.That(m_http.Calls, Has.Length.EqualTo(1), "the list is the same as for an offline message");
        }

        [Test]
        public async Task AMessageAHeldAvatarsSessionEndedWithIsStoredThroughTheLegacyPageToo()
        {
            Start(("OfflineMessageURL", LegacyUrl));
            m_http.Respond = _ => (HttpStatusCode.OK, "<?xml version=\"1.0\" encoding=\"utf-8\"?><boolean>true</boolean>");

            m_scene.EventManager.TriggerOnHeldAvatarMessageToStore(Im(m_client.AgentId, UUID.Random(), "kept"));
            await Quiet();

            Assert.That(m_http.Calls, Has.Length.EqualTo(1));
            Assert.That(m_client.InstantMessages, Is.Empty);
        }

        [Test]
        public async Task AClosedModuleStoresNothingMoreFromAHeldAvatar()
        {
            StartService();
            m_module.Close();

            m_scene.EventManager.TriggerOnHeldAvatarMessageToStore(Im(UUID.Random(), UUID.Random(), "late"));
            await Task.Delay(50);

            Assert.That(m_http.Calls, Is.Empty);
        }

        // ---- delivery: claim after the root agent, acknowledge what was handed over ----

        /// <summary>A message of a claim's reply as a test wants it: for the agent who logs in unless <see cref="To"/> says otherwise, or broken (no sender id: the region cannot build it).</summary>
        private sealed class Row
        {
            public long Id;
            public string Text;
            public int Dialog;
            public bool FromGroup;
            public Guid? To;
            public bool Broken;
            public string Name = "Sender";
        }

        private static string ClaimReply(string claimId, Guid agent, IEnumerable<Row> rows)
        {
            return JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["claimId"] = claimId,
                ["messages"] = rows.Select(r =>
                {
                    Dictionary<string, object> m = new Dictionary<string, object>
                    {
                        ["id"] = r.Id, ["fromAgentId"] = Guid.NewGuid().ToString(), ["fromAgentName"] = r.Name, ["toAgentId"] = (r.To ?? agent).ToString(), ["dialog"] = r.Dialog,
                        ["fromGroup"] = r.FromGroup, ["message"] = r.Text, ["imSessionId"] = Guid.NewGuid().ToString(), ["offline"] = 1,
                        ["position"] = new { x = 1.5, y = 2.5, z = 3.5 }, ["binaryBucket"] = "AQID", ["parentEstateId"] = 1, ["regionId"] = Guid.NewGuid().ToString(), ["timestamp"] = 1700000000,
                    };
                    if (r.Broken)
                        m.Remove("fromAgentId");
                    return m;
                }).ToArray(),
            });
        }

        private string Claim(string claimId, params (long Id, string Text)[] messages)
        {
            return ClaimReply(claimId, m_client.AgentId.Guid, messages.Select(m => new Row { Id = m.Id, Text = m.Text }));
        }

        /// <summary>
        /// The service's contract in a few lines, so a test can count attempts and see what a login leaves behind: a claim leases the unleased rows with an attempt left, in id order, up
        /// to the batch, and counts an attempt on each; an acknowledgement deletes the delivered ones and releases the failed ones that still carry its claim. Leases never lapse here.
        /// </summary>
        private sealed class FakeService
        {
            public sealed class Stored
            {
                public Row Row;
                public string ClaimId;
                public int Attempts;
                public bool Deleted;
            }

            private readonly object m_lock = new object();
            private readonly Guid m_agent;
            public readonly List<Stored> Rows = new List<Stored>();
            public readonly List<(string ClaimId, long[] Delivered, long[] Failed)> Acks = new List<(string, long[], long[])>();
            public int Claims;
            public int MaxAttempts = 3;
            public int Batch = 100;

            public FakeService(Guid agent) { m_agent = agent; }

            public void Add(long id, string text, bool broken = false, int dialog = 0, bool fromGroup = false, Guid? to = null)
            {
                Rows.Add(new Stored { Row = new Row { Id = id, Text = text, Broken = broken, Dialog = dialog, FromGroup = fromGroup, To = to } });
            }

            public Stored this[long id] { get { return Rows.Single(r => r.Row.Id == id); } }

            public (HttpStatusCode, string) Handle(StubHandler.Seen call)
            {
                lock (m_lock)
                {
                    if (call.Uri.AbsolutePath.EndsWith("/claim"))
                    {
                        Claims++;
                        string claimId = Guid.NewGuid().ToString();
                        List<Stored> leased = Rows.Where(r => !r.Deleted && r.ClaimId == null && r.Attempts < MaxAttempts).OrderBy(r => r.Row.Id).Take(Batch).ToList();
                        foreach (Stored r in leased)
                        {
                            r.ClaimId = claimId;
                            r.Attempts++;
                        }
                        return (HttpStatusCode.OK, ClaimReply(claimId, m_agent, leased.Select(r => r.Row)));
                    }

                    if (call.Uri.AbsolutePath.EndsWith("/ack"))
                    {
                        using (JsonDocument body = JsonDocument.Parse(call.Body))
                        {
                            string claimId = body.RootElement.GetProperty("claimId").GetString();
                            long[] delivered = body.RootElement.GetProperty("delivered").EnumerateArray().Select(e => e.GetInt64()).ToArray();
                            long[] failed = body.RootElement.GetProperty("failed").EnumerateArray().Select(e => e.GetInt64()).ToArray();
                            Acks.Add((claimId, delivered, failed));
                            int deleted = 0, released = 0;
                            foreach (Stored r in Rows.Where(r => r.ClaimId == claimId && !r.Deleted))
                            {
                                if (delivered.Contains(r.Row.Id)) { r.Deleted = true; deleted++; }
                                else if (failed.Contains(r.Row.Id)) { r.ClaimId = null; released++; }
                            }
                            return (HttpStatusCode.OK, "{\"deleted\":" + deleted + ",\"released\":" + released + "}");
                        }
                    }
                }
                return (HttpStatusCode.NotFound, "{}");
            }
        }

        private FakeService ServiceWithRows(Action<FakeService> fill)
        {
            FakeService service = new FakeService(m_client.AgentId.Guid);
            fill(service);
            m_http.Respond = service.Handle;
            return service;
        }

        private async Task OneLogin()
        {
            m_client.RaiseRetrieveInstantMessages();
            await Quiet();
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
            StubHandler.Seen[] acks = m_http.Calls.Where(c => c.Uri.AbsolutePath.EndsWith("/ack")).ToArray();
            using (JsonDocument body = JsonDocument.Parse(acks.First().Body))
            {
                Assert.That(body.RootElement.GetProperty("delivered").EnumerateArray().Select(e => e.GetInt64()), Is.EqualTo(new long[] { 1, 3 }));
                Assert.That(body.RootElement.GetProperty("failed").GetArrayLength(), Is.EqualTo(0), "the failed id is not released while the login is still running: it would be claimed again");
            }
            using (JsonDocument body = JsonDocument.Parse(acks.Last().Body))
            {
                Assert.That(body.RootElement.GetProperty("claimId").GetString(), Is.EqualTo("44444444-4444-4444-4444-444444444444"), "released by the claim that leased it");
                Assert.That(body.RootElement.GetProperty("delivered").GetArrayLength(), Is.EqualTo(0));
                Assert.That(body.RootElement.GetProperty("failed").EnumerateArray().Select(e => e.GetInt64()), Is.EqualTo(new long[] { 2 }));
            }
        }

        [Test]
        public async Task ClaimsContinueUntilOneComesBackEmptyAndAMessageThatFailedIsNotClaimedAgainAtThisLoginBecauseItIsNotReleasedUntilTheLoginEnds()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            m_deliveryThrows = im => im.message == "boom";
            FakeService service = ServiceWithRows(f => { f.Add(1, "boom"); f.Add(2, "two"); f.Batch = 1; });

            await OneLogin();

            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "two" }));
            Assert.That(service[1].Attempts, Is.EqualTo(1), "the failed message was handed out once in this login, not once per round and again in the second pass");
            Assert.That(service[2].Deleted, Is.True);
            Assert.That(service[1].ClaimId, Is.Null, "released when the login ended, its attempt already counted");
            Assert.That(service.Acks.Where(a => a.Failed.Length > 0).Count(), Is.EqualTo(1), "one acknowledgement that releases, at the end");
        }

        [Test]
        public async Task AMessageThatFailsToBeDeliveredCostsOneAttemptPerLoginAndIsHandedOutMaxAttemptsTimesInAllAndNoMore()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            m_deliveryThrows = im => im.message == "boom";
            FakeService service = ServiceWithRows(f => { f.Add(1, "one"); f.Add(2, "boom"); f.Add(3, "three"); });

            await OneLogin();
            Assert.That(service[2].Attempts, Is.EqualTo(1), "one attempt, though the login claims in rounds and once more after the delay");
            await OneLogin();
            await OneLogin();
            Assert.That(service[2].Attempts, Is.EqualTo(3));
            int handedOut = m_delivered.Count;
            await OneLogin();

            Assert.That(service[2].Attempts, Is.EqualTo(3), "exhausted: not claimed a fourth time");
            Assert.That(service[2].Deleted, Is.False, "it stays at the service until it expires");
            Assert.That(m_delivered, Has.Count.EqualTo(handedOut));
            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "one", "three" }), "the others arrived once, at the first login");
        }

        [Test]
        public async Task APoisonRowNeverBlocksTheRowsBehindItEvenWhenMoreThanABatchOfThemComeFirst()
        {
            // 130 rows the region cannot build (no sender id) at the lowest ids: more than one claim's batch. The good rows behind them still arrive, in this login,
            // and every bad row costs one attempt.
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_root.Add(m_client.AgentId);
                FakeService service = ServiceWithRows(f =>
                {
                    for (int i = 1; i <= 130; i++)
                        f.Add(i, "secret text of a bad row", broken: true);
                    f.Add(131, "good one");
                    f.Add(132, "good two");
                });

                await OneLogin();

                Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "good one", "good two" }));
                Assert.That(service.Rows.Where(r => r.Row.Broken).Select(r => r.Attempts), Is.All.EqualTo(1));
                Assert.That(service.Rows.Where(r => r.Row.Broken).Select(r => r.ClaimId), Is.All.Null, "all released at the end");
                Assert.That(log.Text(), Does.Not.Contain("secret text"));
            }
        }

        [Test]
        public async Task AMessageWithNoImAtAllIsAFailureNotAnExceptionAndSoIsOneForSomeoneElse()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            FakeService service = ServiceWithRows(f => { f.Add(1, "x", broken: true); f.Add(2, "fine"); });

            await OneLogin();

            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "fine" }));
            Assert.That(service[1].Attempts, Is.EqualTo(1));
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

        // ---- what the service hands over is checked again, on the region ----

        [TestCase(InstantMessageDialog.GroupInvitationAccept, false, false)]
        [TestCase(InstantMessageDialog.SessionSend, false, false)]
        [TestCase(InstantMessageDialog.GroupVote, false, false)]
        [TestCase(InstantMessageDialog.RequestTeleport, false, false)]
        [TestCase(InstantMessageDialog.FriendshipAccepted, true, false)]    // a "friendship accepted" that claims to be from a group: forged
        [TestCase(InstantMessageDialog.FriendshipAccepted, false, true)]    // a "friendship accepted" addressed to someone else: forged
        [TestCase(InstantMessageDialog.MessageFromAgent, true, false)]      // group chat is not stored
        public async Task AClaimedMessageThePolicyNeverStoresOrThatIsForSomeoneElseIsNeverDeliveredAndIsDeletedByTheAcknowledgement(InstantMessageDialog dialog, bool fromGroup, bool toSomeoneElse)
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_root.Add(m_client.AgentId);
                FakeService service = ServiceWithRows(f =>
                {
                    f.Add(1, "forged words", dialog: (int)dialog, fromGroup: fromGroup, to: toSomeoneElse ? Guid.NewGuid() : (Guid?)null);
                    f.Add(2, "a real message");
                });

                await OneLogin();

                Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "a real message" }), "the forged row never reaches the scene");
                Assert.That(service[1].Deleted, Is.True, "reported delivered so the service deletes it: it would otherwise be claimed at every login");
                Assert.That(service.Acks.SelectMany(a => a.Failed), Is.Empty);
                string line = log.Lines(Level.Warn).Concat(log.Lines(Level.Info)).Single(l => l.Contains("rejected"));
                Assert.That(line, Does.Contain("id 1 "), "by the row's id");
                Assert.That(log.Text(), Does.Not.Contain("forged words").And.Not.Contain("Sender"));
            }
        }

        [Test]
        public async Task EveryDialogTheServiceStoresIsDeliveredWhenItIsForTheAgent()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            FakeService service = ServiceWithRows(f =>
            {
                int id = 1;
                foreach (InstantMessageDialog dialog in new[] { InstantMessageDialog.MessageFromAgent, InstantMessageDialog.MessageFromObject, InstantMessageDialog.FriendshipOffered,
                    InstantMessageDialog.FriendshipAccepted, InstantMessageDialog.FriendshipDeclined, InstantMessageDialog.InventoryOffered, InstantMessageDialog.InventoryAccepted,
                    InstantMessageDialog.InventoryDeclined, InstantMessageDialog.TaskInventoryOffered })
                    f.Add(id++, dialog.ToString(), dialog: (int)dialog);
                f.Add(id++, "notice", dialog: (int)InstantMessageDialog.GroupNotice, fromGroup: true);
                f.Add(id++, "invitation", dialog: (int)InstantMessageDialog.GroupInvitation, fromGroup: true);
            });

            await OneLogin();

            Assert.That(m_delivered, Has.Count.EqualTo(11));
            Assert.That(service.Rows.All(r => r.Deleted), Is.True);
        }

        // ---- the order of one sender's messages (item 2) ----

        [Test]
        public async Task StoresForOneSenderAndRecipientRunOneAfterTheOtherInTheOrderSentWhateverTheFirstOnesAnswerTakes()
        {
            StartService();
            List<string> started = new List<string>();
            int inFlight = 0, mostInFlight = 0;
            m_http.RespondAsync = async (call, cancel) =>
            {
                string text = JsonDocument.Parse(call.Body).RootElement.GetProperty("message").GetString();
                int now = System.Threading.Interlocked.Increment(ref inFlight);
                lock (started)
                {
                    started.Add(text);
                    mostInFlight = Math.Max(mostInFlight, now);
                }
                await Task.Delay(text == "m0" ? 150 : 5, cancel);   // the first one is the slow one: unchained, it would finish last
                System.Threading.Interlocked.Decrement(ref inFlight);
                return (HttpStatusCode.OK, "{\"stored\":true,\"id\":1}");
            };
            UUID from = UUID.Random(), to = UUID.Random();

            for (int i = 0; i < 6; i++)
                m_transfer.Undelivered(Im(from, to, "m" + i));
            await Quiet();

            Assert.That(started, Is.EqualTo(new[] { "m0", "m1", "m2", "m3", "m4", "m5" }));
            Assert.That(mostInFlight, Is.EqualTo(1), "the next store starts after the previous one has finished");
        }

        [Test]
        public async Task StoresForDifferentSendersOrRecipientsAreNotHeldBackByOneAnother()
        {
            StartService();
            int inFlight = 0, mostInFlight = 0;
            m_http.RespondAsync = async (call, cancel) =>
            {
                int now = System.Threading.Interlocked.Increment(ref inFlight);
                lock (m_http)
                    mostInFlight = Math.Max(mostInFlight, now);
                await Task.Delay(100, cancel);
                System.Threading.Interlocked.Decrement(ref inFlight);
                return (HttpStatusCode.OK, "{\"stored\":true,\"id\":1}");
            };

            for (int i = 0; i < 5; i++)
                m_transfer.Undelivered(Im(UUID.Random(), UUID.Random(), "x"));
            await Quiet();

            Assert.That(mostInFlight, Is.GreaterThan(1));
        }

        [Test]
        public async Task ManyStoresAtOnceFromManyThreadsKeepEachPairsOrder()
        {
            StartService();
            ConcurrentDictionary<string, List<int>> seen = new ConcurrentDictionary<string, List<int>>();
            m_http.RespondAsync = async (call, cancel) =>
            {
                using (JsonDocument body = JsonDocument.Parse(call.Body))
                {
                    string pair = body.RootElement.GetProperty("fromAgentId").GetString() + ">" + body.RootElement.GetProperty("toAgentId").GetString();
                    int n = int.Parse(body.RootElement.GetProperty("message").GetString());
                    List<int> list = seen.GetOrAdd(pair, _ => new List<int>());
                    lock (list)
                        list.Add(n);
                }
                await Task.Yield();
                return (HttpStatusCode.OK, "{\"stored\":true,\"id\":1}");
            };
            UUID[] senders = Enumerable.Range(0, 4).Select(_ => UUID.Random()).ToArray();
            UUID to = UUID.Random();

            await Task.WhenAll(senders.Select(sender => Task.Run(() =>
            {
                for (int i = 0; i < 25; i++)
                    m_transfer.Undelivered(Im(sender, to, i.ToString()));
            })));
            await Quiet();

            Assert.That(seen, Has.Count.EqualTo(4));
            foreach (List<int> list in seen.Values)
                Assert.That(list, Is.EqualTo(Enumerable.Range(0, 25).ToArray()));
        }

        // ---- a claim whose answer is lost (item 4) ----

        [Test]
        public void TheClaimsTimeoutIsLongerThanTheServicesStatementTimeoutOfTenSeconds()
        {
            Assert.That(new OfflineMessageModule().ClaimTimeout, Is.GreaterThan(TimeSpan.FromSeconds(10)));
            Assert.That(new OfflineMessageModule().ServiceTimeout, Is.LessThan(new OfflineMessageModule().ClaimTimeout));
        }

        [Test]
        public async Task AClaimMayTakeLongerThanTheStoreTimeoutAndStillBeDelivered()
        {
            StartService(("OfflineMessageTimeoutSeconds", "1"));
            m_module.ClaimTimeout = TimeSpan.FromSeconds(10);
            m_root.Add(m_client.AgentId);
            int claims = 0;
            m_http.RespondAsync = async (call, cancel) =>
            {
                if (!call.Uri.AbsolutePath.EndsWith("/claim"))
                    return (HttpStatusCode.OK, "{}");
                if (System.Threading.Interlocked.Increment(ref claims) == 1)
                {
                    await Task.Delay(1500, cancel);   // slower than the store's 1 s, as a busy database is
                    return (HttpStatusCode.OK, Claim("11111111-1111-1111-1111-111111111111", (1, "slow but here")));
                }
                return (HttpStatusCode.OK, Claim("22222222-2222-2222-2222-222222222222"));
            };

            await OneLogin();

            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "slow but here" }));
        }

        [Test]
        public async Task AClaimThatFailsIsClaimedOnceMoreAfterTheLeaseHasLapsedWhileTheAgentIsStillARootAgent()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_root.Add(m_client.AgentId);
                int claims = 0;
                DateTime failedAt = default, retriedAt = default;
                m_http.Respond = call =>
                {
                    if (!call.Uri.AbsolutePath.EndsWith("/claim"))
                        return (HttpStatusCode.OK, "{}");
                    switch (System.Threading.Interlocked.Increment(ref claims))
                    {
                        case 1: failedAt = DateTime.UtcNow; return (HttpStatusCode.ServiceUnavailable, "{\"error\":\"store_unavailable\"}");   // the reply was lost: its rows are leased
                        case 2: retriedAt = DateTime.UtcNow; return (HttpStatusCode.OK, Claim("33333333-3333-3333-3333-333333333333", (1, "after the lease")));
                        default: return (HttpStatusCode.OK, Claim("44444444-4444-4444-4444-444444444444"));
                    }
                };

                await OneLogin();

                Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "after the lease" }));
                Assert.That(retriedAt - failedAt, Is.GreaterThanOrEqualTo(m_module.LeaseWait - TimeSpan.FromMilliseconds(20)), "not before the lease lapses: the rows are still leased");
                Assert.That(log.Lines(Level.Warn).Count(l => l.Contains("Claiming")), Is.EqualTo(1));
            }
        }

        [Test]
        public async Task AClaimThatTimesOutIsClaimedOnceMoreAfterTheLeaseToo()
        {
            StartService();
            m_module.ClaimTimeout = TimeSpan.FromMilliseconds(100);
            m_root.Add(m_client.AgentId);
            int claims = 0;
            m_http.RespondAsync = async (call, cancel) =>
            {
                if (!call.Uri.AbsolutePath.EndsWith("/claim"))
                    return (HttpStatusCode.OK, "{}");
                if (System.Threading.Interlocked.Increment(ref claims) == 1)
                {
                    await Task.Delay(5000, cancel);   // never answers in time
                    return (HttpStatusCode.OK, "{}");
                }
                return (HttpStatusCode.OK, claims == 2 ? Claim("55555555-5555-5555-5555-555555555555", (1, "late")) : Claim("66666666-6666-6666-6666-666666666666"));
            };

            await OneLogin();

            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "late" }));
        }

        [Test]
        public async Task AFailedClaimIsNotClaimedAgainWhenTheAgentHasGoneByThenAndTheClaimIsOnlyRetriedOnce()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            int claims = 0;
            m_http.Respond = call =>
            {
                if (call.Uri.AbsolutePath.EndsWith("/claim") && System.Threading.Interlocked.Increment(ref claims) == 1)
                {
                    m_root.Remove(m_client.AgentId);   // the agent leaves while the first claim fails
                    return (HttpStatusCode.ServiceUnavailable, "{}");
                }
                return (HttpStatusCode.OK, Claim("77777777-7777-7777-7777-777777777777", (1, "never")));
            };

            await OneLogin();

            Assert.That(claims, Is.EqualTo(1), "no claim for an agent who has gone: the rows would be leased to nobody");
            Assert.That(m_delivered, Is.Empty);

            // and when every claim fails there is exactly one more after the first, not a loop
            m_root.Add(m_client.AgentId);
            claims = 0;
            m_http.Respond = call => { if (call.Uri.AbsolutePath.EndsWith("/claim")) System.Threading.Interlocked.Increment(ref claims); return (HttpStatusCode.ServiceUnavailable, "{}"); };

            await OneLogin();

            Assert.That(claims, Is.EqualTo(2));
        }

        // ---- a reply that is not what the contract says (item 9) ----

        [TestCase("{\"claimId\":null,\"messages\":[]}")]
        [TestCase("{\"messages\":[]}")]
        [TestCase("{\"claimId\":\"c\"}")]
        [TestCase("{\"claimId\":\"c\",\"messages\":{}}")]
        [TestCase("{\"claimId\":\"c\",\"messages\":[{\"id\":\"seven\"}]}")]
        [TestCase("{\"claimId\":\"c\",\"messages\":[{\"fromAgentId\":\"x\"}]}")]
        [TestCase("{\"claimId\":5,\"messages\":[]}")]
        [TestCase("{\"claimId\":\"c\",\"messages\":[null]}")]
        [TestCase("[1,2,3]")]
        [TestCase("not json at all")]
        [TestCase("")]
        public async Task AClaimReplyThatIsNotWhatTheContractSaysIsDroppedAsAWholeHandledAndLoggedOnceByTheExceptionsTypeOnly(string reply)
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_root.Add(m_client.AgentId);
                m_http.Respond = call => (HttpStatusCode.OK, call.Uri.AbsolutePath.EndsWith("/claim") ? reply : "{}");

                await OneLogin();

                Assert.That(m_delivered, Is.Empty);
                Assert.That(m_http.Calls.Any(c => c.Uri.AbsolutePath.EndsWith("/ack")), Is.False, "nothing to acknowledge: the whole reply was dropped");
                string[] warnings = log.Lines(Level.Warn).Where(l => l.Contains("reply")).ToArray();
                Assert.That(warnings, Has.Length.GreaterThanOrEqualTo(1));
                Assert.That(log.Lines(Level.Error), Is.Empty, "handled: not an error from the outer catch");
                Assert.That(log.Text(), Does.Not.Contain("seven").And.Not.Contain("not json"), "the type of the exception, never its text");
            }
        }

        [Test]
        public async Task AClaimReplyOverFourMebibytesIsRefusedWhileItIsReadAndIsTheSameHandledBadReply()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_root.Add(m_client.AgentId);
                string huge = "{\"claimId\":\"c\",\"messages\":[],\"padding\":\"" + new string('x', 5 * 1024 * 1024) + "\"}";
                m_http.Respond = call => (HttpStatusCode.OK, call.Uri.AbsolutePath.EndsWith("/claim") ? huge : "{}");

                await OneLogin();

                Assert.That(m_delivered, Is.Empty);
                Assert.That(log.Lines(Level.Warn).Any(l => l.Contains("reply")), Is.True);
                Assert.That(log.Text(), Does.Not.Contain("xxxxxxxxxx"));
            }
        }

        [Test]
        public async Task OneMessageWithAMissingOrNullFieldIsAFailureOfThatMessageAloneAndTheOthersAreDelivered()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            string good = Claim("88888888-8888-8888-8888-888888888888", (2, "good"));
            string bad = "{\"id\":1,\"fromAgentId\":null,\"fromAgentName\":null,\"toAgentId\":null,\"dialog\":0,\"fromGroup\":false,\"message\":null,\"imSessionId\":null,\"offline\":1,\"position\":{\"x\":0,\"y\":0,\"z\":0},\"binaryBucket\":\"\",\"parentEstateId\":1,\"regionId\":null,\"timestamp\":1}";
            string reply = good.Replace("\"messages\":[", "\"messages\":[" + bad + ",");
            int claims = 0;
            m_http.Respond = call => call.Uri.AbsolutePath.EndsWith("/claim") ? (HttpStatusCode.OK, claims++ == 0 ? reply : Claim("99999999-9999-9999-9999-999999999999")) : (HttpStatusCode.OK, "{}");

            await OneLogin();

            Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "good" }));
        }

        // ---- one retrieval at a time (item 6) ----

        [Test]
        public async Task ARepeatedRetrieveRequestWhileOneIsInFlightDoesNothing()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            int claims = 0;
            System.Threading.ManualResetEventSlim release = new System.Threading.ManualResetEventSlim();
            m_http.RespondAsync = async (call, cancel) =>
            {
                if (!call.Uri.AbsolutePath.EndsWith("/claim"))
                    return (HttpStatusCode.OK, "{}");
                System.Threading.Interlocked.Increment(ref claims);
                while (!release.IsSet)
                    await Task.Delay(10, cancel);
                return (HttpStatusCode.OK, Claim("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));
            };

            for (int i = 0; i < 10; i++)
                m_client.RaiseRetrieveInstantMessages();
            await Task.Delay(200);
            Assert.That(claims, Is.EqualTo(1), "nine packets did nothing");
            release.Set();
            await Quiet();

            // and once it has finished, a new request is served again
            claims = 0;
            await OneLogin();
            Assert.That(claims, Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public async Task AFailedRetrievalClearsTheFlagSoTheNextRequestIsServed()
        {
            StartService();
            m_root.Add(m_client.AgentId);
            int claims = 0;
            m_http.Respond = call => { if (call.Uri.AbsolutePath.EndsWith("/claim")) claims++; return (HttpStatusCode.OK, "not json"); };
            m_module.LeaseWait = TimeSpan.FromMilliseconds(10);

            await OneLogin();
            int first = claims;
            await OneLogin();

            Assert.That(claims, Is.GreaterThan(first));
        }

        // ---- the agent leaves between the claim and the delivery (item 7) ----

        [Test]
        public async Task AnAgentWhoLeftBetweenTheClaimAndTheDeliveryIsNotRestoredThroughTheUndeliveredHookAndTheMessagesAreReleased()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_root.Add(m_client.AgentId);
                FakeService service = ServiceWithRows(f => { f.Add(1, "one"); f.Add(2, "two"); f.Add(3, "three"); });
                m_incomingHook = im =>
                {
                    if (im.message == "one")
                        m_root.Remove(m_client.AgentId);   // gone after the first
                    return false;
                };

                await OneLogin();

                Assert.That(m_delivered.Select(m => m.message), Is.EqualTo(new[] { "one" }));
                Assert.That(m_http.Calls.Any(c => c.Uri.AbsolutePath.EndsWith("/store")), Is.False, "never re-stored through the undelivered hook: that is a duplicate in the box");
                Assert.That(service[1].Deleted, Is.True);
                Assert.That(service.Rows.Where(r => r.Row.Id > 1).Select(r => (r.Deleted, r.ClaimId, r.Attempts)), Is.All.EqualTo((false, (string)null, 1)), "released, each with its one attempt");
                Assert.That(log.Lines(Level.Info).Concat(log.Lines(Level.Warn)).Count(l => l.Contains("left")), Is.EqualTo(1), "one line");
            }
        }

        [Test]
        public async Task AMessageTheSceneCouldNotDeliverBecauseTheAgentWentIsNotRestoredAndIsReleasedAsFailedWithOneLogLine()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_root.Add(m_client.AgentId);
                FakeService service = ServiceWithRows(f => { f.Add(1, "one"); f.Add(2, "gone"); f.Add(3, "three"); });
                // the scene's handler finds nobody to give message 2 to and offers it to the undelivered hook, as the message transfer module does, on the same thread
                m_incomingHook = im =>
                {
                    if (im.message != "gone")
                        return false;
                    m_transfer.Undelivered(im);
                    return true;   // nobody got it
                };

                await OneLogin();

                Assert.That(m_http.Calls.Any(c => c.Uri.AbsolutePath.EndsWith("/store")), Is.False, "not re-stored");
                Assert.That(service[1].Deleted, Is.True);
                Assert.That(service[3].Deleted, Is.True);
                Assert.That(service[2].Deleted, Is.False, "not acknowledged as delivered");
                Assert.That(service[2].ClaimId, Is.Null, "released, its attempt already counted");
                Assert.That(service[2].Attempts, Is.EqualTo(1));
                Assert.That(log.Lines(Level.Info).Concat(log.Lines(Level.Warn)).Count(l => l.Contains("left") || l.Contains("not handed over")), Is.EqualTo(1));
                Assert.That(log.Text(), Does.Not.Contain("gone"), "by id, never the text");
            }
        }

        [Test]
        public async Task AnOrdinaryUndeliveredMessageToTheSameAgentStillGoesToTheServiceWhenNothingIsBeingDeliveredToThem()
        {
            StartService();
            m_http.Respond = _ => (HttpStatusCode.OK, "{\"stored\":true,\"id\":1}");

            m_transfer.Undelivered(Im(UUID.Random(), m_client.AgentId, "for an offline agent"));
            await Quiet();

            Assert.That(m_http.Calls.Single().Uri.AbsolutePath, Is.EqualTo("/offline/v1/store"));
        }

        // ---- the sender's answer when the store's reply is lost (item 8) ----

        [Test]
        public async Task AStoreWhoseReplyWasLostTellsTheSenderThatTheMessageMayNotHaveBeenSavedBecauseItMayHaveBeen()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService(("OfflineMessageTimeoutSeconds", "1"));
                m_http.RespondAsync = async (call, cancel) =>
                {
                    await Task.Delay(5000, cancel);   // the service stored it and the answer never came
                    return (HttpStatusCode.OK, "{}");
                };

                m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "hello"));
                await Quiet();

                Assert.That(m_client.InstantMessages.Single().message, Is.EqualTo("User is not logged in. Message may not have been saved"));
                Assert.That(m_http.Calls, Has.Length.EqualTo(1), "never retried");
                Assert.That(log.Lines(Level.Warn).Single(), Does.Contain("TaskCanceledException").Or.Contain("OperationCanceledException"));
            }
        }

        [Test]
        public async Task AConnectionFailureMayHaveStoredItTooButAnAnswerFromTheServiceWithAStatusSaysNo()
        {
            StartService();
            m_http.Respond = _ => throw new HttpRequestException("reset");
            m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "hello"));
            await Quiet();
            Assert.That(m_client.InstantMessages.Last().message, Is.EqualTo("User is not logged in. Message may not have been saved"));

            m_http.Respond = _ => (HttpStatusCode.ServiceUnavailable, "{\"error\":\"store_unavailable\"}");
            m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "hello"));
            await Quiet();
            Assert.That(m_client.InstantMessages.Last().message, Is.EqualTo("User is not logged in. Message not saved"), "the service answered: it did not store it");

            m_http.Respond = _ => (HttpStatusCode.BadGateway, "bad gateway");   // a balancer in the middle may have forwarded it before it gave up
            m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "hello"));
            await Quiet();
            Assert.That(m_client.InstantMessages.Last().message, Is.EqualTo("User is not logged in. Message may not have been saved"));
        }

        [Test]
        public async Task AFailureOfATrackedTaskThatNothingAwaitsIsLoggedOnceByTypeAndNeverByMessage()
        {
            using (LogCapture log = new LogCapture())
            {
                StartService();
                m_http.Respond = _ => (HttpStatusCode.OK, "{\"stored\":true,\"id\":1}");
                m_module.RootClientFinder = _ => throw new InvalidOperationException("a secret that must not be logged");

                m_transfer.Undelivered(Im(m_client.AgentId, UUID.Random(), "hello"));
                await Quiet();

                string[] lines = log.Lines(Level.Warn).Concat(log.Lines(Level.Error)).Where(l => l.Contains("InvalidOperationException")).ToArray();
                Assert.That(lines, Has.Length.EqualTo(1));
                Assert.That(log.Text(), Does.Not.Contain("a secret"));
            }
        }

        // ---- two logins of one agent, and the waiters (item 10) ----

        [Test]
        public async Task TwoLoginsOfOneAgentAtOnceAreBothWokenWhenTheAgentArrivesAndNeitherIsStranded()
        {
            StartService();
            m_module.RootWait = TimeSpan.FromSeconds(20);
            MockClientAPI second = new MockClientAPI { AgentId = m_client.AgentId };
            m_scene.EventManager.TriggerOnNewClient(second);
            int claims = 0;
            m_http.Respond = call => { if (call.Uri.AbsolutePath.EndsWith("/claim")) System.Threading.Interlocked.Increment(ref claims); return (HttpStatusCode.OK, call.Uri.AbsolutePath.EndsWith("/claim") ? Claim("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb") : "{}"); };

            m_client.RaiseRetrieveInstantMessages();
            second.RaiseRetrieveInstantMessages();
            await Task.Delay(100);
            m_root.Add(m_client.AgentId);
            m_module.RootAgentArrived(m_client.AgentId);

            Task idle = Quiet();
            Assert.That(await Task.WhenAny(idle, Task.Delay(TimeSpan.FromSeconds(10))), Is.SameAs(idle), "neither login waits out its twenty seconds");
            Assert.That(claims, Is.GreaterThanOrEqualTo(2));
        }

        [Test]
        public async Task AWaiterThatRegistersWhileAnotherForTheSameAgentIsLeavingIsNeverLostFromTheList()
        {
            // The old list was removed from the table after a read of its count outside the lock, so a second login that had just taken the same list could be left with a list
            // nobody would ever wake. Hammer the two operations against each other.
            OfflineMessageModule.RootWaiters waiters = new OfflineMessageModule.RootWaiters();
            for (int round = 0; round < 3000; round++)
            {
                UUID agent = UUID.Random();
                OfflineMessageModule.RootWaiters.Registration staying = null;
                Task leaving = Task.Run(() => { using (waiters.Register(agent)) { } });
                Task arriving = Task.Run(() => staying = waiters.Register(agent));
                await Task.WhenAll(leaving, arriving);

                waiters.Arrive(agent);

                Assert.That(staying.Arrived.IsCompleted, Is.True, "round " + round);
                staying.Dispose();
                Assert.That(waiters.Count, Is.EqualTo(0), "no entry left behind");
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

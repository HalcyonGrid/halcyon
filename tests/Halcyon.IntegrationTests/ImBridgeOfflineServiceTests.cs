using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.Serialization;
using Halcyon.ImBridge;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Messaging;
using Halcyon.ImBridge.Offline;
using Halcyon.ImBridge.Tests;
using Halcyon.ImBridge.Xmpp;
using Halcyon.ServiceHost;
using NUnit.Framework;
using Halcyon.Framework;
using static Halcyon.IntegrationTests.OfflineTestSupport;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The bridge's <c>service</c> offline upstream against the real offline message service and the real MySQL (brief 41 stage 2 item 1): two copies of the bridge in process, both pointed at one
    /// service. A <c>SaveMessage</c> through either copy is a row in <c>offlines</c>; two <c>RetrieveMessages</c> for one agent at the same moment through the two copies hand every message to
    /// the region exactly once (the claim is one atomic <c>UPDATE</c>, so the second copy's claim is empty until the lease lapses) and the rows are gone once the replies were written; a
    /// phone's message to an avatar who is not online is a row from the linked avatar. The same rules over a fake service are in <c>OfflineServiceUpstreamTests</c>.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ImBridgeOfflineServiceTests
    {
        private const string Secret = "offline-hook-secret-0123456789-abcdefghij";
        private const string Domain = "example.test";
        private const string Component = "avatars.example.test";

        private Service m_service;
        private FakeGrid m_grid;
        private List<ServiceApp> m_copies;
        private List<XElement> m_sent;

        [SetUp]
        public void StartTwoCopiesOfTheBridgeOverOneService()
        {
            m_service = new Service(null);
            m_grid = new FakeGrid();
            m_sent = new List<XElement>();
            m_copies = new List<ServiceApp> { StartCopy(), StartCopy() };
        }

        [TearDown]
        public void Stop()
        {
            foreach (ServiceApp copy in m_copies)
                copy.Dispose();
            m_grid.Dispose();
            m_service.Dispose();
        }

        private ServiceApp StartCopy()
        {
            ImBridgeSettings settings = new ImBridgeSettings
            {
                Token = "im-bridge-two-copy-test-token-01",
                CoreConnectionString = HalcyonDatabase.CoreConnectionString,
                OfflineSecret = Secret,
                ServiceAvatarId = Guid.NewGuid().ToString(),
                XmppDomain = Domain,
                XmppComponentDomain = Component,
                XmppServerHost = "xmpp.example.test",
                XmppComponentSecret = "component-secret-for-the-tests",
                UserServerUrl = "http://127.0.0.1:1",
                GridServerUrl = "http://127.0.0.1:1",
                ListenAddress = "127.0.0.1",
                Port = 0,
                OfflineUpstream = "service",
                OfflineUpstreamUrl = m_service.Url,
                OfflineUpstreamToken = Token,
            };
            Assert.That(settings.Problems(), Is.Empty);

            ServiceApp app = ServiceProgram.CreateApp(ImBridgeService.CreateDefinition(s =>
            {
                GridClient grid = new GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1));
                OfflineUpstream upstream = new OfflineUpstream(s);
                ImStore store = new ImStore(HalcyonDatabase.CoreConnectionString);
                BridgeMessenger messenger = new BridgeMessenger(s, store, grid, stanza =>
                {
                    lock (m_sent)
                        m_sent.Add(stanza);
                    return Task.FromResult(true);
                }, TimeProvider.System, upstream: upstream);
                return new ImBridgeRuntime(s, store, grid, null, messenger, upstream);
            }), settings);
            app.Start();
            return app;
        }

        private static string BaseUrl(ServiceApp app)
        {
            return app.Addresses.First().Replace("[::]", "127.0.0.1").Replace("0.0.0.0", "127.0.0.1").TrimEnd('/');
        }

        private static async Task<(int Status, byte[] Body)> Post(ServiceApp copy, string route, string body)
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) })
            using (ByteArrayContent content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)))
            {
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/xml");
                using (HttpResponseMessage response = await client.PostAsync(BaseUrl(copy) + ImBridgeSettings.HookPrefix + Secret + route, content))
                    return ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync());
            }
        }

        private static string SaveBody(Guid from, string fromName, string to, string text)
        {
            return "<?xml version=\"1.0\" encoding=\"utf-8\"?><GridInstantMessage xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"><fromAgentID>" + from + "</fromAgentID><fromAgentName>" + fromName
                + "</fromAgentName><toAgentID>" + to + "</toAgentID><dialog>0</dialog><fromGroup>false</fromGroup><message>" + System.Security.SecurityElement.Escape(text) + "</message><imSessionID>"
                + Guid.NewGuid() + "</imSessionID><offline>1</offline><binaryBucket></binaryBucket><ParentEstateID>0</ParentEstateID><RegionID>" + Guid.NewGuid() + "</RegionID><timestamp>1700000000</timestamp>"
                + "<Position><X>1</X><Y>2</Y><Z>3</Z></Position></GridInstantMessage>";
        }

        private static string RetrieveBody(string agent)
        {
            return "<UUID><Guid>" + agent + "</Guid></UUID>";
        }

        private static bool Boolean(byte[] reply)
        {
            using (MemoryStream stream = new MemoryStream(reply))
                return (bool)new XmlSerializer(typeof(bool)).Deserialize(stream);
        }

        private static List<GridInstantMessage> Messages(byte[] reply)
        {
            using (MemoryStream stream = new MemoryStream(reply))
                return (List<GridInstantMessage>)new XmlSerializer(typeof(List<GridInstantMessage>)).Deserialize(stream);
        }

        private static async Task Eventually(Func<bool> done, string what)
        {
            for (int i = 0; i < 100 && !done(); i++)
                await Task.Delay(100);
            Assert.That(done(), Is.True, "Gave up waiting for " + what);
        }

        [Test]
        public async Task ASaveMessageThroughEitherCopyIsARowInTheSharedTableWithTheTextAsSent()
        {
            string agent = CreateAccount();
            Guid[] senders = { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
            string awkward = "Cafe & Co <b>\"hi\"</b> &amp; \U0001F600";

            for (int i = 0; i < 6; i++)
            {
                var reply = await Post(m_copies[i % 2], "/SaveMessage/", SaveBody(senders[i % 3], "Sender " + i, agent, i == 0 ? awkward : "message " + i));
                Assert.That(reply.Status, Is.EqualTo(200));
                Assert.That(Boolean(reply.Body), Is.True, "stored: the service said so");
            }

            Assert.That(Rows(agent), Is.EqualTo(6));
            Assert.That(Text("SELECT offlineMessage FROM offlines WHERE toAgentId = '" + agent + "' ORDER BY id LIMIT 1"), Is.EqualTo(awkward), "the text as sent: the service stores raw text");
        }

        [Test]
        public async Task TwoCopiesRetrievingForOneAgentAtTheSameMomentHandEveryMessageToTheRegionExactlyOnceAndTheRowsAreGoneAfterTheReplies()
        {
            string agent = CreateAccount();
            string[] expected = Enumerable.Range(1, 30).Select(i => "message " + i.ToString("D2")).ToArray();
            Guid[] senders = { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
            for (int i = 0; i < expected.Length; i++)
                Assert.That(Boolean((await Post(m_copies[i % 2], "/SaveMessage/", SaveBody(senders[i % 3], "Sender", agent, expected[i]))).Body), Is.True);
            Assert.That(Rows(agent), Is.EqualTo(30));

            var both = await Task.WhenAll(Post(m_copies[0], "/RetrieveMessages/", RetrieveBody(agent)), Post(m_copies[1], "/RetrieveMessages/", RetrieveBody(agent)));

            Assert.That(both.Select(r => r.Status), Is.All.EqualTo(200));
            string[] first = Messages(both[0].Body).Select(m => m.message).ToArray(), second = Messages(both[1].Body).Select(m => m.message).ToArray();
            Assert.That(first.Concat(second).OrderBy(t => t).ToArray(), Is.EqualTo(expected), "every message, once: the claim is one atomic UPDATE, so one copy got them all and the other got none (or they split them)");
            Assert.That(first.Intersect(second), Is.Empty, "nothing was handed to two regions");

            await Eventually(() => Rows(agent) == 0, "the rows to be deleted by the acknowledgements after the replies were written");
            var third = await Post(m_copies[0], "/RetrieveMessages/", RetrieveBody(agent));
            Assert.That(Messages(third.Body), Is.Empty);
        }

        [Test]
        public async Task ASenderOverTheServicesCapIsToldNotSavedAndAnUnknownRecipientToo()
        {
            string agent = CreateAccount();
            Guid sender = Guid.NewGuid();
            for (int i = 0; i < 20; i++)
                Assert.That(Boolean((await Post(m_copies[0], "/SaveMessage/", SaveBody(sender, "Sender", agent, "m" + i))).Body), Is.True);

            var capped = await Post(m_copies[1], "/SaveMessage/", SaveBody(sender, "Sender", agent, "one too many"));
            var nobody = await Post(m_copies[1], "/SaveMessage/", SaveBody(Guid.NewGuid(), "Sender", Guid.NewGuid().ToString(), "to no one"));

            Assert.That(Boolean(capped.Body), Is.False, "max_per_sender_per_agent: the service refused, and the region tells the sender 'Message not saved'");
            Assert.That(Boolean(nobody.Body), Is.False, "unknown_recipient");
            Assert.That(Rows(agent), Is.EqualTo(20));
        }

        [Test]
        public async Task AMessageFromAPhoneToAnAvatarWhoIsNotOnlineIsARowFromTheLinkedAvatarWithTheSessionBothViewersUse()
        {
            string sender = CreateAccount(), recipient = CreateAccount();
            Guid senderId = Guid.Parse(sender), recipientId = Guid.Parse(recipient);
            string account = "a-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Sql("INSERT INTO im_links (avatarId, account, state, createdAt, activatedAt, inviteExpiresAt) VALUES ('" + sender + "', '" + account + "', 1, UNIX_TIMESTAMP(), UNIX_TIMESTAMP(), UNIX_TIMESTAMP())");
            m_grid.AddRegion(5);
            m_grid.AddUser("Offline", sender.Substring(0, 8), senderId);
            m_grid.AddUser("Offline", recipient.Substring(0, 8), recipientId);
            m_grid.Agents[senderId] = (true, 5);
            m_grid.Agents[recipientId] = (false, 0);

            ImBridgeSettings settings = new ImBridgeSettings
            {
                XmppDomain = Domain, XmppComponentDomain = Component, ServiceAvatarId = Guid.NewGuid().ToString(),
                OfflineUpstream = "service", OfflineUpstreamUrl = m_service.Url, OfflineUpstreamToken = Token,
            };
            using (GridClient grid = new GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1)))
            using (OfflineUpstream upstream = new OfflineUpstream(settings))
            {
                BridgeMessenger messenger = new BridgeMessenger(settings, new ImStore(HalcyonDatabase.CoreConnectionString), grid, stanza =>
                {
                    lock (m_sent)
                        m_sent.Add(stanza);
                    return Task.FromResult(true);
                }, TimeProvider.System, upstream: upstream);

                XNamespace ns = Stanzas.Component;
                await messenger.HandleStanzaAsync(new XElement(ns + "message", new XAttribute("from", account + "@" + Domain + "/phone"),
                    new XAttribute("to", "offline." + recipient.Substring(0, 8) + "@" + Component), new XAttribute("type", "chat"), new XElement(ns + "body", "see you at the party & bring <cake>")));
                await messenger.WhenIdleAsync();
            }

            Assert.That(Rows(recipient), Is.EqualTo(1));
            Assert.That(Text("SELECT fromAgentId FROM offlines WHERE toAgentId = '" + recipient + "'"), Is.EqualTo(sender), "the linked avatar, as the viewer will show it");
            Assert.That(Text("SELECT offlineMessage FROM offlines WHERE toAgentId = '" + recipient + "'"), Is.EqualTo("see you at the party & bring <cake>"));
            Assert.That(Text("SELECT dialogVal FROM offlines WHERE toAgentId = '" + recipient + "'"), Is.EqualTo("0"));
            lock (m_sent)
                Assert.That(m_sent.Last().Element("body")?.Value, Does.StartWith("Stored for "));

            // And the avatar's region claims it through the bridge at the next login, as an IM from the linked avatar.
            var retrieved = await Post(m_copies[1], "/RetrieveMessages/", RetrieveBody(recipient));
            GridInstantMessage im = Messages(retrieved.Body).Single();
            Assert.That(im.fromAgentID, Is.EqualTo(senderId));
            Assert.That(im.toAgentID, Is.EqualTo(recipientId));
            Assert.That(im.message, Is.EqualTo("see you at the party & bring <cake>"));
            Assert.That(im.offline, Is.EqualTo((byte)1));
            await Eventually(() => Rows(recipient) == 0, "the row to be acknowledged away");
        }
    }
}

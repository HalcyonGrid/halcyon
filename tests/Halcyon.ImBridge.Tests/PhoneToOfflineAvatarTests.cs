using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Messaging;
using Halcyon.ImBridge.Offline;
using Halcyon.ImBridge.Xmpp;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// A phone's message to an avatar who is not online (brief 41 stage 2 item 1, docs/in-world-messaging.md section 6): it is stored through the same upstream the regions' offline
    /// messages go to (<c>store</c> on the offline message service, <c>SaveMessage</c> to the toolkit's page), with the linked avatar's own id and name as the sender, so the avatar
    /// has it at the next login; the phone is told "stored" or "not delivered". With no upstream the phone is told the avatar is not online, as in stage 1. There is no second store in the bridge.
    /// </summary>
    [TestFixture]
    public class PhoneToOfflineAvatarTests
    {
        private const string PhoneAccount = "a-abc12345";
        private const string PhoneAddress = "a-abc12345@example.test";
        private const string Component = "avatars.example.test";

        private FakeGrid m_grid;
        private FakeImStore m_store;
        private Halcyon.ImBridge.Grid.GridClient m_client;
        private FakeOfflineService m_service;
        private OfflineUpstreamTests.Page m_page;
        private FakeRegion m_region;
        private ConcurrentQueue<XElement> m_sent;
        private FakeGrid.FakeUser m_alice, m_carol, m_dave;

        [SetUp]
        public void SetUp()
        {
            m_grid = new FakeGrid();
            m_store = new FakeImStore();
            m_sent = new ConcurrentQueue<XElement>();
            m_client = new Halcyon.ImBridge.Grid.GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(500));
            m_region = m_grid.AddRegion(5);
            m_alice = m_grid.AddUser("Alice", "Liddell");
            m_carol = m_grid.AddUser("Carol", "Offline");
            m_dave = m_grid.AddUser("Dave", "Muter");
            m_grid.Agents[m_alice.Id] = (true, 5);
            m_grid.Agents[m_carol.Id] = (false, 0);
            m_grid.Agents[m_dave.Id] = (false, 0);
            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", false);
            m_store.AddActiveLink(m_alice.Id, PhoneAccount);
            m_store.Mutes.Add((m_dave.Id, m_alice.Id));
            m_service = new FakeOfflineService();
            m_page = new OfflineUpstreamTests.Page();
        }

        [TearDown]
        public void TearDown()
        {
            m_client.Dispose();
            m_grid.Dispose();
            m_service.Dispose();
            m_page.Dispose();
        }

        private BridgeMessenger Messenger(string mode)
        {
            ImBridgeSettings settings = new ImBridgeSettings { XmppDomain = "example.test", XmppComponentDomain = Component, ServiceAvatarId = Guid.NewGuid().ToString(), OfflineUpstream = mode };
            if (mode == "service")
            {
                settings.OfflineUpstreamUrl = m_service.Url;
                settings.OfflineUpstreamToken = FakeOfflineService.Token;
            }
            else if (mode == "legacy")
            {
                settings.OfflineUpstreamUrl = "http://127.0.0.1:" + m_page.Port + "/toolkit";
            }

            return new BridgeMessenger(settings, m_store, m_client, stanza =>
            {
                m_sent.Enqueue(stanza);
                return Task.FromResult(true);
            }, TimeProvider.System, upstream: new OfflineUpstream(settings));
        }

        private static XElement Phone(string to, string body)
        {
            XNamespace ns = Stanzas.Component;
            return new XElement(ns + "message", new XAttribute("from", PhoneAddress + "/phone"), new XAttribute("to", to), new XAttribute("type", "chat"), new XElement(ns + "body", body));
        }

        private async Task<string[]> Say(BridgeMessenger messenger, string to, string text)
        {
            while (m_sent.TryDequeue(out _)) { }
            await messenger.HandleStanzaAsync(Phone(to, text));
            await messenger.WhenIdleAsync();
            return m_sent.Select(s => s.Element("body")?.Value).Where(b => b != null).ToArray();
        }

        [Test]
        public async Task AMessageToAnOfflineAvatarIsStoredOnTheServiceWithTheLinkedAvatarsIdAndNameAndThePhoneIsTold()
        {
            string[] told = await Say(Messenger("service"), "carol.offline@" + Component, "see you tomorrow & bring <cake>");

            FakeOfflineService.Seen store = m_service.Calls("/offline/v1/store").Single();
            Assert.That((string)store.Body["fromAgentId"], Is.EqualTo(m_alice.Id.ToString()), "the linked avatar, not anything the phone said");
            Assert.That((string)store.Body["fromAgentName"], Is.EqualTo("Alice Liddell"));
            Assert.That((string)store.Body["toAgentId"], Is.EqualTo(m_carol.Id.ToString()));
            Assert.That((int)store.Body["dialog"], Is.EqualTo(0));
            Assert.That((bool)store.Body["fromGroup"], Is.False);
            Assert.That((string)store.Body["message"], Is.EqualTo("see you tomorrow & bring <cake>"));
            Assert.That((int)store.Body["offline"], Is.EqualTo(1), "stored, as the region marks an IM it could not deliver");
            Assert.That(Guid.Parse((string)store.Body["imSessionId"]), Is.EqualTo(Xor(m_alice.Id, m_carol.Id)), "the one-to-one session id both viewers use");
            Assert.That(told, Has.Length.EqualTo(1));
            Assert.That(told[0], Does.StartWith("Stored for Carol Offline"));
            Assert.That(told[0], Does.Not.Contain("not online"));
            Assert.That(m_service.Rows(m_carol.Id), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task AMessageToAnOfflineAvatarIsPostedToTheToolkitsPageAsAnInstantMessageWithAmpersandsAsEntitiesLikeTheRegionsOwnCompatMode()
        {
            m_page.SaveReply = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><boolean>true</boolean>");

            string[] told = await Say(Messenger("legacy"), "carol.offline@" + Component, "Tom & Jerry <3");

            var posted = m_page.Requests.Single();
            Assert.That(posted.Path, Is.EqualTo("/toolkit/SaveMessage/"));
            Assert.That(posted.ContentType, Does.StartWith("text/xml"));
            Assert.That(GridImXml.TryParseFull(posted.Body, out OfflineIm im), Is.True);
            Assert.That(im.FromAgentId, Is.EqualTo(m_alice.Id));
            Assert.That(im.FromAgentName, Is.EqualTo("Alice Liddell"));
            Assert.That(im.ToAgentId, Is.EqualTo(m_carol.Id));
            Assert.That(im.Message, Is.EqualTo("Tom &amp; Jerry <3"), "the page stores the text as it is and joins it into its reply unescaped: a bare & would make the reply unreadable and the page would delete the agent's whole queue");
            Assert.That(told[0], Does.StartWith("Stored for Carol Offline"));
        }

        [Test]
        public async Task APageThatSaysNoOrDoesNotAnswerMeansNotDelivered()
        {
            m_page.SaveReply = Encoding.UTF8.GetBytes("<boolean>false</boolean>");
            Assert.That(await Say(Messenger("legacy"), "carol.offline@" + Component, "x"), Is.EqualTo(new[] { "Not delivered." }));

            m_page.Dispose();
            Assert.That(await Say(Messenger("legacy"), "carol.offline@" + Component, "y"), Is.EqualTo(new[] { "Not delivered." }));
        }

        [TestCase("mailbox_full")]
        [TestCase("rate_limited")]
        [TestCase("not_allowed")]
        [TestCase("unknown_recipient")]
        public async Task ARefusalOrAnErrorFromTheServiceIsNotDeliveredAndNothingMoreIsSaid(string reason)
        {
            m_service.RefuseStoreWith = _ => reason;
            string[] refused = await Say(Messenger("service"), "carol.offline@" + Component, "x");
            m_service.RefuseStoreWith = null;
            m_service.StoreStatus = 503;
            string[] down = await Say(Messenger("service"), "carol.offline@" + Component, "y");

            Assert.That(refused, Is.EqualTo(new[] { "Not delivered." }), "no reason is given: a mailbox that is full would be told to a stranger");
            Assert.That(down, Is.EqualTo(new[] { "Not delivered." }));
        }

        [Test]
        public async Task WithNoUpstreamThePhoneIsToldTheAvatarIsNotOnlineAsInStageOneAndNothingIsStored()
        {
            string[] told = await Say(Messenger("none"), "carol.offline@" + Component, "x");

            Assert.That(told, Is.EqualTo(new[] { "Carol Offline is not online." }));
            Assert.That(m_service.Requests, Is.Empty);
            Assert.That(m_page.Requests, Is.Empty);
        }

        [Test]
        public async Task ALongMessageIsStoredAsOneMessageForEachPartInOrderAndTheFirstRefusalStopsTheRest()
        {
            string text = string.Join(" ", Enumerable.Range(1, 400).Select(i => "word" + i.ToString("D3")));
            string[] told = await Say(Messenger("service"), "carol.offline@" + Component, text);

            FakeOfflineService.Seen[] stores = m_service.Calls("/offline/v1/store");
            Assert.That(stores.Length, Is.GreaterThan(1));
            Assert.That(string.Join(" ", stores.Select(s => (string)s.Body["message"])), Is.EqualTo(text.Substring(0, string.Join(" ", stores.Select(s => (string)s.Body["message"])).Length)));
            Assert.That(stores.Select(s => Encoding.UTF8.GetByteCount((string)s.Body["message"])), Is.All.LessThanOrEqualTo(BridgeMessenger.MaxPartBytes));
            Assert.That(told.Last(), Does.StartWith("Stored for Carol Offline").Or.Contain("too long"));

            int calls = m_service.Calls("/offline/v1/store").Length;
            m_service.RefuseStoreWith = _ => "mailbox_full";
            string[] refused = await Say(Messenger("service"), "carol.offline@" + Component, text);
            Assert.That(m_service.Calls("/offline/v1/store").Length, Is.EqualTo(calls + 1), "the first refusal ends it: no part after it is stored");
            Assert.That(refused, Is.EqualTo(new[] { "Not delivered." }));
        }

        [Test]
        public async Task AMessageToAnOfflineAvatarWhoHasAPhoneOfTheirOwnIsStoredForLoginAndAlsoCopiedToThatPhoneAsAnAvatarToAvatarImIs()
        {
            m_store.AddActiveLink(m_carol.Id, "a-carol0001");
            m_store.Accounts[m_carol.Id] = new AccountInfo(m_carol.Id, "Carol", "Offline", false);

            string[] told = await Say(Messenger("service"), "carol.offline@" + Component, "for you and your phone");

            Assert.That(m_service.Rows(m_carol.Id), Has.Length.EqualTo(1), "stored for login");
            XElement copy = m_sent.Single(s => (string)s.Attribute("to") == "a-carol0001@example.test" && s.Element("body") != null);
            Assert.That(copy.Element("body").Value, Is.EqualTo("for you and your phone"));
            Assert.That((string)copy.Attribute("from"), Is.EqualTo("alice.liddell@" + Component), "from the sender's contact, as any IM to that phone");
            Assert.That(told.Last(), Does.StartWith("Stored for Carol Offline"));
        }

        [Test]
        public async Task AMessageThatIsOnlyPartlyStoredTellsThePhoneHowMuchWentAndLeavesThatPartStored()
        {
            string text = string.Join(" ", Enumerable.Range(1, 400).Select(i => "word" + i.ToString("D3")));
            int calls = 0;
            m_service.RefuseStoreWith = _ => Interlocked.Increment(ref calls) >= 2 ? "mailbox_full" : null;

            string[] told = await Say(Messenger("service"), "carol.offline@" + Component, text);

            Assert.That(m_service.Rows(m_carol.Id), Has.Length.EqualTo(1), "part one stays stored");
            Assert.That(told, Is.EqualTo(new[] { "Only the first part of your message was stored; the rest was not delivered." }));
        }

        [Test]
        public async Task AnAvatarWhoMutedThePhonesAvatarGetsNothingStoredAndThePhoneIsToldNothing()
        {
            string[] told = await Say(Messenger("service"), "dave.muter@" + Component, "let me in");

            Assert.That(told, Is.Empty);
            Assert.That(m_service.Requests, Is.Empty);
        }

        [Test]
        public async Task AnAvatarWhoIsOnlineIsStillDeliveredToAndNothingIsStored()
        {
            m_grid.Agents[m_carol.Id] = (true, 5);

            string[] told = await Say(Messenger("service"), "carol.offline@" + Component, "hello now");

            Assert.That(told, Is.Empty);
            Assert.That(m_service.Requests, Is.Empty, "the viewer wins: it is delivered, not stored");
            Assert.That(m_region.Messages.Single()["message"], Is.EqualTo("hello now"));
        }

        [Test]
        public async Task TheLogHoldsNeitherTheTextNorTheNamesNorTheServiceToken()
        {
            using (Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture())
            {
                await Say(Messenger("service"), "carol.offline@" + Component, "a-body-for-the-log-xyz");
                m_service.StoreStatus = 500;
                await Say(Messenger("service"), "carol.offline@" + Component, "another-body-for-the-log-xyz");

                string everything = log.Text();
                Assert.That(everything, Does.Not.Contain("body-for-the-log-xyz"));
                Assert.That(everything, Does.Not.Contain("Carol"));
                Assert.That(everything, Does.Not.Contain("Alice"));
                Assert.That(everything, Does.Not.Contain(FakeOfflineService.Token));
            }
        }

        private static Guid Xor(Guid a, Guid b)
        {
            byte[] left = a.ToByteArray(), right = b.ToByteArray();
            for (int i = 0; i < left.Length; i++)
                left[i] ^= right[i];
            return new Guid(left);
        }
    }
}

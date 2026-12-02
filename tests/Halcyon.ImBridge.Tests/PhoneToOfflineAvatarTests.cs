using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
    /// messages go to (<c>SaveMessage</c> to the <c>legacy</c> upstream: the toolkit's page or an operator's own store), with the linked avatar's own id and name as the sender, so the avatar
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
            m_page = new OfflineUpstreamTests.Page();
        }

        [TearDown]
        public void TearDown()
        {
            m_client.Dispose();
            m_grid.Dispose();
            m_page.Dispose();
        }

        private BridgeMessenger Messenger(string mode)
        {
            ImBridgeSettings settings = new ImBridgeSettings { XmppDomain = "example.test", XmppComponentDomain = Component, ServiceAvatarId = Guid.NewGuid().ToString(), OfflineUpstream = mode };
            if (mode == "legacy")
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
        public async Task AMessageToAnOfflineAvatarIsPostedToTheUpstreamAsAnInstantMessageFromTheLinkedAvatarWithAmpersandsAsEntitiesLikeTheRegionsOwnCompatMode()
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
            Assert.That(im.Dialog, Is.EqualTo(0));
            Assert.That(im.FromGroup, Is.False);
            Assert.That(im.Offline, Is.EqualTo(1), "stored, as the region marks an IM it could not deliver");
            Assert.That(im.ImSessionId, Is.EqualTo(Xor(m_alice.Id, m_carol.Id)), "the one-to-one session id both viewers use");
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

        [Test]
        public async Task WithNoUpstreamThePhoneIsToldTheAvatarIsNotOnlineAsInStageOneAndNothingIsStored()
        {
            string[] told = await Say(Messenger("none"), "carol.offline@" + Component, "x");

            Assert.That(told, Is.EqualTo(new[] { "Carol Offline is not online." }));
            Assert.That(m_page.Requests, Is.Empty);
        }

        [Test]
        public async Task ALongMessageIsStoredAsOneMessageForEachPartInOrderAndTheFirstRefusalStopsTheRest()
        {
            string text = string.Join(" ", Enumerable.Range(1, 400).Select(i => "word" + i.ToString("D3")));
            string[] told = await Say(Messenger("legacy"), "carol.offline@" + Component, text);

            string[] parts = Stored();
            Assert.That(parts.Length, Is.GreaterThan(1));
            Assert.That(string.Join(" ", parts), Is.EqualTo(text.Substring(0, string.Join(" ", parts).Length)));
            Assert.That(parts.Select(p => Encoding.UTF8.GetByteCount(p)), Is.All.LessThanOrEqualTo(BridgeMessenger.MaxPartBytes));
            Assert.That(told.Last(), Does.StartWith("Stored for Carol Offline").Or.Contain("too long"));

            int calls = m_page.Requests.Count;
            m_page.SaveReplyForCall = _ => Encoding.UTF8.GetBytes("<boolean>false</boolean>");
            string[] refused = await Say(Messenger("legacy"), "carol.offline@" + Component, text);
            Assert.That(m_page.Requests.Count, Is.EqualTo(calls + 1), "the first refusal ends it: no part after it is stored");
            Assert.That(refused, Is.EqualTo(new[] { "Not delivered." }));
        }

        /// <summary>The text of each message the upstream was asked to save, in order.</summary>
        private string[] Stored()
        {
            return m_page.Requests.Where(r => r.Path.EndsWith("/SaveMessage/")).Select(r =>
            {
                Assert.That(GridImXml.TryParseFull(r.Body, out OfflineIm im), Is.True);
                return im.Message;
            }).ToArray();
        }

        [Test]
        public async Task AMessageToAnOfflineAvatarWhoHasAPhoneOfTheirOwnIsStoredForLoginAndAlsoCopiedToThatPhoneAsAnAvatarToAvatarImIs()
        {
            m_store.AddActiveLink(m_carol.Id, "a-carol0001");
            m_store.Accounts[m_carol.Id] = new AccountInfo(m_carol.Id, "Carol", "Offline", false);

            string[] told = await Say(Messenger("legacy"), "carol.offline@" + Component, "for you and your phone");

            Assert.That(Stored(), Has.Length.EqualTo(1), "stored for login");
            XElement copy = m_sent.Single(s => (string)s.Attribute("to") == "a-carol0001@example.test" && s.Element("body") != null);
            Assert.That(copy.Element("body").Value, Is.EqualTo("for you and your phone"));
            Assert.That((string)copy.Attribute("from"), Is.EqualTo("alice.liddell@" + Component), "from the sender's contact, as any IM to that phone");
            Assert.That(told.Last(), Does.StartWith("Stored for Carol Offline"));
        }

        [Test]
        public async Task AMessageThatIsOnlyPartlyStoredTellsThePhoneHowMuchWentAndLeavesThatPartStored()
        {
            string text = string.Join(" ", Enumerable.Range(1, 400).Select(i => "word" + i.ToString("D3")));
            m_page.SaveReplyForCall = call => Encoding.UTF8.GetBytes(call >= 2 ? "<boolean>false</boolean>" : "<boolean>true</boolean>");

            string[] told = await Say(Messenger("legacy"), "carol.offline@" + Component, text);

            Assert.That(Stored(), Has.Length.EqualTo(2), "part one was stored and part two was refused");
            Assert.That(told, Is.EqualTo(new[] { "Only the first part of your message was stored; the rest was not delivered." }));
        }

        [Test]
        public async Task AnAvatarWhoMutedThePhonesAvatarGetsNothingStoredAndThePhoneIsToldNothing()
        {
            string[] told = await Say(Messenger("legacy"), "dave.muter@" + Component, "let me in");

            Assert.That(told, Is.Empty);
            Assert.That(m_page.Requests, Is.Empty);
        }

        [Test]
        public async Task AnAvatarWhoIsOnlineIsStillDeliveredToAndNothingIsStored()
        {
            m_grid.Agents[m_carol.Id] = (true, 5);

            string[] told = await Say(Messenger("legacy"), "carol.offline@" + Component, "hello now");

            Assert.That(told, Is.Empty);
            Assert.That(m_page.Requests, Is.Empty, "the viewer wins: it is delivered, not stored");
            Assert.That(m_region.Messages.Single()["message"], Is.EqualTo("hello now"));
        }

        [Test]
        public async Task TheLogHoldsNeitherTheTextNorTheNames()
        {
            using (Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture())
            {
                await Say(Messenger("legacy"), "carol.offline@" + Component, "a-body-for-the-log-xyz");
                m_page.Dispose();
                await Say(Messenger("legacy"), "carol.offline@" + Component, "another-body-for-the-log-xyz");

                string everything = log.Text();
                Assert.That(everything, Does.Not.Contain("body-for-the-log-xyz"));
                Assert.That(everything, Does.Not.Contain("Carol"));
                Assert.That(everything, Does.Not.Contain("Alice"));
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

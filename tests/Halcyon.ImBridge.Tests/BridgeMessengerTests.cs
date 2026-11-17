using System;
using System.Collections;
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
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// Text IMs in both directions (brief 41 stage 1 item 4, decisions 9 to 12), over a fake database, a fake grid (user server, grid server, regions) and a recording
    /// stand-in for the XMPP stream: an IM for a linked, offline avatar becomes a chat message to the phone from the lowercase contact address; a phone's message becomes
    /// a <c>grid_instant_message</c> from the linked avatar after the link, the account state, the rate, the recipient's mute list and the name lookup. A bounced stanza is
    /// never answered, every <c>iq get</c> is. The links are inserted by hand: pairing is session B.
    /// </summary>
    [TestFixture]
    public class BridgeMessengerTests
    {
        private const string PhoneAccount = "a-abc12345";
        private const string PhoneAddress = "a-abc12345@example.test";
        private const string Component = "avatars.example.test";

        private FakeGrid m_grid;
        private FakeImStore m_store;
        private GridClient m_client;
        private ManualTimeProvider m_clock;
        private ConcurrentQueue<XElement> m_sent;
        private bool m_streamUp;
        private BridgeMessenger m_messenger;
        private FakeRegion m_region;
        private FakeGrid.FakeUser m_alice, m_bob, m_carol, m_dave;

        [SetUp]
        public void SetUp()
        {
            m_grid = new FakeGrid();
            m_store = new FakeImStore();
            m_clock = new ManualTimeProvider();
            m_sent = new ConcurrentQueue<XElement>();
            m_streamUp = true;
            m_client = new GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(500));
            m_region = m_grid.AddRegion(5);

            m_alice = m_grid.AddUser("Alice", "Liddell");
            m_bob = m_grid.AddUser("Bob", "Builder");
            m_carol = m_grid.AddUser("Carol", "Offline");
            m_dave = m_grid.AddUser("Dave", "Muter");
            m_grid.Agents[m_alice.Id] = (true, 5);
            m_grid.Agents[m_bob.Id] = (true, 5);
            m_grid.Agents[m_carol.Id] = (false, 0);
            m_grid.Agents[m_dave.Id] = (true, 5);

            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", false);
            m_store.AddActiveLink(m_alice.Id, PhoneAccount);
            m_store.Mutes.Add((m_dave.Id, m_alice.Id));

            m_messenger = new BridgeMessenger(Settings(), m_store, m_client, stanza =>
            {
                if (!m_streamUp)
                    return Task.FromResult(false);
                m_sent.Enqueue(stanza);
                return Task.FromResult(true);
            }, m_clock);
        }

        [TearDown]
        public void TearDown()
        {
            m_client.Dispose();
            m_grid.Dispose();
        }

        private static ImBridgeSettings Settings()
        {
            return new ImBridgeSettings { XmppDomain = "example.test", XmppComponentDomain = Component, ServiceAvatarId = Guid.NewGuid().ToString() };
        }

        private static XElement Phone(string to, string body, string from = PhoneAddress + "/phone", string type = "chat", params object[] extra)
        {
            XNamespace ns = Stanzas.Component;
            XElement message = new XElement(ns + "message", new XAttribute("from", from), new XAttribute("to", to));
            if (type != null)
                message.SetAttributeValue("type", type);
            if (body != null)
                message.Add(new XElement(ns + "body", body));
            foreach (object e in extra)
                message.Add(e);
            return message;
        }

        private static SavedIm Saved(Guid from, string fromName, Guid to, string text, byte dialog = 0)
        {
            return new SavedIm(from, fromName, to, dialog, false, text, Guid.NewGuid());
        }

        private XElement[] Sent { get { return m_sent.ToArray(); } }

        private async Task FromPhone(XElement stanza)
        {
            await m_messenger.HandleStanzaAsync(stanza);
            await m_messenger.WhenIdleAsync();
        }

        private static string Text(XElement message)
        {
            return message.Element("body")?.Value;
        }

        // ---- an avatar's IM to a phone ----------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task AnImForALinkedOfflineAvatarIsAChatMessageToThePhoneFromTheSendersLowercaseContactAndTheFirstOneIntroducesTheContactWithPresence()
        {
            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob Builder", m_alice.Id, "are you there?"), CancellationToken.None), Is.True);
            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob Builder", m_alice.Id, "hello?"), CancellationToken.None), Is.True);

            XElement[] sent = Sent;
            Assert.That(sent.Select(s => s.Name.LocalName), Is.EqualTo(new[] { "presence", "message", "message" }), "presence once, so the phone shows the contact; then the messages");
            Assert.That((string)sent[0].Attribute("from"), Is.EqualTo("bob.builder@" + Component));
            Assert.That((string)sent[0].Attribute("to"), Is.EqualTo(PhoneAddress));
            Assert.That((string)sent[0].Attribute("type"), Is.Null, "available");
            Assert.That((string)sent[1].Attribute("from"), Is.EqualTo("bob.builder@" + Component));
            Assert.That((string)sent[1].Attribute("to"), Is.EqualTo(PhoneAddress));
            Assert.That((string)sent[1].Attribute("type"), Is.EqualTo("chat"));
            Assert.That(Text(sent[1]), Is.EqualTo("are you there?"));
            Assert.That(Text(sent[2]), Is.EqualTo("hello?"));
            Assert.That(m_store.Touched, Is.Not.Empty, "the link records that an IM crossed it");
        }

        [Test]
        public async Task ASecondContactGetsItsOwnPresence()
        {
            await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob Builder", m_alice.Id, "one"), CancellationToken.None);
            await m_messenger.AvatarToPhoneAsync(Saved(m_carol.Id, "Carol Offline", m_alice.Id, "two"), CancellationToken.None);

            Assert.That(Sent.Select(s => s.Name.LocalName + ":" + (string)s.Attribute("from")), Is.EqualTo(new[]
            {
                "presence:bob.builder@" + Component, "message:bob.builder@" + Component, "presence:carol.offline@" + Component, "message:carol.offline@" + Component,
            }));
        }

        [Test]
        public async Task AnImForAnAvatarWithNoLinkOrAPendingOrARevokedOneIsNotTakenAndNothingIsSent()
        {
            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_alice.Id, "Alice Liddell", m_bob.Id, "x"), CancellationToken.None), Is.False, "no link");

            m_store.AddActiveLink(m_bob.Id, "a-pending01", LinkState.Pending);
            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_alice.Id, "Alice Liddell", m_bob.Id, "x"), CancellationToken.None), Is.False, "pending");

            m_store.AddActiveLink(m_carol.Id, "a-revoked01", LinkState.Revoked);
            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_alice.Id, "Alice Liddell", m_carol.Id, "x"), CancellationToken.None), Is.False, "revoked");
            Assert.That(Sent, Is.Empty);
        }

        [TestCase(1, "a message box")]
        [TestCase(3, "a group invitation")]
        [TestCase(4, "an inventory offer")]
        [TestCase(19, "a message from an object")]
        [TestCase(22, "a teleport request")]
        [TestCase(32, "a group notice")]
        [TestCase(38, "a friendship offer")]
        [TestCase(41, "start typing")]
        [TestCase(42, "stop typing")]
        public async Task OnlyAPlainTextImIsRelayedToThePhoneEveryOtherDialogIsLeftForTheUpstream(byte dialog, string what)
        {
            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob Builder", m_alice.Id, "x", dialog), CancellationToken.None), Is.False, what);
            Assert.That(Sent, Is.Empty, what);
        }

        [Test]
        public async Task ABlockedAccountGetsNothingOnItsPhone()
        {
            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", true);

            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob Builder", m_alice.Id, "x"), CancellationToken.None), Is.False);
            Assert.That(Sent, Is.Empty);
        }

        [Test]
        public async Task WhenTheStreamIsDownTheImIsNotTakenSoTheRegionsOwnOfflineBehaviourApplies()
        {
            m_streamUp = false;

            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob Builder", m_alice.Id, "x"), CancellationToken.None), Is.False);
        }

        [Test]
        public async Task WhenTheDatabaseIsDownTheImIsNotTakenAndNothingThrows()
        {
            m_store.Down = true;

            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob Builder", m_alice.Id, "x"), CancellationToken.None), Is.False);
        }

        [Test]
        public async Task TheSendersNameBecomesALowercaseAddressWithNothingThatIsNotAllowedInALocalPart()
        {
            await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob \"B/u<i>l&d'er", m_alice.Id, "x"), CancellationToken.None);

            string local = Stanzas.LocalOf((string)Sent.First().Attribute("from"));
            Assert.That(local, Does.Match("^[a-z0-9._-]+$"));
            Assert.That(local, Is.Not.Empty);
        }

        // ---- a phone's message to an avatar ----------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task APhonesMessageToAnOnlineAvatarIsAnImFromTheLinkedAvatarWithItsNameAndTheViewerGetsOnlyTheBody()
        {
            await FromPhone(Phone("bob.builder@" + Component, "hello Bob"));

            Hashtable sent = m_region.Messages.Single();
            Assert.That(sent["from_agent_id"], Is.EqualTo(m_alice.Id.ToString()));
            Assert.That(sent["from_agent_name"], Is.EqualTo("Alice Liddell"));
            Assert.That(sent["to_agent_id"], Is.EqualTo(m_bob.Id.ToString()));
            Assert.That(sent["message"], Is.EqualTo("hello Bob"));
            Assert.That(sent["dialog"], Is.EqualTo("AA=="));
            Assert.That(Sent, Is.Empty, "a delivered message is not answered");
            Assert.That(m_store.Touched, Is.Not.Empty);
        }

        [Test]
        public async Task TheSenderIsTheLinkNotTheFromAttributesCaseOrResourceAndUpperCaseAddressesStillMatch()
        {
            await FromPhone(Phone("Bob.Builder@AVATARS.example.test", "hi", from: "A-ABC12345@Example.Test/Some Phone"));

            Assert.That(m_region.Messages.Single()["from_agent_id"], Is.EqualTo(m_alice.Id.ToString()));
        }

        [Test]
        public async Task AMessageFromAnAddressOnAnotherDomainOrNoLinkOrAPendingOrARevokedLinkIsIgnoredAndNeverAnswered()
        {
            await FromPhone(Phone("bob.builder@" + Component, "x", from: "a-abc12345@other.test/p"));
            await FromPhone(Phone("bob.builder@" + Component, "x", from: "a-nolink00@example.test/p"));
            m_store.AddActiveLink(m_bob.Id, "a-pending01", LinkState.Pending);
            await FromPhone(Phone("carol.offline@" + Component, "x", from: "a-pending01@example.test/p"));
            m_store.AddActiveLink(m_carol.Id, "a-revoked01", LinkState.Revoked);
            await FromPhone(Phone("bob.builder@" + Component, "x", from: "a-revoked01@example.test/p"));

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Sent, Is.Empty);
        }

        [Test]
        public async Task AMessageNotAddressedToTheComponentDomainIsIgnored()
        {
            await FromPhone(Phone("bob.builder@example.test", "x"));
            await FromPhone(Phone("bob.builder@elsewhere.test", "x"));

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Sent, Is.Empty);
        }

        [Test]
        public async Task ABouncedStanzaIsNeverAnsweredNoMatterWhatItNamesOrCarries()
        {
            await FromPhone(Phone("nobody.here@" + Component, "Messages from strangers are rejected", type: "error"));
            await FromPhone(Phone("bob.builder@" + Component, "Messages from strangers are rejected", type: "error"));

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Sent, Is.Empty, "two error stanzas would otherwise loop");
        }

        [Test]
        public async Task AChatStateOrReceiptWithNoBodyIsIgnoredButAFileLinkGetsOneLineNotice()
        {
            XNamespace chatStates = "http://jabber.org/protocol/chatstates";
            await FromPhone(Phone("bob.builder@" + Component, null, extra: new XElement(chatStates + "composing")));
            Assert.That(Sent, Is.Empty);
            Assert.That(m_region.Messages, Is.Empty);

            XNamespace oob = "jabber:x:oob";
            await FromPhone(Phone("bob.builder@" + Component, "https://files.example/x.png", extra: new XElement(oob + "x", new XElement(oob + "url", "https://files.example/x.png"))));
            Assert.That(m_region.Messages, Is.Empty, "a file is not text");
            XElement notice = Sent.Single();
            Assert.That(Text(notice), Does.Contain("text").IgnoreCase);
            Assert.That((string)notice.Attribute("from"), Is.EqualTo("bob.builder@" + Component), "the notice appears in the conversation it is about");
            Assert.That((string)notice.Attribute("to"), Is.EqualTo(PhoneAddress));
        }

        [Test]
        public async Task AnAvatarWhoIsNotOnlineIsToldToThePhoneByName()
        {
            await FromPhone(Phone("carol.offline@" + Component, "are you there"));

            Assert.That(m_region.Messages, Is.Empty);
            XElement notice = Sent.Single();
            Assert.That((string)notice.Attribute("from"), Is.EqualTo("carol.offline@" + Component));
            Assert.That(Text(notice), Is.EqualTo("Carol Offline is not online."));
        }

        [Test]
        public async Task AnUnknownNameAndAnAmbiguousOneEachGetOneNotice()
        {
            await FromPhone(Phone("no.body@" + Component, "x"));
            Assert.That(Text(Sent.Single()), Is.EqualTo("There is no avatar with that name."));

            // H9: a first name that holds a dot makes "mary.ann.smith" two names; when both exist the bridge refuses instead of guessing.
            FakeGrid.FakeUser one = m_grid.AddUser("Mary", "Ann.Smith");
            FakeGrid.FakeUser two = m_grid.AddUser("Mary.Ann", "Smith");
            m_grid.Agents[one.Id] = (true, 5);
            m_grid.Agents[two.Id] = (true, 5);
            while (m_sent.TryDequeue(out XElement _))
            {
            }

            await FromPhone(Phone("mary.ann.smith@" + Component, "x"));
            Assert.That(Text(Sent.Single()), Is.EqualTo("That name matches more than one avatar, so nothing was sent."));
            Assert.That(m_region.Messages, Is.Empty);
        }

        [Test]
        public async Task ANameWithADotInItIsFoundByTryingEachSplitWhenOnlyOneMatches()
        {
            FakeGrid.FakeUser target = m_grid.AddUser("Mary.Ann", "Smith");
            m_grid.Agents[target.Id] = (true, 5);

            await FromPhone(Phone("mary.ann.smith@" + Component, "hello Mary"));

            Assert.That(m_region.Messages.Single()["to_agent_id"], Is.EqualTo(target.Id.ToString()));
        }

        [Test]
        public async Task AnAddressThatIsAnAvatarIdResolvesByIdSoAContactWithNoUsableNameStillAnswers()
        {
            await FromPhone(Phone(m_bob.Id.ToString("D") + "@" + Component, "by id"));

            Assert.That(m_region.Messages.Single()["to_agent_id"], Is.EqualTo(m_bob.Id.ToString()));
        }

        [Test]
        public async Task ARecipientWhoMutedTheSenderGetsNothingAndThePhoneIsToldNothingAtAllAsTheRegionDoes()
        {
            await FromPhone(Phone("dave.muter@" + Component, "please?"));

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Sent, Is.Empty, "a muted sender is dropped silently: no reply that says it was a mute, and none that says it was not");
        }

        [Test]
        public async Task ABlockedAccountsPhoneIsRefusedAndTheAvatarGetsNothing()
        {
            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", true);

            await FromPhone(Phone("bob.builder@" + Component, "hi"));

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Text(Sent.Single()), Is.EqualTo("This account cannot send messages."));
        }

        [Test]
        public async Task TheAccountStateIsReadOnceAMinuteNotOnEveryMessageAndABlockIsSeenWithinTheBound()
        {
            await FromPhone(Phone("bob.builder@" + Component, "one"));
            await FromPhone(Phone("bob.builder@" + Component, "two"));
            Assert.That(m_store.AccountReads, Is.EqualTo(1), "cached");

            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", true);
            m_clock.Advance(TimeSpan.FromSeconds(30));
            await FromPhone(Phone("bob.builder@" + Component, "three"));
            Assert.That(m_region.Messages.Count, Is.EqualTo(3), "inside the 60-second bound the old answer stands");

            m_clock.Advance(TimeSpan.FromSeconds(31));
            await FromPhone(Phone("bob.builder@" + Component, "four"));
            Assert.That(m_region.Messages.Count, Is.EqualTo(3), "past it the block is seen and nothing more is delivered");
        }

        [Test]
        public async Task ALinkedAvatarCannotMessageItself()
        {
            await FromPhone(Phone("alice.liddell@" + Component, "me"));

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Text(Sent.Single()), Is.EqualTo("You cannot send a message to yourself."));
        }

        [Test]
        public async Task TheRatePerMinuteIsAnAccountsAndTheTwentyFirstMessageInAMinuteIsRefusedWithOneNotice()
        {
            for (int i = 0; i < 20; i++)
                await FromPhone(Phone("bob.builder@" + Component, "m" + i));
            Assert.That(m_region.Messages.Count, Is.EqualTo(20));

            await FromPhone(Phone("bob.builder@" + Component, "m21"));
            Assert.That(m_region.Messages.Count, Is.EqualTo(20));
            Assert.That(Text(Sent.Single()), Is.EqualTo("You are sending too many messages. Try again in a minute."));

            m_clock.Advance(TimeSpan.FromSeconds(61));
            await FromPhone(Phone("bob.builder@" + Component, "m22"));
            Assert.That(m_region.Messages.Count, Is.EqualTo(21), "the window moved on");
        }

        [Test]
        public async Task AFirstContactWithMoreNewRecipientsThanTheHourAllowsIsRefused()
        {
            string[] names = { "Ann Aa", "Ben Bb", "Cat Cc", "Dan Dd", "Eve Ee", "Fay Ff" };
            foreach (string name in names)
            {
                string[] words = name.Split(' ');
                FakeGrid.FakeUser user = m_grid.AddUser(words[0], words[1]);
                m_grid.Agents[user.Id] = (true, 5);
            }

            foreach (string name in names)
                await FromPhone(Phone(name.Replace(' ', '.').ToLowerInvariant() + "@" + Component, "hi"));

            Assert.That(m_region.Messages.Count, Is.EqualTo(5), "five new recipients an hour");
            Assert.That(Text(Sent.Single()), Is.EqualTo("You are sending too many messages. Try again in a minute."));
        }

        [Test]
        public async Task ALongMessageIsSplitAtWordBoundariesIntoPartsOfAtMost1000BytesAndTheRestIsDroppedWithANotice()
        {
            string word = "word ";
            string text = String.Concat(Enumerable.Repeat(word, 1700)).TrimEnd();   // 8499 bytes

            await FromPhone(Phone("bob.builder@" + Component, text));

            string[] parts = m_region.Messages.Select(m => (string)m["message"]).ToArray();
            Assert.That(parts.Length, Is.EqualTo(4));
            Assert.That(parts, Has.All.Matches<string>(p => Encoding.UTF8.GetByteCount(p) <= 1000));
            Assert.That(parts, Has.All.Matches<string>(p => p.EndsWith("word") || p.EndsWith("word ")), "cut between words, never inside one");
            Assert.That(Text(Sent.Single()), Is.EqualTo("Your message was too long: only the first four parts were sent."));
        }

        [Test]
        public async Task AMessageOfAboutTwoAndAHalfThousandBytesIsThreeImsInOrderWithNoNotice()
        {
            string text = String.Join(" ", Enumerable.Range(1, 480).Select(i => "w" + i.ToString("D4")));   // 2879 bytes: three parts of up to 1000, cut at spaces

            await FromPhone(Phone("bob.builder@" + Component, text));

            string[] parts = m_region.Messages.Select(m => (string)m["message"]).ToArray();
            Assert.That(parts.Length, Is.EqualTo(3));
            Assert.That(String.Join(" ", parts.Select(p => p.Trim())), Is.EqualTo(text), "in order, nothing lost, nothing added");
            Assert.That(Sent, Is.Empty);
        }

        [Test]
        public async Task AMultibyteTextIsNeverCutInsideACharacter()
        {
            string text = String.Concat(Enumerable.Repeat("\U0001F600", 700));   // 2800 bytes, no spaces at all

            await FromPhone(Phone("bob.builder@" + Component, text));

            Assert.That(String.Concat(m_region.Messages.Select(m => (string)m["message"])), Is.EqualTo(text));
        }

        [Test]
        public async Task WhenTheUserServerIsDownThePhoneIsToldNotDeliveredAndNothingThrows()
        {
            m_grid.Hang = true;
            using (GridClient quick = new GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300)))
            {
                BridgeMessenger messenger = new BridgeMessenger(Settings(), m_store, quick, s =>
                {
                    m_sent.Enqueue(s);
                    return Task.FromResult(true);
                }, m_clock);

                await messenger.HandleStanzaAsync(Phone("bob.builder@" + Component, "hi"));
                await messenger.WhenIdleAsync();
            }

            Assert.That(Text(Sent.Single()), Is.EqualTo("Not delivered."));
        }

        [Test]
        public async Task WhenTheDatabaseIsDownAPhoneMessageGetsNotDeliveredAndNothingThrows()
        {
            m_store.Down = true;

            await FromPhone(Phone("bob.builder@" + Component, "hi"));

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Text(Sent.Single()), Is.EqualTo("Not delivered."), "the phone is told, from the contact it addressed");
        }

        [Test]
        public async Task TwoMessagesFromOnePhoneArriveInTheOrderSent()
        {
            for (int i = 0; i < 6; i++)
                await m_messenger.HandleStanzaAsync(Phone("bob.builder@" + Component, "m" + i));
            await m_messenger.WhenIdleAsync();

            Assert.That(m_region.Messages.Select(m => (string)m["message"]), Is.EqualTo(new[] { "m0", "m1", "m2", "m3", "m4", "m5" }));
        }

        // ---- the iq and presence the servers send unprompted ----------------------------------------------------------------------------------------------------

        [Test]
        public async Task EveryIqGetOrSetIsAnsweredAPingWithAResultAndEverythingElseWithServiceUnavailable()
        {
            XNamespace ns = Stanzas.Component;
            XElement ping = new XElement(ns + "iq", new XAttribute("type", "get"), new XAttribute("id", "p1"), new XAttribute("from", PhoneAddress + "/p"), new XAttribute("to", "bob.builder@" + Component), new XElement(Stanzas.PingNamespace + "ping"));
            XElement disco = new XElement(ns + "iq", new XAttribute("type", "get"), new XAttribute("id", "d1"), new XAttribute("from", PhoneAddress + "/p"), new XAttribute("to", Component), new XElement(XNamespace.Get("http://jabber.org/protocol/disco#info") + "query"));
            XElement vcard = new XElement(ns + "iq", new XAttribute("type", "get"), new XAttribute("id", "v1"), new XAttribute("from", PhoneAddress + "/p"), new XAttribute("to", "bob.builder@" + Component), new XElement(XNamespace.Get("vcard-temp") + "vCard"));
            XElement set = new XElement(ns + "iq", new XAttribute("type", "set"), new XAttribute("id", "s1"), new XAttribute("from", PhoneAddress + "/p"), new XAttribute("to", Component), new XElement(XNamespace.Get("urn:example:unknown") + "thing"));

            foreach (XElement iq in new[] { ping, disco, vcard, set })
                await FromPhone(iq);

            XElement[] answers = Sent;
            Assert.That(answers.Select(a => (string)a.Attribute("id")), Is.EqualTo(new[] { "p1", "d1", "v1", "s1" }), "none left unanswered");
            Assert.That(Stanzas.TypeOf(answers[0]), Is.EqualTo("result"));
            Assert.That(answers.Skip(1).Select(Stanzas.TypeOf), Is.All.EqualTo("error"));
            Assert.That(answers.Skip(1).Select(a => a.Descendants().Any(d => d.Name.LocalName == "service-unavailable")), Is.All.True);
            Assert.That(answers.Select(a => (string)a.Attribute("to")), Has.All.EqualTo(PhoneAddress + "/p"), "answered to where it came from");
        }

        [Test]
        public async Task AnIqResultOrErrorIsNeverAnswered()
        {
            XNamespace ns = Stanzas.Component;
            await FromPhone(new XElement(ns + "iq", new XAttribute("type", "result"), new XAttribute("id", "r1"), new XAttribute("from", PhoneAddress), new XAttribute("to", Component)));
            await FromPhone(new XElement(ns + "iq", new XAttribute("type", "error"), new XAttribute("id", "r2"), new XAttribute("from", PhoneAddress), new XAttribute("to", Component)));

            Assert.That(Sent, Is.Empty);
        }

        [Test]
        public async Task APresenceSubscribeAndEveryOtherPresenceAreAcceptedWithoutAnswerOrError()
        {
            XNamespace ns = Stanzas.Component;
            await FromPhone(new XElement(ns + "presence", new XAttribute("type", "subscribe"), new XAttribute("from", PhoneAddress), new XAttribute("to", "bob.builder@" + Component)));
            await FromPhone(new XElement(ns + "presence", new XAttribute("from", PhoneAddress + "/p"), new XAttribute("to", Component)));
            await FromPhone(new XElement(ns + "presence", new XAttribute("type", "unavailable"), new XAttribute("from", PhoneAddress + "/p"), new XAttribute("to", Component)));

            Assert.That(Sent, Is.Empty, "stage 2 adds presence for friends; until then a contact gets none and no error");
        }

        // ---- what the log must not hold ---------------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task AFullFlowLogsNoBodyNoNameNoAddressAndNoSecret()
        {
            using (LogCapture log = new LogCapture())
            {
                await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob Builder", m_alice.Id, "secret-body-text-one"), CancellationToken.None);
                await FromPhone(Phone("bob.builder@" + Component, "secret-body-text-two"));
                await FromPhone(Phone("carol.offline@" + Component, "secret-body-text-three"));
                await FromPhone(Phone("dave.muter@" + Component, "secret-body-text-four"));
                await FromPhone(Phone("no.body@" + Component, "secret-body-text-five"));
                m_store.Down = true;
                await FromPhone(Phone("bob.builder@" + Component, "secret-body-text-six"));
                await m_messenger.AvatarToPhoneAsync(Saved(m_bob.Id, "Bob Builder", m_alice.Id, "secret-body-text-seven"), CancellationToken.None);

                string everything = log.Text();
                Assert.That(everything, Does.Not.Contain("secret-body-text"), "no message body");
                foreach (string forbidden in new[] { "Bob", "Builder", "Alice", "Liddell", "Carol", "Dave", "bob.builder", "a-abc12345", "example.test", "127.0.0.1" })
                    Assert.That(everything, Does.Not.Contain(forbidden), "no name, handle or address of a resident or a server: " + forbidden);
                Assert.That(everything, Does.Not.Contain("the database is down"), "an exception's message is not logged, only its type");
            }
        }
    }
}

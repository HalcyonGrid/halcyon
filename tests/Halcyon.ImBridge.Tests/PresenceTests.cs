using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Messaging;
using Halcyon.ImBridge.Xmpp;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// Presence for friends (brief 41 stage 2 item 2, docs/in-world-messaging.md section 10): a phone that sends <c>presence subscribe</c> to the contact of one of its resident's friends is
    /// answered <c>subscribed</c> and the contact's <c>available</c> or <c>unavailable</c>; a probe (what a phone's server sends when the phone reconnects) is answered with the presence alone; a
    /// contact that is not a friend gets no presence and no error. A change is found by polling the online friends of the linked residents, sending only on a change against this copy's own last
    /// known state, so a copy that restarts sends the online ones once more and two copies may send the same stanza twice. The friendships are the rows of the view <c>im_friend_presence</c>
    /// (both directions, and visible only where the friend granted the right), which <c>ImFriendPresenceViewTests</c> holds to its rules against a real database.
    /// </summary>
    [TestFixture]
    public class PresenceTests
    {
        private const string PhoneAccount = "a-abc12345";
        private const string PhoneAddress = "a-abc12345@example.test";
        private const string Component = "avatars.example.test";

        private FakeGrid m_grid;
        private FakeImStore m_store;
        private Halcyon.ImBridge.Grid.GridClient m_client;
        private ManualTimeProvider m_clock;
        private ConcurrentQueue<XElement> m_sent;
        private bool m_streamUp;
        private BridgeMessenger m_messenger;
        private FakeGrid.FakeUser m_alice, m_bob, m_carol, m_dave, m_zoe;

        [SetUp]
        public void SetUp()
        {
            m_grid = new FakeGrid();
            m_store = new FakeImStore();
            m_clock = new ManualTimeProvider();
            m_sent = new ConcurrentQueue<XElement>();
            m_streamUp = true;
            m_client = new Halcyon.ImBridge.Grid.GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(500));
            m_grid.AddRegion(5);
            m_alice = m_grid.AddUser("Alice", "Liddell");
            m_bob = m_grid.AddUser("Bob", "Builder");
            m_carol = m_grid.AddUser("Carol", "Offline");
            m_dave = m_grid.AddUser("Dave", "Stranger");
            m_zoe = m_grid.AddUser("Zoë", "Ley");
            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", false);
            m_store.AddActiveLink(m_alice.Id, PhoneAccount);
            m_store.FriendRows.Add((m_alice.Id, m_bob.Id, "Bob", "Builder", true));
            m_store.FriendRows.Add((m_alice.Id, m_carol.Id, "Carol", "Offline", false));
            m_store.FriendRows.Add((m_alice.Id, m_zoe.Id, "Zoë", "Ley", true));
            m_messenger = NewCopy();
        }

        [TearDown]
        public void TearDown()
        {
            m_client.Dispose();
            m_grid.Dispose();
        }

        private BridgeMessenger NewCopy(ImBridgeSettings settings = null)
        {
            return new BridgeMessenger(settings ?? Settings(), m_store, m_client, stanza =>
            {
                if (!m_streamUp)
                    return Task.FromResult(false);
                m_sent.Enqueue(stanza);
                return Task.FromResult(true);
            }, m_clock);
        }

        private static ImBridgeSettings Settings()
        {
            return new ImBridgeSettings { XmppDomain = "example.test", XmppComponentDomain = Component, ServiceAvatarId = Guid.NewGuid().ToString() };
        }

        private static XElement Presence(string to, string type, string from = PhoneAddress + "/phone")
        {
            XElement presence = new XElement(Stanzas.Component + "presence", new XAttribute("from", from), new XAttribute("to", to));
            if (type != null)
                presence.SetAttributeValue("type", type);
            return presence;
        }

        private async Task<string[]> Handle(XElement stanza, BridgeMessenger messenger = null)
        {
            while (m_sent.TryDequeue(out _)) { }
            await (messenger ?? m_messenger).HandleStanzaAsync(stanza);
            await (messenger ?? m_messenger).WhenIdleAsync();
            return Summary();
        }

        private async Task<string[]> Poll(BridgeMessenger messenger = null)
        {
            while (m_sent.TryDequeue(out _)) { }
            await (messenger ?? m_messenger).Presence.RunOnceAsync(CancellationToken.None);
            return Summary();
        }

        /// <summary>What was sent, as <c>kind from -&gt; to</c>, with the local part of each address only.</summary>
        private string[] Summary()
        {
            return m_sent.Select(s => (s.Attribute("type")?.Value ?? "available") + " " + Stanzas.LocalOf((string)s.Attribute("from")) + " -> " + Stanzas.LocalOf((string)s.Attribute("to"))).ToArray();
        }

        private string Bob { get { return "bob.builder"; } }

        // ---- the phone asks ------------------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task ASubscribeToAnOnlineFriendIsAnsweredSubscribedThenAvailableFromTheContact()
        {
            string[] sent = await Handle(Presence(Bob + "@" + Component, "subscribe"));

            Assert.That(sent, Is.EqualTo(new[] { "subscribed bob.builder -> a-abc12345", "available bob.builder -> a-abc12345" }));
            XElement first = m_sent.First();
            Assert.That((string)first.Attribute("from"), Is.EqualTo("bob.builder@" + Component), "from the contact, to the phone's bare address");
            Assert.That((string)first.Attribute("to"), Is.EqualTo(PhoneAddress));
        }

        [Test]
        public async Task ASubscribeToAnOfflineFriendIsAnsweredSubscribedThenUnavailable()
        {
            string[] sent = await Handle(Presence("carol.offline@" + Component, "subscribe"));

            Assert.That(sent, Is.EqualTo(new[] { "subscribed carol.offline -> a-abc12345", "unavailable carol.offline -> a-abc12345" }));
        }

        [Test]
        public async Task ASubscribeToAnAvatarWhoIsNotAFriendGetsNoPresenceAndNoError()
        {
            Assert.That(await Handle(Presence("dave.stranger@" + Component, "subscribe")), Is.Empty);
            Assert.That(await Handle(Presence("nobody.atall@" + Component, "subscribe")), Is.Empty, "no such avatar: nothing either");
            Assert.That(await Handle(Presence(m_alice.Id + "@" + Component, "subscribe")), Is.Empty, "not even oneself");
        }

        [Test]
        public async Task AFriendWhoseNameHoldsACharacterTheAddressCannotCarryIsReachedByIdAsMessagesAre()
        {
            string[] sent = await Handle(Presence(m_zoe.Id.ToString("D") + "@" + Component, "subscribe"));

            Assert.That(sent, Is.EqualTo(new[] { "subscribed " + m_zoe.Id.ToString("D") + " -> a-abc12345", "available " + m_zoe.Id.ToString("D") + " -> a-abc12345" }));
        }

        [Test]
        public async Task AProbeIsAnsweredWithThePresenceAloneAndAProbeForANonFriendWithNothing()
        {
            Assert.That(await Handle(Presence(Bob + "@" + Component, "probe")), Is.EqualTo(new[] { "available bob.builder -> a-abc12345" }));
            Assert.That(await Handle(Presence("carol.offline@" + Component, "probe")), Is.EqualTo(new[] { "unavailable carol.offline -> a-abc12345" }));
            Assert.That(await Handle(Presence("dave.stranger@" + Component, "probe")), Is.Empty);
        }

        [TestCase(null)]
        [TestCase("unavailable")]
        [TestCase("subscribed")]
        [TestCase("unsubscribe")]
        [TestCase("error")]
        public async Task OtherPresenceFromThePhoneIsNotAnswered(string type)
        {
            Assert.That(await Handle(Presence(Bob + "@" + Component, type)), Is.Empty);
        }

        [Test]
        public async Task AccountsWithoutAnActiveLinkOrOnAnotherDomainOrAPhoneThatIsNotTheLinkedOneGetNothing()
        {
            m_store.AddActiveLink(Guid.NewGuid(), "a-revoked01", LinkState.Revoked);
            m_store.AddActiveLink(Guid.NewGuid(), "a-pending01", LinkState.Pending);

            Assert.That(await Handle(Presence(Bob + "@" + Component, "subscribe", "a-revoked01@example.test/x")), Is.Empty);
            Assert.That(await Handle(Presence(Bob + "@" + Component, "subscribe", "a-pending01@example.test/x")), Is.Empty);
            Assert.That(await Handle(Presence(Bob + "@" + Component, "subscribe", "a-nolink001@example.test/x")), Is.Empty);
            Assert.That(await Handle(Presence(Bob + "@" + Component, "subscribe", PhoneAccount + "@elsewhere.test/x")), Is.Empty, "the account on another domain is no one's");
            Assert.That(await Handle(Presence(Bob + "@elsewhere.test", "subscribe")), Is.Empty, "a contact on another domain is not the bridge's");
        }

        [Test]
        public async Task PresenceRequestsOverTheLimitAreIgnoredSoOnePhoneCannotMakeTheBridgeAskTheGridWithoutEnd()
        {
            ImBridgeSettings settings = Settings();
            settings.PresenceRequestsPerMinute = 2;
            BridgeMessenger limited = NewCopy(settings);

            Assert.That(await Handle(Presence(Bob + "@" + Component, "subscribe"), limited), Is.Not.Empty);
            Assert.That(await Handle(Presence(Bob + "@" + Component, "probe"), limited), Is.Not.Empty);
            Assert.That(await Handle(Presence(Bob + "@" + Component, "probe"), limited), Is.Empty, "the third in the minute");

            m_clock.Advance(TimeSpan.FromSeconds(61));
            Assert.That(await Handle(Presence(Bob + "@" + Component, "probe"), limited), Is.Not.Empty, "a new minute");
        }

        // ---- the poll ------------------------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task ThePollSendsAvailableForEachOnlineFriendOnceAndNothingWhenNothingChanged()
        {
            string[] first = await Poll();
            string[] second = await Poll();

            Assert.That(first, Is.EquivalentTo(new[] { "available bob.builder -> a-abc12345", "available " + m_zoe.Id.ToString("D") + " -> a-abc12345", "unavailable carol.offline -> a-abc12345" }),
                "the first pass after a start says what is true for every friend, so a phone never keeps a state an earlier process told it");
            Assert.That(second, Is.Empty);
        }

        [Test]
        public async Task AFriendWhoLogsOutIsUnavailableAndWhoLogsBackInIsAvailableAgainAndAnUnfriendedOneIsUnavailable()
        {
            await Poll();

            m_store.SetFriendOnline(m_alice.Id, m_bob.Id, false);
            Assert.That(await Poll(), Is.EqualTo(new[] { "unavailable bob.builder -> a-abc12345" }));
            Assert.That(await Poll(), Is.Empty);

            m_store.SetFriendOnline(m_alice.Id, m_bob.Id, true);
            m_store.SetFriendOnline(m_alice.Id, m_carol.Id, true);
            Assert.That(await Poll(), Is.EquivalentTo(new[] { "available bob.builder -> a-abc12345", "available carol.offline -> a-abc12345" }));

            m_store.FriendRows.RemoveAll(r => r.Friend == m_carol.Id);
            Assert.That(await Poll(), Is.EqualTo(new[] { "unavailable carol.offline -> a-abc12345" }), "no longer a friend: the contact is shown offline, nothing more");
        }

        [Test]
        public async Task ADatabaseThatIsDownSendsNothingAndForgetsNothingSoNobodyIsMarkedOfflineForAnOutage()
        {
            await Poll();

            m_store.Down = true;
            Assert.That(await Poll(), Is.Empty, "a failed read is not 'everyone went offline'");
            m_store.Down = false;
            Assert.That(await Poll(), Is.Empty, "and the state was kept: nothing changed");
        }

        [Test]
        public async Task AStreamThatIsDownLeavesTheChangeForTheNextPassInsteadOfRecordingItAsSent()
        {
            m_streamUp = false;
            Assert.That(await Poll(), Is.Empty);

            m_streamUp = true;
            Assert.That(await Poll(), Has.Length.EqualTo(3), "the same three, now that they can be sent");
            Assert.That(await Poll(), Is.Empty);
        }

        [Test]
        public async Task ARestartedCopySendsTheOnlineFriendsOnceMoreAndTwoCopiesBothSendTheSameStanzaWhichIsHarmless()
        {
            await Poll();
            BridgeMessenger restarted = NewCopy();

            string[] again = await Poll(restarted);

            Assert.That(again, Has.Length.EqualTo(3), "no state of its own: it says what is true now, once, for every friend (Carol is told offline)");
            Assert.That(await Poll(restarted), Is.Empty);
            Assert.That(await Poll(), Is.Empty, "the first copy has nothing new to say");
        }

        [Test]
        public async Task AnUnlinkedPhoneSeesItsContactsGoOfflineOnceAndIsNeverToldAnyoneIsOnlineAgain()
        {
            await Poll();
            m_store.LinksByAccount.Remove(PhoneAccount);

            string[] sent = await Poll();

            Assert.That(sent, Is.EquivalentTo(new[] { "unavailable bob.builder -> a-abc12345", "unavailable " + m_zoe.Id.ToString("D") + " -> a-abc12345" }), "the link is gone: its contacts are shown offline");
            Assert.That(await Poll(), Is.Empty);
            m_store.SetFriendOnline(m_alice.Id, m_carol.Id, true);
            Assert.That(await Poll(), Is.Empty, "and nothing more reaches it");
        }

        [Test]
        public async Task AFriendWhoWentOfflineWhileTheBridgeWasDownIsToldUnavailableByTheFirstPassOfTheNextCopy()
        {
            await Poll();                                                    // the old process told the phone Bob is online
            m_store.SetFriendOnline(m_alice.Id, m_bob.Id, false);           // he logged out while it was down
            BridgeMessenger restarted = NewCopy();

            string[] sent = await Poll(restarted);

            Assert.That(sent, Does.Contain("unavailable bob.builder -> a-abc12345"));
            Assert.That(sent, Does.Not.Contain("available bob.builder -> a-abc12345"));
            Assert.That(await Poll(restarted), Is.Empty);
        }

        [Test]
        public async Task AFriendWhoIsRenamedWhileOnlineIsToldUnavailableAtTheOldContactBeforeAvailableAtTheNewOne()
        {
            await Poll();
            m_store.FriendRows.RemoveAll(r => r.Friend == m_bob.Id);
            m_store.FriendRows.Add((m_alice.Id, m_bob.Id, "Robert", "Builder", true));

            string[] sent = await Poll();

            Assert.That(sent, Is.EqualTo(new[] { "unavailable bob.builder -> a-abc12345", "available robert.builder -> a-abc12345" }), "the old contact does not stay online on the phone");
            Assert.That(await Poll(), Is.Empty);
        }

        [Test]
        public async Task ABlockedAvatarsPhoneIsNotAnsweredAndIsNotToldWhoIsOnlineAndSeesItsContactsGoOffline()
        {
            await Poll();
            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", true);
            m_clock.Advance(TimeSpan.FromSeconds(61));   // past the 60-second account cache

            Assert.That(await Handle(Presence(Bob + "@" + Component, "subscribe")), Is.Empty, "a blocked account's phone is not answered");
            Assert.That(await Handle(Presence(Bob + "@" + Component, "probe")), Is.Empty);

            string[] sent = await Poll();
            Assert.That(sent.All(s => s.StartsWith("unavailable ")), Is.True, "its contacts are shown offline once: " + string.Join(", ", sent));
            m_store.SetFriendOnline(m_alice.Id, m_carol.Id, true);
            Assert.That(await Poll(), Is.Empty, "and nothing more reaches it");
        }

        [Test]
        public async Task ARevokedLinksPhoneIsNotAnsweredAndNotToldWhoIsOnline()
        {
            await Poll();
            m_store.LinksByAccount[PhoneAccount] = new ImLink(m_alice.Id, PhoneAccount, LinkState.Revoked, 1, null, null, 0);

            Assert.That(await Handle(Presence(Bob + "@" + Component, "subscribe")), Is.Empty);
            string[] sent = await Poll();
            Assert.That(sent.All(s => s.StartsWith("unavailable ")), Is.True);
            m_store.SetFriendOnline(m_alice.Id, m_carol.Id, true);
            Assert.That(await Poll(), Is.Empty);
        }

        [Test]
        public async Task AnAnswerAndThePollDoNotRepeatEachOtherForTheSameFriend()
        {
            await Handle(Presence(Bob + "@" + Component, "subscribe"));

            string[] poll = await Poll();

            Assert.That(poll, Is.EquivalentTo(new[] { "available " + m_zoe.Id.ToString("D") + " -> a-abc12345", "unavailable carol.offline -> a-abc12345" }), "Bob was announced with the answer: the poll says only what it has not said");
        }

        [Test]
        public async Task TheLogHoldsNoNameNoContactNoAddressWhateverGoesWrong()
        {
            using (LogCapture log = new LogCapture())
            {
                await Poll();
                m_store.Down = true;
                await Poll();
                await Handle(Presence(Bob + "@" + Component, "subscribe"));
                m_store.Down = false;
                m_streamUp = false;
                m_store.SetFriendOnline(m_alice.Id, m_bob.Id, false);
                await Poll();

                string everything = log.Text();
                Assert.That(everything, Does.Not.Contain("Bob"));
                Assert.That(everything, Does.Not.Contain("bob.builder"));
                Assert.That(everything, Does.Not.Contain("Builder"));
                Assert.That(everything, Does.Not.Contain(PhoneAccount));
                Assert.That(everything, Does.Not.Contain("Liddell"));
            }
        }
    }
}

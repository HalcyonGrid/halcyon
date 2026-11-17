using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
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
    /// Pairing and identity links (brief 41 stage 1 item 6, decisions 6 to 8 and 11): the commands to the service avatar, the state machine of <c>im_links</c>, the one invite per
    /// <c>phone</c>, activation for exactly the account that was invited, and every refusal that makes no invite. Over a fake database that does what the SQL does, a fake grid, a fake
    /// invite API and a recording stand-in for the XMPP stream. The same rules against real MySQL, and two copies racing, are in the integration tests.
    /// </summary>
    [TestFixture]
    public class PairingTests
    {
        private const string Domain = "example.test";
        private const string Component = "avatars.example.test";
        private const string Token = "t0ken-of-the-invite-0123";

        private FakeGrid m_grid;
        private FakeImStore m_store;
        private GridClient m_client;
        private ManualTimeProvider m_clock;
        private ConcurrentQueue<XElement> m_sent;
        private FakeInviteApi m_api;
        private Queue<string> m_names;
        private BridgeMessenger m_messenger;
        private FakeRegion m_region;
        private FakeGrid.FakeUser m_alice, m_bob, m_service;
        private ImBridgeSettings m_settings;
        private InviteClient m_invites;

        [SetUp]
        public void SetUp()
        {
            m_grid = new FakeGrid();
            m_clock = new ManualTimeProvider();
            m_store = new FakeImStore(m_clock);
            m_sent = new ConcurrentQueue<XElement>();
            m_client = new GridClient(m_grid.Url, m_grid.Url, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(500));
            m_region = m_grid.AddRegion(5);
            m_alice = m_grid.AddUser("Alice", "Liddell");
            m_bob = m_grid.AddUser("Bob", "Builder");
            m_service = m_grid.AddUser("Phone", "Relay");
            m_grid.Agents[m_alice.Id] = (true, 5);
            m_grid.Agents[m_bob.Id] = (true, 5);
            m_grid.Agents[m_service.Id] = (false, 0);
            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", false);
            m_store.Accounts[m_bob.Id] = new AccountInfo(m_bob.Id, "Bob", "Builder", false);

            m_api = new FakeInviteApi { Answer = name => (HttpStatusCode.OK, "{\"invite_uri\":\"xmpp:" + name + "@" + Domain + "?register;preauth=" + Token + "\",\"landing_page\":\"http://phone.example.test/invites/" + Token + "\"}") };
            m_names = new Queue<string>(new[] { "a-aaaaaaaa", "a-bbbbbbbb", "a-cccccccc", "a-dddddddd", "a-eeeeeeee", "a-ffffffff", "a-gggggggg" });
            Build(new ImBridgeSettings
            {
                XmppDomain = Domain,
                XmppComponentDomain = Component,
                ServiceAvatarId = m_service.Id.ToString(),
                XmppAdminApiUrl = "http://ejabberd:5281",
                XmppAdminUser = "invites@" + Domain,
                XmppAdminPassword = "pa55word-of-the-invite-account",
            });
        }

        private void Build(ImBridgeSettings settings)
        {
            m_settings = settings;
            m_invites = new InviteClient(settings, m_api);
            m_messenger = new BridgeMessenger(settings, m_store, m_client, stanza =>
            {
                m_sent.Enqueue(stanza);
                return Task.FromResult(true);
            }, m_clock, null, m_invites, () => m_names.Count == 0 ? "a-zzzzzzzz" : m_names.Dequeue());
        }

        [TearDown]
        public void TearDown()
        {
            m_invites.Dispose();
            m_client.Dispose();
            m_grid.Dispose();
        }

        private SavedIm Command(Guid from, string text, byte dialog = 0, bool group = false)
        {
            return new SavedIm(from, "Someone Name", m_service.Id, dialog, group, text, Guid.NewGuid());
        }

        private async Task<bool> Say(string text, FakeGrid.FakeUser from = null, string source = "10.0.0.7")
        {
            bool taken = m_messenger.TryAcceptCommand(Command((from ?? m_alice).Id, text), source);
            await m_messenger.WhenIdleAsync();
            return taken;
        }

        private string[] Replies(FakeGrid.FakeUser to = null)
        {
            Guid id = (to ?? m_alice).Id;
            return m_region.Messages.Where(m => (string)m["to_agent_id"] == id.ToString()).Select(m => (string)m["message"]).ToArray();
        }

        private string LastReply(FakeGrid.FakeUser to = null)
        {
            return Replies(to).LastOrDefault();
        }

        private XElement[] Sent { get { return m_sent.ToArray(); } }

        private static XElement PhoneStanza(string name, string from, string to, string body = "hello", string type = "chat", string subtype = null)
        {
            XNamespace ns = Stanzas.Component;
            XElement element = new XElement(ns + name, new XAttribute("from", from), new XAttribute("to", to));
            if (type != null && name == "message")
                element.SetAttributeValue("type", type);
            if (subtype != null)
                element.SetAttributeValue("type", subtype);
            if (name == "message")
                element.Add(new XElement(ns + "body", body));
            return element;
        }

        // ---- the commands ------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task PhoneMakesOnePendingRowAndExactlyOneInviteWithTheOneCredentialAndAnswersWithTheLinkFromTheServiceAvatar()
        {
            Assert.That(await Say("phone"), Is.True, "a command is consumed: nothing is stored or relayed");

            ImLink row = m_store.LinkOf(m_alice.Id);
            Assert.That(row.State, Is.EqualTo(LinkState.Pending));
            Assert.That(row.Account, Is.EqualTo("a-aaaaaaaa"));
            Assert.That(row.InviteExpiresAt, Is.EqualTo((uint)m_clock.GetUtcNow().ToUnixTimeSeconds() + 600));

            Assert.That(m_api.Calls, Has.Count.EqualTo(1), "one call, to the one command");
            Assert.That(m_api.Calls.First().Url, Does.EndWith("/api/generate_invite_with_username"));
            Assert.That(m_api.Calls.First().Authorization, Does.StartWith("Basic "));

            string reply = LastReply();
            Assert.That(reply, Does.Contain("http://phone.example.test/invites/" + Token), "the link is in the reply");
            Assert.That(reply, Does.Contain(m_service.Id.ToString() + "@" + Component), "and where to write to finish it");
            Assert.That(reply, Does.Not.Contain("a-aaaaaaaa"), "the account's name is not in the reply");
            Assert.That(m_region.Messages.Single()["from_agent_id"], Is.EqualTo(m_service.Id.ToString()), "from the service avatar");
            Assert.That(m_region.Messages.Single()["from_agent_name"], Is.EqualTo("Phone Relay"));
            Assert.That(Sent, Is.Empty, "nothing goes to the phone: there is none yet");
        }

        [Test]
        public async Task ASecondPhoneInsideTheWindowIsRefusedWithNoSecondInviteAndAnActiveLinkSaysUnlinkFirst()
        {
            await Say("phone");
            await Say("phone");

            Assert.That(LastReply(), Does.Contain("less than ten minutes ago"));
            Assert.That(LastReply(), Does.Not.Contain(Token));
            Assert.That(m_api.Calls, Has.Count.EqualTo(1));

            m_store.LinksByAccount["a-aaaaaaaa"] = m_store.LinksByAccount["a-aaaaaaaa"] with { State = LinkState.Active };
            await Say("phone");

            Assert.That(LastReply(), Does.Contain("already linked").And.Contain("unlink"));
            Assert.That(m_api.Calls, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task APendingRowWhoseInviteRanOutIsReplacedByANewPhoneAndGetsANewInvite()
        {
            await Say("phone");
            m_clock.Advance(TimeSpan.FromSeconds(601));

            await Say("phone");

            Assert.That(m_api.Calls, Has.Count.EqualTo(2));
            Assert.That(m_store.LinkOf(m_alice.Id).Account, Is.EqualTo("a-bbbbbbbb"));
            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Pending));
            Assert.That(LastReply(), Does.Contain(Token));
        }

        [Test]
        public async Task UnlinkRemovesTheLinkAndTellsThePhoneAndTheAvatar()
        {
            m_store.AddActiveLink(m_alice.Id, "a-abc12345");

            await Say("unlink");

            Assert.That(m_store.LinkOf(m_alice.Id), Is.Null);
            Assert.That(LastReply(), Does.Contain("unlinked"));
            XElement notice = Sent.Single();
            Assert.That((string)notice.Attribute("to"), Is.EqualTo("a-abc12345@" + Domain));
            Assert.That(notice.Element("body").Value, Does.Contain("no longer linked"));
        }

        [Test]
        public async Task UnlinkOfAPendingLinkAndOfNothingAndOfARevokedLinkAreEachAnswered()
        {
            await Say("phone");
            await Say("unlink");
            Assert.That(m_store.LinkOf(m_alice.Id), Is.Null, "a pending link is cancelled too");
            Assert.That(Sent, Is.Empty, "there is no phone to tell yet");

            await Say("unlink");
            Assert.That(LastReply(), Does.Contain("not linked"));

            m_store.AddActiveLink(m_alice.Id, "a-abc12345", LinkState.Revoked);
            await Say("unlink");
            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Revoked), "an operator's revoke is not the resident's to undo");
            Assert.That(LastReply(), Does.Contain("operator"));
        }

        [Test]
        public async Task StatusSaysEachStateInOneLineAndNeverTheAccountOrTheLink()
        {
            await Say("status");
            Assert.That(LastReply(), Does.Contain("not linked"));

            await Say("phone");
            await Say("status");
            Assert.That(LastReply(), Does.Contain("waiting"));
            Assert.That(LastReply(), Does.Not.Contain(Token).And.Not.Contain("a-aaaaaaaa"));

            m_store.LinksByAccount["a-aaaaaaaa"] = m_store.LinksByAccount["a-aaaaaaaa"] with { State = LinkState.Active, ActivatedAt = 1 };
            await Say("status");
            Assert.That(LastReply(), Does.Contain("linked").And.Not.Contain("a-aaaaaaaa"));

            m_store.LinksByAccount["a-aaaaaaaa"] = m_store.LinksByAccount["a-aaaaaaaa"] with { State = LinkState.Revoked };
            await Say("status");
            Assert.That(LastReply(), Does.Contain("operator"));
        }

        [TestCase("help")]
        [TestCase("")]
        [TestCase("hello there")]
        [TestCase("phone please")]
        [TestCase("unlink now")]
        [TestCase("/phone")]
        public async Task HelpAndAnythingElseGetTheHelpTextAndChangeNothing(string text)
        {
            await Say(text);

            Assert.That(LastReply(), Does.Contain("phone").And.Contain("unlink").And.Contain("status").And.Contain("help"));
            Assert.That(m_store.LinksByAccount, Is.Empty);
            Assert.That(m_api.Calls, Is.Empty);
        }

        [TestCase("PHONE")]
        [TestCase("  phone  ")]
        [TestCase("Phone\n")]
        public async Task ACommandIsTheWholeMessageWhateverTheCaseOrTheSpaces(string text)
        {
            await Say(text);

            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Pending));
        }

        [Test]
        public async Task OnlyAPlainImToTheServiceAvatarIsACommandAndOtherDialogsAndGroupImsAndOtherAvatarsAreNot()
        {
            Assert.That(m_messenger.TryAcceptCommand(Command(m_alice.Id, "phone", dialog: 41), "10.0.0.7"), Is.False, "a typing notification");
            Assert.That(m_messenger.TryAcceptCommand(Command(m_alice.Id, "phone", dialog: 9), "10.0.0.7"), Is.False, "an offer");
            Assert.That(m_messenger.TryAcceptCommand(Command(m_alice.Id, "phone", group: true), "10.0.0.7"), Is.False, "from a group");
            Assert.That(m_messenger.TryAcceptCommand(new SavedIm(m_alice.Id, "Alice Liddell", m_bob.Id, 0, false, "phone", Guid.NewGuid()), "10.0.0.7"), Is.False, "another avatar");
            await m_messenger.WhenIdleAsync();

            Assert.That(m_store.LinksByAccount, Is.Empty);
            Assert.That(m_api.Calls, Is.Empty);
        }

        // ---- the account name --------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task ReservedAndTakenAnswersDrawANewNameWithinThreeTries()
        {
            int call = 0;
            m_api.Answer = name => ++call == 1 ? (HttpStatusCode.OK, "\"reserved\"") : call == 2 ? (HttpStatusCode.OK, "\"Username already taken\"")
                : (HttpStatusCode.OK, "{\"invite_uri\":\"xmpp:" + name + "@" + Domain + "?register;preauth=" + Token + "\",\"landing_page\":\"http://phone.example.test/invites/" + Token + "\"}");

            await Say("phone");

            Assert.That(m_api.Calls, Has.Count.EqualTo(3));
            Assert.That(m_store.LinkOf(m_alice.Id).Account, Is.EqualTo("a-cccccccc"), "the third name was used and the first two were not kept");
            Assert.That(m_store.LinksByAccount.Keys, Is.EquivalentTo(new[] { "a-cccccccc" }));
            Assert.That(LastReply(), Does.Contain(Token));
        }

        [Test]
        public async Task ThreeUnavailableNamesInARowEndWithNoRowAndOneApologyAndNoMoreCalls()
        {
            m_api.Answer = _ => (HttpStatusCode.OK, "\"reserved\"");

            await Say("phone");

            Assert.That(m_api.Calls, Has.Count.EqualTo(3));
            Assert.That(m_store.LinksByAccount, Is.Empty);
            Assert.That(LastReply(), Does.Contain("try again"));
        }

        [Test]
        public async Task AnEmptyOrMalformedNameFromTheGeneratorNeverReachesTheApiAndCountsAsATry()
        {
            m_names = new Queue<string>(new[] { "", "A B", "a-good1234" });

            await Say("phone");

            Assert.That(m_api.Calls, Has.Count.EqualTo(1), "only the good name was sent");
            Assert.That(m_api.Calls.First().Body, Does.Contain("a-good1234"));
            Assert.That(m_store.LinkOf(m_alice.Id).Account, Is.EqualTo("a-good1234"));

            m_store.LinksByAccount.Clear();
            m_api.Calls.Clear();
            m_names = new Queue<string>(new[] { "", "", "" });
            await Say("phone");
            Assert.That(m_api.Calls, Is.Empty);
            Assert.That(m_store.LinksByAccount, Is.Empty);
        }

        [Test]
        public async Task ANameAnotherRowHoldsIsDrawnAgainWithoutCallingTheApi()
        {
            m_store.AddActiveLink(m_bob.Id, "a-aaaaaaaa");

            await Say("phone");

            Assert.That(m_store.LinkOf(m_alice.Id).Account, Is.EqualTo("a-bbbbbbbb"));
            Assert.That(m_api.Calls, Has.Count.EqualTo(1), "the collision was found in the table, before any invite was made");
        }

        // ---- refusals that make no invite -----------------------------------------------------------------------------------------------

        [Test]
        public async Task ABlockedAvatarIsRefusedWithNoRowAndNoInvite()
        {
            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", true);

            await Say("phone");

            Assert.That(m_store.LinksByAccount, Is.Empty);
            Assert.That(m_api.Calls, Is.Empty);
            Assert.That(LastReply(), Does.Contain("cannot"));
        }

        [Test]
        public async Task TheFourthPhoneCommandInAnHourIsRefusedWithNoInviteAndAnotherAvatarIsNotAffected()
        {
            for (int i = 0; i < 3; i++)
                await Say("phone");
            int before = m_api.Calls.Count;

            await Say("phone");
            Assert.That(m_api.Calls, Has.Count.EqualTo(before));
            Assert.That(LastReply(), Does.Contain("too many"));

            await Say("phone", m_bob);
            Assert.That(m_store.LinkOf(m_bob.Id).State, Is.EqualTo(LinkState.Pending));
        }

        [Test]
        public async Task ThePairingFloodLimitIsPerSourceAddressAndCountsOnlyCommandsThatWouldMakeAnInvite()
        {
            Build(new ImBridgeSettings
            {
                XmppDomain = Domain, XmppComponentDomain = Component, ServiceAvatarId = m_service.Id.ToString(), PairingFloodPerHour = 1, PhoneCommandsPerHour = 100,
                XmppAdminApiUrl = "http://ejabberd:5281", XmppAdminUser = "invites@" + Domain, XmppAdminPassword = "pa55word-of-the-invite-account",
            });
            FakeGrid.FakeUser carol = m_grid.AddUser("Carol", "Third");
            m_grid.Agents[carol.Id] = (true, 5);
            m_store.Accounts[carol.Id] = new AccountInfo(carol.Id, "Carol", "Third", false);

            await Say("status");
            await Say("help");
            await Say("phone", m_alice, "10.0.0.7");
            await Say("phone", m_bob, "10.0.0.7");
            await Say("phone", carol, "10.0.0.8");

            Assert.That(m_store.LinkOf(m_alice.Id)?.State, Is.EqualTo(LinkState.Pending));
            Assert.That(m_store.LinkOf(m_bob.Id), Is.Null, "the second invite from one address in the hour");
            Assert.That(LastReply(m_bob), Does.Contain("Too many"));
            Assert.That(m_store.LinkOf(carol.Id)?.State, Is.EqualTo(LinkState.Pending), "another address");
            Assert.That(m_api.Calls, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task WhenTheInviteApiIsDownTheRowIsRemovedAndTheResidentCanAskAgain()
        {
            m_api.Throw = new HttpRequestException("down");

            await Say("phone");

            Assert.That(m_store.LinksByAccount, Is.Empty, "a row with no invite behind it would block the resident for ten minutes");
            Assert.That(LastReply(), Does.Contain("could not").Or.Contain("try again"));

            m_api.Throw = null;
            await Say("phone", m_alice);
            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Pending));
        }

        [Test]
        public async Task WhenTheReplyCannotBeDeliveredTheRowIsRemovedBecauseTheLinkWasNeverSeen()
        {
            m_grid.Agents[m_alice.Id] = (false, 0);

            await Say("phone");

            Assert.That(m_api.Calls, Has.Count.EqualTo(1));
            Assert.That(m_store.LinksByAccount, Is.Empty);
        }

        [Test]
        public async Task WithNoInviteApiSetUpPhoneSaysSoAndMakesNothing()
        {
            Build(new ImBridgeSettings { XmppDomain = Domain, XmppComponentDomain = Component, ServiceAvatarId = m_service.Id.ToString() });

            await Say("phone");

            Assert.That(LastReply(), Does.Contain("not set up"));
            Assert.That(m_store.LinksByAccount, Is.Empty);
            Assert.That(m_api.Calls, Is.Empty);
        }

        [Test]
        public async Task ARevokedAvatarIsToldToAskTheOperatorsAndGetsNoInvite()
        {
            m_store.AddActiveLink(m_alice.Id, "a-abc12345", LinkState.Revoked);

            await Say("phone");

            Assert.That(LastReply(), Does.Contain("operator"));
            Assert.That(m_api.Calls, Is.Empty);
            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Revoked));
        }

        [Test]
        public async Task TwoPhoneCommandsAtOnceFromOneAvatarMakeOneRowAndOneInvite()
        {
            m_api.Answer = name =>
            {
                Thread.Sleep(50);
                return (HttpStatusCode.OK, "{\"invite_uri\":\"xmpp:" + name + "@" + Domain + "?register;preauth=" + Token + "\",\"landing_page\":\"http://phone.example.test/invites/" + Token + "\"}");
            };

            Task<bool>[] both = { Task.Run(() => m_messenger.TryAcceptCommand(Command(m_alice.Id, "phone"), "10.0.0.7")), Task.Run(() => m_messenger.TryAcceptCommand(Command(m_alice.Id, "phone"), "10.0.0.7")) };
            await Task.WhenAll(both);
            await m_messenger.WhenIdleAsync();

            Assert.That(m_store.LinksByAccount, Has.Count.EqualTo(1));
            Assert.That(m_api.Calls, Has.Count.EqualTo(1));
        }

        // ---- activation: exactly the account that was invited ------------------------------------------------------------------------------

        private async Task<string> StartPairing()
        {
            await Say("phone");
            return m_store.LinkOf(m_alice.Id).Account;
        }

        [Test]
        public async Task TheFirstMessageFromExactlyTheInvitedAccountActivatesTheLinkAndTellsTheAvatarAndThePhone()
        {
            string account = await StartPairing();
            int repliesBefore = Replies().Length;

            await m_messenger.HandleStanzaAsync(PhoneStanza("message", account.ToUpperInvariant() + "@" + Domain + "/Conversations.x1", m_service.Id + "@" + Component));
            await m_messenger.WhenIdleAsync();

            ImLink link = m_store.LinkOf(m_alice.Id);
            Assert.That(link.State, Is.EqualTo(LinkState.Active));
            Assert.That(link.ActivatedAt, Is.Not.Null);
            Assert.That(Replies(), Has.Length.EqualTo(repliesBefore + 1));
            Assert.That(LastReply(), Does.Contain("linked").And.Contain("unlink"));
            Assert.That(Sent.Single().Element("body").Value, Does.Contain("linked"));
            Assert.That((string)Sent.Single().Attribute("to"), Is.EqualTo(account + "@" + Domain));
        }

        [Test]
        public async Task AStanzaFromAnyOtherAccountNeverActivatesAPendingLink()
        {
            string account = await StartPairing();
            m_store.AddActiveLink(m_bob.Id, "a-bob00000");

            // Bob's own phone, another account of the same domain, an address that only looks alike, another domain, a server-made error and a presence of another kind.
            await m_messenger.HandleStanzaAsync(PhoneStanza("message", "a-bob00000@" + Domain + "/x", m_service.Id + "@" + Component));
            await m_messenger.HandleStanzaAsync(PhoneStanza("message", "a-bbbbbbbb@" + Domain + "/x", m_service.Id + "@" + Component));
            await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "@evil.example.test/x", m_service.Id + "@" + Component));
            await m_messenger.HandleStanzaAsync(PhoneStanza("message", "x@" + Domain + "/" + account + "@" + Domain, m_service.Id + "@" + Component));
            await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "x@" + Domain, m_service.Id + "@" + Component));
            await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "@" + Domain, m_service.Id + "@" + Component, type: "error"));
            await m_messenger.HandleStanzaAsync(PhoneStanza("presence", account + "@" + Domain, Component, subtype: "unavailable"));
            await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "@" + Domain, "elsewhere.example.test"));
            await m_messenger.WhenIdleAsync();

            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Pending));
            Assert.That(m_store.LinkOf(m_bob.Id).AvatarId, Is.EqualTo(m_bob.Id), "Bob's own link is not touched");
            Assert.That(Sent.Select(s => (string)s.Attribute("to")), Is.All.EqualTo("a-bob00000@" + Domain), "only Bob's own phone is answered (that this chat is the link itself); nothing goes to the invited account");
        }

        [Test]
        public async Task APresenceSubscribeFromTheExactAccountAlsoFinishesTheLinkButAnAvailablePresenceFromAnotherDoesNot()
        {
            string account = await StartPairing();

            await m_messenger.HandleStanzaAsync(PhoneStanza("presence", "a-other000@" + Domain + "/x", "bob.builder@" + Component, subtype: "subscribe"));
            await m_messenger.WhenIdleAsync();
            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Pending));

            await m_messenger.HandleStanzaAsync(PhoneStanza("presence", account + "@" + Domain + "/x", "bob.builder@" + Component, subtype: "subscribe"));
            await m_messenger.WhenIdleAsync();
            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Active));
        }

        [Test]
        public async Task AMessageToAnotherContactThatFinishesTheLinkIsDeliveredAsWell()
        {
            string account = await StartPairing();
            m_grid.Agents[m_bob.Id] = (true, 5);

            await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "@" + Domain + "/x", "bob.builder@" + Component, "hi bob"));
            await m_messenger.WhenIdleAsync();

            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Active));
            Assert.That(Replies(m_bob), Is.EqualTo(new[] { "hi bob" }));
        }

        [Test]
        public async Task ALinkIsActivatedOnceWhateverNumberOfStanzasAndCopiesSeeIt()
        {
            string account = await StartPairing();
            int repliesBefore = Replies().Length;

            for (int i = 0; i < 5; i++)
                await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "@" + Domain, m_service.Id + "@" + Component, "again " + i));
            await m_messenger.WhenIdleAsync();

            Assert.That(Replies(), Has.Length.EqualTo(repliesBefore + 1), "one in-world notice: the avatar is told once");
            Assert.That(Sent.Count(s => s.Name.LocalName == "message"), Is.EqualTo(1 + 4), "one welcome, and four notices that the chat is the link itself");
        }

        [Test]
        public async Task ABlockedAvatarsPendingLinkIsNotActivated()
        {
            string account = await StartPairing();
            m_store.Accounts[m_alice.Id] = new AccountInfo(m_alice.Id, "Alice", "Liddell", true);
            m_messenger.Accounts.Clear();

            await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "@" + Domain, m_service.Id + "@" + Component));
            await m_messenger.WhenIdleAsync();

            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Pending));
        }

        [Test]
        public async Task AnInviteThatRanOutIsNotRedeemedAfterTheGraceAndTheRowIsNotRevivedByAStanza()
        {
            string account = await StartPairing();
            m_clock.Advance(TimeSpan.FromSeconds(600 + ImStore.PendingGraceSeconds + 1));

            await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "@" + Domain, m_service.Id + "@" + Component));
            await m_messenger.WhenIdleAsync();

            Assert.That(m_store.LinkOf(m_alice.Id).State, Is.EqualTo(LinkState.Pending));
            Assert.That(Sent, Is.Empty);
        }

        [Test]
        public async Task AStanzaAfterAnUnlinkFindsNoRowAndNeverRelinks()
        {
            string account = await StartPairing();
            await Say("unlink");

            await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "@" + Domain, m_service.Id + "@" + Component));
            await m_messenger.WhenIdleAsync();

            Assert.That(m_store.LinkOf(m_alice.Id), Is.Null);
            Assert.That(Sent, Is.Empty);
        }

        [Test]
        public async Task AMessageToTheServiceContactFromAnActiveLinkIsNotAnImToTheServiceAvatar()
        {
            m_store.AddActiveLink(m_alice.Id, "a-abc12345");

            await m_messenger.HandleStanzaAsync(PhoneStanza("message", "a-abc12345@" + Domain, m_service.Id + "@" + Component, "hello?"));
            await m_messenger.WhenIdleAsync();

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Sent.Single().Element("body").Value, Does.Contain("link itself"));
        }

        [Test]
        public async Task AnImForALinkedAvatarWhoMutedTheSenderIsNotPassedToThePhoneEvenIfItReachesTheBridge()
        {
            m_store.AddActiveLink(m_alice.Id, "a-abc12345");
            m_store.Mutes.Add((m_alice.Id, m_bob.Id));

            bool taken = await m_messenger.AvatarToPhoneAsync(new SavedIm(m_bob.Id, "Bob Builder", m_alice.Id, 0, false, "psst", Guid.NewGuid()), CancellationToken.None);

            Assert.That(taken, Is.True, "dropped silently, answered as saved: the sender learns nothing about the mute");
            Assert.That(Sent, Is.Empty);
        }

        [Test]
        public async Task ARevokedLinkStopsBothDirectionsAtTheNextMessage()
        {
            m_store.AddActiveLink(m_alice.Id, "a-abc12345");
            Assert.That(await m_messenger.AvatarToPhoneAsync(new SavedIm(m_bob.Id, "Bob Builder", m_alice.Id, 0, false, "one", Guid.NewGuid()), CancellationToken.None), Is.True);

            await m_store.RevokeAsync(m_alice.Id, CancellationToken.None);

            Assert.That(await m_messenger.AvatarToPhoneAsync(new SavedIm(m_bob.Id, "Bob Builder", m_alice.Id, 0, false, "two", Guid.NewGuid()), CancellationToken.None), Is.False);
            await m_messenger.HandleStanzaAsync(PhoneStanza("message", "a-abc12345@" + Domain, "bob.builder@" + Component, "hello"));
            await m_messenger.WhenIdleAsync();
            Assert.That(m_region.Messages, Is.Empty);
        }

        // ---- the log -------------------------------------------------------------------------------------------------------------------------

        [Test]
        public async Task AFullPairingFlowLogsNoTokenNoNameNoAccountNoPasswordAndNoLink()
        {
            using (LogCapture log = new LogCapture())
            {
                await Say("phone");
                string account = m_store.LinkOf(m_alice.Id).Account;
                await m_messenger.HandleStanzaAsync(PhoneStanza("message", account + "@" + Domain + "/x", m_service.Id + "@" + Component));
                await m_messenger.WhenIdleAsync();
                m_api.Throw = new HttpRequestException("failed for pa55word-of-the-invite-account " + Token);
                await Say("unlink");
                await Say("phone");

                string text = log.Text();
                foreach (string secret in new[] { Token, "pa55word", "Alice", "Liddell", "Phone Relay", account, "phone.example.test", "invites@" })
                    Assert.That(text, Does.Not.Contain(secret), "the log holds " + secret);
            }
        }
    }
}

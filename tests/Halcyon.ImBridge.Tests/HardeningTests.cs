using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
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
    /// The fixes of the fresh-context review of session B (brief 41, branch brief41-b-fixes): a rate-limit race that could let one new recipient through, a muted sender dropped silently, the
    /// limits on <c>status</c>, <c>unlink</c> and <c>help</c> and on avatar-to-phone messages, the bounded per-key queue, contact addresses that are unique and stable, and the start-up
    /// warning for an admin API with no shared store.
    /// </summary>
    [TestFixture]
    public class HardeningTests
    {
        private const string Domain = "example.test";
        private const string Component = "avatars.example.test";
        private const string PhoneAccount = "a-abc12345";

        private FakeGrid m_grid;
        private FakeImStore m_store;
        private GridClient m_client;
        private ManualTimeProvider m_clock;
        private ConcurrentQueue<XElement> m_sent;
        private BridgeMessenger m_messenger;
        private FakeRegion m_region;
        private FakeGrid.FakeUser m_alice, m_bob, m_service;
        private ImBridgeSettings m_settings;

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
            m_store.AddActiveLink(m_alice.Id, PhoneAccount);
            m_settings = new ImBridgeSettings { XmppDomain = Domain, XmppComponentDomain = Component, ServiceAvatarId = m_service.Id.ToString() };
            Build(m_settings);
        }

        private void Build(ImBridgeSettings settings)
        {
            m_messenger = new BridgeMessenger(settings, m_store, m_client, stanza =>
            {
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

        private XElement[] Sent { get { return m_sent.ToArray(); } }

        private static SavedIm Saved(FakeGrid.FakeUser from, Guid to, string text)
        {
            return new SavedIm(from.Id, from.First + " " + from.Last, to, 0, false, text, Guid.NewGuid());
        }

        private SavedIm Command(string text)
        {
            return new SavedIm(m_alice.Id, "Alice Liddell", m_service.Id, 0, false, text, Guid.NewGuid());
        }

        private static XElement Phone(string to, string body)
        {
            XNamespace ns = Stanzas.Component;
            return new XElement(ns + "message", new XAttribute("from", PhoneAccount + "@" + Domain + "/phone"), new XAttribute("to", to), new XAttribute("type", "chat"), new XElement(ns + "body", body));
        }

        private async Task FromPhone(string to, string body)
        {
            await m_messenger.HandleStanzaAsync(Phone(to, body));
            await m_messenger.WhenIdleAsync();
        }

        // ---- item 2: count first, mark after, a race double-counts and never lets one through -----------------------------------------------

        /// <summary>Counters that hold every caller at the question "is this recipient known?" until two have asked, so the two cannot be told apart by who was first.</summary>
        private sealed class GatedCounters : IRateCounters
        {
            private readonly MemoryRateCounters m_inner;
            private readonly TaskCompletionSource m_gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            private int m_asked;

            public GatedCounters(TimeProvider time)
            {
                m_inner = new MemoryRateCounters(time);
            }

            public Task<bool> TryCountAsync(string key, TimeSpan window, int limit, CancellationToken cancellationToken)
            {
                return m_inner.TryCountAsync(key, window, limit, cancellationToken);
            }

            public async Task<bool> IsMarkedAsync(string key, CancellationToken cancellationToken)
            {
                if (Interlocked.Increment(ref m_asked) == 2)
                    m_gate.TrySetResult();
                await m_gate.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
                return await m_inner.IsMarkedAsync(key, cancellationToken);
            }

            public Task MarkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken)
            {
                return m_inner.MarkAsync(key, lifetime, cancellationToken);
            }

            public Task<bool> TryMarkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken)
            {
                return m_inner.TryMarkAsync(key, lifetime, cancellationToken);
            }

            public Task ForgetAsync(string key, CancellationToken cancellationToken)
            {
                return m_inner.ForgetAsync(key, cancellationToken);
            }
        }

        [Test]
        public async Task TwoCopiesAskingAboutTheSameNewRecipientAtOnceNeverLetMoreThanTheHourAllowsThrough()
        {
            GatedCounters counters = new GatedCounters(m_clock);
            ImBridgeSettings settings = new ImBridgeSettings { NewRecipientsPerHour = 1 };
            RateLimits copyA = new RateLimits(settings, counters), copyB = new RateLimits(settings, counters);
            Guid recipient = Guid.NewGuid();

            bool[] results = await Task.WhenAll(copyA.TryRecipientAsync("a-abc12345", recipient, CancellationToken.None), copyB.TryRecipientAsync("a-abc12345", recipient, CancellationToken.None));

            Assert.That(results.Count(r => r), Is.EqualTo(1), "a race counts twice and refuses the second: it never lets two through for a limit of one");
        }

        [Test]
        public async Task ARefusedNewRecipientIsNeverMarkedKnown()
        {
            MemoryRateCounters counters = new MemoryRateCounters(m_clock);
            RateLimits limits = new RateLimits(new ImBridgeSettings { NewRecipientsPerHour = 1 }, counters);
            Guid first = Guid.NewGuid(), second = Guid.NewGuid();

            Assert.That(await limits.TryRecipientAsync("a-abc12345", first, CancellationToken.None), Is.True);
            Assert.That(await limits.TryRecipientAsync("a-abc12345", second, CancellationToken.None), Is.False);

            Assert.That(await counters.IsMarkedAsync("k-a-abc12345-" + second.ToString("N"), CancellationToken.None), Is.False);
            Assert.That(await counters.IsMarkedAsync("k-a-abc12345-" + first.ToString("N"), CancellationToken.None), Is.True);
        }

        // ---- item 3: a muted sender is dropped silently, as the region does -----------------------------------------------------------------

        [Test]
        public async Task APhonesMessageToAnAvatarWhoMutedItGetsNoReplyAtAll()
        {
            FakeGrid.FakeUser dave = m_grid.AddUser("Dave", "Muter");
            m_grid.Agents[dave.Id] = (true, 5);
            m_store.Mutes.Add((dave.Id, m_alice.Id));

            await FromPhone("dave.muter@" + Component, "please?");

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Sent, Is.Empty, "no \"Not delivered.\": the region tells a muted sender nothing either");
        }

        [Test]
        public async Task AnImForALinkedAvatarWhoMutedTheSenderIsDroppedSilentlyAndTheRegionSeesItAsSaved()
        {
            m_store.Mutes.Add((m_alice.Id, m_bob.Id));

            bool taken = await m_messenger.AvatarToPhoneAsync(Saved(m_bob, m_alice.Id, "psst"), CancellationToken.None);

            Assert.That(taken, Is.True, "answered as for any avatar with a phone: nothing tells the sender about the mute");
            Assert.That(Sent, Is.Empty);
        }

        // ---- item 5: limits on the cheap commands and on avatar-to-phone messages, a bounded queue --------------------------------------------

        [Test]
        public async Task TheTwentyFirstStatusInAMinuteGetsNoReplyAndTheNextMinuteStartsAgain()
        {
            for (int i = 0; i < 25; i++)
                m_messenger.TryAcceptCommand(Command(i % 3 == 0 ? "status" : i % 3 == 1 ? "help" : "unlink"), "10.0.0.7");
            await m_messenger.WhenIdleAsync();

            Assert.That(m_region.Messages.Count(m => (string)m["to_agent_id"] == m_alice.Id.ToString()), Is.EqualTo(20), "twenty a minute per avatar, the rest dropped without a reply");

            m_clock.Advance(TimeSpan.FromSeconds(61));
            m_messenger.TryAcceptCommand(Command("status"), "10.0.0.7");
            await m_messenger.WhenIdleAsync();
            Assert.That(m_region.Messages.Count(m => (string)m["to_agent_id"] == m_alice.Id.ToString()), Is.EqualTo(21));
        }

        [Test]
        public async Task OneSenderCanSendAPhoneAtMostThirtyImsAMinuteAndTheRestAreDroppedSilently()
        {
            int taken = 0;
            for (int i = 0; i < 40; i++)
            {
                if (await m_messenger.AvatarToPhoneAsync(Saved(m_bob, m_alice.Id, "m" + i), CancellationToken.None))
                    taken++;
            }

            Assert.That(Sent.Count(s => s.Name.LocalName == "message"), Is.EqualTo(30));
            Assert.That(taken, Is.EqualTo(40), "a dropped message is answered as saved: the sender learns nothing");

            m_clock.Advance(TimeSpan.FromSeconds(61));
            Assert.That(await m_messenger.AvatarToPhoneAsync(Saved(m_bob, m_alice.Id, "later"), CancellationToken.None), Is.True);
            Assert.That(Sent.Count(s => s.Name.LocalName == "message"), Is.EqualTo(31));
        }

        [Test]
        public async Task OnePhoneCanBeSentAtMostOneHundredAndTwentyImsAMinuteBySendersTogether()
        {
            ImBridgeSettings settings = new ImBridgeSettings
            {
                XmppDomain = Domain, XmppComponentDomain = Component, ServiceAvatarId = m_service.Id.ToString(), InboundRatePerPairPerMinute = 1000, InboundRatePerRecipientPerMinute = 120,
            };
            Build(settings);
            FakeGrid.FakeUser[] senders = Enumerable.Range(0, 6).Select(i => m_grid.AddUser("Sender", "N" + i)).ToArray();
            foreach (FakeGrid.FakeUser s in senders)
                m_store.Accounts[s.Id] = new AccountInfo(s.Id, s.First, s.Last, false);

            for (int i = 0; i < 150; i++)
                await m_messenger.AvatarToPhoneAsync(Saved(senders[i % senders.Length], m_alice.Id, "m" + i), CancellationToken.None);

            Assert.That(Sent.Count(s => s.Name.LocalName == "message"), Is.EqualTo(120));
        }

        [Test]
        public async Task DroppedMessagesAreCountedInOneLogLineAMinuteWithNoNameAndNoText()
        {
            using (LogCapture log = new LogCapture())
            {
                for (int i = 0; i < 100; i++)
                    await m_messenger.AvatarToPhoneAsync(Saved(m_bob, m_alice.Id, "secret text " + i), CancellationToken.None);
                string first = log.Text();
                Assert.That(first.Split('\n').Count(l => l.Contains("dropped by the rate limit")), Is.EqualTo(1));

                m_clock.Advance(TimeSpan.FromSeconds(61));
                for (int i = 0; i < 40; i++)
                    await m_messenger.AvatarToPhoneAsync(Saved(m_bob, m_alice.Id, "secret text " + i), CancellationToken.None);

                string text = log.Text();
                Assert.That(text.Split('\n').Count(l => l.Contains("dropped by the rate limit")), Is.EqualTo(2), "one a minute at most");
                Assert.That(text, Does.Not.Contain("secret text").And.Not.Contain("Bob").And.Not.Contain("Builder"));
            }
        }

        [Test]
        public async Task ASerialQueueKeepsAtMostFiftyWaitingPerKeyDropsTheOldestAndLogsOnceByLabel()
        {
            SerialQueue queue = new SerialQueue("[IM BRIDGE] test work failed", maxPending: 50);
            TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            List<int> ran = new List<int>();
            Guid avatar = Guid.NewGuid();

            using (LogCapture log = new LogCapture())
            {
                queue.Enqueue("k", async () =>
                {
                    started.SetResult();
                    await release.Task;
                    lock (ran)
                        ran.Add(-1);
                }, avatar.ToString());
                await started.Task;
                for (int i = 0; i < 60; i++)
                {
                    int n = i;
                    queue.Enqueue("k", () =>
                    {
                        lock (ran)
                            ran.Add(n);
                        return Task.CompletedTask;
                    }, avatar.ToString());
                }

                release.SetResult();
                await queue.WhenIdleAsync();

                Assert.That(ran.First(), Is.EqualTo(-1), "the one running when the queue filled finishes");
                Assert.That(ran.Skip(1), Is.EqualTo(Enumerable.Range(10, 50)), "the 50 newest waited; the 10 oldest were dropped, in order");
                string[] lines = log.Text().Split('\n').Where(l => l.Contains("dropped")).ToArray();
                Assert.That(lines, Has.Length.EqualTo(1));
                Assert.That(lines[0], Does.Contain(avatar.ToString()).And.Contain("10"));
            }
        }

        [Test]
        public async Task AnotherKeyIsNotHeldUpByAFullQueue()
        {
            SerialQueue queue = new SerialQueue("[IM BRIDGE] test work failed", maxPending: 2);
            TaskCompletionSource release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool otherRan = false;
            queue.Enqueue("slow", () => release.Task, "x");
            queue.Enqueue("other", () =>
            {
                otherRan = true;
                return Task.CompletedTask;
            }, "y");

            await Task.Delay(200);
            Assert.That(otherRan, Is.True);
            release.SetResult();
            await queue.WhenIdleAsync();
        }

        // ---- item 8: contact addresses are unique and stable ------------------------------------------------------------------------------------

        [Test]
        public void ANameWithAStrippedCharacterGetsTheAvatarIdAndANameWithoutOneStaysReadable()
        {
            Guid zoe = Guid.NewGuid(), zo = Guid.NewGuid();

            string withAccent = m_messenger.ContactAddress("Zoë Ley", zoe);
            string plain = m_messenger.ContactAddress("Zo Ley", zo);

            Assert.That(withAccent, Is.EqualTo(zoe.ToString("D") + "@" + Component), "stripping 'ë' made 'zo.ley': the id is the only address that can be resolved back");
            Assert.That(plain, Is.EqualTo("zo.ley@" + Component));
            Assert.That(withAccent, Is.Not.EqualTo(plain));
        }

        [Test]
        public void ANameWithADotInAWordGetsAShortStableHashOfTheIdSoTwoReadingsOfOneAddressDiffer()
        {
            Guid a = Guid.Parse("11111111-2222-3333-4444-555555555555"), b = Guid.Parse("66666666-7777-8888-9999-000000000000");

            string first = m_messenger.ContactAddress("A.B C", a);
            string second = m_messenger.ContactAddress("A B.C", b);

            Assert.That(first, Does.Match("^a\\.b\\.c-[a-z2-7]{4}@" + Component.Replace(".", "\\.") + "$"));
            Assert.That(second, Does.Match("^a\\.b\\.c-[a-z2-7]{4}@" + Component.Replace(".", "\\.") + "$"));
            Assert.That(first, Is.Not.EqualTo(second));
            Assert.That(m_messenger.ContactAddress("A.B C", a), Is.EqualTo(first), "stable: the same avatar, the same address, every time");
            Assert.That(m_messenger.ContactAddress("Bob Builder", a), Is.EqualTo("bob.builder@" + Component), "an ordinary name has no suffix");
        }

        [Test]
        public async Task ARepliesToEachOfTheTwoContactsOfASharedReadingReachTheRightAvatar()
        {
            FakeGrid.FakeUser one = m_grid.AddUser("A.B", "C"), two = m_grid.AddUser("A", "B.C");
            m_grid.Agents[one.Id] = (true, 5);
            m_grid.Agents[two.Id] = (true, 5);
            await m_messenger.AvatarToPhoneAsync(Saved(one, m_alice.Id, "from one"), CancellationToken.None);
            await m_messenger.AvatarToPhoneAsync(Saved(two, m_alice.Id, "from two"), CancellationToken.None);
            string[] contacts = Sent.Where(s => s.Name.LocalName == "message").Select(s => Stanzas.LocalOf((string)s.Attribute("from"))).ToArray();
            Assert.That(contacts, Has.Length.EqualTo(2));
            Assert.That(contacts[0], Is.Not.EqualTo(contacts[1]));

            await FromPhone(contacts[0] + "@" + Component, "reply one");
            await FromPhone(contacts[1] + "@" + Component, "reply two");

            Assert.That(m_region.Messages.Where(m => (string)m["to_agent_id"] == one.Id.ToString()).Select(m => (string)m["message"]), Is.EqualTo(new[] { "reply one" }));
            Assert.That(m_region.Messages.Where(m => (string)m["to_agent_id"] == two.Id.ToString()).Select(m => (string)m["message"]), Is.EqualTo(new[] { "reply two" }));
        }

        [Test]
        public async Task AnAccentedNameIsAnsweredThroughItsIdContactAndAnOrdinaryTypedAddressStillWorks()
        {
            FakeGrid.FakeUser zoe = m_grid.AddUser("Zoë", "Ley");
            m_grid.Agents[zoe.Id] = (true, 5);
            await m_messenger.AvatarToPhoneAsync(Saved(zoe, m_alice.Id, "hello"), CancellationToken.None);
            string contact = Stanzas.LocalOf((string)Sent.Last(s => s.Name.LocalName == "message").Attribute("from"));

            await FromPhone(contact + "@" + Component, "hi Zoë");
            await FromPhone("bob.builder@" + Component, "hi Bob");

            Assert.That(m_region.Messages.Where(m => (string)m["to_agent_id"] == zoe.Id.ToString()).Select(m => (string)m["message"]), Is.EqualTo(new[] { "hi Zoë" }));
            Assert.That(m_region.Messages.Any(m => (string)m["to_agent_id"] == m_bob.Id.ToString()), Is.True);
        }

        [Test]
        public async Task AContactWithTheRightNameButTheWrongSuffixIsNoOnes()
        {
            FakeGrid.FakeUser dotted = m_grid.AddUser("A.B", "C");
            m_grid.Agents[dotted.Id] = (true, 5);

            await FromPhone("a.b.c-aaaa@" + Component, "who?");

            Assert.That(m_region.Messages, Is.Empty);
            Assert.That(Sent.Single().Element("body").Value, Does.Contain("no avatar").IgnoreCase);
        }

        // ---- item 6: the start-up warning ------------------------------------------------------------------------------------------------------

        [Test]
        public void AnAdminApiWithNoSharedStoreIsWarnedAboutAndOneWithAStoreOrNoAdminApiIsNot()
        {
            ImBridgeSettings none = new ImBridgeSettings();
            ImBridgeSettings shared = new ImBridgeSettings { SharedStore = new Halcyon.SharedStore.SharedStoreSettings { Connection = "valkey:6379" } };
            Dictionary<string, string> on = new Dictionary<string, string> { ["HALCYON__ADMINAPI__ENABLED"] = "true" };
            Dictionary<string, string> memory = new Dictionary<string, string> { ["HALCYON__ADMINAPI__ENABLED"] = "TRUE", ["HALCYON__ADMINAPI__TOKEN_STORE"] = "memory" };

            string warning = ImBridgeService.AdminApiWarning(none, on);
            Assert.That(warning, Does.Contain("[SharedStore]").And.Contain("401"));
            Assert.That(ImBridgeService.AdminApiWarning(shared, on), Is.Null);
            Assert.That(ImBridgeService.AdminApiWarning(shared, memory), Is.Not.Null, "a store is configured but the tokens are forced into memory");
            Assert.That(ImBridgeService.AdminApiWarning(none, new Dictionary<string, string>()), Is.Null, "the admin API is off");
            Assert.That(ImBridgeService.AdminApiWarning(none, new Dictionary<string, string> { ["HALCYON__ADMINAPI__ENABLED"] = "false" }), Is.Null);
        }

        [Test]
        public void TheNewRateSettingsHaveTheirDefaultsAndRanges()
        {
            ImBridgeSettings defaults = new ImBridgeSettings();
            Assert.That((defaults.CommandRatePerMinute, defaults.InboundRatePerPairPerMinute, defaults.InboundRatePerRecipientPerMinute), Is.EqualTo((20, 30, 120)));

            ImBridgeSettings bad = new ImBridgeSettings { CommandRatePerMinute = 0, InboundRatePerPairPerMinute = 100000, InboundRatePerRecipientPerMinute = 0 };
            Assert.That(bad.Problems().Count(p => p.Contains("command_rate_per_minute") || p.Contains("inbound_rate_per_pair_per_minute") || p.Contains("inbound_rate_per_recipient_per_minute")), Is.EqualTo(3));
        }
    }
}

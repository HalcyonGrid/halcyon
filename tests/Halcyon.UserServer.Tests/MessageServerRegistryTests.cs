using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.SharedStore;
using NUnit.Framework;
using Halcyon.Framework.Servers;
using Halcyon.Grid.UserServer.Modules;

namespace Halcyon.UserServer.Tests
{
    /// <summary>A store that can be made unreachable, counts its reads, and runs a hook while a read is in flight.</summary>
    internal sealed class SwitchableStore : IMessageServerStore
    {
        private readonly IMessageServerStore m_inner;

        public SwitchableStore(IMessageServerStore inner)
        {
            m_inner = inner;
        }

        public bool Down;

        /// <summary>Runs when a call is about to fail because the store is down: a store that takes its time to fail.</summary>
        public Action BeforeFailing;
        public int Lists;
        public int Writes;

        /// <summary>Runs after a read has taken its answer from the store and before it returns it.</summary>
        public Action WhileReading;

        public void Put(MessageServerInfo server, TimeSpan lease)
        {
            Writes++;
            if (Down)
                throw new SharedStoreUnavailableException();
            m_inner.Put(server, lease);
        }

        public void Remove(string uri)
        {
            Writes++;
            if (Down)
                throw new SharedStoreUnavailableException();
            m_inner.Remove(uri);
        }

        public IReadOnlyList<MessageServerInfo> ListLive()
        {
            Lists++;
            if (Down)
            {
                BeforeFailing?.Invoke();
                throw new SharedStoreUnavailableException();
            }
            IReadOnlyList<MessageServerInfo> answer = m_inner.ListLive();
            WhileReading?.Invoke();
            return answer;
        }
    }

    /// <summary>
    /// The list of messaging servers a copy of the user server sends its notices to (brief 35 stage 3, ADR 0032 point 4, ADR 0034): the bounds are tested with a clock the test moves and
    /// two copies (two registries) over one store, which is how two user servers over one Valkey behave.
    /// </summary>
    [TestFixture]
    public sealed class MessageServerRegistryTests
    {
        private static readonly TimeSpan Lease = TimeSpan.FromSeconds(180);
        private static readonly TimeSpan Cache = TimeSpan.FromSeconds(5);

        private ManualTimeProvider m_time;
        private MemoryMessageServerStore m_shared;
        private SwitchableStore m_storeA, m_storeB;
        private MessageServerRegistry m_a, m_b;

        [SetUp]
        public void TwoCopiesOverOneStore()
        {
            m_time = new ManualTimeProvider();
            m_shared = new MemoryMessageServerStore(m_time);
            m_storeA = new SwitchableStore(m_shared);
            m_storeB = new SwitchableStore(m_shared);
            m_a = new MessageServerRegistry(m_storeA, Lease, Cache, m_time);
            m_b = new MessageServerRegistry(m_storeB, Lease, Cache, m_time);
        }

        internal static MessageServerInfo Server(string name)
        {
            return new MessageServerInfo { URI = "http://msg-" + name + ".example:8006", sendkey = "send-secret-" + name, recvkey = "recv-secret-" + name };
        }

        private static string[] Uris(IEnumerable<MessageServerInfo> list)
        {
            return list.Select(s => s.URI).OrderBy(u => u, StringComparer.Ordinal).ToArray();
        }

        // ---- what a registration may hold ----

        [Test]
        public void ARegisteredServerIsListedWithItsKeysAndADeregisteredOneIsNot()
        {
            Assert.That(m_a.Register(Server("one")), Is.EqualTo(RegistryOutcome.Done));
            Assert.That(m_a.Register(Server("two")), Is.EqualTo(RegistryOutcome.Done));

            IReadOnlyList<MessageServerInfo> list = m_a.Current();
            Assert.That(Uris(list), Is.EqualTo(new[] { Server("one").URI, Server("two").URI }));
            MessageServerInfo one = list.Single(s => s.URI == Server("one").URI);
            Assert.That(one.sendkey, Is.EqualTo("send-secret-one"));
            Assert.That(one.recvkey, Is.EqualTo("recv-secret-one"));

            Assert.That(m_a.Deregister(Server("one").URI), Is.EqualTo(RegistryOutcome.Done));
            Assert.That(Uris(m_a.Current()), Is.EqualTo(new[] { Server("two").URI }));
        }

        [Test]
        public void ARegistrationForTheSameUriReplacesItsKeysAndIsNotASecondServer()
        {
            m_a.Register(Server("one"));
            MessageServerInfo changed = Server("one");
            changed.sendkey = "rotated-send";
            changed.recvkey = "rotated-recv";

            m_a.Register(changed);

            IReadOnlyList<MessageServerInfo> list = m_a.Current();
            Assert.That(list, Has.Count.EqualTo(1));
            Assert.That(list[0].sendkey, Is.EqualTo("rotated-send"));
        }

        [Test]
        public void DeregisteringAnUnknownServerIsDoneAndChangesNothing()
        {
            m_a.Register(Server("one"));

            Assert.That(m_a.Deregister("http://nobody.example:1"), Is.EqualTo(RegistryOutcome.Done));
            Assert.That(m_a.Current(), Has.Count.EqualTo(1));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("msg.example:8006")]
        [TestCase("/relative")]
        [TestCase("ftp://msg.example/")]
        [TestCase("file:///etc/passwd")]
        [TestCase("http://msg.example:8006/ with space")]
        [TestCase("http://msg.example:8006/\nline")]
        [TestCase("http://user:password@msg.example:8006/")]
        public void AUriThatIsNotAPlainHttpOrHttpsAddressIsRefusedAndNothingIsWritten(string uri)
        {
            MessageServerInfo bad = Server("bad");
            bad.URI = uri;

            Assert.That(m_a.Register(bad), Is.EqualTo(RegistryOutcome.Invalid));

            Assert.That(m_storeA.Writes, Is.EqualTo(0));
            Assert.That(m_a.Current(), Is.Empty);
        }

        [Test]
        public void AUriOver256CharactersAndKeysThatAreMissingOrOver256AreRefused()
        {
            MessageServerInfo longUri = Server("long");
            longUri.URI = "http://msg.example/" + new string('a', 250);
            MessageServerInfo noSendKey = Server("nosend");
            noSendKey.sendkey = null;
            MessageServerInfo noRecvKey = Server("norecv");
            noRecvKey.recvkey = null;
            MessageServerInfo longKey = Server("longkey");
            longKey.recvkey = new string('k', 257);

            foreach (MessageServerInfo bad in new[] { longUri, noSendKey, noRecvKey, longKey })
                Assert.That(m_a.Register(bad), Is.EqualTo(RegistryOutcome.Invalid), bad.URI);

            MessageServerInfo atTheLimit = Server("limit");
            atTheLimit.URI = "http://msg.example/" + new string('a', 256 - "http://msg.example/".Length);
            atTheLimit.sendkey = new string('s', 256);
            atTheLimit.recvkey = new string('r', 256);
            Assert.That(m_a.Register(atTheLimit), Is.EqualTo(RegistryOutcome.Done), "256 characters is allowed");
            Assert.That(m_storeA.Writes, Is.EqualTo(1));
        }

        [TestCase("")]
        [TestCase(null)]
        public void AnEmptyKeyIsRefusedWhichIsWhatAnUnconfiguredMessagingServerSends(string key)
        {
            MessageServerInfo noRecv = Server("norecv");
            noRecv.recvkey = key;
            MessageServerInfo noSend = Server("nosend");
            noSend.sendkey = key;

            Assert.That(m_a.Register(noRecv), Is.EqualTo(RegistryOutcome.Invalid));
            Assert.That(m_a.Register(noSend), Is.EqualTo(RegistryOutcome.Invalid));
            Assert.That(m_storeA.Writes, Is.EqualTo(0));
        }

        [Test]
        public void ARegistrationThatWouldNotFitTheStoresValueLimitIsInvalidNotAnException()
        {
            // 256 three-byte characters in each key: 1,536 bytes of keys alone, over the 1,536 byte limit with the address and the JSON around them.
            MessageServerInfo big = Server("big");
            big.sendkey = new string('€', 256);
            big.recvkey = new string('€', 256);

            Assert.That(MessageServerRules.Check(big), Is.Not.Null);
            Assert.That(m_a.Register(big), Is.EqualTo(RegistryOutcome.Invalid));
        }

        [Test]
        public void KeysWithQuotesAndBackslashesAndAccentsAreStillAcceptedAtTheirFullLength()
        {
            MessageServerInfo odd = Server("odd");
            odd.sendkey = new string('"', 256);
            odd.recvkey = new string('\\', 128) + new string('é', 128);

            Assert.That(MessageServerRules.Check(odd), Is.Null, "the limit counts the stored bytes, with the escaping the store really uses");
            Assert.That(m_a.Register(odd), Is.EqualTo(RegistryOutcome.Done));
        }

        [Test]
        public void TheIdOfAServerIs32HexDigitsOfTheSha256OfItsUriAndNoTwoUrisShareOne()
        {
            string id = MessageServerRules.IdOf("http://msg.example:8006");

            Assert.That(id, Does.Match("^[0-9a-f]{32}$"));
            Assert.That(id, Is.EqualTo(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("http://msg.example:8006"))).ToLowerInvariant().Substring(0, 32)));
            Assert.That(MessageServerRules.IdOf("http://msg.example:8007"), Is.Not.EqualTo(id));
        }

        // ---- the lease ----

        [Test]
        public void AServerStaysFor180SecondsAfterItsLastRegistrationAndNotOneMore()
        {
            m_a.Register(Server("one"));

            m_time.Advance(TimeSpan.FromSeconds(179));
            // A fresh registry, so the cache is not what answers.
            MessageServerRegistry late = new MessageServerRegistry(m_shared, Lease, Cache, m_time);
            Assert.That(late.Current(), Has.Count.EqualTo(1), "179 s after the last registration");

            m_time.Advance(TimeSpan.FromSeconds(1));
            late = new MessageServerRegistry(m_shared, Lease, Cache, m_time);
            Assert.That(late.Current(), Is.Empty, "180 s after it: a messaging server that stopped renewing has fallen out");
        }

        [Test]
        public void ARenewalEveryMinuteKeepsAServerForever()
        {
            for (int minute = 0; minute < 10; minute++)
            {
                m_a.Register(Server("one"));
                m_time.Advance(TimeSpan.FromSeconds(60));
            }

            Assert.That(m_b.Current(), Has.Count.EqualTo(1));
        }

        [Test]
        public void AtMost64ServersAreListed()
        {
            for (int i = 0; i < 70; i++)
                m_a.Register(Server("n" + i));

            Assert.That(m_b.Current(), Has.Count.EqualTo(MessageServerRules.MaxServers));
        }

        // ---- the five-second bound between copies ----

        [Test]
        public void AServerRegisteredThroughOneCopyIsSeenByAnotherThatHadReadTheListWithinTheCacheLifeAndNotBefore()
        {
            Assert.That(m_b.Current(), Is.Empty, "B reads the empty list and caches it");

            m_a.Register(Server("one"));

            m_time.Advance(TimeSpan.FromSeconds(4.999));
            Assert.That(m_b.Current(), Is.Empty, "4.999 s after B's read, still the cached list");
            m_time.Advance(TimeSpan.FromSeconds(0.001));
            Assert.That(Uris(m_b.Current()), Is.EqualTo(new[] { Server("one").URI }), "at 5 s B reads again and sends the notice to the new server");
        }

        [Test]
        public void ADeregistrationThroughOneCopyIsSeenByAnotherWithinTheCacheLife()
        {
            m_a.Register(Server("one"));
            Assert.That(m_b.Current(), Has.Count.EqualTo(1));

            m_a.Deregister(Server("one").URI);

            m_time.Advance(TimeSpan.FromSeconds(4.999));
            Assert.That(m_b.Current(), Has.Count.EqualTo(1), "4.999 s: B still has it (one more notice to a server that has stopped, which is harmless)");
            m_time.Advance(TimeSpan.FromSeconds(0.001));
            Assert.That(m_b.Current(), Is.Empty);
        }

        [Test]
        public void TheCopyThatTookTheWriteSeesItAtOnce()
        {
            Assert.That(m_a.Current(), Is.Empty);

            m_a.Register(Server("one"));
            Assert.That(m_a.Current(), Has.Count.EqualTo(1), "its own cache was cleared by the write");

            m_a.Deregister(Server("one").URI);
            Assert.That(m_a.Current(), Is.Empty);
        }

        [Test]
        public void TheStoreIsReadOncePerCacheLifeHoweverManyNoticesAreSent()
        {
            m_a.Register(Server("one"));
            m_storeA.Lists = 0;

            for (int i = 0; i < 100; i++)
                m_a.Current();
            Assert.That(m_storeA.Lists, Is.EqualTo(1), "100 notices inside one cache life");

            m_time.Advance(Cache);
            for (int i = 0; i < 100; i++)
                m_a.Current();
            Assert.That(m_storeA.Lists, Is.EqualTo(2));
        }

        [Test]
        public void ACacheLifeOfZeroReadsTheStoreEveryTime()
        {
            MessageServerRegistry none = new MessageServerRegistry(m_storeA, Lease, TimeSpan.Zero, m_time);
            none.Register(Server("one"));
            m_storeA.Lists = 0;

            none.Current();
            none.Current();

            Assert.That(m_storeA.Lists, Is.EqualTo(2));
        }

        [Test]
        public void AListAlreadyHandedOutIsNotChangedByALaterWrite()
        {
            m_a.Register(Server("one"));
            IReadOnlyList<MessageServerInfo> handedOut = m_a.Current();

            m_a.Register(Server("two"));

            Assert.That(handedOut, Has.Count.EqualTo(1), "a notice loop in progress sees the list it started with");
            Assert.That(m_a.Current(), Has.Count.EqualTo(2));
        }

        [Test]
        public void ARegistrationThatFinishesWhileAReadIsInFlightIsNotHiddenByThatReadsOlderAnswer()
        {
            m_a.Register(Server("one"));
            m_time.Advance(Cache);
            bool once = false;
            m_storeA.WhileReading = () =>
            {
                if (once)
                    return;
                once = true;
                // The read has the list [one]; another request registers two and finishes before the read returns.
                m_a.Register(Server("two"));
            };

            m_a.Current();
            m_storeA.WhileReading = null;

            Assert.That(Uris(m_a.Current()), Is.EqualTo(new[] { Server("one").URI, Server("two").URI }), "the older answer was not installed as the fresh list");
        }

        // ---- the store is unreachable ----

        [Test]
        public void WhileTheStoreIsAwayTheLastListIsUsedFor180SecondsAndThenThereIsNone()
        {
            m_a.Register(Server("one"));
            Assert.That(m_b.Current(), Has.Count.EqualTo(1), "B read the list at T0");
            m_storeB.Down = true;

            m_time.Advance(TimeSpan.FromSeconds(10));
            Assert.That(m_b.Current(), Has.Count.EqualTo(1), "10 s into the outage");
            m_time.Advance(TimeSpan.FromSeconds(169));
            Assert.That(m_b.Current(), Has.Count.EqualTo(1), "179 s after the last good read");
            m_time.Advance(TimeSpan.FromSeconds(1));
            Assert.That(m_b.Current(), Is.Empty, "180 s: notices are not sent");
        }

        [Test]
        public void ACopyThatHasNeverReadAListAndCannotReachTheStoreHasNone()
        {
            m_storeB.Down = true;

            Assert.That(m_b.Current(), Is.Empty);
        }

        [Test]
        public void WhileTheStoreIsAwayTheCopyDoesNotAskItOnEveryNotice()
        {
            m_b.Current();
            m_storeB.Down = true;
            m_time.Advance(Cache);
            m_storeB.Lists = 0;

            for (int i = 0; i < 500; i++)
                m_b.Current();

            Assert.That(m_storeB.Lists, Is.EqualTo(1), "one attempt, then none until the retry gap");
            m_time.Advance(TimeSpan.FromSeconds(3));
            m_b.Current();
            Assert.That(m_storeB.Lists, Is.EqualTo(2), "and one more after it");
        }

        [Test]
        public void TheRetryGapRunsFromTheEndOfAFailureNotFromItsStartSoAStoreThatTakes5SecondsToFailIsNotAskedAgainAtOnce()
        {
            m_b.Current();
            m_storeB.Down = true;
            m_storeB.BeforeFailing = () => m_time.Advance(TimeSpan.FromSeconds(5));
            m_time.Advance(Cache);
            m_storeB.Lists = 0;

            m_b.Current();
            m_b.Current();
            m_b.Current();

            Assert.That(m_storeB.Lists, Is.EqualTo(1), "one slow failure, then the gap: not one 5 second wait for every notice");
        }

        [Test]
        public void ARegistrationOrADeregistrationWhileTheStoreIsAwayIsUnavailableAndIsNotKeptInMemoryInstead()
        {
            m_storeA.Down = true;

            Assert.That(m_a.Register(Server("one")), Is.EqualTo(RegistryOutcome.Unavailable));
            Assert.That(m_a.Deregister(Server("one").URI), Is.EqualTo(RegistryOutcome.Unavailable));

            m_storeA.Down = false;
            Assert.That(m_a.Current(), Is.Empty, "the failed registration is not in this copy's memory: the messaging server registers again at its next renewal");
        }

        [Test]
        public void AStoreThatComesBackEmptyIsTrustedAndTheListIsHealedByTheNextRenewal()
        {
            m_a.Register(Server("one"));
            Assert.That(m_b.Current(), Has.Count.EqualTo(1));

            // The store restarted with nothing in it.
            m_shared.Clear();
            m_time.Advance(Cache);
            Assert.That(m_b.Current(), Is.Empty, "the store is the truth: nothing is registered until the servers renew");

            m_a.Register(Server("one"));
            m_time.Advance(Cache);
            Assert.That(m_b.Current(), Has.Count.EqualTo(1), "a renewal (within 60 s) restores it, and B sees it within the cache life");
        }

        [Test]
        public void AnOutageIsOneWarningAndItsEndIsOneLineAndNoUriOrKeyIsEverInALogLine()
        {
            m_a.Register(Server("one"));
            m_b.Current();
            using LogCapture log = new LogCapture();
            m_storeB.Down = true;

            for (int i = 0; i < 20; i++)
            {
                m_time.Advance(TimeSpan.FromSeconds(10));
                m_b.Current();
            }
            m_storeB.Down = false;
            m_time.Advance(TimeSpan.FromSeconds(10));
            m_b.Current();
            m_b.Register(Server("two"));
            m_b.Deregister(Server("two").URI);

            Assert.That(log.Warnings.Where(w => w.Contains("message server")).ToList(), Has.Count.EqualTo(1), "one warning for the whole outage: " + string.Join("\n", log.Warnings));
            Assert.That(log.Infos.Where(l => l.Contains("message server") && l.Contains("again")).ToList(), Has.Count.EqualTo(1));
            Assert.That(log.All, Does.Not.Contain("msg-one").And.Not.Contain("msg-two").And.Not.Contain("secret"), "no address and no key in any line");
        }

        [Test]
        public void ARegistryNeverThrowsWhateverTheStoreDoes()
        {
            m_storeA.Down = true;
            Assert.DoesNotThrow(() => m_a.Current());
            Assert.DoesNotThrow(() => m_a.Register(Server("one")));
            Assert.DoesNotThrow(() => m_a.Deregister("http://x.example"));
        }

        // ---- the store the registry stands on when there is none: this process's memory ----

        [Test]
        public void WithNoSharedStoreTheMemoryStoreServesOneCopyWithTheSameLeaseAndNoDelay()
        {
            MessageServerRegistry alone = new MessageServerRegistry(new MemoryMessageServerStore(m_time), Lease, Cache, m_time);

            alone.Register(Server("one"));
            Assert.That(alone.Current(), Has.Count.EqualTo(1), "a login right after the messaging server registered still reaches it");

            m_time.Advance(TimeSpan.FromSeconds(60));
            alone.Register(Server("one"));
            m_time.Advance(TimeSpan.FromSeconds(179));
            Assert.That(alone.Current(), Has.Count.EqualTo(1));
            m_time.Advance(TimeSpan.FromSeconds(1) + Cache);
            Assert.That(alone.Current(), Is.Empty, "the lease ended at 180 s and the copy's own 5 second cache is the last of it");
        }
    }
}

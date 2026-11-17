using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.SharedStore;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.InventoryServer.Tests
{
    /// <summary>
    /// A store several copies share, in memory, on the test's clock, that can be made to fail: the shared store as far as the
    /// registry can tell. Counts its reads, so a test can say what the store was asked.
    /// </summary>
    public sealed class SharedFakeStore : IRegistrationStore
    {
        private readonly ManualTimeProvider m_time;
        private readonly Dictionary<UUID, (UUID Agent, UUID Session, DateTimeOffset Expires)> m_rows = new Dictionary<UUID, (UUID, UUID, DateTimeOffset)>();

        public SharedFakeStore(ManualTimeProvider time)
        {
            m_time = time;
        }

        /// <summary>While true, every method throws <see cref="SharedStoreUnavailableException"/>.</summary>
        public bool Down { get; set; }

        public int Reads { get; private set; }

        public int Writes { get; private set; }

        private void Check()
        {
            if (Down)
                throw new SharedStoreUnavailableException();
        }

        public Task SetAsync(UUID capabilityId, UUID agentId, UUID secureSessionId, TimeSpan lease)
        {
            Check();
            Writes++;
            m_rows[capabilityId] = (agentId, secureSessionId, m_time.GetUtcNow() + lease);
            return Task.CompletedTask;
        }

        public Task<StoredRegistration> GetAsync(UUID capabilityId)
        {
            Check();
            Reads++;
            if (m_rows.TryGetValue(capabilityId, out var row) && row.Expires > m_time.GetUtcNow())
                return Task.FromResult(new StoredRegistration(row.Agent, row.Session, row.Expires - m_time.GetUtcNow()));
            return Task.FromResult<StoredRegistration>(null);
        }

        public Task RemoveAsync(UUID capabilityId)
        {
            Check();
            m_rows.Remove(capabilityId);
            return Task.CompletedTask;
        }

        public void Forget()
        {
            m_rows.Clear();
        }
    }

    /// <summary>
    /// The registry over a store (ADR 0034, inventory/0003 as amended): the three bounds a copy's cache gives, the soft state it
    /// keeps, and what it does while the store cannot be reached. Two copies are two registries over one <see cref="SharedFakeStore"/>.
    /// </summary>
    [TestFixture]
    public sealed class CapabilityRegistryTests
    {
        private static readonly TimeSpan Lease = TimeSpan.FromSeconds(180);
        private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

        private ManualTimeProvider m_time;
        private SharedFakeStore m_store;
        private CapabilityRegistry m_a;
        private CapabilityRegistry m_b;

        [SetUp]
        public void TwoCopies()
        {
            m_time = new ManualTimeProvider();
            m_store = new SharedFakeStore(m_time);
            m_a = new CapabilityRegistry(m_store, Lease, CacheFor, m_time);
            m_b = new CapabilityRegistry(m_store, Lease, CacheFor, m_time);
        }

        [Test]
        public async Task ARegisteredCapabilityMapsToItsAgentAndSession()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await m_a.AddAsync(cap, agent, session);

            CapabilityGrant grant = await m_a.FindAsync(cap);

            Assert.That(grant.AgentId, Is.EqualTo(agent));
            Assert.That(grant.SecureSessionId, Is.EqualTo(session));
            Assert.That(await m_a.FindAsync(UUID.Random()), Is.Null, "an unknown capability");
        }

        [Test]
        public async Task ACapabilityEndsWithItsLeaseAndARenewalExtendsItAndKeepsItsState()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await m_a.AddAsync(cap, agent, session);

            m_time.Advance(TimeSpan.FromSeconds(179));
            CapabilityGrant grant = await m_a.FindAsync(cap);
            Assert.That(grant, Is.Not.Null);
            FetchFailures failures = grant.Failures;

            await m_a.AddAsync(cap, agent, session);    // the region's renewal
            m_time.Advance(TimeSpan.FromSeconds(179));
            grant = await m_a.FindAsync(cap);
            Assert.That(grant, Is.Not.Null, "renewed 179 s ago");
            Assert.That(grant.Failures, Is.SameAs(failures), "a renewal keeps the capability's state");

            m_time.Advance(TimeSpan.FromSeconds(1));
            Assert.That(await m_a.FindAsync(cap), Is.Null, "180 s after the last ADDCAP");
        }

        [Test]
        public async Task ARegistrationForAnotherAgentOrSessionReplacesTheOldOneAndItsState()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await m_a.AddAsync(cap, agent, session);
            CapabilityGrant before = await m_a.FindAsync(cap);

            await m_a.AddAsync(cap, UUID.Random(), session);
            CapabilityGrant other = await m_a.FindAsync(cap);
            Assert.That(other.AgentId, Is.Not.EqualTo(agent));
            Assert.That(other.Failures, Is.Not.SameAs(before.Failures));
            Assert.That(other.FetchSlots, Is.Not.SameAs(before.FetchSlots));

            await m_a.AddAsync(cap, other.AgentId, UUID.Random());
            Assert.That((await m_a.FindAsync(cap)).Failures, Is.Not.SameAs(other.Failures), "another session replaces it too");
        }

        [Test]
        public async Task ARefreshFromTheStoreForTheSameAgentAndSessionKeepsTheSoftStateAndAnotherDropsIt()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await m_a.AddAsync(cap, agent, session);
            CapabilityGrant first = await m_b.FindAsync(cap);

            m_time.Advance(CacheFor);                       // B's entry is due a refresh
            CapabilityGrant refreshed = await m_b.FindAsync(cap);
            Assert.That(refreshed.Failures, Is.SameAs(first.Failures));
            Assert.That(refreshed.FetchSlots, Is.SameAs(first.FetchSlots));

            await m_a.AddAsync(cap, UUID.Random(), session); // the region re-registers it for another agent
            m_time.Advance(CacheFor);
            CapabilityGrant replaced = await m_b.FindAsync(cap);
            Assert.That(replaced.AgentId, Is.Not.EqualTo(agent));
            Assert.That(replaced.Failures, Is.Not.SameAs(first.Failures));
        }

        [Test]
        public async Task TheSoftStateIsDroppedWhenTheEntryIsRemoved()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await m_a.AddAsync(cap, agent, session);
            CapabilityGrant before = await m_a.FindAsync(cap);

            await m_a.RemoveAsync(cap);
            await m_a.AddAsync(cap, agent, session);

            Assert.That((await m_a.FindAsync(cap)).Failures, Is.Not.SameAs(before.Failures));
        }

        [Test]
        public async Task ARemovalThroughOneCopyIsHonouredByAnotherForAtMostTheCacheLifeAndNotASecondLonger()
        {
            UUID cap = UUID.Random();
            await m_a.AddAsync(cap, UUID.Random(), UUID.Random());
            Assert.That(await m_b.FindAsync(cap), Is.Not.Null, "B has read it");

            await m_a.RemoveAsync(cap);

            m_time.Advance(CacheFor - TimeSpan.FromMilliseconds(1));
            Assert.That(await m_b.FindAsync(cap), Is.Not.Null, "within the bound B may still honour it");
            m_time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.That(await m_b.FindAsync(cap), Is.Null, "registration_cache_seconds after B read it, not a moment longer");
        }

        [Test]
        public async Task ARegistrationThroughOneCopyIsHonouredByAnotherAtOnceWhenItNeverSawTheCapabilityAndWithinASecondWhenItDid()
        {
            UUID fresh = UUID.Random();
            await m_a.AddAsync(fresh, UUID.Random(), UUID.Random());
            Assert.That(await m_b.FindAsync(fresh), Is.Not.Null, "no wait at all on a copy that never saw it");

            UUID asked = UUID.Random();
            Assert.That(await m_b.FindAsync(asked), Is.Null, "B asks first: unknown, and remembered as unknown");
            await m_a.AddAsync(asked, UUID.Random(), UUID.Random());

            m_time.Advance(TimeSpan.FromMilliseconds(999));
            Assert.That(await m_b.FindAsync(asked), Is.Null, "the negative cache holds for a second");
            m_time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.That(await m_b.FindAsync(asked), Is.Not.Null, "and not a moment longer");
        }

        [Test]
        public async Task AnUnknownCapabilityAskedAgainWithinASecondCostsTheStoreNothing()
        {
            UUID cap = UUID.Random();
            await m_b.FindAsync(cap);
            int reads = m_store.Reads;

            for (int i = 0; i < 100; i++)
                await m_b.FindAsync(cap);

            Assert.That(m_store.Reads, Is.EqualTo(reads));
        }

        [Test]
        public async Task ACachedCapabilityCostsOneReadPerCacheLife()
        {
            UUID cap = UUID.Random();
            await m_a.AddAsync(cap, UUID.Random(), UUID.Random());
            await m_b.FindAsync(cap);
            int reads = m_store.Reads;

            for (int i = 0; i < 100; i++)
                await m_b.FindAsync(cap);
            Assert.That(m_store.Reads, Is.EqualTo(reads), "a busy fetch within the bound reads nothing");

            m_time.Advance(CacheFor);
            await m_b.FindAsync(cap);
            Assert.That(m_store.Reads, Is.EqualTo(reads + 1));
        }

        [Test]
        public async Task TheCopyThatTakesARemoveDropsItsOwnEntryAtOnce()
        {
            UUID cap = UUID.Random();
            await m_a.AddAsync(cap, UUID.Random(), UUID.Random());
            Assert.That(await m_a.FindAsync(cap), Is.Not.Null);

            await m_a.RemoveAsync(cap);

            Assert.That(await m_a.FindAsync(cap), Is.Null);
        }

        [Test]
        public async Task TheCacheAndTheNegativeCacheNeverExceedTheirSizes()
        {
            Assert.That(CapabilityRegistry.MaxCached, Is.EqualTo(20000));
            Assert.That(CapabilityRegistry.MaxUnknown, Is.EqualTo(2000));

            // The miss limit is lifted here: this test is about the sizes, in one fake second.
            CapabilityRegistry reader = new CapabilityRegistry(m_store, Lease, CacheFor, m_time, maxMissesPerSecond: Int32.MaxValue, maxConcurrentMisses: 64);
            for (int i = 0; i < CapabilityRegistry.MaxCached + 50; i++)
            {
                UUID cap = UUID.Random();
                await m_a.AddAsync(cap, UUID.Random(), UUID.Random());
                await reader.FindAsync(cap);
            }
            Assert.That(reader.CachedCount, Is.EqualTo(CapabilityRegistry.MaxCached), "a new entry replaces the oldest when full");

            for (int i = 0; i < CapabilityRegistry.MaxUnknown + 50; i++)
                await reader.FindAsync(UUID.Random());
            Assert.That(reader.UnknownCount, Is.EqualTo(CapabilityRegistry.MaxUnknown));
        }

        [Test]
        public async Task WithTheCacheOffEveryLookupReadsTheStore()
        {
            CapabilityRegistry uncached = new CapabilityRegistry(m_store, Lease, TimeSpan.Zero, m_time);
            UUID cap = UUID.Random();
            await uncached.AddAsync(cap, UUID.Random(), UUID.Random());
            int reads = m_store.Reads;

            await uncached.FindAsync(cap);
            await uncached.FindAsync(cap);
            await uncached.FindAsync(UUID.Random());
            await uncached.FindAsync(UUID.Random());

            Assert.That(m_store.Reads, Is.EqualTo(reads + 4));
            await m_a.RemoveAsync(cap);
            Assert.That(await uncached.FindAsync(cap), Is.Null, "a removal is seen at once");
        }

        // ----- a flood of distinct random ids (review item 2) ----------------------------------------------------------

        [Test]
        public async Task AFloodOfDistinctRandomIdsReadsTheStoreAtMostTheMissRateAndTheRestAreBusyWithoutTouchingIt()
        {
            Assert.That(CapabilityRegistry.MaxMissesPerSecond, Is.EqualTo(500));
            int reads = m_store.Reads;
            int busy = 0, unknown = 0;

            for (int i = 0; i < 2000; i++)
            {
                try
                {
                    Assert.That(await m_b.FindAsync(UUID.Random()), Is.Null);
                    unknown++;
                }
                catch (RegistryBusyException)
                {
                    busy++;
                }
            }

            Assert.That(m_store.Reads - reads, Is.EqualTo(CapabilityRegistry.MaxMissesPerSecond), "no more than the rate, in one second");
            Assert.That(unknown, Is.EqualTo(CapabilityRegistry.MaxMissesPerSecond));
            Assert.That(busy, Is.EqualTo(1500));

            m_time.Advance(TimeSpan.FromSeconds(1));
            Assert.That(await m_b.FindAsync(UUID.Random()), Is.Null, "the next second has its own allowance");
        }

        [Test]
        public async Task TheMissLimitsDoNotTouchCachedHitsOrRefreshesOfKnownCapabilities()
        {
            UUID known = UUID.Random();
            await m_a.AddAsync(known, UUID.Random(), UUID.Random());
            Assert.That(await m_b.FindAsync(known), Is.Not.Null);
            for (int i = 0; i < 2000; i++)
            {
                try { await m_b.FindAsync(UUID.Random()); } catch (RegistryBusyException) { }
            }

            Assert.That(await m_b.FindAsync(known), Is.Not.Null, "a cached hit during the flood");
            m_time.Advance(CacheFor);                                  // due for a refresh: a read of a capability this copy knows
            for (int i = 0; i < 2000; i++)
            {
                try { await m_b.FindAsync(UUID.Random()); } catch (RegistryBusyException) { }
            }
            Assert.That(await m_b.FindAsync(known), Is.Not.Null, "a refresh of a known capability is not a miss");
        }

        /// <summary>A store whose reads wait until the test lets them go, to hold reads in flight.</summary>
        private sealed class HeldStore : IRegistrationStore
        {
            private readonly TaskCompletionSource<bool> m_release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private int m_started;

            public int Started { get { return Volatile.Read(ref m_started); } }

            public void Release() { m_release.TrySetResult(true); }

            public Task SetAsync(UUID capabilityId, UUID agentId, UUID secureSessionId, TimeSpan lease) { return Task.CompletedTask; }

            public async Task<StoredRegistration> GetAsync(UUID capabilityId)
            {
                Interlocked.Increment(ref m_started);
                await m_release.Task;
                return null;
            }

            public Task RemoveAsync(UUID capabilityId) { return Task.CompletedTask; }
        }

        [Test]
        public async Task NoMoreThanTheConcurrencyCapOfMissReadsAreInFlightAndTheRestAreBusy()
        {
            Assert.That(CapabilityRegistry.MaxConcurrentMisses, Is.EqualTo(64));
            HeldStore held = new HeldStore();
            CapabilityRegistry registry = new CapabilityRegistry(held, Lease, CacheFor, m_time, maxMissesPerSecond: 100000);

            List<Task<CapabilityGrant>> calls = Enumerable.Range(0, 100).Select(_ => registry.FindAsync(UUID.Random())).ToList();
            await Task.Delay(200);

            Assert.That(held.Started, Is.EqualTo(64), "the store was asked 64 times and no more");
            Assert.That(calls.Count(c => c.IsFaulted && c.Exception.InnerException is RegistryBusyException), Is.EqualTo(36));

            held.Release();
            Assert.That(await Task.WhenAll(calls.Where(c => !c.IsFaulted)), Has.All.Null);
            Assert.That(await registry.FindAsync(UUID.Random()), Is.Null, "the slots came back");
        }

        // ----- a read in flight while this copy registers or removes the same capability (review item 4) --------------------

        /// <summary>Reads the inner store at once, then holds the answer until the test lets it go: the read has "happened", its result arrives late.</summary>
        private sealed class LateAnswerStore : IRegistrationStore
        {
            private readonly IRegistrationStore m_inner;
            private TaskCompletionSource<bool> m_gate;
            private readonly TaskCompletionSource<bool> m_read = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public LateAnswerStore(IRegistrationStore inner) { m_inner = inner; }

            /// <summary>The next read's answer is held until <see cref="Release"/>.</summary>
            public void HoldNextRead() { m_gate = m_held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }

            public Task ReadHappened { get { return m_read.Task; } }

            public void Release() { m_held.TrySetResult(true); }

            private TaskCompletionSource<bool> m_held;

            public Task SetAsync(UUID capabilityId, UUID agentId, UUID secureSessionId, TimeSpan lease) { return m_inner.SetAsync(capabilityId, agentId, secureSessionId, lease); }

            public Task RemoveAsync(UUID capabilityId) { return m_inner.RemoveAsync(capabilityId); }

            public async Task<StoredRegistration> GetAsync(UUID capabilityId)
            {
                StoredRegistration read = await m_inner.GetAsync(capabilityId);
                TaskCompletionSource<bool> gate = m_gate;
                if (gate != null)
                {
                    m_gate = null;
                    m_read.TrySetResult(true);
                    await gate.Task;
                }
                return read;
            }
        }

        [Test]
        public async Task ARemovalThatHappensWhileAReadIsInFlightIsNotUndoneWhenTheReadArrives()
        {
            LateAnswerStore late = new LateAnswerStore(m_store);
            CapabilityRegistry copy = new CapabilityRegistry(late, Lease, CacheFor, m_time);
            UUID cap = UUID.Random();
            await copy.AddAsync(cap, UUID.Random(), UUID.Random());
            m_time.Advance(CacheFor);                                   // due a refresh

            late.HoldNextRead();
            Task<CapabilityGrant> finding = copy.FindAsync(cap);        // reads the registration, which is still there
            await late.ReadHappened;
            await copy.RemoveAsync(cap);                                // the viewer logs out: REMCAP on this copy
            late.Release();
            await finding;

            Assert.That(copy.CachedCount, Is.EqualTo(0), "the late answer was not installed over the removal");
            Assert.That(await copy.FindAsync(cap), Is.Null, "and it is gone for the next request too");
        }

        [Test]
        public async Task ARegistrationForAnotherAgentThatHappensWhileAReadIsInFlightIsNotOverwrittenByTheOldAnswer()
        {
            LateAnswerStore late = new LateAnswerStore(m_store);
            CapabilityRegistry copy = new CapabilityRegistry(late, Lease, CacheFor, m_time);
            UUID cap = UUID.Random(), oldAgent = UUID.Random(), newAgent = UUID.Random(), session = UUID.Random();
            await copy.AddAsync(cap, oldAgent, session);
            m_time.Advance(CacheFor);

            late.HoldNextRead();
            Task<CapabilityGrant> finding = copy.FindAsync(cap);        // reads the old agent's registration
            await late.ReadHappened;
            await copy.AddAsync(cap, newAgent, session);                // the region re-registers it for another agent
            late.Release();
            await finding;

            CapabilityGrant now = await copy.FindAsync(cap);
            Assert.That(now.AgentId, Is.EqualTo(newAgent), "the old agent's answer did not replace the new registration in the cache");
        }

        [Test]
        public async Task AnUnknownAnswerThatArrivesAfterARegistrationDoesNotHideIt()
        {
            LateAnswerStore late = new LateAnswerStore(m_store);
            CapabilityRegistry copy = new CapabilityRegistry(late, Lease, CacheFor, m_time);
            UUID cap = UUID.Random();

            late.HoldNextRead();
            Task<CapabilityGrant> finding = copy.FindAsync(cap);        // the store has nothing yet
            await late.ReadHappened;
            await copy.AddAsync(cap, UUID.Random(), UUID.Random());
            late.Release();
            await finding;

            Assert.That(await copy.FindAsync(cap), Is.Not.Null, "the 'unknown' answer was not remembered over the registration");
        }

        // ----- while the store cannot be reached (decision 6.5) ------------------------------------------------------------

        [Test]
        public async Task ACachedCapabilityIsServedUntilItsRememberedLeaseWouldHaveEndedAndNotAfter()
        {
            UUID cap = UUID.Random();
            await m_a.AddAsync(cap, UUID.Random(), UUID.Random());
            m_time.Advance(TimeSpan.FromSeconds(60));
            Assert.That(await m_b.FindAsync(cap), Is.Not.Null, "B reads it with 120 s of lease left");

            m_store.Down = true;
            m_time.Advance(TimeSpan.FromSeconds(119));
            Assert.That(await m_b.FindAsync(cap), Is.Not.Null, "served stale: the store cannot say, and the lease has a second left");

            m_time.Advance(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => m_b.FindAsync(cap), "the lease would have ended: 503, not 404");
        }

        [Test]
        public async Task ALifetimeTheStoreReportsAboveTheLeaseIsClampedToTheLease()
        {
            // A store that answers with more than a lease (a planted key, a changed lease) must not make the stale-serving window longer.
            UUID cap = UUID.Random();
            await m_store.SetAsync(cap, UUID.Random(), UUID.Random(), TimeSpan.FromDays(300));
            Assert.That(await m_b.FindAsync(cap), Is.Not.Null);

            m_store.Down = true;
            m_time.Advance(TimeSpan.FromSeconds(179));
            Assert.That(await m_b.FindAsync(cap), Is.Not.Null, "within the lease");
            m_time.Advance(TimeSpan.FromSeconds(1));
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => m_b.FindAsync(cap), "past the lease, whatever the store said");
        }

        [Test]
        public async Task ACapabilityTheCopyNeverHadIsUnavailableNotUnknownWhileTheStoreIsDown()
        {
            m_store.Down = true;

            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => m_b.FindAsync(UUID.Random()));
        }

        [Test]
        public async Task AddAndRemoveAreUnavailableWhileTheStoreIsDownAndWriteNothingElsewhere()
        {
            UUID cap = UUID.Random();
            m_store.Down = true;

            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => m_a.AddAsync(cap, UUID.Random(), UUID.Random()));
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => m_a.RemoveAsync(cap));

            // Nothing is kept by this copy alone: the old defect was a registration only one copy held.
            m_store.Down = false;
            Assert.That(await m_a.FindAsync(cap), Is.Null);
            Assert.That(await m_b.FindAsync(cap), Is.Null);
        }

        [Test]
        public async Task ARegistrationThatAddedWhileTheStoreWasDownIsNotKeptByTheCopy()
        {
            UUID cap = UUID.Random();
            m_store.Down = true;
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => m_a.AddAsync(cap, UUID.Random(), UUID.Random()));

            // Still down: the copy has no entry to serve, so the answer is 503 and not a registration it invented.
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => m_a.FindAsync(cap));
        }

        [Test]
        public async Task AFreshOutageIsOneWarningAndItsEndOneLineAndNeitherNamesAnAgentASessionOrACapability()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await m_a.AddAsync(cap, agent, session);
            await m_b.FindAsync(cap);
            using LogCapture log = new LogCapture();

            m_store.Down = true;
            m_time.Advance(TimeSpan.FromSeconds(6));
            for (int i = 0; i < 20; i++)
            {
                await m_b.FindAsync(cap);                                                           // stale, served
                await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => m_b.FindAsync(UUID.Random()));
                await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => m_b.AddAsync(UUID.Random(), agent, session));
            }
            Assert.That(log.Warnings, Has.Count.EqualTo(1), "one warning per outage, not one per request");

            m_store.Down = false;
            await m_b.FindAsync(cap);
            await m_b.FindAsync(cap);
            Assert.That(log.Lines.Where(l => l.Contains("answers again")).ToList(), Has.Count.EqualTo(1), "one line when it ends");

            string everything = log.All;
            Assert.That(everything, Does.Not.Contain(cap.ToString()));
            Assert.That(everything, Does.Not.Contain(agent.ToString()));
            Assert.That(everything, Does.Not.Contain(session.ToString()));
        }

        [Test]
        public async Task AStoreThatComesBackEmptyIsHealedByTheNextRenewal()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await m_a.AddAsync(cap, agent, session);
            await m_b.FindAsync(cap);

            m_store.Forget();                       // the store was restarted with no data
            m_time.Advance(CacheFor);
            Assert.That(await m_b.FindAsync(cap), Is.Null, "until the region renews, a copy whose cache has expired says 404 and the viewer retries");

            await m_a.AddAsync(cap, agent, session);    // the region's renewal, within 60 s
            m_time.Advance(TimeSpan.FromSeconds(1));
            Assert.That(await m_b.FindAsync(cap), Is.Not.Null);
        }

        [Test]
        public async Task SweepForgetsOnlyEntriesWhoseLeaseHasEnded()
        {
            UUID old = UUID.Random(), young = UUID.Random();
            await m_a.AddAsync(old, UUID.Random(), UUID.Random());
            m_time.Advance(TimeSpan.FromSeconds(100));
            await m_a.AddAsync(young, UUID.Random(), UUID.Random());
            m_time.Advance(TimeSpan.FromSeconds(100));

            m_a.Sweep();

            Assert.That(m_a.CachedCount, Is.EqualTo(1));
            Assert.That(await m_a.FindAsync(young), Is.Not.Null);
        }

        [Test]
        public void AnUnreadableLeaseOrCacheLifeIsRefused()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new CapabilityRegistry(m_store, TimeSpan.Zero, CacheFor, m_time));
            Assert.Throws<ArgumentOutOfRangeException>(() => new CapabilityRegistry(m_store, Lease, TimeSpan.FromSeconds(-1), m_time));
        }
    }
}

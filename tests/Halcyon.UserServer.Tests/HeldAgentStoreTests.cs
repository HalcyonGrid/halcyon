using System;
using System.Linq;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.SharedStore;
using LibreMetaverse;
using NUnit.Framework;
using StackExchange.Redis;

namespace Halcyon.UserServer.Tests
{
    /// <summary>What every <see cref="IHeldAgentStore"/> does (ADR 0048 point 5): the same for this process's memory and for the shared store on Valkey and on Garnet.</summary>
    public abstract class HeldAgentStoreContract
    {
        protected abstract IHeldAgentStore Store { get; }

        /// <summary>Lets <paramref name="time"/> pass for the entries: a clock moved, or a real wait.</summary>
        protected abstract Task Pass(TimeSpan time);

        [Test]
        public void AListedRegionIsListedWithItsSession()
        {
            UUID agent = UUID.Random(), session = UUID.Random();

            Store.Add(agent, session, 1099511628032000UL, TimeSpan.FromSeconds(60));

            HeldRegion found = Store.List(agent).Single();
            Assert.That(found.Handle, Is.EqualTo(1099511628032000UL));
            Assert.That(found.Session, Is.EqualTo(session));
        }

        [Test]
        public void AnotherAgentsListIsNotThisOnes()
        {
            UUID agent = UUID.Random();
            Store.Add(UUID.Random(), UUID.Random(), 5, TimeSpan.FromSeconds(60));

            Assert.That(Store.List(agent), Is.Empty);
        }

        [Test]
        public void ASecondCallForTheSameRegionReplacesTheFirstAndTwoRegionsAreTwoEntries()
        {
            UUID agent = UUID.Random(), first = UUID.Random(), second = UUID.Random();
            Store.Add(agent, first, 5, TimeSpan.FromSeconds(60));
            Store.Add(agent, second, 5, TimeSpan.FromSeconds(60));
            Store.Add(agent, second, 6, TimeSpan.FromSeconds(60));

            Assert.That(Store.List(agent).Select(r => (r.Handle, r.Session)).OrderBy(r => r.Handle), Is.EqualTo(new[] { (5UL, second), (6UL, second) }));
        }

        [Test]
        public async Task AnEntryEndsAtItsLifetimeAndTheOthersStay()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            Store.Add(agent, session, 5, TimeSpan.FromSeconds(2));
            Store.Add(agent, session, 6, TimeSpan.FromSeconds(60));

            for (int i = 0; i < 40 && Store.List(agent).Any(r => r.Handle == 5); i++)
                await Pass(TimeSpan.FromMilliseconds(500));

            Assert.That(Store.List(agent).Select(r => r.Handle), Is.EqualTo(new[] { 6UL }));
        }

        [Test]
        public void RemovingASessionTakesItsEntriesAndNotAnotherSessions()
        {
            UUID agent = UUID.Random(), old = UUID.Random(), current = UUID.Random();
            Store.Add(agent, old, 5, TimeSpan.FromSeconds(60));
            Store.Add(agent, current, 6, TimeSpan.FromSeconds(60));

            Store.Remove(agent, old);

            Assert.That(Store.List(agent).Select(r => r.Handle), Is.EqualTo(new[] { 6UL }));
            Store.Remove(agent, UUID.Random());
            Store.Remove(UUID.Random(), old);
            Assert.That(Store.List(agent), Has.Count.EqualTo(1), "an unknown session or agent does nothing");
        }

        [Test]
        public void AnAgentsListHoldsAtMostSixtyFourRegions()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            for (ulong handle = 1; handle <= HeldAgentRules.MaxRegions + 5; handle++)
                Store.Add(agent, session, handle, TimeSpan.FromSeconds(60));

            Assert.That(Store.List(agent), Has.Count.EqualTo(HeldAgentRules.MaxRegions));
            Assert.That(Store.List(agent).Select(r => r.Handle), Does.Contain(1UL), "the first hops stay: a login must reach them");

            Store.Add(agent, session, 1, TimeSpan.FromSeconds(60));
            Assert.That(Store.List(agent), Has.Count.EqualTo(HeldAgentRules.MaxRegions), "a region already listed is renewed, not refused");
        }
    }

    [TestFixture]
    public sealed class MemoryHeldAgentStoreTests : HeldAgentStoreContract
    {
        private ManualTimeProvider m_time;
        private MemoryHeldAgentStore m_store;

        [SetUp]
        public void NewStore()
        {
            m_time = new ManualTimeProvider();
            m_store = new MemoryHeldAgentStore(m_time);
        }

        protected override IHeldAgentStore Store { get { return m_store; } }

        protected override Task Pass(TimeSpan time)
        {
            m_time.Advance(time);
            return Task.CompletedTask;
        }

        [Test]
        public void ALifetimeOverTheMostAHoldCanLastIsTheMost()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            m_store.Add(agent, session, 5, TimeSpan.FromMinutes(10));

            m_time.Advance(HeldAgentRules.MaxTimeLeft + HeldAgentRules.ExtraLife + TimeSpan.FromSeconds(2));

            Assert.That(m_store.List(agent), Is.Empty, "no entry outlives 30 s of time left and 30 s of extra life, whatever a caller asks");
        }

        [Test]
        public void AgentsWhoseEntriesHaveAllLapsedAreForgottenWithoutAnyoneAskingForThem()
        {
            for (int i = 0; i < 500; i++)
                m_store.Add(UUID.Random(), UUID.Random(), 5, TimeSpan.FromSeconds(10));
            Assert.That(m_store.AgentCount, Is.EqualTo(500));

            m_time.Advance(TimeSpan.FromMinutes(2));
            m_store.Add(UUID.Random(), UUID.Random(), 5, TimeSpan.FromSeconds(10));

            Assert.That(m_store.AgentCount, Is.EqualTo(1), "an agent that is never listed again does not stay in memory");
        }

        [Test]
        public void TheSweepIsNotMadeOnEveryAdd()
        {
            for (int i = 0; i < 100; i++)
                m_store.Add(UUID.Random(), UUID.Random(), 5, TimeSpan.FromSeconds(10));
            m_time.Advance(TimeSpan.FromSeconds(11));   // all lapsed, but the sweep is not due yet
            m_store.Add(UUID.Random(), UUID.Random(), 5, TimeSpan.FromSeconds(10));

            Assert.That(m_store.AgentCount, Is.GreaterThan(1).And.LessThanOrEqualTo(101), "a bounded amount of work for one call");
        }
    }

    /// <summary>The shared store on a real server, Valkey and Garnet in their default configurations (category Integration).</summary>
    [TestFixture(RespMessageServerStoreTests.Valkey)]
    [TestFixture(RespMessageServerStoreTests.Garnet)]
    [Category("Integration")]
    public sealed class RespHeldAgentStoreTests : HeldAgentStoreContract
    {
        private const string Timeouts = ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000";

        private readonly string m_image;
        private IContainer m_server;
        private SharedStoreConnection m_shared;
        private RespHeldAgentStore m_store;
        private ConnectionMultiplexer m_inspector;

        public RespHeldAgentStoreTests(string image)
        {
            m_image = image;
        }

        [OneTimeSetUp]
        public async Task StartServer()
        {
            m_server = new ContainerBuilder(m_image)
                .WithPortBinding(6379, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .WithLabel("halcyon.integration-tests", "resp")
                .Build();
            await m_server.StartAsync();
            string connection = m_server.Hostname + ":" + m_server.GetMappedPublicPort(6379) + Timeouts;
            m_shared = SharedStoreConnection.Open(new SharedStoreSettings { Connection = connection }, RespHeldAgentStore.RequiredFeatures);
            m_store = new RespHeldAgentStore(m_shared);
            m_inspector = await ConnectionMultiplexer.ConnectAsync(connection);
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            m_inspector?.Dispose();
            m_shared?.Dispose();
            if (m_server != null)
                await m_server.DisposeAsync();
        }

        protected override IHeldAgentStore Store { get { return m_store; } }

        protected override Task Pass(TimeSpan time)
        {
            return Task.Delay(time);
        }

        private IDatabase Inspect { get { return m_inspector.GetDatabase(); } }

        [Test]
        public async Task TheKeyIsHalcyonHeldAndTheAgentAHashOfRegionHandleToSessionAndEnd()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            m_store.Add(agent, session, 1099511628032000UL, TimeSpan.FromSeconds(60));

            HashEntry[] fields = await Inspect.HashGetAllAsync("halcyon:held:" + agent.ToString());

            Assert.That(fields, Has.Length.EqualTo(1));
            Assert.That((string)fields[0].Name, Is.EqualTo("1099511628032000"));
            string[] value = ((string)fields[0].Value).Split('|');
            Assert.That(value[0], Is.EqualTo(session.ToString()));
            RedisResult[] time = (RedisResult[])await Inspect.ExecuteAsync("TIME");
            long nowMs = (long)time[0] * 1000 + (long)time[1] / 1000;
            Assert.That(long.Parse(value[1]) - nowMs, Is.InRange(50_000, 61_000), "the end is on the store's own clock");
        }

        [Test]
        public async Task TheKeyIsAlwaysSetToTheMostAnEntryCanLastSoNoFieldOutlivesIt()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            m_store.Add(agent, session, 5, TimeSpan.FromSeconds(60));
            m_store.Add(agent, session, 6, TimeSpan.FromSeconds(30));

            TimeSpan? ttl = await Inspect.KeyTimeToLiveAsync("halcyon:held:" + agent.ToString());

            Assert.That(ttl, Is.Not.Null.And.GreaterThan(TimeSpan.FromSeconds(55)).And.LessThanOrEqualTo(TimeSpan.FromSeconds(61)), "a shorter add does not shorten what the first needs");
        }

        [Test]
        public async Task ALifetimeOverTheMostIsStoredAsTheMostAndTheKeyIsNeverShorterThanAnyField()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            m_store.Add(agent, session, 5, TimeSpan.FromMinutes(10));

            HashEntry[] fields = await Inspect.HashGetAllAsync("halcyon:held:" + agent.ToString());
            TimeSpan? ttl = await Inspect.KeyTimeToLiveAsync("halcyon:held:" + agent.ToString());
            RedisResult[] time = (RedisResult[])await Inspect.ExecuteAsync("TIME");
            long nowMs = (long)time[0] * 1000 + (long)time[1] / 1000;
            long end = long.Parse(((string)fields[0].Value).Split('|')[1]);

            Assert.That(end - nowMs, Is.LessThanOrEqualTo(61_000), "an end past the most a hold can last is cut");
            Assert.That(ttl.Value.TotalMilliseconds, Is.GreaterThanOrEqualTo(end - nowMs - 1000), "no field outlives the key");
        }

        [Test]
        public async Task AShortFirstEntryStillGivesTheKeyTheMostSoALongerLaterOneIsNeverCutShort()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            m_store.Add(agent, session, 5, TimeSpan.FromSeconds(5));

            TimeSpan? ttl = await Inspect.KeyTimeToLiveAsync("halcyon:held:" + agent.ToString());

            Assert.That(ttl, Is.Not.Null.And.GreaterThan(TimeSpan.FromSeconds(55)), "the PTTL-then-PEXPIRE pair was not atomic: another call between them could shrink the key");
        }

        [Test]
        public async Task AnEntryPastItsEndIsNotListedEvenIfTheKeyIsStillThere()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            await Inspect.HashSetAsync("halcyon:held:" + agent.ToString(), "7", session.ToString() + "|1");
            await Inspect.KeyExpireAsync("halcyon:held:" + agent.ToString(), TimeSpan.FromMinutes(5));

            Assert.That(m_store.List(agent), Is.Empty);
        }

        [TestCase("not a value")]
        [TestCase("")]
        [TestCase("|")]
        [TestCase("not-a-uuid|99999999999999")]
        [TestCase("01234567-89ab-4cde-8f01-23456789abcd|not-a-number")]
        public async Task AFieldPlantedByHandThatIsNotAnEntryIsSkippedAndNeverQuoted(string planted)
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            m_store.Add(agent, session, 5, TimeSpan.FromSeconds(60));
            await Inspect.HashSetAsync("halcyon:held:" + agent.ToString(), "9", planted);
            await Inspect.HashSetAsync("halcyon:held:" + agent.ToString(), "not-a-handle", session.ToString() + "|99999999999999");

            using LogCapture log = new LogCapture();
            Assert.That(m_store.List(agent).Select(r => r.Handle), Is.EqualTo(new[] { 5UL }));
            if (planted.Length > 3)
                Assert.That(log.All, Does.Not.Contain(planted));
        }

        [Test]
        public async Task RemovingTheLastEntryLeavesNoKey()
        {
            UUID agent = UUID.Random(), session = UUID.Random();
            m_store.Add(agent, session, 5, TimeSpan.FromSeconds(60));

            m_store.Remove(agent, session);

            Assert.That(await Inspect.KeyExistsAsync("halcyon:held:" + agent.ToString()), Is.False);
        }
    }
}

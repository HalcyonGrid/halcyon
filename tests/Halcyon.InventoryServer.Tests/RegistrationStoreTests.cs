using System;
using System.Linq;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.SharedStore;
using LibreMetaverse;
using NUnit.Framework;
using StackExchange.Redis;

namespace Halcyon.InventoryServer.Tests
{
    /// <summary>
    /// What every <see cref="IRegistrationStore"/> does (ADR 0034, inventory/0003 as amended): the same for the memory store and
    /// for the shared store on Valkey and on Garnet.
    /// </summary>
    public abstract class RegistrationStoreContract
    {
        protected static readonly TimeSpan Lease = TimeSpan.FromSeconds(180);

        protected abstract IRegistrationStore Store { get; }

        /// <summary>Lets <paramref name="time"/> pass for the leases: a clock moved, or a real wait.</summary>
        protected abstract Task Pass(TimeSpan time);

        [Test]
        public async Task ARegistrationMapsToItsAgentAndSessionAndHasALeaseLeft()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await Store.SetAsync(cap, agent, session, Lease);

            StoredRegistration found = await Store.GetAsync(cap);

            Assert.That(found, Is.Not.Null);
            Assert.That(found.AgentId, Is.EqualTo(agent));
            Assert.That(found.SecureSessionId, Is.EqualTo(session));
            Assert.That(found.Remaining, Is.GreaterThan(Lease - TimeSpan.FromSeconds(10)).And.LessThanOrEqualTo(Lease), "the lease is the lifetime");
        }

        [Test]
        public async Task AnUnknownCapabilityIsNull()
        {
            Assert.That(await Store.GetAsync(UUID.Random()), Is.Null);
        }

        [Test]
        public async Task ARenewalExtendsTheLease()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            TimeSpan lease = TimeSpan.FromSeconds(3);
            await Store.SetAsync(cap, agent, session, lease);

            await Pass(TimeSpan.FromSeconds(2));
            await Store.SetAsync(cap, agent, session, lease);
            await Pass(TimeSpan.FromSeconds(2));

            Assert.That(await Store.GetAsync(cap), Is.Not.Null, "renewed 2 s ago; without the renewal it would have ended 1 s ago");
        }

        [Test]
        public async Task ARenewalForAnotherAgentOrSessionReplacesTheOldRegistration()
        {
            UUID cap = UUID.Random(), first = UUID.Random(), other = UUID.Random(), session = UUID.Random(), otherSession = UUID.Random();
            await Store.SetAsync(cap, first, session, Lease);

            await Store.SetAsync(cap, other, session, Lease);
            Assert.That((await Store.GetAsync(cap)).AgentId, Is.EqualTo(other));

            await Store.SetAsync(cap, other, otherSession, Lease);
            Assert.That((await Store.GetAsync(cap)).SecureSessionId, Is.EqualTo(otherSession));
        }

        [Test]
        public async Task RemovingWorksAtOnceAndRemovingAnUnknownCapabilityDoesNothing()
        {
            UUID cap = UUID.Random();
            await Store.SetAsync(cap, UUID.Random(), UUID.Random(), Lease);

            await Store.RemoveAsync(cap);
            await Store.RemoveAsync(UUID.Random());

            Assert.That(await Store.GetAsync(cap), Is.Null);
        }

        [Test]
        public async Task TheLeaseEndsIt()
        {
            UUID cap = UUID.Random();
            await Store.SetAsync(cap, UUID.Random(), UUID.Random(), TimeSpan.FromSeconds(1));
            Assert.That(await Store.GetAsync(cap), Is.Not.Null);

            // Memory: the clock moves a second and a half. A server: poll, do not sleep the whole of it.
            for (int i = 0; i < 50 && await Store.GetAsync(cap) != null; i++)
                await Pass(TimeSpan.FromMilliseconds(500));

            Assert.That(await Store.GetAsync(cap), Is.Null);
        }
    }

    [TestFixture]
    public sealed class MemoryRegistrationStoreTests : RegistrationStoreContract
    {
        private ManualTimeProvider m_time;
        private MemoryRegistrationStore m_store;

        [SetUp]
        public void NewStore()
        {
            m_time = new ManualTimeProvider();
            m_store = new MemoryRegistrationStore(m_time);
        }

        protected override IRegistrationStore Store { get { return m_store; } }

        protected override Task Pass(TimeSpan time)
        {
            m_time.Advance(time);
            return Task.CompletedTask;
        }

        [Test]
        public async Task ARegistrationEndsExactlyWhenItsLeaseDoes()
        {
            UUID cap = UUID.Random();
            await m_store.SetAsync(cap, UUID.Random(), UUID.Random(), Lease);

            m_time.Advance(TimeSpan.FromSeconds(179));
            Assert.That(await m_store.GetAsync(cap), Is.Not.Null);
            Assert.That((await m_store.GetAsync(cap)).Remaining, Is.EqualTo(TimeSpan.FromSeconds(1)));

            m_time.Advance(TimeSpan.FromSeconds(1));
            Assert.That(await m_store.GetAsync(cap), Is.Null, "180 s after the last registration");
            Assert.That(m_store.Count, Is.EqualTo(0), "an expired registration is forgotten when it is asked for");
        }

        [Test]
        public async Task SweepForgetsOnlyExpiredRegistrations()
        {
            await m_store.SetAsync(UUID.Random(), UUID.Random(), UUID.Random(), Lease);
            m_time.Advance(TimeSpan.FromSeconds(100));
            UUID young = UUID.Random();
            await m_store.SetAsync(young, UUID.Random(), UUID.Random(), Lease);
            m_time.Advance(TimeSpan.FromSeconds(100));

            Assert.That(m_store.Sweep(), Is.EqualTo(1));
            Assert.That(await m_store.GetAsync(young), Is.Not.Null);
        }
    }

    /// <summary>
    /// ADR 0047: the value under <c>halcyon:invreg:*</c> is read by every copy of a major's minors, so a later minor may add to it. The
    /// reader accepts <c>&lt;uuid&gt;:&lt;uuid&gt;</c> followed by nothing or by a colon and anything, and ignores the rest.
    /// </summary>
    [TestFixture]
    public sealed class RegistrationValueParsingTests
    {
        private const string Agent = "00000000-0000-0000-0000-000000000001";
        private const string Session = "00000000-0000-0000-0000-000000000002";

        [TestCase("")]
        [TestCase(":")]
        [TestCase(":v2")]
        [TestCase(":v2:and:more:colons")]
        [TestCase(":{\"flags\":1}")]
        public void ASuffixAfterTheSecondUuidIsIgnored(string suffix)
        {
            Assert.That(RespRegistrationStore.TryParse(Agent + ":" + Session + suffix, out UUID agent, out UUID session), Is.True);
            Assert.That(agent, Is.EqualTo(new UUID(Agent)));
            Assert.That(session, Is.EqualTo(new UUID(Session)));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not a registration")]
        [TestCase(Agent)]
        [TestCase(Agent + ":")]
        [TestCase(Agent + ":00000000-0000-0000-0000-00000000000")]
        [TestCase(Agent + ":not-a-uuid-not-a-uuid-not-a-uuid-xxxx:extra")]
        [TestCase(Agent + ":" + Session + "x")]
        [TestCase(Agent + ";" + Session)]
        [TestCase(":" + Session)]
        public void AValueThatIsNotTwoUuidsStillIsNotARegistration(string value)
        {
            Assert.That(RespRegistrationStore.TryParse(value, out UUID agent, out UUID session), Is.False);
            Assert.That(agent, Is.EqualTo(UUID.Zero));
            Assert.That(session, Is.EqualTo(UUID.Zero));
        }
    }

    /// <summary>The shared store on a real server, Valkey 9.1 and Garnet 2.2.12 in their default configurations (category Integration).</summary>
    [TestFixture(Valkey)]
    [TestFixture(Garnet)]
    [Category("Integration")]
    public sealed class RespRegistrationStoreTests : RegistrationStoreContract
    {
        public const string Valkey = "valkey/valkey:9.1";
        public const string Garnet = "ghcr.io/microsoft/garnet:2.2.12";

        private const string Timeouts = ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000";

        private readonly string m_image;
        private IContainer m_server;
        private string m_connectionString;
        private SharedStoreConnection m_shared;
        private RespRegistrationStore m_store;
        private ConnectionMultiplexer m_inspector;

        public RespRegistrationStoreTests(string image)
        {
            m_image = image;
        }

        internal static IContainer Build(string image)
        {
            return new ContainerBuilder(image)
                .WithPortBinding(6379, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .WithLabel("halcyon.integration-tests", "resp")
                .Build();
        }

        [OneTimeSetUp]
        public async Task StartServer()
        {
            m_server = Build(m_image);
            await m_server.StartAsync();
            m_connectionString = m_server.Hostname + ":" + m_server.GetMappedPublicPort(6379) + Timeouts;
            m_shared = SharedStoreConnection.Open(new SharedStoreSettings { Connection = m_connectionString });
            m_store = new RespRegistrationStore(m_shared);
            m_inspector = await ConnectionMultiplexer.ConnectAsync(m_connectionString);
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            m_inspector?.Dispose();
            m_shared?.Dispose();
            if (m_server != null)
                await m_server.DisposeAsync();
        }

        protected override IRegistrationStore Store { get { return m_store; } }

        protected override Task Pass(TimeSpan time)
        {
            return Task.Delay(time);
        }

        private IDatabase Inspect { get { return m_inspector.GetDatabase(); } }

        [Test]
        public async Task TheKeyIsExactlyHalcyonInvregAndTheCapabilityIdAndTheValueAgentColonSession()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await m_store.SetAsync(cap, agent, session, Lease);

            Assert.That((string)await Inspect.StringGetAsync("halcyon:invreg:" + cap.ToString()), Is.EqualTo(agent + ":" + session));
        }

        [Test]
        public async Task TheTtlOnTheKeyIsTheLease()
        {
            UUID cap = UUID.Random();
            await m_store.SetAsync(cap, UUID.Random(), UUID.Random(), Lease);

            TimeSpan? ttl = await Inspect.KeyTimeToLiveAsync("halcyon:invreg:" + cap.ToString());

            Assert.That(ttl, Is.Not.Null.And.LessThanOrEqualTo(Lease).And.GreaterThan(Lease - TimeSpan.FromSeconds(10)));
        }

        [TestCase("not a registration")]
        [TestCase("")]
        [TestCase("00000000-0000-0000-0000-000000000001")]
        [TestCase("00000000-0000-0000-0000-000000000001:not-a-uuid")]
        [TestCase("00000000-0000-0000-0000-000000000001:00000000-0000-0000-0000-000000000002x")]
        [TestCase(":00000000-0000-0000-0000-000000000002")]
        public async Task AValuePlantedByHandThatIsNotUuidColonUuidReadsAsNotFoundWithOneWarningThatDoesNotQuoteIt(string planted)
        {
            UUID cap = UUID.Random();
            await Inspect.StringSetAsync("halcyon:invreg:" + cap.ToString(), planted, TimeSpan.FromMinutes(5));
            using LogCapture log = new LogCapture();

            Assert.That(await m_store.GetAsync(cap), Is.Null);

            Assert.That(log.Warnings, Has.Count.EqualTo(1));
            if (planted.Length > 3)
                Assert.That(log.All, Does.Not.Contain(planted));
            Assert.That(log.All, Does.Not.Contain(cap.ToString()), "no capability id in a log line");
        }

        [Test]
        public async Task AValueWithASuffixFromALaterMinorReadsAsRegisteredWithNoWarning()
        {
            UUID cap = UUID.Random(), agent = UUID.Random(), session = UUID.Random();
            await Inspect.StringSetAsync("halcyon:invreg:" + cap.ToString(), agent + ":" + session + ":later:minor", TimeSpan.FromMinutes(5));
            using LogCapture log = new LogCapture();

            StoredRegistration found = await m_store.GetAsync(cap);

            Assert.That(found, Is.Not.Null);
            Assert.That(found.AgentId, Is.EqualTo(agent));
            Assert.That(found.SecureSessionId, Is.EqualTo(session));
            Assert.That(log.Warnings, Is.Empty);
        }

        [Test]
        public async Task AKeyWithNoLifetimeIsASilentMissNotAWarning()
        {
            // A registration always has a lifetime. No lifetime reads the same as a key that expired between the GET and the PTTL (which
            // is common at a lease's end), so it is a miss and not worth a warning.
            UUID cap = UUID.Random();
            await Inspect.StringSetAsync("halcyon:invreg:" + cap.ToString(), UUID.Random() + ":" + UUID.Random());
            using LogCapture log = new LogCapture();

            Assert.That(await m_store.GetAsync(cap), Is.Null);

            Assert.That(log.Warnings, Is.Empty);
        }

        [Test]
        public async Task AStoreThatGoesAwayThrowsTheOneExceptionForEveryMethod()
        {
            IContainer own = Build(m_image);
            await own.StartAsync();
            using SharedStoreConnection connection = SharedStoreConnection.Open(
                new SharedStoreSettings { Connection = own.Hostname + ":" + own.GetMappedPublicPort(6379) + Timeouts });
            RespRegistrationStore store = new RespRegistrationStore(connection);
            UUID cap = UUID.Random();
            await store.SetAsync(cap, UUID.Random(), UUID.Random(), Lease);

            await own.DisposeAsync();

            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => store.SetAsync(cap, UUID.Random(), UUID.Random(), Lease));
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => store.GetAsync(cap));
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => store.RemoveAsync(cap));
        }
    }
}

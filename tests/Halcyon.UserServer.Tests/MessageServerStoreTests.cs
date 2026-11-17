using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.SharedStore;
using NUnit.Framework;
using OpenSim.Framework.Servers;
using OpenSim.Grid.UserServer.Modules;
using StackExchange.Redis;

namespace Halcyon.UserServer.Tests
{
    /// <summary>What every <see cref="IMessageServerStore"/> does: the same for this process's memory and for the shared store on Valkey and on Garnet.</summary>
    public abstract class MessageServerStoreContract
    {
        protected static readonly TimeSpan Lease = TimeSpan.FromSeconds(180);

        protected abstract IMessageServerStore Store { get; }

        /// <summary>Lets <paramref name="time"/> pass for the leases: a clock moved, or a real wait.</summary>
        protected abstract Task Pass(TimeSpan time);

        protected static MessageServerInfo Server(string name)
        {
            return MessageServerRegistryTests.Server(name + Guid.NewGuid().ToString("N").Substring(0, 8));
        }

        [Test]
        public void APutServerIsListedWithItsUriAndBothKeys()
        {
            MessageServerInfo one = Server("one");
            Store.Put(one, Lease);

            MessageServerInfo found = Store.ListLive().Single(s => s.URI == one.URI);

            Assert.That(found.sendkey, Is.EqualTo(one.sendkey));
            Assert.That(found.recvkey, Is.EqualTo(one.recvkey));
        }

        [Test]
        public void KeysWithQuotesBackslashesAndAccentsRoundTripAtTheirFullLengthAndNothingThrows()
        {
            MessageServerInfo odd = Server("odd");
            odd.sendkey = new string('"', 256);
            odd.recvkey = new string('\\', 128) + new string('é', 128);

            Assert.DoesNotThrow(() => Store.Put(odd, Lease), "the JSON escaping must not push a key over the value limit");

            MessageServerInfo found = Store.ListLive().Single(s => s.URI == odd.URI);
            Assert.That(found.sendkey, Is.EqualTo(odd.sendkey));
            Assert.That(found.recvkey, Is.EqualTo(odd.recvkey));
        }

        [Test]
        public void APutForTheSameUriReplacesTheKeys()
        {
            MessageServerInfo one = Server("one");
            Store.Put(one, Lease);

            one.sendkey = "rotated";
            Store.Put(one, Lease);

            Assert.That(Store.ListLive().Where(s => s.URI == one.URI).Select(s => s.sendkey), Is.EqualTo(new[] { "rotated" }));
        }

        [Test]
        public void RemovingWorksAtOnceAndRemovingAnUnknownServerDoesNothing()
        {
            MessageServerInfo one = Server("one");
            Store.Put(one, Lease);

            Store.Remove(one.URI);
            Store.Remove("http://nobody.example:1");

            Assert.That(Store.ListLive().Select(s => s.URI), Does.Not.Contain(one.URI));
        }

        [Test]
        public async Task TheLeaseEndsIt()
        {
            MessageServerInfo one = Server("one");
            Store.Put(one, TimeSpan.FromSeconds(2));
            Assert.That(Store.ListLive().Select(s => s.URI), Does.Contain(one.URI));

            for (int i = 0; i < 40 && Store.ListLive().Any(s => s.URI == one.URI); i++)
                await Pass(TimeSpan.FromMilliseconds(500));

            Assert.That(Store.ListLive().Select(s => s.URI), Does.Not.Contain(one.URI));
        }

        [Test]
        public async Task ARenewalExtendsTheLease()
        {
            MessageServerInfo one = Server("one");
            TimeSpan lease = TimeSpan.FromSeconds(3);
            Store.Put(one, lease);

            await Pass(TimeSpan.FromSeconds(2));
            Store.Put(one, lease);
            await Pass(TimeSpan.FromSeconds(2));

            Assert.That(Store.ListLive().Select(s => s.URI), Does.Contain(one.URI), "renewed 2 s ago; without the renewal it would have ended 1 s ago");
        }
    }

    [TestFixture]
    public sealed class MemoryMessageServerStoreTests : MessageServerStoreContract
    {
        private ManualTimeProvider m_time;
        private MemoryMessageServerStore m_store;

        [SetUp]
        public void NewStore()
        {
            m_time = new ManualTimeProvider();
            m_store = new MemoryMessageServerStore(m_time);
        }

        protected override IMessageServerStore Store { get { return m_store; } }

        protected override Task Pass(TimeSpan time)
        {
            m_time.Advance(time);
            return Task.CompletedTask;
        }
    }

    /// <summary>The shared store on a real server, Valkey 9.1 and Garnet 2.2.12 in their default configurations (category Integration).</summary>
    [TestFixture(Valkey)]
    [TestFixture(Garnet)]
    [Category("Integration")]
    public sealed class RespMessageServerStoreTests : MessageServerStoreContract
    {
        public const string Valkey = "valkey/valkey:9.1";
        public const string Garnet = "ghcr.io/microsoft/garnet:2.2.12";

        private const string Timeouts = ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000";

        private readonly string m_image;
        private IContainer m_server;
        private string m_connectionString;
        private SharedStoreConnection m_shared;
        private RespMessageServerStore m_store;
        private ConnectionMultiplexer m_inspector;

        public RespMessageServerStoreTests(string image)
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
            m_connectionString = m_server.Hostname + ":" + m_server.GetMappedPublicPort(6379) + Timeouts;
            m_shared = SharedStoreConnection.Open(new SharedStoreSettings { Connection = m_connectionString }, RespMessageServerStore.RequiredFeatures);
            m_store = new RespMessageServerStore(m_shared);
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

        protected override IMessageServerStore Store { get { return m_store; } }

        protected override Task Pass(TimeSpan time)
        {
            return Task.Delay(time);
        }

        private IDatabase Inspect { get { return m_inspector.GetDatabase(); } }

        private static string Id(string uri)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri))).ToLowerInvariant().Substring(0, 32);
        }

        [Test]
        public async Task TheKeyIsHalcyonMsgsrvAndTheFirst32HexDigitsOfTheSha256OfTheUriAndTheValueIsTheUriAndBothKeysAsJson()
        {
            MessageServerInfo one = Server("one");
            m_store.Put(one, Lease);

            string json = await Inspect.StringGetAsync("halcyon:msgsrv:" + Id(one.URI));

            using JsonDocument document = JsonDocument.Parse(json);
            Assert.That(document.RootElement.GetProperty("uri").GetString(), Is.EqualTo(one.URI));
            Assert.That(document.RootElement.GetProperty("sendkey").GetString(), Is.EqualTo(one.sendkey));
            Assert.That(document.RootElement.GetProperty("recvkey").GetString(), Is.EqualTo(one.recvkey));
            Assert.That(Encoding.UTF8.GetByteCount(json), Is.LessThanOrEqualTo(SharedKeys.MessageServerMaxValueBytes));
        }

        [Test]
        public async Task TheKeyAndTheIndexEntryBothHaveTheLeaseAsTheirLifetimeOnTheStoresClock()
        {
            MessageServerInfo one = Server("one");
            m_store.Put(one, Lease);

            TimeSpan? ttl = await Inspect.KeyTimeToLiveAsync("halcyon:msgsrv:" + Id(one.URI));
            double? score = await Inspect.SortedSetScoreAsync("halcyon:msgsrvidx:0", Id(one.URI));
            RedisResult[] time = (RedisResult[])await Inspect.ExecuteAsync("TIME");
            long nowMs = (long)time[0] * 1000 + (long)time[1] / 1000;

            Assert.That(ttl, Is.Not.Null.And.LessThanOrEqualTo(Lease).And.GreaterThan(Lease - TimeSpan.FromSeconds(10)));
            Assert.That(score, Is.Not.Null);
            Assert.That(score.Value - nowMs, Is.InRange(Lease.TotalMilliseconds - 10000, Lease.TotalMilliseconds + 1000), "the index is scored by the end of the lease, from the store's own clock");
        }

        [Test]
        public async Task RemovingTakesTheKeyAndTheIndexEntry()
        {
            MessageServerInfo one = Server("one");
            m_store.Put(one, Lease);

            m_store.Remove(one.URI);

            Assert.That(await Inspect.KeyExistsAsync("halcyon:msgsrv:" + Id(one.URI)), Is.False);
            Assert.That(await Inspect.SortedSetScoreAsync("halcyon:msgsrvidx:0", Id(one.URI)), Is.Null);
        }

        [Test]
        public async Task AnIndexEntryWhoseKeyHasGoneIsNotListed()
        {
            await Inspect.SortedSetAddAsync("halcyon:msgsrvidx:0", Id("http://ghost.example:1"), double.MaxValue / 4);

            Assert.That(m_store.ListLive().Select(s => s.URI), Does.Not.Contain("http://ghost.example:1"));
            m_store.Put(Server("one"), Lease);
            Assert.That(m_store.ListLive(), Is.Not.Empty);
        }

        [TestCase("not json")]
        [TestCase("")]
        [TestCase("{}")]
        [TestCase("{\"uri\":\"http://planted.example:1\"}")]
        [TestCase("{\"uri\":\"ftp://planted.example:1\",\"sendkey\":\"a\",\"recvkey\":\"b\"}")]
        [TestCase("[1,2,3]")]
        public async Task AValuePlantedByHandThatIsNotARegistrationIsNotListedAndIsNotQuotedInAnyLogLine(string planted)
        {
            MessageServerInfo real = Server("real");
            m_store.Put(real, Lease);
            string id = Id("http://planted-" + Guid.NewGuid().ToString("N") + ".example:1");
            await Inspect.StringSetAsync("halcyon:msgsrv:" + id, planted, TimeSpan.FromMinutes(5));
            await Inspect.SortedSetAddAsync("halcyon:msgsrvidx:0", id, double.MaxValue / 4);
            using LogCapture log = new LogCapture();

            System.Collections.Generic.IReadOnlyList<MessageServerInfo> list = m_store.ListLive();

            Assert.That(list.Select(s => s.URI), Does.Contain(real.URI), "the real server is still listed");
            Assert.That(list.Select(s => s.URI), Does.Not.Contain("http://planted.example:1").And.Not.Contain("ftp://planted.example:1"));
            if (planted.Length > 3)
                Assert.That(log.All, Does.Not.Contain(planted));
        }

    }

    /// <summary>The shared store's server is stopped under an open connection and started again empty on the same port (category Integration).</summary>
    [TestFixture]
    [Category("Integration")]
    public sealed class StoppedStoreTests
    {
        private const string Image = RespMessageServerStoreTests.Valkey;

        private static IContainer Build(int hostPort)
        {
            return new ContainerBuilder(Image)
                .WithPortBinding(hostPort, 6379)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .WithLabel("halcyon.integration-tests", "resp")
                .Build();
        }

        [Test]
        public async Task EveryOperationOfAStoreThatWentAwayIsTheOneUnavailableExceptionAndAnEmptyRestartIsHealedByARenewal()
        {
            int port = FreePort();
            IContainer server = Build(port);
            await server.StartAsync();
            SharedStoreConnection shared = null;
            try
            {
                shared = SharedStoreConnection.Open(new SharedStoreSettings { Connection = "127.0.0.1:" + port + ",connectTimeout=2000,syncTimeout=2000,asyncTimeout=2000" }, RespMessageServerStore.RequiredFeatures);
                RespMessageServerStore store = new RespMessageServerStore(shared);
                MessageServerInfo one = MessageServerRegistryTests.Server("stopped");
                store.Put(one, TimeSpan.FromSeconds(180));
                Assert.That(store.ListLive(), Has.Count.EqualTo(1));

                await server.DisposeAsync();

                using (LogCapture log = new LogCapture())
                {
                    Assert.Throws<SharedStoreUnavailableException>(() => store.ListLive());
                    Assert.Throws<SharedStoreUnavailableException>(() => store.Put(one, TimeSpan.FromSeconds(180)));
                    Assert.Throws<SharedStoreUnavailableException>(() => store.Remove(one.URI));
                    Assert.That(log.All, Does.Not.Contain(one.sendkey).And.Not.Contain(one.recvkey).And.Not.Contain(one.URI), "no key and no address in any line");
                }

                server = Build(port);
                await server.StartAsync();
                // The connection reconnects by itself within a few seconds.
                DateTime deadline = DateTime.UtcNow.AddSeconds(30);
                while (true)
                {
                    try
                    {
                        Assert.That(store.ListLive(), Is.Empty, "the store came back empty and is the truth");
                        break;
                    }
                    catch (SharedStoreUnavailableException) when (DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(500);
                    }
                }

                store.Put(one, TimeSpan.FromSeconds(180));
                Assert.That(store.ListLive().Select(s => s.URI), Is.EqualTo(new[] { one.URI }), "the next renewal restores the list");
            }
            finally
            {
                shared?.Dispose();
                await server.DisposeAsync();
            }
        }

        private static int FreePort()
        {
            System.Net.Sockets.TcpListener listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}

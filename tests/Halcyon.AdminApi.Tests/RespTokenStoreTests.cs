using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.AdminApi.Tokens;
using NUnit.Framework;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The contract against <see cref="RespTokenStore"/> on the two servers ADR 0019 recommends, each in its default
    /// configuration (no scripting, no modules), started by Testcontainers (ADR 0015). Needs Docker: category Integration.
    /// </summary>
    [TestFixture(Valkey)]
    [TestFixture(Garnet)]
    [Category("Integration")]
    public class RespTokenStoreTests : TokenStoreContract
    {
        public const string Valkey = "valkey/valkey:9.1";
        public const string Garnet = "ghcr.io/microsoft/garnet:2.2.12";

        /// <summary>Short timeouts so a server that is gone is noticed within the test.</summary>
        private const string Timeouts = ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000";

        private readonly string m_image;
        private IContainer m_server;
        private string m_connection;
        private ConnectionMultiplexer m_inspector;

        public RespTokenStoreTests(string image)
        {
            m_image = image;
        }

        internal static IContainer BuildServer(string image)
        {
            if (image == Garnet)
            {
                // Garnet's image has no redis-cli for the Redis module's readiness check; it logs the same line Redis does.
                return new ContainerBuilder(image)
                    .WithPortBinding(6379, true)
                    .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                    .WithLabel("halcyon.integration-tests", "resp")
                    .Build();
            }

            return new RedisBuilder(image)
                .WithLabel("halcyon.integration-tests", "resp")
                .Build();
        }

        internal static string ConnectionOf(IContainer server)
        {
            return server.Hostname + ":" + server.GetMappedPublicPort(6379);
        }

        [OneTimeSetUp]
        public async Task StartServer()
        {
            m_server = BuildServer(m_image);
            await m_server.StartAsync();
            m_connection = ConnectionOf(m_server);
            m_inspector = await ConnectionMultiplexer.ConnectAsync(m_connection);
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            m_inspector?.Dispose();
            if (m_server != null)
                await m_server.DisposeAsync();
        }

        protected override ITokenStore OpenStore()
        {
            return RespTokenStore.Connect(m_connection + Timeouts);
        }

        protected override async Task<(ITokenStore Store, Func<Task> TakeDown)> OpenStoreToTakeDown()
        {
            IContainer server = BuildServer(m_image);
            await server.StartAsync();
            RespTokenStore store = RespTokenStore.Connect(ConnectionOf(server) + Timeouts);
            return (store, async () => await server.DisposeAsync());
        }

        private IDatabase Inspect
        {
            get { return m_inspector.GetDatabase(); }
        }

        private List<RedisKey> HalcyonKeys()
        {
            IServer server = m_inspector.GetServer(m_inspector.GetEndPoints().Single());
            return server.Keys(pattern: "halcyon:*").ToList();
        }

        [Test]
        public async Task Keys_AreTheDocumentedOnesAndHoldNoToken()
        {
            Guid user = Guid.NewGuid();
            IssuedToken issued = await Store.CreateAsync(Login(user));
            await Store.ValidateAsync(issued.Token);
            await Store.RevokeAllAsync(Guid.NewGuid());
            string hash = HashOf(issued.Token);

            Assert.That((string)await Inspect.StringGetAsync("halcyon:token:" + hash), Is.Not.Null, "the document is under the token's SHA-256");
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:token:" + hash), Is.Not.Null.And.LessThanOrEqualTo(TimeSpan.FromMinutes(60)));
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:tokenid:" + issued.Principal.TokenId), Is.Not.Null.And.GreaterThan(TimeSpan.FromHours(11)));
            Assert.That(await Inspect.SortedSetScoreAsync("halcyon:tokens:" + user.ToString("D"), issued.Principal.TokenId),
                Is.EqualTo(issued.Principal.ExpiresAt.Value.ToUnixTimeMilliseconds()));

            foreach (RedisKey key in HalcyonKeys())
            {
                string name = key.ToString();
                Assert.That(name, Does.Match("^halcyon:(token|tokenid|tokens|notbefore|throttle):"), name);
                Assert.That(name, Does.Not.Contain(issued.Token));
                RedisType type = await Inspect.KeyTypeAsync(key);
                string value = type == RedisType.String
                    ? (string)await Inspect.StringGetAsync(key)
                    : String.Join(",", (await Inspect.SortedSetRangeByRankAsync(key)).Select(v => v.ToString()));
                Assert.That(value, Does.Not.Contain(issued.Token), name);
            }
        }

        [Test]
        public async Task Validate_RefusesADocumentThatDoesNotMatchItsToken()
        {
            Guid user = Guid.NewGuid();
            IssuedToken issued = await Store.CreateAsync(Login(user));
            string key = "halcyon:token:" + HashOf(issued.Token);

            // Something with write access to the store puts another user's id in the document: refused, not trusted.
            string forged = ((string)await Inspect.StringGetAsync(key)).Replace(user.ToString("D"), Guid.NewGuid().ToString("D"));
            await Inspect.StringSetAsync(key, forged, TimeSpan.FromMinutes(5));
            Assert.That((await Store.ValidateAsync(issued.Token)).Refusal, Is.EqualTo(TokenRefusal.Unknown));

            using (LogCapture log = new LogCapture())
            {
                await Inspect.StringSetAsync(key, "{not json", TimeSpan.FromMinutes(5));
                Assert.That((await Store.ValidateAsync(issued.Token)).Refusal, Is.EqualTo(TokenRefusal.Unknown));
                Assert.That(log.Lines, Has.Some.Contains("not one the admin API wrote"));
                Assert.That(String.Join("\n", log.Lines), Does.Not.Contain(HashOf(issued.Token)));
            }
        }

        [Test]
        public async Task Validate_AMarkerThatIsNotANumberRefusesEverything()
        {
            Guid user = Guid.NewGuid();
            IssuedToken issued = await Store.CreateAsync(Login(user));

            await Inspect.StringSetAsync("halcyon:notbefore:" + user.ToString("D"), "garbage");

            Assert.That((await Store.ValidateAsync(issued.Token)).Refusal, Is.EqualTo(TokenRefusal.Revoked));
        }

        [Test]
        public async Task Validate_AProcessClockBehindTheServerDoesNotExtendTheCap()
        {
            // Review M4: lifetimes are on the server's clock, so a process ten minutes behind must neither refresh a token's
            // expiry past its cap nor accept it after the cap.
            using RespTokenStore behind = RespTokenStore.Connect(m_connection + Timeouts, new SkewedClock(TimeSpan.FromMinutes(-10)));
            IssuedToken capped = await behind.CreateAsync(Login(Guid.NewGuid(), idle: TimeSpan.FromMinutes(60), lifetime: TimeSpan.FromMinutes(30)));

            Assert.That((await behind.ValidateAsync(capped.Token)).IsValid, Is.True);
            TimeSpan? ttl = await Inspect.KeyTimeToLiveAsync("halcyon:token:" + HashOf(capped.Token));
            Assert.That(ttl, Is.Not.Null.And.LessThanOrEqualTo(TimeSpan.FromMinutes(30)), "the write-back's expiry is the cap's, not cap + skew");

            IssuedToken shortLived = await behind.CreateAsync(Service(Guid.NewGuid(), lifetime: TimeSpan.FromSeconds(1)));
            await Task.Delay(1500);
            await Inspect.KeyPersistAsync("halcyon:token:" + HashOf(shortLived.Token));
            Assert.That((await behind.ValidateAsync(shortLived.Token)).IsValid, Is.False, "past its cap by the server's clock");
        }

        [Test]
        public async Task Validate_AProcessClockAheadOfTheServerDoesNotSkipWriteBacks()
        {
            // A process ten minutes ahead records a last use in the future; another process must still write back on time.
            using RespTokenStore ahead = RespTokenStore.Connect(m_connection + Timeouts, new SkewedClock(TimeSpan.FromMinutes(10)));
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid(), idle: TimeSpan.FromSeconds(3), lifetime: TimeSpan.FromMinutes(5)));
            Assert.That((await ahead.ValidateAsync(issued.Token)).IsValid, Is.True);

            for (int i = 0; i < 5; i++)
            {
                await Task.Delay(1000);
                Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True, "used every second, its 3 s idle timeout keeps sliding");
            }

            TokenSummary summary = await Store.FindAsync(issued.Principal.TokenId);
            Assert.That(summary.LastUsedAt, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromSeconds(30)), "last use on the server's clock");
        }

        [Test]
        public async Task WriteBack_ARevocationBetweenTheReadAndTheWriteBackRefusesTheRequestAndRecreatesNothing()
        {
            using RespTokenStore store = RespTokenStore.Connect(m_connection + Timeouts);
            IssuedToken issued = await store.CreateAsync(Login(Guid.NewGuid()));
            store.BeforeWriteBack = async () => Assert.That(await Store.RevokeAsync(issued.Principal.TokenId), Is.True);

            TokenCheck check = await store.ValidateAsync(issued.Token);

            Assert.That(check.IsValid, Is.False, "the write-back's EXPIRE found the document gone");
            Assert.That(await Inspect.KeyExistsAsync("halcyon:token:" + HashOf(issued.Token)), Is.False);
            Assert.That(await Inspect.KeyExistsAsync("halcyon:tokenid:" + issued.Principal.TokenId), Is.False, "SET XX did not bring the record back");
            store.BeforeWriteBack = null;
            Assert.That((await store.ValidateAsync(issued.Token)).Refusal, Is.EqualTo(TokenRefusal.Unknown));
        }

        [Test]
        public async Task WriteBack_WithTheDefaultHourHappensOnceAMinuteNotOnEveryRequest()
        {
            IssuedToken issued = await Store.CreateAsync(Login(Guid.NewGuid()));
            string key = "halcyon:token:" + HashOf(issued.Token);
            Assert.That(await Inspect.KeyTimeToLiveAsync(key), Is.GreaterThan(TimeSpan.FromMinutes(59)).And.LessThanOrEqualTo(TimeSpan.FromMinutes(60)));

            Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True, "the first use writes back");
            DateTimeOffset? first = (await Store.FindAsync(issued.Principal.TokenId)).LastUsedAt;
            Assert.That(first, Is.Not.Null);

            // Shorten the stored expiry by hand: a use within the minute must not write it back up to an hour.
            await Inspect.KeyExpireAsync(key, TimeSpan.FromMinutes(30));
            await Task.Delay(20);
            Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True);
            Assert.That((await Store.FindAsync(issued.Principal.TokenId)).LastUsedAt, Is.EqualTo(first), "not due: no write");
            Assert.That(await Inspect.KeyTimeToLiveAsync(key), Is.LessThanOrEqualTo(TimeSpan.FromMinutes(30)));
        }

        [Test]
        public async Task RevokeAll_NeverLowersAMarkerAlreadyAhead()
        {
            // The marker another call wrote, or one written before the server's clock stepped back (review M1).
            Guid user = Guid.NewGuid();
            long ahead = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
            await Inspect.StringSetAsync("halcyon:notbefore:" + user.ToString("D"), ahead);

            DateTimeOffset marker = await Store.RevokeAllAsync(user);

            Assert.That(marker.ToUnixTimeMilliseconds(), Is.EqualTo(ahead), "the marker in force is returned");
            Assert.That((long)await Inspect.StringGetAsync("halcyon:notbefore:" + user.ToString("D")), Is.EqualTo(ahead));
        }

        [Test]
        public async Task RevokeAll_AMarkerWrittenBetweenTheReadAndTheWriteIsNotLowered()
        {
            // Review F7: the property the old concurrent test claimed to hold and did not (it passed against a plain SET). Another
            // writer lands a later marker after this call has read the clock and the marker and before it writes: the write must
            // notice, and the marker in force must stay the later one.
            RespTokenStore store = (RespTokenStore)Store;
            Guid user = Guid.NewGuid();
            string key = "halcyon:notbefore:" + user.ToString("D");
            long ahead = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
            int raced = 0;
            store.BetweenMarkerReadAndWrite = async () =>
            {
                if (Interlocked.Increment(ref raced) == 1)
                    await Inspect.StringSetAsync(key, ahead);
            };

            DateTimeOffset marker = await store.RevokeAllAsync(user);

            Assert.That(raced, Is.GreaterThanOrEqualTo(1), "the race was staged");
            Assert.That(marker.ToUnixTimeMilliseconds(), Is.EqualTo(ahead), "the later marker is the one in force");
            Assert.That((long)await Inspect.StringGetAsync(key), Is.EqualTo(ahead), "and it was not overwritten");
        }

        [Test]
        public async Task RevokeAllAt_AMarkerWrittenBetweenTheReadAndTheWriteIsNotLoweredEither()
        {
            RespTokenStore store = (RespTokenStore)Store;
            Guid user = Guid.NewGuid();
            string key = "halcyon:notbefore:" + user.ToString("D");
            long ahead = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeMilliseconds();
            int raced = 0;
            store.BetweenMarkerReadAndWrite = async () =>
            {
                if (Interlocked.Increment(ref raced) == 1)
                    await Inspect.StringSetAsync(key, ahead);
            };

            DateTimeOffset marker = await store.RevokeAllAtAsync(user, DateTimeOffset.UtcNow - TimeSpan.FromSeconds(5));

            Assert.That(marker.ToUnixTimeMilliseconds(), Is.EqualTo(ahead));
            Assert.That((long)await Inspect.StringGetAsync(key), Is.EqualTo(ahead));
        }

        [Test]
        public async Task Throttle_ACounterLeftWithoutAnExpiryGetsOne()
        {
            string key = "name:" + Guid.NewGuid().ToString("N");
            await Inspect.StringSetAsync("halcyon:throttle:" + key, 4);

            ThrottleCount count = await Store.IncrementThrottleAsync(key, TimeSpan.FromSeconds(30));

            Assert.That(count.Count, Is.EqualTo(5));
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:throttle:" + key), Is.Not.Null);
        }

        [Test]
        public async Task Throttle_AReadOfACounterWithoutAnExpiryDoesNotKeepItForever()
        {
            // A counter that lost its expiry (an older version, or a write cut short) must not lock a name out for good
            // when the caller only reads it at the limit (review M3).
            string key = "name:" + Guid.NewGuid().ToString("N");
            await Inspect.StringSetAsync("halcyon:throttle:" + key, 50);

            Assert.That(await Store.GetThrottleAsync(key), Is.EqualTo(0), "a counter with no window is not trusted");
            TimeSpan? ttl = await Inspect.KeyTimeToLiveAsync("halcyon:throttle:" + key);
            bool exists = await Inspect.KeyExistsAsync("halcyon:throttle:" + key);
            Assert.That(!exists || ttl != null, Is.True, "gone, or given an expiry");
        }

        [Test]
        public async Task Throttle_TheFirstIncrementCreatesTheCounterWithItsExpiry()
        {
            string key = "address:" + Guid.NewGuid().ToString("N");

            ThrottleCount count = await Store.IncrementThrottleAsync(key, TimeSpan.FromMinutes(15));

            Assert.That(count.Count, Is.EqualTo(1));
            Assert.That(await Inspect.KeyTimeToLiveAsync("halcyon:throttle:" + key), Is.Not.Null.And.LessThanOrEqualTo(TimeSpan.FromMinutes(15)));
            Assert.That(count.RetryAfter, Is.GreaterThan(TimeSpan.FromMinutes(14)).And.LessThanOrEqualTo(TimeSpan.FromMinutes(15)));
        }

        [Test]
        public async Task Connect_WarnsWhenTheServerMayEvictMarkers()
        {
            // Review M5: an evicted not-valid-before marker un-revokes tokens, so a server that evicts keys is worth a warning.
            using ConnectionMultiplexer admin = await ConnectionMultiplexer.ConnectAsync(m_connection + ",allowAdmin=true");
            IServer server = admin.GetServer(admin.GetEndPoints().Single());
            string before = null;
            try
            {
                before = (await server.ConfigGetAsync("maxmemory-policy")).Select(p => p.Value).FirstOrDefault();
                if (before != null)
                    await server.ConfigSetAsync("maxmemory-policy", "allkeys-lru");
            }
            catch (RedisException)
            {
                before = null;
            }

            if (before == null)
            {
                // Garnet has no maxmemory-policy; the store then says nothing, which the next test covers.
                Assert.Ignore(m_image + " has no maxmemory-policy a client can read or set.");
                return;
            }

            try
            {
                using LogCapture log = new LogCapture();
                using (RespTokenStore.Connect(m_connection + Timeouts))
                {
                }
                Assert.That(log.Lines, Has.Some.Contains("maxmemory-policy").And.Contains("allkeys-lru"));
            }
            finally
            {
                await server.ConfigSetAsync("maxmemory-policy", before);
            }
        }

        [Test]
        public void Connect_SaysNothingAboutEvictionOnAServerThatDoesNotEvict()
        {
            using LogCapture log = new LogCapture();
            using (RespTokenStore.Connect(m_connection + Timeouts))
            {
            }
            Assert.That(log.Lines, Has.None.Contains("maxmemory-policy"));
        }

        [Test]
        public async Task Settings_OpenTheRespStoreFromTheSharedStore()
        {
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, TokenStore = "resp", SharedStore = new SharedStore.SharedStoreSettings { Connection = m_connection } };
            Assert.That(settings.Problems(), Is.Empty);

            using ITokenStore store = AdminApiServer.OpenTokenStore(settings);

            Assert.That(store, Is.InstanceOf<RespTokenStore>());
            IssuedToken issued = await store.CreateAsync(Login(Guid.NewGuid()));
            Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True, "another connection to the same server sees it");
        }

        [Test]
        public async Task Settings_AutoFollowsASharedStoreTheHostOpenedAndLeavesItToTheHost()
        {
            // One connection per process (ADR 0034): the host opens it, every consumer in the process uses it, the host disposes it.
            using SharedStore.SharedStoreConnection shared = SharedStore.SharedStoreConnection.Open(
                new SharedStore.SharedStoreSettings { Connection = m_connection }, RespTokenStore.RequiredFeatures);
            AdminApiSettings settings = new AdminApiSettings { Enabled = true };
            Assert.That(settings.TokenStoreKind, Is.EqualTo(TokenStoreKind.Auto));

            ITokenStore store = AdminApiServer.OpenTokenStore(settings, shared);

            Assert.That(store, Is.InstanceOf<RespTokenStore>());
            IssuedToken issued = await store.CreateAsync(Login(Guid.NewGuid()));
            Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True);

            store.Dispose();
            Assert.That(store.IsAvailable, Is.False);
            Assert.That(shared.IsAvailable, Is.True, "the store did not dispose a connection it was given");
            Assert.That((await Store.ValidateAsync(issued.Token)).IsValid, Is.True);
        }

        [Test]
        public void Settings_MemoryIgnoresASharedStoreTheHostOpened()
        {
            using SharedStore.SharedStoreConnection shared = SharedStore.SharedStoreConnection.Open(
                new SharedStore.SharedStoreSettings { Connection = m_connection }, RespTokenStore.RequiredFeatures);

            using ITokenStore store = AdminApiServer.OpenTokenStore(new AdminApiSettings { Enabled = true, TokenStore = "memory" }, shared);

            Assert.That(store, Is.InstanceOf<MemoryTokenStore>());
        }
    }
}

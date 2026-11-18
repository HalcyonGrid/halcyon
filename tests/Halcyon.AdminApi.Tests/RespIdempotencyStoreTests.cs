using System;
using System.Linq;
using System.Threading.Tasks;
using DotNet.Testcontainers.Containers;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Halcyon.SharedStore;
using NUnit.Framework;
using StackExchange.Redis;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The idempotency records on the real shared store (hypothesis H7 of brief 43: plain <c>SET key value NX PX ttl</c> works on Valkey and on Garnet in their
    /// default configurations), and the two copies of an API-hosting service that share them. Needs Docker: category Integration.
    /// </summary>
    [TestFixture(RespTokenStoreTests.Valkey)]
    [TestFixture(RespTokenStoreTests.Garnet)]
    [Category("Integration")]
    public sealed class RespIdempotencyStoreTests
    {
        private readonly string m_image;
        private IContainer m_server;
        private RespTokenStore m_tokensA;
        private RespTokenStore m_tokensB;
        private SharedStoreConnection m_copyA;
        private SharedStoreConnection m_copyB;

        public RespIdempotencyStoreTests(string image)
        {
            m_image = image;
        }

        [OneTimeSetUp]
        public async Task Start()
        {
            m_server = RespTokenStoreTests.BuildServer(m_image);
            await m_server.StartAsync();
            string connection = RespTokenStoreTests.ConnectionOf(m_server) + ",connectTimeout=3000,syncTimeout=3000,asyncTimeout=3000";
            m_tokensA = RespTokenStore.Connect(connection);
            m_tokensB = RespTokenStore.Connect(connection);
            m_copyA = m_tokensA.Connection;
            m_copyB = m_tokensB.Connection;
        }

        [OneTimeTearDown]
        public async Task Stop()
        {
            m_tokensA?.Dispose();
            m_tokensB?.Dispose();
            if (m_server != null)
                await m_server.DisposeAsync();
        }

        private static string Key()
        {
            return Convert.ToHexString(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray()).ToLowerInvariant();
        }

        [Test]
        public async Task OneRequestOwnsAKeyAndARepeatOnAnotherCopyGetsItsAnswer()
        {
            RespIdempotencyStore a = new RespIdempotencyStore(m_copyA);
            RespIdempotencyStore b = new RespIdempotencyStore(m_copyB);
            string key = Key();

            Assert.That(await a.TryReserveAsync(key, "hash"), Is.Null, "copy A owns the key");
            IdempotencyRecord seenByB = await b.TryReserveAsync(key, "hash");
            Assert.That(seenByB.Done, Is.False, "copy B meets it being served");

            await a.CompleteAsync(key, "hash", 202, "{\"jobId\":\"j-1\"}", "/v1/jobs/j-1");
            IdempotencyRecord replay = await b.TryReserveAsync(key, "hash");
            Assert.That(replay, Is.EqualTo(new IdempotencyRecord("hash", true, 202, "{\"jobId\":\"j-1\"}", "/v1/jobs/j-1")), "the other copy sees the answer");
        }

        [Test]
        public async Task ARecordHasALifetimeOf24HoursAndAReservationOfOneMinuteAndNothingElseIsInTheKey()
        {
            RespIdempotencyStore store = new RespIdempotencyStore(m_copyA);
            string key = Key();
            IDatabase db = m_copyA.Database;

            await store.TryReserveAsync(key, "hash");
            Assert.That(await db.KeyTimeToLiveAsync("halcyon:adminidem:" + key), Is.Not.Null.And.LessThanOrEqualTo(TimeSpan.FromSeconds(60)));

            await store.CompleteAsync(key, "hash", 200, "{\"exitCode\":63}", null);
            TimeSpan? ttl = await db.KeyTimeToLiveAsync("halcyon:adminidem:" + key);
            Assert.That(ttl, Is.Not.Null.And.GreaterThan(TimeSpan.FromHours(23)).And.LessThanOrEqualTo(TimeSpan.FromHours(24)));
            Assert.That((string)await db.StringGetAsync("halcyon:adminidem:" + key), Does.Not.Contain("Bearer"));
        }

        [Test]
        public async Task AFreedKeyCanBeUsedAgain()
        {
            RespIdempotencyStore store = new RespIdempotencyStore(m_copyA);
            string key = Key();
            await store.TryReserveAsync(key, "one");
            await store.ReleaseAsync(key);
            Assert.That(await store.TryReserveAsync(key, "two"), Is.Null);
        }

        [Test]
        public async Task TwoCopiesRacingForOneKeyHaveExactlyOneWinner()
        {
            RespIdempotencyStore a = new RespIdempotencyStore(m_copyA);
            RespIdempotencyStore b = new RespIdempotencyStore(m_copyB);

            for (int i = 0; i < 20; i++)
            {
                string key = Key();
                IdempotencyRecord[] results = await Task.WhenAll(a.TryReserveAsync(key, "h"), b.TryReserveAsync(key, "h"));
                Assert.That(results.Count(r => r == null), Is.EqualTo(1), "exactly one request runs");
            }
        }

        [Test]
        public async Task TheRateCountersOfTheTokenStoreCountAcrossCopies()
        {
            RespTokenStore a = m_tokensA;
            RespTokenStore b = m_tokensB;
            string key = "adminrate:" + Guid.NewGuid().ToString("N") + ":write";

            await a.IncrementThrottleAsync(key, TimeSpan.FromMinutes(1));
            await b.IncrementThrottleAsync(key, TimeSpan.FromMinutes(1));
            ThrottleCount third = await a.IncrementThrottleAsync(key, TimeSpan.FromMinutes(1));

            Assert.That(third.Count, Is.EqualTo(3), "a counter counts across copies");
        }
    }
}

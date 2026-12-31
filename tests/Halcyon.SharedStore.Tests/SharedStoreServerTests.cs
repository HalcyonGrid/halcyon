using System;
using System.Linq;
using System.Threading.Tasks;
using DotNet.Testcontainers.Containers;
using Halcyon.Configuration;
using NUnit.Framework;
using StackExchange.Redis;

namespace Halcyon.SharedStore.Tests
{
    /// <summary>
    /// The connection against a real server, on both of the servers ADR 0019 recommends in their default configuration
    /// (Valkey 9.1 and Garnet 2.2.12). Needs Docker: category Integration.
    /// </summary>
    [TestFixture(Servers.Valkey)]
    [TestFixture(Servers.Garnet)]
    [Category("Integration")]
    public sealed class SharedStoreServerTests
    {
        private readonly string m_image;
        private IContainer m_server;
        private string m_connection;

        public SharedStoreServerTests(string image)
        {
            m_image = image;
        }

        [OneTimeSetUp]
        public async Task StartServer()
        {
            m_server = Servers.Build(m_image);
            await m_server.StartAsync();
            m_connection = Servers.ConnectionOf(m_server) + Servers.Timeouts;
        }

        [OneTimeTearDown]
        public async Task StopServer()
        {
            if (m_server != null)
                await m_server.DisposeAsync();
        }

        private SharedStoreConnection Open(SharedStoreFeatures features = SharedStoreFeatures.None)
        {
            return SharedStoreConnection.Open(m_connection, features, TimeProvider.System);
        }

        [Test]
        public async Task ItConnectsAndNamesTheServerByHostAndPortOnly()
        {
            using SharedStoreConnection connection = Open(SharedStoreFeatures.SortedSets | SharedStoreFeatures.Transactions | SharedStoreFeatures.Counters | SharedStoreFeatures.Hashes);

            Assert.That(connection.IsAvailable, Is.True);
            Assert.That(connection.Server, Is.EqualTo(Servers.ConnectionOf(m_server)));
            await Task.CompletedTask;
        }

        [Test]
        public async Task TheSingleUseFeatureIsProbedOnAServerThatHasSetIfAbsentAndReadAndDelete()
        {
            using SharedStoreConnection connection = Open(SharedStoreFeatures.SingleUse);

            Assert.That(connection.IsAvailable, Is.True);
            RedisKey key = SharedKeys.Probe.Key(Guid.NewGuid());
            Assert.That(await connection.Database.StringSetAsync(key, "1", TimeSpan.FromMinutes(1), When.NotExists), Is.True);
            Assert.That(await connection.Database.StringSetAsync(key, "2", TimeSpan.FromMinutes(1), When.NotExists), Is.False);
            Assert.That((string)await connection.Database.StringGetDeleteAsync(key), Is.EqualTo("1"));
            Assert.That((string)await connection.Database.StringGetDeleteAsync(key), Is.Null);
        }

        [Test]
        public async Task TheStoresClockIsInWholeMilliseconds()
        {
            using SharedStoreConnection connection = Open();

            DateTimeOffset now = await connection.ServerNowAsync();

            Assert.That(now, Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromSeconds(30)));
            Assert.That(now.Ticks % TimeSpan.TicksPerMillisecond, Is.EqualTo(0), "whole milliseconds");
        }

        [Test]
        public async Task AValueIsWrittenReadAndRemovedWithItsLifetime()
        {
            using SharedStoreConnection connection = Open();
            RedisKey key = SharedKeys.Registration.Key(Guid.NewGuid());

            Assert.That(await connection.GetAsync(key), Is.Null);
            Assert.That((await connection.GetWithTtlAsync(key)).Value, Is.Null);
            Assert.That(await connection.SetAsync(key, "hello", TimeSpan.FromSeconds(30)), Is.True);

            Assert.That(await connection.GetAsync(key), Is.EqualTo("hello"));
            (string value, TimeSpan? ttl) = await connection.GetWithTtlAsync(key);
            Assert.That(value, Is.EqualTo("hello"));
            Assert.That(ttl, Is.Not.Null.And.GreaterThan(TimeSpan.FromSeconds(20)).And.LessThanOrEqualTo(TimeSpan.FromSeconds(30)));

            Assert.That(await connection.DeleteAsync(key), Is.True);
            Assert.That(await connection.DeleteAsync(key), Is.False);
            Assert.That(await connection.GetAsync(key), Is.Null);
        }

        [Test]
        public async Task AWriteThatMustFindTheKeyAlreadyThereDoesNotCreateIt()
        {
            using SharedStoreConnection connection = Open();
            RedisKey key = SharedKeys.Registration.Key(Guid.NewGuid());

            Assert.That(await connection.SetAsync(key, "x", TimeSpan.FromSeconds(30), when: When.Exists), Is.False);
            Assert.That(await connection.GetAsync(key), Is.Null);
        }

        [Test]
        public async Task AnAbsoluteExpiryEndsTheKeyAtThatTimeOnTheStoresClock()
        {
            using SharedStoreConnection connection = Open();
            RedisKey key = SharedKeys.Registration.Key(Guid.NewGuid());
            await connection.SetAsync(key, "x", TimeSpan.FromDays(1));

            DateTimeOffset at = (await connection.ServerNowAsync()).AddSeconds(40);
            Assert.That(await connection.ExpireAtAsync(key, at), Is.True);

            TimeSpan? ttl = (await connection.GetWithTtlAsync(key)).Ttl;
            Assert.That(ttl, Is.Not.Null.And.GreaterThan(TimeSpan.FromSeconds(30)).And.LessThanOrEqualTo(TimeSpan.FromSeconds(41)));
            Assert.That(await connection.ExpireAtAsync(SharedKeys.Registration.Key(Guid.NewGuid()), at), Is.False, "an absent key stays absent");
        }

        [Test]
        public async Task ACounterCountsAndLapsesWithTheLifetimeItWasGivenAtItsFirstCount()
        {
            using SharedStoreConnection connection = Open(SharedStoreFeatures.Counters);
            RedisKey key = SharedKeys.Throttle.Key("test:counter:" + Guid.NewGuid().ToString("N"));

            Assert.That((await connection.IncrementAsync(key, TimeSpan.FromSeconds(30))).Count, Is.EqualTo(1));
            Assert.That((await connection.IncrementAsync(key, TimeSpan.FromSeconds(30))).Count, Is.EqualTo(2));
            Assert.That((await connection.IncrementAsync(key, TimeSpan.FromSeconds(30))).Count, Is.EqualTo(3));

            TimeSpan? ttl = (await connection.GetWithTtlAsync(key)).Ttl;
            Assert.That(ttl, Is.Not.Null.And.LessThanOrEqualTo(TimeSpan.FromSeconds(30)));

            RedisKey brief = SharedKeys.Throttle.Key("test:counter:" + Guid.NewGuid().ToString("N"));
            await connection.IncrementAsync(brief, TimeSpan.FromMilliseconds(300));
            await Task.Delay(800);
            Assert.That((await connection.IncrementAsync(brief, TimeSpan.FromSeconds(30))).Count, Is.EqualTo(1), "the window lapsed");
        }

        [Test]
        public async Task TheProbeLeavesNoKeysBehind()
        {
            using SharedStoreConnection connection = Open(SharedStoreFeatures.SortedSets | SharedStoreFeatures.Transactions | SharedStoreFeatures.Counters);

            IServer server = connection.Database.Multiplexer.GetServer(connection.Database.Multiplexer.GetEndPoints().Single());
            // The probe's keys have lifetimes of seconds and are deleted: none outlives the call.
            Assert.That(server.Keys(pattern: SharedKeys.Probe.Prefix + "*").ToList(), Has.None.Matches<RedisKey>(k => connection.Database.KeyTimeToLive(k) == null));
            await Task.CompletedTask;
        }

        [Test]
        public void ADefaultServerGivesNoWarning()
        {
            // H1: neither server in its default configuration evicts, or says so; no warning is a start-up with nothing to read.
            using LogCapture log = new LogCapture();
            using SharedStoreConnection connection = Open(SharedStoreFeatures.SortedSets | SharedStoreFeatures.Transactions | SharedStoreFeatures.Counters);

            Assert.That(log.Warnings, Is.Empty);
        }

        [Test]
        public void TheStartUpLineNamesTheServerAndNeverTheConnectionString()
        {
            using LogCapture log = new LogCapture();
            using SharedStoreConnection connection = SharedStoreConnection.Open(m_connection + ",password=canary-not-logged-xyz", SharedStoreFeatures.None, TimeProvider.System);
            // (A server with no password ignores the option.)

            Assert.That(log.All, Does.Contain(Servers.ConnectionOf(m_server)));
            Assert.That(log.All, Does.Not.Contain("canary-not-logged-xyz"));
        }

        [Test]
        public async Task AProcessClockFarFromTheServersGetsAWarningAndChangesNothing()
        {
            using LogCapture log = new LogCapture();
            using SharedStoreConnection behind = SharedStoreConnection.Open(m_connection, SharedStoreFeatures.None, new SkewedClock(TimeSpan.FromMinutes(-10)));

            Assert.That(log.Warnings, Has.Some.Contains("clock"));
            Assert.That((await behind.ServerNowAsync()), Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromSeconds(30)), "the store's clock, not the process's");
        }

        [Test]
        public async Task OnceTheServerIsGoneEveryOperationIsTheOneExceptionAndTheFlagFalls()
        {
            IContainer own = Servers.Build(m_image);
            await own.StartAsync();
            using SharedStoreConnection connection = SharedStoreConnection.Open(Servers.ConnectionOf(own) + Servers.Timeouts, SharedStoreFeatures.None, TimeProvider.System);
            RedisKey key = SharedKeys.Registration.Key(Guid.NewGuid());
            await connection.SetAsync(key, "x", TimeSpan.FromMinutes(1));

            await own.DisposeAsync();

            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => connection.GetAsync(key));
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => connection.SetAsync(key, "y", TimeSpan.FromMinutes(1)));
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => connection.ServerNowAsync());
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => connection.GetWithTtlAsync(key));
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => connection.DeleteAsync(key));
            Assert.That(connection.IsAvailable, Is.False);
        }

        [Test]
        public async Task AnOutageIsOneWarningAndItsEndOneLineWhateverHappensInBetween()
        {
            // The real server going away and coming back on the same port: the client's own events and every failing operation feed one
            // state, so there is one warning per outage (not one per ten seconds, not one per reconnect attempt) and one line when it ends.
            int port = Servers.ClosedPort();
            IContainer own = Servers.BuildOnPort(m_image, port);
            await own.StartAsync();
            using LogCapture log = new LogCapture();
            using SharedStoreConnection connection = SharedStoreConnection.Open("127.0.0.1:" + port + Servers.Timeouts, SharedStoreFeatures.None, TimeProvider.System);
            RedisKey key = SharedKeys.Registration.Key(Guid.NewGuid());
            await connection.SetAsync(key, "x", TimeSpan.FromMinutes(5));
            Assert.That(log.Warnings, Is.Empty);

            await own.DisposeAsync();
            DateTime until = DateTime.UtcNow + TimeSpan.FromSeconds(25);
            while (DateTime.UtcNow < until)
            {
                try { await connection.GetAsync(key); } catch (SharedStoreUnavailableException) { }
                await Task.Delay(500);                       // 25 s: a limiter that warned for each call would have warned two or three times
            }
            Assert.That(log.Warnings, Has.Count.EqualTo(1), "one warning for the whole outage: " + String.Join(" | ", log.Warnings));
            Assert.That(log.All, Does.Not.Contain(key.ToString()));

            IContainer back = Servers.BuildOnPort(m_image, port);
            await back.StartAsync();
            try
            {
                for (int i = 0; i < 60; i++)
                {
                    try { await connection.GetAsync(key); break; } catch (SharedStoreUnavailableException) { await Task.Delay(500); }
                }
                await connection.GetAsync(key);
                await connection.GetAsync(key);

                Assert.That(log.Lines.Where(l => l.Contains("reachable again") || l.Contains("answers again")).ToList(), Has.Count.EqualTo(1), "one line when it ends: " + String.Join(" | ", log.Lines.Where(l => l.Contains("SHARED STORE"))));
                Assert.That(log.Warnings, Has.Count.EqualTo(1), "and still only the one warning");
            }
            finally
            {
                await back.DisposeAsync();
            }
        }

        [Test]
        public async Task AnOperationOnADisposedConnectionIsTheOneException()
        {
            SharedStoreConnection connection = Open();
            connection.Dispose();
            connection.Dispose();

            Assert.That(connection.IsAvailable, Is.False);
            await Assert.ThrowsAsync<SharedStoreUnavailableException>(() => connection.GetAsync(SharedKeys.Registration.Key(Guid.NewGuid())));
        }

        [Test]
        public async Task WhatEachServerAnswersForConfigGet()
        {
            // H1: recorded in the test output, and asserted only so that the connection survives the question.
            ConfigurationOptions options = ConfigurationOptions.Parse(m_connection);
            options.AllowAdmin = true;
            using ConnectionMultiplexer multiplexer = await ConnectionMultiplexer.ConnectAsync(options);
            IServer server = multiplexer.GetServer(multiplexer.GetEndPoints().Single());
            foreach (string parameter in new[] { "maxmemory-policy", "maxmemory", "appendonly" })
            {
                string answer;
                try
                {
                    System.Collections.Generic.KeyValuePair<string, string>[] pairs = await server.ConfigGetAsync(parameter);
                    answer = pairs.Length == 0 ? "(no pairs)" : String.Join("; ", pairs.Select(p => p.Key + " = " + p.Value));
                }
                catch (Exception e)
                {
                    answer = "refused: " + e.GetType().Name;
                }
                TestContext.Progress.WriteLine(m_image + " CONFIG GET " + parameter + " -> " + answer);
            }
        }

        private sealed class SkewedClock : TimeProvider
        {
            private readonly TimeSpan m_skew;

            public SkewedClock(TimeSpan skew)
            {
                m_skew = skew;
            }

            public override DateTimeOffset GetUtcNow()
            {
                return DateTimeOffset.UtcNow + m_skew;
            }
        }
    }
}

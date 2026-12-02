using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Halcyon.ImBridge;
using Halcyon.ImBridge.Messaging;
using Halcyon.SharedStore;
using NUnit.Framework;
using StackExchange.Redis;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The bridge's rate counters in the grid's shared store (brief 41 stage 1 item 8, brief 34): one bound for every copy, a lifetime on every key, keys in the store's own
    /// <c>imrate</c> namespace, and a store that cannot be reached refusing rather than allowing. Against a real Valkey (the one the Compose grid runs).
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class ImSharedRateCountersTests
    {
        private const string ValkeyImage = "valkey/valkey:9.1";

        private IContainer m_valkey;
        private string m_connection;

        [OneTimeSetUp]
        public async Task StartValkey()
        {
            m_valkey = new ContainerBuilder(ValkeyImage)
                .WithCommand("valkey-server", "--maxmemory-policy", "noeviction")
                .WithPortBinding(6379, true)
                .WithLabel("halcyon.integration-tests", "valkey")
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("Ready to accept connections"))
                .Build();
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await m_valkey.StartAsync(timeout.Token);
            m_connection = m_valkey.Hostname + ":" + m_valkey.GetMappedPublicPort(6379) + ",connectTimeout=3000,syncTimeout=3000,abortConnect=false";
        }

        [OneTimeTearDown]
        public async Task StopValkey()
        {
            if (m_valkey != null)
                await m_valkey.DisposeAsync();
        }

        private SharedStoreConnection Open()
        {
            return SharedStoreConnection.Open(new SharedStoreSettings { Connection = m_connection }, SharedStoreFeatures.Counters);
        }

        private static ImBridgeSettings Settings()
        {
            return new ImBridgeSettings();
        }

        [Test]
        public async Task TwoCopiesOnOneStoreShareTheMinuteBoundAndEachKeyHasALifetime()
        {
            using SharedStoreConnection storeA = Open(), storeB = Open();
            RateLimits copyA = new RateLimits(Settings(), new SharedRateCounters(storeA)), copyB = new RateLimits(Settings(), new SharedRateCounters(storeB));
            string account = "a-" + Guid.NewGuid().ToString("N").Substring(0, 8);

            int allowed = 0;
            for (int i = 0; i < 60; i++)
            {
                if (await (i % 2 == 0 ? copyA : copyB).TryMessageAsync(account, CancellationToken.None))
                    allowed++;
            }

            Assert.That(allowed, Is.EqualTo(20), "the limit, not the limit times two copies");

            ConnectionMultiplexer inspect = ConnectionMultiplexer.Connect(m_connection);
            try
            {
                IDatabase db = inspect.GetDatabase();
                TimeSpan? minute = await db.KeyTimeToLiveAsync("halcyon:imrate:m-" + account);
                TimeSpan? day = await db.KeyTimeToLiveAsync("halcyon:imrate:d-" + account);
                Assert.That(minute, Is.Not.Null.And.LessThanOrEqualTo(TimeSpan.FromSeconds(60)));
                Assert.That(day, Is.Not.Null.And.LessThanOrEqualTo(TimeSpan.FromDays(1)));
                Assert.That((long)await db.StringGetAsync("halcyon:imrate:d-" + account), Is.EqualTo(20), "the 40 refusals did not spend the day");
            }
            finally
            {
                inspect.Dispose();
            }
        }

        [Test]
        public async Task AWindowEndsWithItsLifetimeAndCountingStartsAgain()
        {
            using SharedStoreConnection store = Open();
            SharedRateCounters counters = new SharedRateCounters(store);
            string key = "w-" + Guid.NewGuid().ToString("N");

            Assert.That(await counters.TryCountAsync(key, TimeSpan.FromSeconds(2), 2, CancellationToken.None), Is.True);
            Assert.That(await counters.TryCountAsync(key, TimeSpan.FromSeconds(2), 2, CancellationToken.None), Is.True);
            Assert.That(await counters.TryCountAsync(key, TimeSpan.FromSeconds(2), 2, CancellationToken.None), Is.False);

            await Task.Delay(TimeSpan.FromMilliseconds(2400));
            Assert.That(await counters.TryCountAsync(key, TimeSpan.FromSeconds(2), 2, CancellationToken.None), Is.True);
        }

        [Test]
        public async Task AKnownRecipientAndARefusedNewOneAreRememberedAndForgottenInTheStoreForEveryCopy()
        {
            using SharedStoreConnection storeA = Open(), storeB = Open();
            RateLimits copyA = new RateLimits(new ImBridgeSettings { NewRecipientsPerHour = 1 }, new SharedRateCounters(storeA));
            RateLimits copyB = new RateLimits(new ImBridgeSettings { NewRecipientsPerHour = 1 }, new SharedRateCounters(storeB));
            string account = "a-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Guid first = Guid.NewGuid(), second = Guid.NewGuid();

            Assert.That(await copyA.TryRecipientAsync(account, first, CancellationToken.None), Is.True);
            Assert.That(await copyB.TryRecipientAsync(account, first, CancellationToken.None), Is.True, "another copy knows the recipient");
            Assert.That(await copyB.TryRecipientAsync(account, second, CancellationToken.None), Is.False, "the hour's one new recipient is spent");
            Assert.That(await copyA.TryRecipientAsync(account, second, CancellationToken.None), Is.False, "and a refusal made nobody known");
        }

        [Test]
        public async Task ThePhoneAndFloodCountersAreInTheStoreToo()
        {
            using SharedStoreConnection storeA = Open(), storeB = Open();
            ImBridgeSettings settings = new ImBridgeSettings { PhoneCommandsPerHour = 3, PairingFloodPerHour = 2 };
            RateLimits copyA = new RateLimits(settings, new SharedRateCounters(storeA)), copyB = new RateLimits(settings, new SharedRateCounters(storeB));
            Guid avatar = Guid.NewGuid();
            string address = "10.1." + Random.Shared.Next(256) + "." + Random.Shared.Next(256);

            Assert.That(await copyA.TryPhoneCommandAsync(avatar, CancellationToken.None), Is.True);
            Assert.That(await copyB.TryPhoneCommandAsync(avatar, CancellationToken.None), Is.True);
            Assert.That(await copyA.TryPhoneCommandAsync(avatar, CancellationToken.None), Is.True);
            Assert.That(await copyB.TryPhoneCommandAsync(avatar, CancellationToken.None), Is.False);

            Assert.That(await copyA.TryPairingFloodAsync(address, CancellationToken.None), Is.True);
            Assert.That(await copyB.TryPairingFloodAsync(address, CancellationToken.None), Is.True);
            Assert.That(await copyA.TryPairingFloodAsync(address, CancellationToken.None), Is.False);
        }

        [Test]
        public async Task AStoreThatCannotBeReachedRefusesWithTheOneExceptionTypeAndTheLogNamesNoKey()
        {
            SharedStoreConnection store = Open();
            RateLimits limits = new RateLimits(Settings(), new SharedRateCounters(store));
            store.Dispose();

            using (Halcyon.ServiceHost.Tests.Contract.LogCapture log = new Halcyon.ServiceHost.Tests.Contract.LogCapture())
            {
                Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.False);
                Assert.That(await limits.TryPhoneCommandAsync(Guid.NewGuid(), CancellationToken.None), Is.False);

                string text = log.Text();
                Assert.That(text, Does.Contain(nameof(SharedStoreUnavailableException)));
                Assert.That(text, Does.Not.Contain("a-abc12345").And.Not.Contain("halcyon:imrate"));
            }
        }
    }
}

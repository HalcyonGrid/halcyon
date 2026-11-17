using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.ImBridge.Messaging;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The rate limits of brief 41 decision 11 over the memory counters and a fake clock (the shared store's counters are tested against a real server in the integration tests, with
    /// the same expectations): the minute, the day, first contacts, <c>phone</c> commands and the pairing flood limit; what a refusal does and does not spend; the bound with two
    /// copies; and that a counter that cannot be read refuses.
    /// </summary>
    [TestFixture]
    public class RateLimitsTests
    {
        private ManualTimeProvider m_clock;

        [SetUp]
        public void SetUp()
        {
            m_clock = new ManualTimeProvider();
        }

        private static ImBridgeSettings Settings(int perMinute = 20, int perDay = 300, int newPerHour = 5, int phonePerHour = 3, int floodPerHour = 60)
        {
            return new ImBridgeSettings { RatePerMinute = perMinute, RatePerDay = perDay, NewRecipientsPerHour = newPerHour, PhoneCommandsPerHour = phonePerHour, PairingFloodPerHour = floodPerHour };
        }

        private RateLimits Limits(ImBridgeSettings settings, IRateCounters counters = null)
        {
            return new RateLimits(settings, counters ?? new MemoryRateCounters(m_clock));
        }

        [Test]
        public async Task TheTwentyFirstMessageInAMinuteIsRefusedAndTheNextMinuteStartsAgain()
        {
            RateLimits limits = Limits(Settings());

            for (int i = 0; i < 20; i++)
                Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.True, "message " + (i + 1));
            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.False);
            Assert.That(await limits.TryMessageAsync("a-other000", CancellationToken.None), Is.True, "the limit is per account");

            m_clock.Advance(TimeSpan.FromSeconds(61));
            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.True);
        }

        [Test]
        public async Task TheDayLimitHoldsAcrossMinutes()
        {
            RateLimits limits = Limits(Settings(perMinute: 2, perDay: 3));

            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.True);
            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.True);
            m_clock.Advance(TimeSpan.FromSeconds(61));
            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.True);
            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.False, "the fourth of the day");

            m_clock.Advance(TimeSpan.FromHours(24));
            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.True, "a day later");
        }

        [Test]
        public async Task AMessageRefusedForTheMinuteDoesNotSpendTheDay()
        {
            RateLimits limits = Limits(Settings(perMinute: 1, perDay: 2));

            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.True);
            for (int i = 0; i < 50; i++)
                Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.False);

            m_clock.Advance(TimeSpan.FromSeconds(61));
            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.True, "the day had one left: refusals cost nothing");
            m_clock.Advance(TimeSpan.FromSeconds(61));
            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.False, "and now it has none");
        }

        [Test]
        public async Task AKnownRecipientIsAlwaysAllowedAndTheSixthNewOneInAnHourIsNotAndIsNotRemembered()
        {
            RateLimits limits = Limits(Settings());
            Guid[] first = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
            foreach (Guid recipient in first)
                Assert.That(await limits.TryRecipientAsync("a-abc12345", recipient, CancellationToken.None), Is.True);

            Assert.That(await limits.TryRecipientAsync("a-abc12345", first[0], CancellationToken.None), Is.True, "a recipient already messaged");
            Guid sixth = Guid.NewGuid();
            Assert.That(await limits.TryRecipientAsync("a-abc12345", sixth, CancellationToken.None), Is.False);
            Assert.That(await limits.TryRecipientAsync("a-abc12345", sixth, CancellationToken.None), Is.False, "refused again: the refusal did not make it known");
            Assert.That(await limits.TryRecipientAsync("a-other000", sixth, CancellationToken.None), Is.True, "another account's own count");

            m_clock.Advance(TimeSpan.FromMinutes(61));
            Assert.That(await limits.TryRecipientAsync("a-abc12345", sixth, CancellationToken.None), Is.True, "the hour is over");
        }

        [Test]
        public async Task ThreePhoneCommandsAnHourPerAvatar()
        {
            RateLimits limits = Limits(Settings());
            Guid avatar = Guid.NewGuid();

            for (int i = 0; i < 3; i++)
                Assert.That(await limits.TryPhoneCommandAsync(avatar, CancellationToken.None), Is.True);
            Assert.That(await limits.TryPhoneCommandAsync(avatar, CancellationToken.None), Is.False);
            Assert.That(await limits.TryPhoneCommandAsync(Guid.NewGuid(), CancellationToken.None), Is.True, "another avatar's own count");

            m_clock.Advance(TimeSpan.FromMinutes(61));
            Assert.That(await limits.TryPhoneCommandAsync(avatar, CancellationToken.None), Is.True);
        }

        [Test]
        public async Task ThePairingFloodLimitIsPerSourceAddress()
        {
            RateLimits limits = Limits(Settings(floodPerHour: 2));

            Assert.That(await limits.TryPairingFloodAsync("10.0.0.7", CancellationToken.None), Is.True);
            Assert.That(await limits.TryPairingFloodAsync("10.0.0.7", CancellationToken.None), Is.True);
            Assert.That(await limits.TryPairingFloodAsync("10.0.0.7", CancellationToken.None), Is.False);
            Assert.That(await limits.TryPairingFloodAsync("10.0.0.8", CancellationToken.None), Is.True);
            Assert.That(await limits.TryPairingFloodAsync("fe80::1%eth0", CancellationToken.None), Is.True, "an address with colons is a key like any other");

            m_clock.Advance(TimeSpan.FromMinutes(61));
            Assert.That(await limits.TryPairingFloodAsync("10.0.0.7", CancellationToken.None), Is.True);
        }

        [Test]
        public async Task WithMemoryCountersTwoCopiesAllowTheLimitTimesTwoAndTheDocsSayThat()
        {
            RateLimits copyA = Limits(Settings()), copyB = Limits(Settings());

            int allowed = 0;
            for (int i = 0; i < 60; i++)
            {
                RateLimits copy = i % 2 == 0 ? copyA : copyB;
                if (await copy.TryMessageAsync("a-abc12345", CancellationToken.None))
                    allowed++;
            }

            Assert.That(allowed, Is.EqualTo(40), "20 a minute on each of two copies: the bound is the limit times the number of copies");
        }

        [Test]
        public async Task TwoCopiesOnOneSetOfCountersShareOneBound()
        {
            MemoryRateCounters shared = new MemoryRateCounters(m_clock);
            RateLimits copyA = Limits(Settings(), shared), copyB = Limits(Settings(), shared);

            int allowed = 0;
            for (int i = 0; i < 60; i++)
            {
                RateLimits copy = i % 2 == 0 ? copyA : copyB;
                if (await copy.TryMessageAsync("a-abc12345", CancellationToken.None))
                    allowed++;
            }

            Assert.That(allowed, Is.EqualTo(20), "what the shared store's counters do for every copy");
        }

        [Test]
        public async Task KeysAreBoundedWordLikeIdsThatNeverHoldAnAddressOrAName()
        {
            RecordingCounters recording = new RecordingCounters();
            RateLimits limits = Limits(Settings(), recording);
            string longest = "a-" + new string('x', 62);

            await limits.TryMessageAsync(longest, CancellationToken.None);
            await limits.TryRecipientAsync(longest, Guid.NewGuid(), CancellationToken.None);
            await limits.TryPhoneCommandAsync(Guid.NewGuid(), CancellationToken.None);
            await limits.TryPairingFloodAsync("203.0.113.9", CancellationToken.None);
            await limits.TryPairingFloodAsync("2001:db8::7%eth0", CancellationToken.None);

            Assert.That(recording.Keys, Is.Not.Empty);
            foreach (string key in recording.Keys)
            {
                Assert.That(key.Length, Is.LessThanOrEqualTo(128), key);
                Assert.That(key, Does.Match("^[A-Za-z0-9_-]+$"), "the store's Word rule");
                // Not the bare "203" or "2001": a random hash or UUID in the key contains those by chance in a few percent of runs. A whole address with its separators dropped
                // (seven digits or hex digits in a row) cannot appear by chance.
                Assert.That(key, Does.Not.Contain("2030113").And.Not.Contain("2001db8").And.Not.Contain("203.0.113.9").And.Not.Contain("203-0-113-9"), "an address is hashed, not written into a key");
            }
        }

        [Test]
        public async Task ACounterThatCannotBeReadRefusesAndNeverThrows()
        {
            RateLimits limits = Limits(Settings(), new RecordingCounters { Fail = true });

            Assert.That(await limits.TryMessageAsync("a-abc12345", CancellationToken.None), Is.False);
            Assert.That(await limits.TryRecipientAsync("a-abc12345", Guid.NewGuid(), CancellationToken.None), Is.False);
            Assert.That(await limits.TryPhoneCommandAsync(Guid.NewGuid(), CancellationToken.None), Is.False);
            Assert.That(await limits.TryPairingFloodAsync("10.0.0.7", CancellationToken.None), Is.False);
        }

        [Test]
        public void TheMemoryCountersForgetWhatIsOldSoTheTableIsBounded()
        {
            MemoryRateCounters counters = new MemoryRateCounters(m_clock);
            for (int i = 0; i < 2000; i++)
                counters.TryCountAsync("m-" + i, TimeSpan.FromMinutes(1), 5, CancellationToken.None).Wait();
            Assert.That(counters.EntryCount, Is.EqualTo(2000));

            m_clock.Advance(TimeSpan.FromMinutes(10));
            counters.TryCountAsync("m-new", TimeSpan.FromMinutes(1), 5, CancellationToken.None).Wait();

            Assert.That(counters.EntryCount, Is.LessThan(10), "expired windows are dropped");
        }

        /// <summary>Counters that record the keys they are asked about, or fail like an unreachable store.</summary>
        private sealed class RecordingCounters : IRateCounters
        {
            public List<string> Keys { get; } = new List<string>();
            public bool Fail { get; set; }

            public Task<bool> TryCountAsync(string key, TimeSpan window, int limit, CancellationToken cancellationToken)
            {
                Keys.Add(key);
                if (Fail)
                    throw new InvalidOperationException("the store is down (a test's)");
                return Task.FromResult(true);
            }

            public Task<bool> TryMarkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken)
            {
                Keys.Add(key);
                if (Fail)
                    throw new InvalidOperationException("the store is down (a test's)");
                return Task.FromResult(true);
            }

            public Task ForgetAsync(string key, CancellationToken cancellationToken)
            {
                Keys.Add(key);
                if (Fail)
                    throw new InvalidOperationException("the store is down (a test's)");
                return Task.CompletedTask;
            }

            public Task<bool> IsMarkedAsync(string key, CancellationToken cancellationToken)
            {
                Keys.Add(key);
                if (Fail)
                    throw new InvalidOperationException("the store is down (a test's)");
                return Task.FromResult(false);
            }

            public Task MarkAsync(string key, TimeSpan lifetime, CancellationToken cancellationToken)
            {
                Keys.Add(key);
                if (Fail)
                    throw new InvalidOperationException("the store is down (a test's)");
                return Task.CompletedTask;
            }
        }
    }
}

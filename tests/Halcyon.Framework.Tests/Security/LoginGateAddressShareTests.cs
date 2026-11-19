using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Security
{
    /// <summary>
    /// The per-address share of the login gate (owner decision 2026-11-18): one client address may hold at most
    /// <c>login_max_pending_per_address</c> of the slots, so that whoever abuses the gate can do it only from behind one NAT layer.
    /// </summary>
    [TestFixture]
    public class LoginGateAddressShareTests
    {
        private static readonly IPAddress A = IPAddress.Parse("203.0.113.7");
        private static readonly IPAddress B = IPAddress.Parse("203.0.113.8");

        private static IDisposable Enter(LoginGate gate, IPAddress address, out GateRefusal refusal)
        {
            return gate.TryEnter(address, out refusal);
        }

        private static IConfig Security(params (string Key, object Value)[] values)
        {
            IConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig("Security");
            foreach ((string key, object value) in values)
                config.Set(key, value);
            return config;
        }

        // ---- (a) an address at its share is busy while another still gets a slot ----

        [Test]
        public void AnAddressAtItsShareIsRefusedAndTakesNoSlotFromAnyoneElse()
        {
            LoginGate gate = new LoginGate(10, 2);

            IDisposable one = Enter(gate, A, out GateRefusal r1);
            IDisposable two = Enter(gate, A, out GateRefusal r2);
            Assert.That(one, Is.Not.Null);
            Assert.That(two, Is.Not.Null);
            Assert.That(new[] { r1, r2 }, Is.All.EqualTo(GateRefusal.None));

            IDisposable three = Enter(gate, A, out GateRefusal refused);
            Assert.That(three, Is.Null, "a third from that address is refused");
            Assert.That(refused, Is.EqualTo(GateRefusal.AddressShare));
            Assert.That(gate.InUse, Is.EqualTo(2), "a refusal holds no slot of the global count");
            Assert.That(gate.InUseBy(A), Is.EqualTo(2));

            IDisposable other = Enter(gate, B, out GateRefusal otherRefusal);
            Assert.That(other, Is.Not.Null, "another address still gets a slot");
            Assert.That(otherRefusal, Is.EqualTo(GateRefusal.None));
            Assert.That(gate.InUse, Is.EqualTo(3));

            one.Dispose();
            IDisposable again = Enter(gate, A, out _);
            Assert.That(again, Is.Not.Null, "a slot given back is the address's to take again");
        }

        [Test]
        public void NoKnownAddressMeansOnlyTheGlobalCapApplies()
        {
            LoginGate gate = new LoginGate(3, 1);

            IDisposable a = Enter(gate, null, out _);
            IDisposable b = Enter(gate, null, out GateRefusal refusal);
            Assert.That(a, Is.Not.Null);
            Assert.That(b, Is.Not.Null, "no address, no share to hold it to");
            Assert.That(refusal, Is.EqualTo(GateRefusal.None));
            Assert.That(gate.AddressesHolding, Is.EqualTo(0));
            a.Dispose();
            b.Dispose();
            Assert.That(gate.InUse, Is.EqualTo(0));
        }

        // ---- (b) the global cap still holds ----

        [Test]
        public void TheGlobalCapStillHoldsAcrossAddresses()
        {
            LoginGate gate = new LoginGate(3, 2);
            List<IDisposable> held = new List<IDisposable>();
            foreach (string last in new[] { "1", "2", "3" })
            {
                IDisposable slot = Enter(gate, IPAddress.Parse("198.51.100." + last), out _);
                Assert.That(slot, Is.Not.Null, last);
                held.Add(slot);
            }

            IDisposable fourth = Enter(gate, IPAddress.Parse("198.51.100.4"), out GateRefusal refusal);
            Assert.That(fourth, Is.Null);
            Assert.That(refusal, Is.EqualTo(GateRefusal.Full), "a new address, and the process is full: busy, not the share");
            Assert.That(gate.InUse, Is.EqualTo(3));
            Assert.That(gate.AddressesHolding, Is.EqualTo(3), "a refusal leaves no entry behind");

            // The caller with no address (the admin API's account routes) takes the same slots.
            Assert.That(gate.TryEnter(), Is.Null);

            // An address under its share, in a full process, is told the process is full.
            IDisposable second = Enter(gate, IPAddress.Parse("198.51.100.1"), out GateRefusal full);
            Assert.That(second, Is.Null);
            Assert.That(full, Is.EqualTo(GateRefusal.Full));

            foreach (IDisposable slot in held)
                slot.Dispose();
            Assert.That(gate.InUse, Is.EqualTo(0));
            Assert.That(gate.AddressesHolding, Is.EqualTo(0));
        }

        [Test]
        public void AnAddressOverItsShareIsToldSoEvenWhenTheProcessIsFull()
        {
            LoginGate gate = new LoginGate(2, 2);
            using (Enter(gate, A, out _))
            using (Enter(gate, A, out _))
            {
                IDisposable third = Enter(gate, A, out GateRefusal refusal);
                Assert.That(third, Is.Null);
                Assert.That(refusal, Is.EqualTo(GateRefusal.AddressShare), "the address that holds the slots is named, not the full process");
            }
        }

        // ---- (c) a slot is given back on every path, for both counters ----

        private static void AssertEmpty(LoginGate gate)
        {
            Assert.That(gate.InUse, Is.EqualTo(0), "the global count");
            Assert.That(gate.InUseBy(A), Is.EqualTo(0), "the address's count");
            Assert.That(gate.AddressesHolding, Is.EqualTo(0), "the table has no entry for it");
        }

        [Test]
        public async Task ASlotIsGivenBackOnSuccessFailureExceptionAndCancellation()
        {
            LoginGate gate = new LoginGate(4, 2);

            // success
            using (Enter(gate, A, out _))
                Assert.That(gate.InUseBy(A), Is.EqualTo(1));
            AssertEmpty(gate);

            // an exception thrown while the slot is held
            Assert.Throws<InvalidOperationException>(() =>
            {
                using (Enter(gate, A, out _))
                    throw new InvalidOperationException("the store broke");
            });
            AssertEmpty(gate);

            // cancellation
            using (CancellationTokenSource cts = new CancellationTokenSource())
            {
                Task task = Task.Run(async () =>
                {
                    using (Enter(gate, A, out _))
                        await Task.Delay(Timeout.Infinite, cts.Token);
                });
                SpinWait.SpinUntil(() => gate.InUseBy(A) == 1, TimeSpan.FromSeconds(10));
                Assert.That(gate.InUseBy(A), Is.EqualTo(1));
                cts.Cancel();
                try
                {
                    await task;
                    Assert.Fail("the task was cancelled");
                }
                catch (OperationCanceledException)
                {
                }
            }
            AssertEmpty(gate);

            // disposed twice frees one slot, not two
            IDisposable first = Enter(gate, A, out _);
            IDisposable second = Enter(gate, A, out _);
            first.Dispose();
            first.Dispose();
            Assert.That(gate.InUse, Is.EqualTo(1));
            Assert.That(gate.InUseBy(A), Is.EqualTo(1));
            second.Dispose();
            AssertEmpty(gate);
        }

        // ---- (d) the table cannot grow past the live holders ----

        [Test]
        public void ManyDistinctAddressesCannotGrowTheTablePastTheSlotsHeld()
        {
            LoginGate gate = new LoginGate(50, 1);
            List<IDisposable> held = new List<IDisposable>();

            for (int i = 0; i < 20000; i++)
            {
                IPAddress sprayed = new IPAddress(new byte[] { 10, (byte)(i >> 16), (byte)(i >> 8), (byte)i });
                IDisposable slot = Enter(gate, sprayed, out GateRefusal refusal);
                if (slot == null)
                {
                    Assert.That(refusal, Is.EqualTo(GateRefusal.Full));
                    continue;
                }

                if (i % 2 == 0)
                    held.Add(slot);
                else
                    slot.Dispose();

                Assert.That(gate.AddressesHolding, Is.LessThanOrEqualTo(gate.InUse), "never more entries than slots held");
                Assert.That(gate.AddressesHolding, Is.LessThanOrEqualTo(50));
            }

            Assert.That(gate.AddressesHolding, Is.EqualTo(held.Count));
            foreach (IDisposable slot in held)
                slot.Dispose();
            Assert.That(gate.AddressesHolding, Is.EqualTo(0), "entries exist only while an address holds a slot");
            Assert.That(gate.InUse, Is.EqualTo(0));
        }

        // ---- (e) concurrency: the check and the take are one step ----

        [Test]
        public void ParallelLoginsFromOneAddressNeverHoldMoreThanTheShare()
        {
            LoginGate gate = new LoginGate(100, 3);
            int highest = 0;
            int holding = 0;
            int taken = 0;

            Parallel.For(0, 20000, new ParallelOptions { MaxDegreeOfParallelism = 32 }, n =>
            {
                IDisposable slot = Enter(gate, A, out _);
                if (slot == null)
                    return;

                Interlocked.Increment(ref taken);
                Raise(ref highest, Interlocked.Increment(ref holding));
                Thread.SpinWait(300);
                Interlocked.Decrement(ref holding);
                slot.Dispose();
            });

            Assert.That(highest, Is.LessThanOrEqualTo(3), "counted by the test, not read from the gate");
            Assert.That(taken, Is.GreaterThan(0));
            AssertEmpty(gate);
        }

        [Test]
        public void ParallelLoginsFromManyAddressesKeepBothCounts()
        {
            LoginGate gate = new LoginGate(8, 2);
            int highest = 0;
            int holding = 0;
            int highestPerAddress = 0;
            ConcurrentDictionary<string, int> perAddress = new ConcurrentDictionary<string, int>();

            Parallel.For(0, 20000, new ParallelOptions { MaxDegreeOfParallelism = 32 }, i =>
            {
                IPAddress who = IPAddress.Parse("192.0.2." + (i % 5));
                IDisposable slot = Enter(gate, who, out _);
                if (slot == null)
                    return;

                Raise(ref highest, Interlocked.Increment(ref holding));
                Raise(ref highestPerAddress, perAddress.AddOrUpdate(who.ToString(), 1, (_, old) => old + 1));
                Thread.SpinWait(300);
                perAddress.AddOrUpdate(who.ToString(), 0, (_, old) => old - 1);
                Interlocked.Decrement(ref holding);
                slot.Dispose();
            });

            Assert.That(highest, Is.LessThanOrEqualTo(8));
            Assert.That(highestPerAddress, Is.LessThanOrEqualTo(2));
            Assert.That(gate.InUse, Is.EqualTo(0));
            Assert.That(gate.AddressesHolding, Is.EqualTo(0));
        }

        private static void Raise(ref int highest, int now)
        {
            int seen;
            while (now > (seen = Volatile.Read(ref highest)) && Interlocked.CompareExchange(ref highest, now, seen) != seen)
            {
            }
        }

        // ---- (f) IPv6 counts by its /64, as the throttle does; IPv4-mapped counts as IPv4 ----

        [Test]
        public void AnIPv6SixtyFourSharesOneCounterAndAnotherSixtyFourDoesNot()
        {
            LoginGate gate = new LoginGate(10, 1);

            IDisposable held = Enter(gate, IPAddress.Parse("2001:db8:1:2::1"), out _);
            Assert.That(held, Is.Not.Null);

            IDisposable sameNetwork = Enter(gate, IPAddress.Parse("2001:db8:1:2:ffff:eeee:dddd:9"), out GateRefusal refusal);
            Assert.That(sameNetwork, Is.Null, "a subscriber holds a whole /64, so the privacy addresses of one household are one address");
            Assert.That(refusal, Is.EqualTo(GateRefusal.AddressShare));
            Assert.That(gate.InUseBy(IPAddress.Parse("2001:db8:1:2:aaaa::7")), Is.EqualTo(1));

            IDisposable otherNetwork = Enter(gate, IPAddress.Parse("2001:db8:1:3::1"), out _);
            Assert.That(otherNetwork, Is.Not.Null, "the next /64 is another subscriber");
            Assert.That(gate.AddressesHolding, Is.EqualTo(2));
            held.Dispose();
            otherNetwork.Dispose();
            Assert.That(gate.AddressesHolding, Is.EqualTo(0));
        }

        [Test]
        public void AnIPv4MappedAddressIsTheIPv4AddressItMaps()
        {
            LoginGate gate = new LoginGate(10, 1);

            using (Enter(gate, IPAddress.Parse("192.0.2.9"), out _))
            {
                IDisposable mapped = Enter(gate, IPAddress.Parse("::ffff:192.0.2.9"), out GateRefusal refusal);
                Assert.That(mapped, Is.Null);
                Assert.That(refusal, Is.EqualTo(GateRefusal.AddressShare));
            }
        }

        [Test]
        public void TheGateKeysOnExactlyWhatTheThrottleKeysOn()
        {
            string[] all = { "192.0.2.9", "::ffff:192.0.2.9", "2001:db8:1:2::1", "2001:db8:1:2:ffff::9", "2001:db8:1:3::1", "198.51.100.1" };
            foreach (string text in all)
            {
                IPAddress address = IPAddress.Parse(text);
                LoginGate gate = new LoginGate(4, 1);
                using (Enter(gate, address, out _))
                {
                    foreach (string other in all)
                    {
                        bool sameForThrottle = LoginThrottle.AddressPart(address) == LoginThrottle.AddressPart(IPAddress.Parse(other));
                        IDisposable second = Enter(gate, IPAddress.Parse(other), out _);
                        Assert.That(second == null, Is.EqualTo(sameForThrottle), text + " and " + other);
                        second?.Dispose();
                    }
                }
            }
        }

        // ---- the setting ----

        [Test]
        public void TheShareIsAQuarterOfTheCapacityAtLeastTwoAndNeverAboveIt()
        {
            Assert.That(LoginGate.DefaultPerAddress(1), Is.EqualTo(1));
            Assert.That(LoginGate.DefaultPerAddress(2), Is.EqualTo(2));
            Assert.That(LoginGate.DefaultPerAddress(4), Is.EqualTo(2));
            Assert.That(LoginGate.DefaultPerAddress(64), Is.EqualTo(16));
            Assert.That(LoginGate.DefaultPerAddress(100000), Is.EqualTo(25000));

            Assert.That(new LoginGate(64).PerAddress, Is.EqualTo(16), "no share given is the default");
            Assert.That(new LoginGate(64, 0).PerAddress, Is.EqualTo(16), "0 is the default, not no limit and not a gate nobody can pass");
            Assert.That(new LoginGate(64, 64).PerAddress, Is.EqualTo(64), "the whole capacity is no per-address limit");
            Assert.Throws<ArgumentOutOfRangeException>(() => new LoginGate(64, 65));
            Assert.Throws<ArgumentOutOfRangeException>(() => new LoginGate(64, -1));
        }

        [Test]
        public void ConfigureReadsTheShareAndChecksIt()
        {
            try
            {
                LoginGate.Configure(Security(("login_max_pending", 40)));
                Assert.That(LoginGate.Shared.Capacity, Is.EqualTo(40));
                Assert.That(LoginGate.Shared.PerAddress, Is.EqualTo(10));

                LoginGate.Configure(Security(("login_max_pending", 40), ("login_max_pending_per_address", 6)));
                Assert.That(LoginGate.Shared.PerAddress, Is.EqualTo(6));

                LoginGate.Configure(Security(("login_max_pending", 40), ("login_max_pending_per_address", 0)));
                Assert.That(LoginGate.Shared.PerAddress, Is.EqualTo(10), "0 is the documented default");

                LoginGate.Configure(Security(("login_max_pending", 40), ("login_max_pending_per_address", 40)));
                Assert.That(LoginGate.Shared.PerAddress, Is.EqualTo(40));

                foreach (int bad in new[] { -1, 41, 100001 })
                {
                    ArgumentException e = Assert.Throws<ArgumentException>(
                        () => LoginGate.Configure(Security(("login_max_pending", 40), ("login_max_pending_per_address", bad))), bad.ToString());
                    Assert.That(e.Message, Does.Contain("login_max_pending_per_address"));
                }

                // A share larger than the capacity is refused, naming both keys.
                ArgumentException both = Assert.Throws<ArgumentException>(
                    () => LoginGate.Configure(Security(("login_max_pending", 5), ("login_max_pending_per_address", 6))));
                Assert.That(both.Message, Does.Contain("login_max_pending"));

                LoginGate.Configure(null);
                Assert.That(LoginGate.Shared.PerAddress, Is.EqualTo(LoginGate.DefaultPerAddress(LoginGate.DefaultCapacity)));
            }
            finally
            {
                LoginGate.Configure(null);
            }
        }

        // ---- the log line is rate limited ----

        private sealed class ManualClock : TimeProvider
        {
            private DateTimeOffset m_now = new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow()
            {
                return m_now;
            }

            public void Advance(TimeSpan by)
            {
                m_now += by;
            }
        }

        [Test]
        public void TheLogLineForAShareRefusalIsRateLimitedAndSaysHowManyWereSkipped()
        {
            ManualClock clock = new ManualClock();
            LoginGate gate = new LoginGate(10, 1, clock);

            Assert.That(gate.ShouldLogShareRefusal(out long skipped), Is.True, "the first is logged");
            Assert.That(skipped, Is.EqualTo(0));
            for (int i = 0; i < 1000; i++)
                Assert.That(gate.ShouldLogShareRefusal(out _), Is.False);

            clock.Advance(LoginGate.ShareLogInterval + TimeSpan.FromSeconds(1));
            Assert.That(gate.ShouldLogShareRefusal(out skipped), Is.True, "and one more after the interval");
            Assert.That(skipped, Is.EqualTo(1000));
            Assert.That(gate.ShouldLogShareRefusal(out _), Is.False);
        }
    }
}

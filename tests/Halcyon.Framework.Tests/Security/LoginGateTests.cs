using System;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Security
{
    /// <summary>The bound on logins checked at once (review F10).</summary>
    [TestFixture]
    public class LoginGateTests
    {
        private static IConfig Security(params (string Key, object Value)[] values)
        {
            IConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig("Security");
            foreach ((string key, object value) in values)
                config.Set(key, value);
            return config;
        }

        [Test]
        public void ALoginPastTheCapacityIsRefusedAtOnceAndASlotFreedIsReused()
        {
            LoginGate gate = new LoginGate(2);

            IDisposable first = gate.TryEnter();
            IDisposable second = gate.TryEnter();
            Assert.That(first, Is.Not.Null);
            Assert.That(second, Is.Not.Null);
            Assert.That(gate.InUse, Is.EqualTo(2));

            Assert.That(gate.TryEnter(), Is.Null, "the third is told to come back");
            Assert.That(gate.InUse, Is.EqualTo(2), "a refusal holds nothing");

            first.Dispose();
            first.Dispose();   // twice frees one slot, not two
            Assert.That(gate.InUse, Is.EqualTo(1));
            IDisposable third = gate.TryEnter();
            Assert.That(third, Is.Not.Null);
            Assert.That(gate.TryEnter(), Is.Null);
            second.Dispose();
            third.Dispose();
            Assert.That(gate.InUse, Is.EqualTo(0));
        }

        [Test]
        public void ManyThreadsNeverHoldMoreThanTheCapacity()
        {
            LoginGate gate = new LoginGate(8);
            int highest = 0;
            int holding = 0;

            System.Threading.Tasks.Parallel.For(0, 2000, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 32 }, _ =>
            {
                IDisposable slot = gate.TryEnter();
                if (slot == null)
                    return;

                // Counted by the test, not read from the gate: a refused caller briefly raises the gate's own counter.
                int now = System.Threading.Interlocked.Increment(ref holding);
                int seen;
                while (now > (seen = System.Threading.Volatile.Read(ref highest)) && System.Threading.Interlocked.CompareExchange(ref highest, now, seen) != seen)
                {
                }
                System.Threading.Thread.SpinWait(200);
                System.Threading.Interlocked.Decrement(ref holding);
                slot.Dispose();
            });

            Assert.That(highest, Is.LessThanOrEqualTo(8));
            Assert.That(gate.InUse, Is.EqualTo(0));
        }

        [Test]
        public void TheCapacityIsASecuritySettingSizedFromTheProcessorCountByDefault()
        {
            LoginGate before = LoginGate.Shared;
            try
            {
                LoginGate.Configure(null);
                Assert.That(LoginGate.Shared.Capacity, Is.EqualTo(LoginGate.DefaultCapacity));
                Assert.That(LoginGate.DefaultCapacity, Is.EqualTo(Math.Max(4, Environment.ProcessorCount * 8)));

                LoginGate.Configure(Security(("login_max_pending", 5)));
                Assert.That(LoginGate.Shared.Capacity, Is.EqualTo(5));

                foreach (int bad in new[] { 0, -3, 100001 })
                {
                    ArgumentException e = Assert.Throws<ArgumentException>(() => LoginGate.Configure(Security(("login_max_pending", bad))), bad.ToString());
                    Assert.That(e.Message, Does.Contain("login_max_pending"));
                }
            }
            finally
            {
                LoginGate.Configure(null);
            }
        }
    }
}

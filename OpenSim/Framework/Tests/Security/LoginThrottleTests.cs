using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Security;
using NUnit.Framework;

namespace OpenSim.Framework.Tests.Security
{
    /// <summary>The login throttle (ADR 0019 point 6, ADR 0021 point 9) on counters in memory.</summary>
    [TestFixture]
    public class LoginThrottleTests
    {
        private sealed class ManualClock : TimeProvider
        {
            public DateTimeOffset Now = new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow()
            {
                return Now;
            }
        }

        private static readonly IPAddress Home = IPAddress.Parse("192.0.2.10");

        private static LoginThrottle Throttle(ManualClock clock, int perName = 3, int perAddress = 10)
        {
            return new LoginThrottle(new MemoryThrottleCounters(clock), new ThrottleLimits(perName, perAddress, TimeSpan.FromMinutes(15)), "test");
        }

        [Test]
        public async Task ANameIsRefusedAfterItsLimitUntilTheWindowLapses()
        {
            ManualClock clock = new ManualClock();
            LoginThrottle throttle = Throttle(clock);

            for (int i = 0; i < 3; i++)
                Assert.That((await throttle.AttemptAsync("Test Admin", Home)).Allowed, Is.True, "attempt " + (i + 1));

            ThrottleDecision refused = await throttle.AttemptAsync("Test Admin", Home);
            Assert.That(refused.Allowed, Is.False);
            Assert.That(refused.RetryAfter, Is.GreaterThan(TimeSpan.Zero).And.LessThanOrEqualTo(TimeSpan.FromMinutes(15)));
            Assert.That((await throttle.AttemptAsync("Other User", Home)).Allowed, Is.True, "another name from the same address");

            clock.Now += TimeSpan.FromMinutes(16);
            Assert.That((await throttle.AttemptAsync("Test Admin", Home)).Allowed, Is.True, "the window lapsed");
        }

        [Test]
        public async Task SpellingsOfOneNameShareACounter()
        {
            // Review L3: "Admin", "admin " and "ADMIN  user" are the same account to the user table.
            LoginThrottle throttle = Throttle(new ManualClock());

            await throttle.AttemptAsync("Test Admin", Home);
            await throttle.AttemptAsync("  test   ADMIN ", IPAddress.Parse("198.51.100.1"));
            await throttle.AttemptAsync("TEST admin", IPAddress.Parse("198.51.100.2"));

            Assert.That((await throttle.AttemptAsync("test admin", IPAddress.Parse("198.51.100.3"))).Allowed, Is.False);
            Assert.That(LoginThrottle.CanonicalName("  Test \t  Admin "), Is.EqualTo("test admin"));
        }

        [Test]
        public async Task ASuccessForgetsTheNameAndCostsTheAddressNothing()
        {
            LoginThrottle throttle = Throttle(new ManualClock(), perName: 2, perAddress: 2);

            await throttle.AttemptAsync("Test Admin", Home);
            await throttle.AttemptAsync("Test Admin", Home);
            await throttle.SucceededAsync("Test Admin");
            Assert.That((await throttle.AttemptAsync("Test Admin", Home)).Allowed, Is.True, "the name starts again");

            // A reverse proxy: every viewer comes from one address, and logging in many times locks nobody out.
            for (int i = 0; i < 50; i++)
            {
                Assert.That((await throttle.AttemptAsync("Resident " + i, Home)).Allowed, Is.True, "success " + i);
                await throttle.SucceededAsync("Resident " + i);
            }

            await throttle.FailedAsync(Home);
            await throttle.FailedAsync(Home);
            Assert.That((await throttle.AttemptAsync("Someone Else", Home)).Allowed, Is.False, "the address has had its two failures");
            Assert.That((await throttle.AttemptAsync("Someone Else", IPAddress.Parse("198.51.100.4"))).Allowed, Is.True);
        }

        [Test]
        public async Task AnAddressOverItsLimitAddsNoCounterForAName()
        {
            // Review L3: an address spraying names makes at most its limit of name counters in a window.
            LoginThrottle throttle = new LoginThrottle(new MemoryThrottleCounters(new ManualClock()), new ThrottleLimits(1, 2, TimeSpan.FromMinutes(15)), "test");

            await throttle.AttemptAsync("One Name", Home);
            await throttle.FailedAsync(Home);
            await throttle.AttemptAsync("Two Name", Home);
            await throttle.FailedAsync(Home);
            Assert.That((await throttle.AttemptAsync("Three Name", Home)).Allowed, Is.False);

            // Had the refused attempt counted against "Three Name", this would be its second attempt and refused.
            Assert.That((await throttle.AttemptAsync("Three Name", IPAddress.Parse("198.51.100.9"))).Allowed, Is.True);
        }

        [Test]
        public void AddressesAreCountedWholeForIPv4AndByTheir64ForIPv6()
        {
            Assert.That(LoginThrottle.AddressPart(IPAddress.Parse("192.0.2.10")), Is.EqualTo("192.0.2.10"));
            Assert.That(LoginThrottle.AddressPart(IPAddress.Parse("::ffff:192.0.2.10")), Is.EqualTo("192.0.2.10"));
            Assert.That(LoginThrottle.AddressPart(IPAddress.Parse("2001:db8:1:2:aaaa:bbbb:cccc:dddd")), Is.EqualTo("2001:db8:1:2::/64"));
            Assert.That(LoginThrottle.AddressPart(IPAddress.Parse("2001:db8:1:2::1")), Is.EqualTo(LoginThrottle.AddressPart(IPAddress.Parse("2001:db8:1:2:ffff::9"))));
            Assert.That(LoginThrottle.AddressPart(null), Is.EqualTo("unknown"));
        }

        [Test]
        public void TheCountersHoldNoName()
        {
            LoginThrottle throttle = Throttle(new ManualClock());
            Assert.That(throttle.NameKey("Grid Owner"), Does.Match("^test:name:[0-9a-f]{32}$"), "a hash, not the name");
            Assert.That(throttle.NameKey("Test Admin").Length, Is.LessThan(64));
        }

        [Test]
        public async Task TheMemoryCountersSweepWhenTheyGrow()
        {
            ManualClock clock = new ManualClock();
            MemoryThrottleCounters counters = new MemoryThrottleCounters(clock);
            foreach (int i in Enumerable.Range(0, MemoryThrottleCounters.SweepAbove))
                await counters.IncrementAsync("k" + i, TimeSpan.FromMinutes(1));

            clock.Now += TimeSpan.FromMinutes(2);
            (long count, TimeSpan _) = await counters.IncrementAsync("new", TimeSpan.FromMinutes(1));
            Assert.That(count, Is.EqualTo(1));
            Assert.That((await counters.IncrementAsync("k0", TimeSpan.FromMinutes(1))).Count, Is.EqualTo(1), "swept, so it starts again");
        }

        private static IConfig Off()
        {
            IConfigSource source = new ConfigSource();
            source.AddConfig("Security").Set("throttle_viewer_logins", false);
            return source.Configs["Security"];
        }

        [Test]
        public void TheViewerThrottleIsOnByDefaultAndCanBeTurnedOff()
        {
            LoginThrottle before = LoginThrottle.Viewer;
            try
            {
                LoginThrottle.ConfigureViewer(null, null);
                Assert.That(LoginThrottle.Viewer, Is.Not.Null);
                Assert.That(LoginThrottle.Viewer.Limits, Is.EqualTo(ThrottleLimits.Viewer));

                LoginThrottle.ConfigureViewer(Off(), null);
                Assert.That(LoginThrottle.Viewer, Is.Null);
            }
            finally
            {
                LoginThrottle.ConfigureViewer(null, null);
                if (before == null)
                {
                    LoginThrottle.ConfigureViewer(Off(), null);
                }
            }
        }
    }
}

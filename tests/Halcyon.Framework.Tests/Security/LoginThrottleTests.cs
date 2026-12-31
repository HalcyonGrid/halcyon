using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Security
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

        private static readonly IPAddress Elsewhere = IPAddress.Parse("198.51.100.1");

        private static LoginThrottle Throttle(ManualClock clock, int perPair = 3, int perAddress = 10)
        {
            return new LoginThrottle(new MemoryThrottleCounters(clock), new ThrottleLimits(perPair, perAddress, TimeSpan.FromMinutes(15)), "test");
        }

        [Test]
        public async Task AnAddressIsRefusedAtANameAfterItsLimitUntilTheWindowLapses()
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
        public async Task AnAttackersAttemptsAtANameNeverRefuseAnotherAddress()
        {
            // The owner's address has its own count, whatever the rest of the world did to the name.
            LoginThrottle throttle = Throttle(new ManualClock(), perPair: 2, perAddress: 1000);

            for (int i = 0; i < 50; i++)
            {
                IPAddress attacker = IPAddress.Parse("203.0.113." + (i + 1));
                for (int guess = 0; guess < 5; guess++)
                {
                    await throttle.AttemptAsync("Test Admin", attacker);
                    await throttle.FailedAsync("Test Admin", attacker);
                }
            }

            Assert.That((await throttle.AttemptAsync("Test Admin", Home)).Allowed, Is.True, "the owner's address");
            Assert.That((await throttle.AttemptAsync("Test Admin", IPAddress.Parse("203.0.113.1"))).Allowed, Is.False, "an attacker's own");
        }

        [Test]
        public async Task SpellingsOfOneNameShareACounter()
        {
            // "Admin", "admin " and "ADMIN  user" are the same account to the user table.
            LoginThrottle throttle = Throttle(new ManualClock());

            await throttle.AttemptAsync("Test Admin", Home);
            await throttle.AttemptAsync("  test   ADMIN ", Home);
            await throttle.AttemptAsync("TEST admin", Home);

            Assert.That((await throttle.AttemptAsync("test admin", Home)).Allowed, Is.False);
            Assert.That(LoginThrottle.CanonicalName("  Test \t  Admin "), Is.EqualTo("test admin"));
        }

        [Test]
        public async Task SpellingsThatResolveToOneAccountShareACounterWhateverTheyLookLike()
        {
            // The user table compares names by its collation (accent and case insensitive), so the throttle counts
            // by the account the name resolves to, not by the spelling.
            LoginThrottle throttle = Throttle(new ManualClock());
            Guid account = Guid.NewGuid();

            Assert.That(LoginSubject.For(account, "Grid Owner"), Is.EqualTo(LoginSubject.For(account, "Gr\u00ecd \u00d6wner")));
            Assert.That(LoginSubject.For(account, "Grid Owner"), Is.Not.EqualTo(LoginSubject.For(Guid.NewGuid(), "Grid Owner")));
            Assert.That(LoginSubject.For(null, "Nobody Here"), Is.EqualTo(LoginSubject.For(null, "  nobody   HERE ")), "an unknown name: its normalised spelling");

            foreach (string spelling in new[] { "Grid Owner", "Gr\u00edd \u00d3wner", "GRID OWNER" })
                Assert.That((await throttle.AttemptAsync(LoginSubject.For(account, spelling), Home)).Allowed, Is.True, spelling);

            Assert.That((await throttle.AttemptAsync(LoginSubject.For(account, "gr\u00ecd \u00f6wner"), Home)).Allowed, Is.False, "the fourth spelling is the fourth attempt");
        }

        [Test]
        public async Task TheAccountKeyHoldsOnlyAHash()
        {
            LoginThrottle throttle = Throttle(new ManualClock());
            Guid account = Guid.Parse("11111111-2222-3333-4444-555555555555");

            Assert.That(throttle.PairKey(LoginSubject.For(account, "Grid Owner"), Home), Does.Match("^test:pair:[0-9a-f]{32}:192\\.0\\.2\\.10$"));
            Assert.That(throttle.NameKey(LoginSubject.For(account, "Grid Owner")), Does.Not.Contain("1111").And.Not.Contain("owner"));
            await Task.CompletedTask;
        }

        [Test]
        public async Task ASuccessForgetsThePairAndCostsTheAddressNothing()
        {
            LoginThrottle throttle = Throttle(new ManualClock(), perPair: 2, perAddress: 2);

            await throttle.AttemptAsync("Test Admin", Home);
            await throttle.AttemptAsync("Test Admin", Home);
            await throttle.SucceededAsync("Test Admin", Home);
            Assert.That((await throttle.AttemptAsync("Test Admin", Home)).Allowed, Is.True, "the pair starts again");

            // A reverse proxy: every viewer comes from one address, and logging in many times locks nobody out.
            for (int i = 0; i < 50; i++)
            {
                Assert.That((await throttle.AttemptAsync("Resident " + i, Home)).Allowed, Is.True, "success " + i);
                await throttle.SucceededAsync("Resident " + i, Home);
            }

            await throttle.FailedAsync("Someone Else", Home);
            await throttle.FailedAsync("Someone Else", Home);
            Assert.That((await throttle.AttemptAsync("Someone Else", Home)).Allowed, Is.False, "the address has had its two failures");
            Assert.That((await throttle.AttemptAsync("Someone Else", IPAddress.Parse("198.51.100.4"))).Allowed, Is.True);
        }

        [Test]
        public async Task ASuccessDoesNotForgetWhatOthersFailedAtTheName()
        {
            // The name's failures from other addresses are theirs, not the owner's to wipe (and not a reason to refuse anyone).
            LoginThrottle throttle = Throttle(new ManualClock(), perPair: 100);
            for (int i = 0; i < 8; i++)
                await throttle.FailedAsync("Test Admin", Elsewhere);

            await throttle.SucceededAsync("Test Admin", Home);

            TimeSpan slowing = await throttle.FailedAsync("Test Admin", Home);
            Assert.That(slowing, Is.GreaterThan(TimeSpan.Zero), "the ninth failure from anywhere is still slowed");
        }

        [Test]
        public async Task AnAddressOverItsLimitAddsNoCounterForAName()
        {
            // An address spraying names makes at most its limit of name counters in a window.
            MemoryThrottleCounters counters = new MemoryThrottleCounters(new ManualClock());
            LoginThrottle throttle = new LoginThrottle(counters, new ThrottleLimits(1, 2, TimeSpan.FromMinutes(15)), "test");

            await throttle.AttemptAsync("One Name", Home);
            await throttle.FailedAsync("One Name", Home);
            await throttle.AttemptAsync("Two Name", Home);
            await throttle.FailedAsync("Two Name", Home);
            Assert.That((await throttle.AttemptAsync("Three Name", Home)).Allowed, Is.False);

            Assert.That(await counters.GetAsync(throttle.PairKey("Three Name", Home)), Is.EqualTo(0), "the refused attempt made no counter");
            Assert.That((await throttle.AttemptAsync("Three Name", IPAddress.Parse("198.51.100.9"))).Allowed, Is.True);
        }

        [Test]
        public void TheDelayOfAFailedLoginGrowsWithTheNamesFailuresAndIsBounded()
        {
            ThrottleLimits limits = new ThrottleLimits(10, 30, TimeSpan.FromMinutes(15))
            {
                DelayAfterNameFailures = 2,
                DelayStep = TimeSpan.FromMilliseconds(100),
                DelayMax = TimeSpan.FromMilliseconds(450),
            };

            Assert.That(limits.DelayFor(0), Is.EqualTo(TimeSpan.Zero));
            Assert.That(limits.DelayFor(2), Is.EqualTo(TimeSpan.Zero), "a few typos are free");
            Assert.That(limits.DelayFor(3), Is.EqualTo(TimeSpan.FromMilliseconds(100)));
            Assert.That(limits.DelayFor(5), Is.EqualTo(TimeSpan.FromMilliseconds(300)));
            Assert.That(limits.DelayFor(100000), Is.EqualTo(TimeSpan.FromMilliseconds(450)), "bounded");
            Assert.That(limits.DelayFor(long.MaxValue), Is.EqualTo(TimeSpan.FromMilliseconds(450)), "bounded, without overflow");
            Assert.That((limits with { DelayMax = TimeSpan.Zero }).DelayFor(1000), Is.EqualTo(TimeSpan.Zero), "a zero maximum switches it off");
            Assert.That(ThrottleLimits.AdminApi.DelayMax, Is.LessThanOrEqualTo(TimeSpan.FromSeconds(5)), "the default is a few seconds at most");
        }

        [Test]
        public async Task FailedAsyncReturnsTheDelayFromTheNamesFailuresOfEveryAddress()
        {
            ThrottleLimits limits = new ThrottleLimits(10, 1000, TimeSpan.FromMinutes(15))
            {
                DelayAfterNameFailures = 3,
                DelayStep = TimeSpan.FromMilliseconds(100),
                DelayMax = TimeSpan.FromSeconds(1),
            };
            LoginThrottle throttle = new LoginThrottle(new MemoryThrottleCounters(new ManualClock()), limits, "test");

            // Four addresses, one failure each, then more: the delay follows the name's total.
            Assert.That(await throttle.FailedAsync("Test Admin", IPAddress.Parse("203.0.113.1")), Is.EqualTo(TimeSpan.Zero));
            Assert.That(await throttle.FailedAsync("Test Admin", IPAddress.Parse("203.0.113.2")), Is.EqualTo(TimeSpan.Zero));
            Assert.That(await throttle.FailedAsync("Test Admin", IPAddress.Parse("203.0.113.3")), Is.EqualTo(TimeSpan.Zero));
            Assert.That(await throttle.FailedAsync("Test Admin", IPAddress.Parse("203.0.113.4")), Is.EqualTo(TimeSpan.FromMilliseconds(100)));
            Assert.That(await throttle.FailedAsync("test  ADMIN", IPAddress.Parse("203.0.113.5")), Is.EqualTo(TimeSpan.FromMilliseconds(200)), "another spelling, the same name");
            Assert.That(await throttle.FailedAsync("Other Name", IPAddress.Parse("203.0.113.5")), Is.EqualTo(TimeSpan.Zero), "another name");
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
            Assert.That(throttle.PairKey("Grid Owner", Home), Does.Match("^test:pair:[0-9a-f]{32}:192\\.0\\.2\\.10$"), "a hash and the address, not the name");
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

        [Test]
        public async Task ManyLiveKeysAreNotSweptAgainForEveryNewKey()
        {
            // Past SweepAbove live keys a new key must not scan the whole table under the lock every time; sign-up makes a key per visitor address, so a stranger could make the
            // counter the slowest thing in the process. The work is counted, not timed: how many table entries the sweeps looked at.
            ManualClock clock = new ManualClock();
            MemoryThrottleCounters counters = new MemoryThrottleCounters(clock);
            const int Keys = MemoryThrottleCounters.SweepAbove + 5000;
            foreach (int i in Enumerable.Range(0, Keys))
                await counters.IncrementAsync("k" + i, TimeSpan.FromHours(1));

            Assert.That(counters.EntriesScannedBySweeps, Is.LessThanOrEqualTo(2L * Keys), "one pass over the table at most for fifteen thousand keys made in one instant, not one pass per key");
        }

        [Test]
        public async Task TheSweepRunsAgainOnceItsIntervalHasPassedAndTheSweptKeysStartOver()
        {
            ManualClock clock = new ManualClock();
            MemoryThrottleCounters counters = new MemoryThrottleCounters(clock);
            foreach (int i in Enumerable.Range(0, MemoryThrottleCounters.SweepAbove + 100))
                await counters.IncrementAsync("k" + i, TimeSpan.FromMinutes(1));
            long before = counters.EntriesScannedBySweeps;

            clock.Now += TimeSpan.FromMinutes(5);
            foreach (int i in Enumerable.Range(0, 50))
                await counters.IncrementAsync("n" + i, TimeSpan.FromMinutes(1));

            Assert.That(counters.EntriesScannedBySweeps - before, Is.GreaterThan(0), "the interval passed, so the table was swept");
            Assert.That(counters.EntriesScannedBySweeps - before, Is.LessThanOrEqualTo(2L * (MemoryThrottleCounters.SweepAbove + 150)), "once, not once per new key");
            Assert.That((await counters.IncrementAsync("k0", TimeSpan.FromMinutes(1))).Count, Is.EqualTo(1), "an expired key starts again");
        }

        private static IConfig Security(params (string Key, object Value)[] values)
        {
            IConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig("Security");
            foreach ((string key, object value) in values)
                config.Set(key, value);
            return config;
        }

        [Test]
        public void TheLimitsAreSecuritySettingsAndTheirDefaultsAreTheOldConstants()
        {
            // No [Security] section, or none of the keys, gives what was built in.
            Assert.That(ThrottleLimits.ForViewer(null), Is.EqualTo(ThrottleLimits.Viewer));
            Assert.That(ThrottleLimits.ForAdmin(null), Is.EqualTo(ThrottleLimits.AdminApi));
            Assert.That(ThrottleLimits.ForViewer(Security()), Is.EqualTo(ThrottleLimits.Viewer));
            Assert.That(ThrottleLimits.ForAdmin(Security()), Is.EqualTo(ThrottleLimits.AdminApi));
            Assert.That((ThrottleLimits.Viewer.PerNameAndAddress, ThrottleLimits.Viewer.PerAddress, ThrottleLimits.Viewer.Window), Is.EqualTo((20, 120, TimeSpan.FromMinutes(15))));
            Assert.That((ThrottleLimits.AdminApi.PerNameAndAddress, ThrottleLimits.AdminApi.PerAddress, ThrottleLimits.AdminApi.Window), Is.EqualTo((10, 30, TimeSpan.FromMinutes(15))));
        }

        [Test]
        public void TheLimitsAreReadFromTheSecuritySection()
        {
            IConfig security = Security(
                ("throttle_viewer_name_failures", 40), ("throttle_viewer_address_failures", 1000),
                ("throttle_admin_name_failures", 7), ("throttle_admin_address_failures", 70),
                ("throttle_window_minutes", 5), ("throttle_slowing_max_seconds", 2));

            ThrottleLimits viewer = ThrottleLimits.ForViewer(security);
            ThrottleLimits admin = ThrottleLimits.ForAdmin(security);

            Assert.That((viewer.PerNameAndAddress, viewer.PerAddress, viewer.Window, viewer.DelayMax), Is.EqualTo((40, 1000, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(2))));
            Assert.That((admin.PerNameAndAddress, admin.PerAddress, admin.Window, admin.DelayMax), Is.EqualTo((7, 70, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(2))));
            Assert.That(ThrottleLimits.ForViewer(Security(("throttle_slowing_max_seconds", 0))).DelayMax, Is.EqualTo(TimeSpan.Zero), "0 switches the slowing off");
        }

        [Test]
        public void ALimitThatCannotWorkIsRefusedWithTheKeyNamed()
        {
            foreach ((string key, object value) in new (string, object)[]
            {
                ("throttle_viewer_name_failures", 0), ("throttle_viewer_address_failures", -1), ("throttle_admin_name_failures", 0),
                ("throttle_admin_address_failures", 1000001), ("throttle_window_minutes", 0), ("throttle_window_minutes", 1441),
                ("throttle_slowing_max_seconds", -1), ("throttle_slowing_max_seconds", 31),
            })
            {
                Func<IConfig, ThrottleLimits> read = key.Contains("viewer") ? ThrottleLimits.ForViewer : ThrottleLimits.ForAdmin;
                ArgumentException e = Assert.Throws<ArgumentException>(() => read(Security((key, value))), key + " = " + value);
                Assert.That(e.Message, Does.Contain(key));
            }
        }

        [Test]
        public void TheViewerThrottleUsesTheConfiguredLimits()
        {
            LoginThrottle before = LoginThrottle.Viewer;
            try
            {
                LoginThrottle.ConfigureViewer(Security(("throttle_viewer_name_failures", 3), ("throttle_window_minutes", 2)), null);
                Assert.That(LoginThrottle.Viewer.Limits.PerNameAndAddress, Is.EqualTo(3));
                Assert.That(LoginThrottle.Viewer.Limits.Window, Is.EqualTo(TimeSpan.FromMinutes(2)));
            }
            finally
            {
                LoginThrottle.ConfigureViewer(null, null);
                if (before == null)
                    LoginThrottle.ConfigureViewer(Off(), null);
            }
        }

        [Test]
        public void TheCeilingPerAccountOfThePasswordCheckIsASecuritySettingThatDefaultsToThirtyAndIsValidatedWhenTheThrottleIsConfigured()
        {
            LoginThrottle before = LoginThrottle.Viewer;
            try
            {
                LoginThrottle.ConfigureViewer(null, null);
                Assert.That(LoginThrottle.Viewer.PasswordCheck.AccountFailures, Is.EqualTo(30));
                Assert.That(LoginThrottle.AccountWindow, Is.EqualTo(TimeSpan.FromHours(1)));

                LoginThrottle.ConfigureViewer(Security(("throttle_password_check_account_failures", 7)), null);
                Assert.That(LoginThrottle.Viewer.PasswordCheck.AccountFailures, Is.EqualTo(7));
                LoginThrottle.ConfigureViewer(Security(("throttle_password_check_account_failures", 1)), null);
                Assert.That(LoginThrottle.Viewer.PasswordCheck.AccountFailures, Is.EqualTo(1));
                LoginThrottle.ConfigureViewer(Security(("throttle_password_check_account_failures", 1000000)), null);
                Assert.That(LoginThrottle.Viewer.PasswordCheck.AccountFailures, Is.EqualTo(1000000));

                foreach (int bad in new[] { 0, -1, 1000001 })
                {
                    ArgumentException e = Assert.Throws<ArgumentException>(() => LoginThrottle.ConfigureViewer(Security(("throttle_password_check_account_failures", bad)), null), bad.ToString());
                    Assert.That(e.Message, Does.Contain("throttle_password_check_account_failures"));
                }

                // Validated even while the viewer throttle is off: a setting that cannot work is a start-up error either way.
                IConfig off = Off();
                off.Set("throttle_password_check_account_failures", 0);
                Assert.Throws<ArgumentException>(() => LoginThrottle.ConfigureViewer(off, null));
            }
            finally
            {
                LoginThrottle.ConfigureViewer(null, null);
                if (before == null)
                    LoginThrottle.ConfigureViewer(Off(), null);
            }
        }

        [Test]
        public async Task ThePasswordChecksCountersAreItsOwnAndTheViewersAreOnlyReadNeverWritten()
        {
            MemoryThrottleCounters counters = new MemoryThrottleCounters();
            LoginThrottle viewer = new LoginThrottle(counters, new ThrottleLimits(3, 5, TimeSpan.FromMinutes(15)), "viewer");
            LoginThrottle check = viewer.PasswordCheck;
            IPAddress address = IPAddress.Parse("203.0.113.5");
            LoginSubject account = LoginSubject.ForAccount(Guid.NewGuid());

            for (int i = 0; i < 10; i++)
            {
                Assert.That((await check.AttemptAsync(account, address)).Allowed, Is.EqualTo(i < 3), "its own pair limit: " + i);
                await check.FailedAsync(account, address);
            }

            Assert.That(await counters.GetAsync(viewer.AddressKey(address)), Is.Zero, "the viewer's address count was not written");
            Assert.That(await counters.GetAsync(viewer.PairKey(account, address)), Is.Zero, "nor its pair count");
            Assert.That(await counters.GetAsync(viewer.NameKey(account)), Is.Zero, "nor its name count");
            Assert.That((await viewer.ReadAttemptAsync(() => Task.FromResult(account), address)).Allowed, Is.True, "the viewer is not refused by what the check counted");
            Assert.That(await counters.GetAsync(viewer.PairKey(account, address)), Is.Zero, "and reading it writes nothing either");
        }

        [Test]
        public async Task ReadingAnAttemptRefusesExactlyWhereTheViewerLoginWouldRefuseTheNextTryWithoutCountingIt()
        {
            MemoryThrottleCounters counters = new MemoryThrottleCounters();
            LoginThrottle viewer = new LoginThrottle(counters, new ThrottleLimits(3, 100, TimeSpan.FromMinutes(15)), "viewer");
            IPAddress address = IPAddress.Parse("203.0.113.5");
            LoginSubject account = LoginSubject.ForAccount(Guid.NewGuid());

            for (int i = 0; i < 3; i++)
            {
                Assert.That((await viewer.ReadAttemptAsync(() => Task.FromResult(account), address)).Allowed, Is.True, "a read counts nothing: " + i);
                Assert.That((await viewer.AttemptAsync(account, address)).Allowed, Is.True);
            }

            Assert.That((await viewer.ReadAttemptAsync(() => Task.FromResult(account), address)).Allowed, Is.False, "three counted: the viewer's next try is refused");
            Assert.That((await viewer.ReadAttemptAsync(() => Task.FromResult(account), IPAddress.Parse("203.0.113.6"))).Allowed, Is.True);
            Assert.That(await counters.GetAsync(viewer.PairKey(account, address)), Is.EqualTo(3), "the read did not add a fourth");
        }

        [Test]
        public void ASkippedScopeSaysWhyAScopeGrantedOneByOneIsNotAScopeNoAccountMayHold()
        {
            Assert.That(AdminScopes.SkipReason("users:authenticate"), Does.Contain("one by one"));
            Assert.That(AdminScopes.SkipReason("scopes:from-the-future"), Does.Contain("not a scope an account may hold"));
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

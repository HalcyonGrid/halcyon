using System;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The sliding lifetime with the defaults (an hour idle, twelve hours cap) on a clock moved by hand (review L4): the
    /// once-a-minute write-back, the price of it (a lapse up to a minute early), the cap, and a clock that steps back.
    /// </summary>
    [TestFixture]
    public class MemoryTokenStoreClockTests
    {
        private static readonly DateTimeOffset Start = new DateTimeOffset(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

        private static NewPrincipal DefaultLogin(Guid user)
        {
            return new NewPrincipal
            {
                Kind = PrincipalKind.User,
                UserId = user,
                UserName = "Test Admin",
                Scopes = new[] { "regions:read" },
                IdleTimeout = TimeSpan.FromMinutes(AdminApiSettings.DefaultSessionIdleMinutes),
                Lifetime = TimeSpan.FromHours(AdminApiSettings.DefaultSessionAbsoluteHours),
            };
        }

        [Test]
        public async Task TheLastUseIsWrittenAtMostOnceAMinute()
        {
            ManualClock clock = new ManualClock(Start);
            using MemoryTokenStore store = new MemoryTokenStore(clock);
            IssuedToken issued = await store.CreateAsync(DefaultLogin(Guid.NewGuid()));

            Assert.That((await store.ValidateAsync(issued.Token)).IsValid, Is.True);
            Assert.That((await store.FindAsync(issued.Principal.TokenId)).LastUsedAt, Is.EqualTo(Start), "the first use is written");

            clock.Advance(TimeSpan.FromSeconds(30));
            Assert.That((await store.ValidateAsync(issued.Token)).IsValid, Is.True);
            Assert.That((await store.FindAsync(issued.Principal.TokenId)).LastUsedAt, Is.EqualTo(Start), "half a minute later: not due");

            clock.Advance(TimeSpan.FromSeconds(31));
            Assert.That((await store.ValidateAsync(issued.Token)).IsValid, Is.True);
            Assert.That((await store.FindAsync(issued.Principal.TokenId)).LastUsedAt, Is.EqualTo(Start + TimeSpan.FromSeconds(61)), "a minute on: written");
        }

        [Test]
        public async Task AUseThatWasNotWrittenBackDoesNotExtendTheIdleTimeout()
        {
            // The documented price: a token can lapse up to a minute before a full idle timeout after its last use.
            ManualClock clock = new ManualClock(Start);
            using MemoryTokenStore store = new MemoryTokenStore(clock);
            IssuedToken issued = await store.CreateAsync(DefaultLogin(Guid.NewGuid()));
            await store.ValidateAsync(issued.Token);

            clock.Advance(TimeSpan.FromSeconds(50));
            Assert.That((await store.ValidateAsync(issued.Token)).IsValid, Is.True, "used, but not written back");

            clock.Advance(TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(10) + TimeSpan.FromMilliseconds(1));
            Assert.That((await store.ValidateAsync(issued.Token)).Refusal, Is.EqualTo(TokenRefusal.Unknown), "an hour after the last write-back, 50 s early");
        }

        [Test]
        public async Task ATokenUsedEveryFewMinutesStillEndsAtItsCap()
        {
            ManualClock clock = new ManualClock(Start);
            using MemoryTokenStore store = new MemoryTokenStore(clock);
            IssuedToken issued = await store.CreateAsync(DefaultLogin(Guid.NewGuid()));

            while (clock.GetUtcNow() + TimeSpan.FromMinutes(5) < issued.Principal.ExpiresAt.Value)
            {
                Assert.That((await store.ValidateAsync(issued.Token)).IsValid, Is.True, clock.GetUtcNow().ToString("O"));
                clock.Advance(TimeSpan.FromMinutes(5));
            }

            clock.Advance(issued.Principal.ExpiresAt.Value - clock.GetUtcNow());
            Assert.That((await store.ValidateAsync(issued.Token)).IsValid, Is.False, "at the cap, used or not");
        }

        [Test]
        public async Task AClockThatStepsBackDoesNotLowerTheMarker()
        {
            ManualClock clock = new ManualClock(Start);
            using MemoryTokenStore store = new MemoryTokenStore(clock);
            Guid user = Guid.NewGuid();
            DateTimeOffset first = await store.RevokeAllAsync(user);

            clock.Advance(TimeSpan.FromMinutes(-10));
            DateTimeOffset second = await store.RevokeAllAsync(user);

            Assert.That(second, Is.EqualTo(first));
            IssuedToken bornRevoked = await store.CreateAsync(DefaultLogin(user));
            Assert.That((await store.ValidateAsync(bornRevoked.Token)).Refusal, Is.EqualTo(TokenRefusal.Revoked), "fail closed until the clock catches up");
        }
    }
}

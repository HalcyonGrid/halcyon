using System;
using System.Linq;
using System.Net;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.TwoFactor
{
    /// <summary>
    /// M1 of the C5 security review: a user server with <c>[TwoFactor] enabled</c> off refuses to start over confirmed rows, but a copy that started before another copy confirmed a row would let a password alone in. The
    /// watch is what it keeps doing at run time: the confirmed-row count is read at most once a minute and cached, an account's own row is read only while the cached count is above zero (or unreadable), and a confirmed
    /// row or an unreadable state is never "no second factor".
    /// </summary>
    [TestFixture]
    public sealed class TwoFactorSwitchWatchTests
    {
        private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

        private sealed class ManualClock : TimeProvider
        {
            public DateTimeOffset Time = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => Time;

            public override long GetTimestamp() => Time.UtcTicks;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        }

        private ManualClock m_clock;
        private MemoryTwoFactorStore m_store;
        private AccountTwoFactor m_service;
        private TwoFactorSwitchWatch m_watch;

        [SetUp]
        public void SetUp()
        {
            m_clock = new ManualClock();
            m_store = new MemoryTwoFactorStore { Now = m_clock.Time.ToUnixTimeSeconds() };
            m_service = new AccountTwoFactor(m_store, new TwoFactorKeys(Key), new MemoryThrottleCounters(m_clock), 30, m_clock);
            m_watch = new TwoFactorSwitchWatch(m_store, m_clock);
        }

        private Guid TurnOn()
        {
            Guid user = Guid.NewGuid();
            m_service.Begin(user, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            Assert.That(m_service.Confirm(user, Totp.Code(key, m_clock.Time.ToUnixTimeSeconds()), IPAddress.Loopback, out _), Is.EqualTo(ConfirmOutcome.Confirmed));
            return user;
        }

        private void Pass(TimeSpan span)
        {
            m_clock.Time += span;
            m_store.Now = m_clock.Time.ToUnixTimeSeconds();
        }

        [Test]
        public void ACopyWithNoConfirmedRowPaysOneCountAMinuteAndNothingPerLogin()
        {
            Guid someone = Guid.NewGuid();

            for (int i = 0; i < 50; i++)
                Assert.That(m_watch.Check(someone), Is.EqualTo(SwitchOffVerdict.Clear));

            Assert.That(m_store.ConfirmedChecks, Is.EqualTo(1), "the count is cached");
            Assert.That(m_store.Reads, Is.EqualTo(0), "no account's row is read while the count is zero");

            Pass(TimeSpan.FromSeconds(61));
            Assert.That(m_watch.Check(someone), Is.EqualTo(SwitchOffVerdict.Clear));
            Assert.That(m_store.ConfirmedChecks, Is.EqualTo(2), "and read again after a minute");
        }

        [Test]
        public void ARowConfirmedByAnotherCopyIsSeenWithinTheMinuteAndRefusesThatAccountOnly()
        {
            Guid resident = Guid.NewGuid();
            Guid other = Guid.NewGuid();
            Assert.That(m_watch.Check(resident), Is.EqualTo(SwitchOffVerdict.Clear), "nothing confirmed yet: the copy started and counted zero");

            // Another copy (the switch on) confirms a row.
            Guid confirmed = TurnOn();
            Assert.That(m_watch.Check(confirmed), Is.EqualTo(SwitchOffVerdict.Clear), "inside the cached minute the old count stands");

            Pass(TimeSpan.FromSeconds(61));
            Assert.That(m_watch.Check(confirmed), Is.EqualTo(SwitchOffVerdict.InUse), "a password alone does not log it in");
            Assert.That(m_watch.Check(other), Is.EqualTo(SwitchOffVerdict.Clear), "an account with no row is unaffected");
            Assert.That(m_store.Reads, Is.GreaterThan(0), "its own row was read, since the count is above zero");
        }

        [Test]
        public void ABegunKeyIsNotInUse()
        {
            Guid user = Guid.NewGuid();
            m_service.Begin(user, out _);
            TurnOn();

            Assert.That(m_watch.Check(user), Is.EqualTo(SwitchOffVerdict.Clear), "a begun key asks nothing at login");
        }

        [Test]
        public void ACountThatCannotBeReadIsNotZeroAndTheAccountsOwnRowDecides()
        {
            Guid confirmed = TurnOn();
            Guid plain = Guid.NewGuid();
            m_store.CountFails = new InvalidOperationException("Server=db;Password=hunter2");

            Assert.That(m_watch.Check(confirmed), Is.EqualTo(SwitchOffVerdict.InUse));
            Assert.That(m_watch.Check(plain), Is.EqualTo(SwitchOffVerdict.Clear), "its own row can be read and has no second factor");
        }

        [Test]
        public void ADatabaseThatCannotBeReadAtAllIsUnreadableNeverClear()
        {
            Guid confirmed = TurnOn();
            m_store.Fails = new InvalidOperationException("down");

            Assert.That(m_watch.Check(confirmed), Is.EqualTo(SwitchOffVerdict.Unreadable));
            Assert.That(m_watch.Check(Guid.NewGuid()), Is.EqualTo(SwitchOffVerdict.Unreadable));
        }

        [Test]
        public void AFailedCountIsNotRetriedOnEveryLoginAndComesBackWhenTheDatabaseDoes()
        {
            Guid confirmed = TurnOn();
            m_store.CountFails = new InvalidOperationException("down");
            m_watch.Check(confirmed);
            m_watch.Check(confirmed);
            Assert.That(m_store.ConfirmedChecks, Is.EqualTo(1));

            m_store.CountFails = null;
            Pass(TimeSpan.FromSeconds(61));
            Assert.That(m_watch.Check(confirmed), Is.EqualTo(SwitchOffVerdict.InUse));
            Assert.That(m_store.ConfirmedChecks, Is.EqualTo(2));
        }

        [Test]
        public void TheCountReachedZeroAgainReleasesEveryone()
        {
            Guid confirmed = TurnOn();
            Assert.That(m_watch.Check(confirmed), Is.EqualTo(SwitchOffVerdict.InUse));

            m_service.TurnOff(confirmed);
            Pass(TimeSpan.FromSeconds(61));

            Assert.That(m_watch.Check(confirmed), Is.EqualTo(SwitchOffVerdict.Clear));
        }

        [Test]
        public void NothingIsLoggedThatNamesAnAccountOrAConnection()
        {
            using Halcyon.Framework.Tests.Health.LogCapture log = new Halcyon.Framework.Tests.Health.LogCapture(log4net.Core.Level.All);
            Guid confirmed = TurnOn();
            m_store.Fails = new InvalidOperationException("Server=db;Password=hunter2");
            m_watch.Check(confirmed);
            Pass(TimeSpan.FromSeconds(61));
            m_store.Fails = null;
            m_watch.Check(confirmed);

            string all = String.Join("\n", log.Events.Select(e => e.RenderedMessage + " " + e.GetExceptionString()));
            Assert.That(all, Does.Not.Contain("hunter2"));
            Assert.That(all, Does.Not.Contain(confirmed.ToString()), "the count is logged, never which account");
            Assert.That(all, Does.Contain("[TwoFactor]"), "an operator is told once a minute that logins are being refused");
        }
    }
}

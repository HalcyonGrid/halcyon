using System;
using System.Linq;
using System.Net;
using Halcyon.Framework.Communications.Services;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// A user server with <c>[TwoFactor] enabled</c> off and any <b>confirmed</b> two-factor row does not start (the owner's decision of 2026-12-11, ADR 0051 decision 12, brief 123 item C5 stage 2): ignoring the rows
    /// would let a password alone into those accounts. It says how many accounts have one, never which, and the way out: switch it on again and reset those accounts. A begun (unconfirmed) key does not count, a switch that is
    /// on asks nothing, and a store that cannot be read stops the start as well (nothing can be said of the accounts).
    /// </summary>
    [TestFixture]
    public sealed class TwoFactorSwitchOffTests
    {
        private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

        private MemoryTwoFactorStore m_store;
        private AccountTwoFactor m_service;

        [SetUp]
        public void SetUp()
        {
            m_store = new MemoryTwoFactorStore { Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            m_service = new AccountTwoFactor(m_store, new TwoFactorKeys(Key), new MemoryThrottleCounters(), 30, TimeProvider.System);
        }

        private Guid TurnOn()
        {
            Guid user = Guid.NewGuid();
            m_service.Begin(user, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            Assert.That(m_service.Confirm(user, Totp.Code(key, m_store.Now), IPAddress.Loopback, out _), Is.EqualTo(ConfirmOutcome.Confirmed));
            return user;
        }

        private string Refusal()
        {
            return Assert.Throws<InvalidOperationException>(() => TwoFactorSwitch.RefuseStartIfInUse(false, m_store)).Message;
        }

        [Test]
        public void WithTheSwitchOffAndNoRowTheServerStartsAndABegunKeyDoesNotCount()
        {
            Assert.That(() => TwoFactorSwitch.RefuseStartIfInUse(false, m_store), Throws.Nothing);

            m_service.Begin(Guid.NewGuid(), out _);
            Assert.That(() => TwoFactorSwitch.RefuseStartIfInUse(false, m_store), Throws.Nothing, "unconfirmed rows do not count");
        }

        [Test]
        public void WithTheSwitchOffAndAConfirmedRowTheServerDoesNotStartAndSaysHowManyAndTheWayOut()
        {
            TurnOn();
            TurnOn();
            TurnOn();

            string message = Refusal();

            Assert.That(message, Does.Contain("3 accounts"));
            Assert.That(message, Does.Contain("[TwoFactor] enabled"));
            Assert.That(message, Does.Contain("reset-all-two-factor"), "the way out names the operator's reset");
            Assert.That(message, Does.Contain("password alone"));
        }

        [Test]
        public void OneAccountIsSaidInTheSingular()
        {
            TurnOn();

            Assert.That(Refusal(), Does.Contain("1 account ").And.Not.Contain("1 accounts"));
        }

        [Test]
        public void TheMessageNeverNamesAnAccount()
        {
            Guid user = TurnOn();

            Assert.That(Refusal(), Does.Not.Contain(user.ToString()).And.Not.Contain(user.ToString("N")));
        }

        [Test]
        public void WithTheSwitchOnNothingIsReadAndTheServerStarts()
        {
            TurnOn();
            int reads = m_store.Reads;

            Assert.That(() => TwoFactorSwitch.RefuseStartIfInUse(true, m_store), Throws.Nothing);
            Assert.That(m_store.Reads, Is.EqualTo(reads));
            Assert.That(m_store.ConfirmedChecks, Is.EqualTo(0));
        }

        [Test]
        public void AfterTheResetTheSwitchCanBeTurnedOff()
        {
            Guid user = TurnOn();
            Assert.That(() => TwoFactorSwitch.RefuseStartIfInUse(false, m_store), Throws.InstanceOf<InvalidOperationException>());

            m_service.TurnOff(user);

            Assert.That(() => TwoFactorSwitch.RefuseStartIfInUse(false, m_store), Throws.Nothing);
        }

        [Test]
        public void AStoreThatCannotBeReadStopsTheStartAndSaysNothingOfTheFailure()
        {
            m_store.Fails = new InvalidOperationException("Server=db;Password=hunter2");

            string message = Refusal();

            Assert.That(message, Does.Contain("[TwoFactor]"));
            Assert.That(message, Does.Not.Contain("hunter2"));
        }
    }
}

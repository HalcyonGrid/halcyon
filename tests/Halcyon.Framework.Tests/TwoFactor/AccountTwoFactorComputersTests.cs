using System;
using System.Linq;
using System.Net;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.TwoFactor
{
    /// <summary>
    /// The remembered computers read back, and the list of accounts with a confirmed second factor (ADR 0051 decision 12.6, brief 123 item C5 stage 2): a device value (<c>mfa_hash</c>) passes only for the account it was made for,
    /// before it lapses, while it is not forgotten and with the machine value it was bound to (an all-zero one binds nothing); a value that is not 64 hexadecimal characters is no computer and is never looked up. The check
    /// finds a computer remembered under the previous key when the key has been changed. A computer that passed has its last use written.
    /// </summary>
    [TestFixture]
    public sealed class AccountTwoFactorComputersTests
    {
        private static readonly byte[] KeyA = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        private static readonly byte[] KeyB = Enumerable.Range(101, 32).Select(i => (byte)i).ToArray();
        private const string Mac = "0123456789abcdef0123456789abcdef";

        private sealed class ManualClock : TimeProvider
        {
            public DateTimeOffset Time = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => Time;

            public long Unix => Time.ToUnixTimeSeconds();
        }

        private ManualClock m_clock;
        private MemoryTwoFactorStore m_store;
        private AccountTwoFactor m_service;
        private Guid m_user;

        [SetUp]
        public void SetUp()
        {
            m_clock = new ManualClock();
            m_store = new MemoryTwoFactorStore { Now = m_clock.Unix };
            m_service = new AccountTwoFactor(m_store, new TwoFactorKeys(KeyA), new MemoryThrottleCounters(m_clock), 30, m_clock);
            m_user = Guid.NewGuid();
        }

        private void Pass(TimeSpan time)
        {
            m_clock.Time += time;
            m_store.Now = m_clock.Unix;
        }

        [Test]
        public void ARememberedComputerPassesWithItsOwnValueAndMachineValue()
        {
            string value = m_service.RememberComputer(m_user, Mac, "Viewer 1");

            Assert.That(m_service.CheckComputer(m_user, value, Mac), Is.True);
            Assert.That(m_service.CheckComputer(m_user, value.ToUpperInvariant(), Mac), Is.True, "the case of the hexadecimal text does not matter");
        }

        [Test]
        public void ThePassingComputerHasItsLastUseWritten()
        {
            string value = m_service.RememberComputer(m_user, Mac, "Viewer 1");
            Pass(TimeSpan.FromDays(2));

            m_service.CheckComputer(m_user, value, Mac);

            Assert.That(m_service.Computers(m_user).Single().LastUsed, Is.EqualTo(m_clock.Unix));
        }

        [Test]
        public void AComputerOfAnotherAccountOrANeverRememberedValueDoesNotPass()
        {
            string value = m_service.RememberComputer(m_user, Mac, "Viewer 1");

            Assert.That(m_service.CheckComputer(Guid.NewGuid(), value, Mac), Is.False);
            Assert.That(m_service.CheckComputer(m_user, new string('a', 64), Mac), Is.False);
        }

        [Test]
        public void AMachineValueThatDiffersDoesNotPassAndAnUnboundComputerTakesAny()
        {
            string bound = m_service.RememberComputer(m_user, Mac, "Viewer 1");
            string unbound = m_service.RememberComputer(m_user, "00000000-0000-0000-0000-000000000000", "Viewer 2");

            Assert.That(m_service.CheckComputer(m_user, bound, "ffffffffffffffffffffffffffffffff"), Is.False);
            Assert.That(m_service.CheckComputer(m_user, bound, null), Is.False, "a viewer that sent no machine value does not pass a bound computer");
            Assert.That(m_service.CheckComputer(m_user, bound, "0000000000000000"), Is.False);
            Assert.That(m_service.CheckComputer(m_user, unbound, "ffffffffffffffffffffffffffffffff"), Is.True);
            Assert.That(m_service.CheckComputer(m_user, unbound, null), Is.True);
        }

        [Test]
        public void ALapsedOrForgottenComputerDoesNotPass()
        {
            string lapsing = m_service.RememberComputer(m_user, Mac, "Viewer 1");
            string forgotten = m_service.RememberComputer(m_user, Mac, "Viewer 2");
            m_service.ForgetComputer(m_user, m_service.Computers(m_user).First(c => c.Viewer == "Viewer 2").Id);

            Assert.That(m_service.CheckComputer(m_user, forgotten, Mac), Is.False);
            Pass(TimeSpan.FromDays(29));
            Assert.That(m_service.CheckComputer(m_user, lapsing, Mac), Is.True);
            Pass(TimeSpan.FromDays(2));
            Assert.That(m_service.CheckComputer(m_user, lapsing, Mac), Is.False);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("abc")]
        [TestCase("zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
        [TestCase("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0")]
        public void AValueThatIsNotSixtyFourHexadecimalCharactersIsNoComputerAndNeverLooksAnythingUp(string value)
        {
            m_service.RememberComputer(m_user, Mac, "Viewer 1");
            int reads = m_store.Reads;

            Assert.That(m_service.CheckComputer(m_user, value, Mac), Is.False);
            Assert.That(m_store.ComputerChecks, Is.EqualTo(0));
        }

        [Test]
        public void AComputerRememberedUnderThePreviousKeyIsFoundAfterTheKeyIsChanged()
        {
            string value = m_service.RememberComputer(m_user, Mac, "Viewer 1");
            AccountTwoFactor changed = new AccountTwoFactor(m_store, new TwoFactorKeys(KeyB, KeyA), new MemoryThrottleCounters(m_clock), 30, m_clock);

            Assert.That(changed.CheckComputer(m_user, value, Mac), Is.True);
            Assert.That(changed.CheckComputer(m_user, value, "ffffffffffffffffffffffffffffffff"), Is.False);
        }

        [Test]
        public void AStoreThatFailsMakesTheCheckThrowNeverFalse()
        {
            string value = m_service.RememberComputer(m_user, Mac, "Viewer 1");
            m_store.Fails = new InvalidOperationException("down");

            Assert.That(() => m_service.CheckComputer(m_user, value, Mac), Throws.InstanceOf<InvalidOperationException>());
        }

        // The accounts that have one

        [Test]
        public void TheConfirmedAccountsAreCountedAndListedAndABegunKeyIsNot()
        {
            Guid begun = Guid.NewGuid();
            Guid second = Guid.NewGuid();
            Confirm(m_user);
            Confirm(second);
            m_service.Begin(begun, out _);

            Assert.That(m_service.ConfirmedCount(), Is.EqualTo(2));
            Assert.That(m_service.ConfirmedAccounts(), Is.EquivalentTo(new[] { m_user, second }));

            m_service.TurnOff(m_user);
            Assert.That(m_service.ConfirmedCount(), Is.EqualTo(1));
        }

        [Test]
        public void NothingConfirmedIsZeroAndAnEmptyList()
        {
            Assert.That(m_service.ConfirmedCount(), Is.EqualTo(0));
            Assert.That(m_service.ConfirmedAccounts(), Is.Empty);
        }

        // A wrong pair is a wrong try (L1 of the C5 review)

        private static readonly IPAddress Here = IPAddress.Parse("203.0.113.9");
        private const string OtherMac = "ffffffffffffffffffffffffffffffff";

        [Test]
        public void ARightPairIsAcceptedAndCountsNothing()
        {
            Confirm(m_user);
            string value = m_service.RememberComputer(m_user, Mac, "Viewer");

            for (int i = 0; i < 20; i++)
                Assert.That(m_service.VerifyComputer(m_user, value, Mac, Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));
        }

        [Test]
        public void AWrongPairCountsInTheSamePerAddressCounterAsAWrongCode()
        {
            Confirm(m_user);
            string value = m_service.RememberComputer(m_user, Mac, "Viewer");
            for (int i = 0; i < 5; i++)
                Assert.That(m_service.VerifyComputer(m_user, value, OtherMac, Here).Outcome, Is.EqualTo(CodeOutcome.Wrong), "a guess at the machine value");

            Assert.That(m_service.VerifyComputer(m_user, value, Mac, Here).Outcome, Is.EqualTo(CodeOutcome.AddressRefused), "the sixth is refused, as a sixth wrong code is, even with the right machine value");
            Assert.That(m_service.Verify(m_user, "123456", Here).Outcome, Is.EqualTo(CodeOutcome.AddressRefused), "and the same counter refuses this address's codes");
            Assert.That(m_service.VerifyComputer(m_user, value, Mac, IPAddress.Parse("198.51.100.7")).Outcome, Is.EqualTo(CodeOutcome.Accepted), "another address is untouched");
        }

        [Test]
        public void AValueThatIsNoComputerOfTheAccountCountsToo()
        {
            Confirm(m_user);
            for (int i = 0; i < 5; i++)
                m_service.VerifyComputer(m_user, new string('a', 64), Mac, Here);

            Assert.That(m_service.VerifyComputer(m_user, new string('b', 64), Mac, Here).Outcome, Is.EqualTo(CodeOutcome.AddressRefused));
        }

        [Test]
        public void TenWrongPairsFromManyAddressesLockTheSecondFactorLikeTenWrongCodes()
        {
            Confirm(m_user);
            string value = m_service.RememberComputer(m_user, Mac, "Viewer");
            for (int i = 0; i < 10; i++)
                m_service.VerifyComputer(m_user, value, OtherMac, IPAddress.Parse("198.51.100." + (i + 1)));

            Assert.That(m_store.Get(m_user).LockedUntil, Is.GreaterThan(m_store.Now));
            Assert.That(m_service.VerifyComputer(m_user, value, Mac, Here).Outcome, Is.EqualTo(CodeOutcome.Accepted), "a remembered computer is still not affected by the lock (ADR 0051 12.7)");
        }

        [Test]
        public void AValueThatIsNotSixtyFourHexCharactersIsWrongAndCountsNothing()
        {
            Confirm(m_user);
            for (int i = 0; i < 20; i++)
                Assert.That(m_service.VerifyComputer(m_user, "not a value", Mac, Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));

            Assert.That(m_store.Get(m_user).LockedUntil, Is.LessThanOrEqualTo(m_store.Now));
            Assert.That(m_service.Verify(m_user, "000000", Here).Outcome, Is.EqualTo(CodeOutcome.Wrong), "no address limit was reached");
        }

        [Test]
        public void ARememberedComputerWithNoMachineBindingIsStillABearerValue()
        {
            Confirm(m_user);
            string value = m_service.RememberComputer(m_user, "00000000000000000000000000000000", "Viewer with no id");

            Assert.That(m_service.VerifyComputer(m_user, value, OtherMac, Here).Outcome, Is.EqualTo(CodeOutcome.Accepted), "documented: a computer remembered with no machine value binds nothing");
        }

        [Test]
        public void ACounterStoreThatIsAwayDoesNotRefuseARememberedComputer()
        {
            Confirm(m_user);
            string value = m_service.RememberComputer(m_user, Mac, "Viewer");
            AccountTwoFactor broken = new AccountTwoFactor(m_store, new TwoFactorKeys(KeyA), new BrokenCounters(), 30, m_clock);

            Assert.That(broken.VerifyComputer(m_user, value, Mac, Here).Outcome, Is.EqualTo(CodeOutcome.Accepted), "the value is 256 bits: its counters only limit machine guesses");
            Assert.That(broken.VerifyComputer(m_user, value, OtherMac, Here).Outcome, Is.EqualTo(CodeOutcome.Wrong), "a miss that cannot be counted is still a miss");
        }

        private sealed class BrokenCounters : IThrottleCounters
        {
            public System.Threading.Tasks.Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) => throw new InvalidOperationException("down");

            public System.Threading.Tasks.Task<long> GetAsync(string key) => throw new InvalidOperationException("down");

            public System.Threading.Tasks.Task ResetAsync(string key) => throw new InvalidOperationException("down");
        }

        private void Confirm(Guid user)
        {
            m_service.Begin(user, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            Assert.That(m_service.Confirm(user, Totp.Code(key, m_clock.Unix), IPAddress.Loopback, out _), Is.EqualTo(ConfirmOutcome.Confirmed));
        }
    }
}

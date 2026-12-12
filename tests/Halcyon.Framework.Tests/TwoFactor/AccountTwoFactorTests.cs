using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.TwoFactor
{
    /// <summary>
    /// <see cref="AccountTwoFactor"/>: what the user server knows of an account's second factor (ADR 0051 decision 12, brief 123 item C5 stage 1): the codes and their window, a step accepted once, the key at rest, the ten recovery
    /// codes, turning on (begin then confirm: nothing is asked until the new key has produced a code), the guess limits and the lock (in the row, so that a restart of the counters forgets nothing), and the remembered computers.
    /// </summary>
    [TestFixture]
    public sealed class AccountTwoFactorTests
    {
        private static readonly byte[] KeyA = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        private static readonly byte[] KeyB = Enumerable.Range(101, 32).Select(i => (byte)i).ToArray();
        private static readonly IPAddress Here = IPAddress.Parse("203.0.113.9");

        private sealed class ManualClock : TimeProvider
        {
            public DateTimeOffset Time = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => Time;

            public override long GetTimestamp() => Time.UtcTicks;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            public long Unix => Time.ToUnixTimeSeconds();

            public void Advance(TimeSpan by) => Time += by;
        }

        private sealed class BrokenCounters : IThrottleCounters
        {
            public Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) => throw new InvalidOperationException("Server=cache;Password=hunter2");

            public Task<long> GetAsync(string key) => throw new InvalidOperationException("down");

            public Task ResetAsync(string key) => throw new InvalidOperationException("down");
        }

        private ManualClock m_clock;
        private MemoryTwoFactorStore m_store;
        private MemoryThrottleCounters m_counters;
        private AccountTwoFactor m_service;
        private Guid m_alice;
        private Guid m_bob;

        [SetUp]
        public void SetUp()
        {
            m_clock = new ManualClock();
            m_store = new MemoryTwoFactorStore { Now = m_clock.Unix };
            m_counters = new MemoryThrottleCounters(m_clock);
            m_service = Service(KeyA);
            m_alice = Guid.NewGuid();
            m_bob = Guid.NewGuid();
        }

        private AccountTwoFactor Service(byte[] key, byte[] previous = null, IThrottleCounters counters = null, int rememberDays = 30)
        {
            return new AccountTwoFactor(m_store, new TwoFactorKeys(key, previous), counters ?? m_counters, rememberDays, m_clock);
        }

        private void Tick()
        {
            m_clock.Advance(TimeSpan.FromSeconds(30));
            m_store.Now = m_clock.Unix;
        }

        /// <summary>Turns the second factor on for the account, as the account page does; returns its key.</summary>
        private byte[] TurnOn(Guid user, AccountTwoFactor service = null, string[] recovery = null)
        {
            service ??= m_service;
            Assert.That(service.Begin(user, out string secret), Is.EqualTo(BeginOutcome.Begun));
            Totp.TryDecodeBase32(secret, out byte[] key);
            // The confirming code is the previous step's, so that the current step's code is still free for a login.
            Assert.That(service.Confirm(user, Totp.Code(key, m_clock.Unix - 30), Here, out string[] codes), Is.EqualTo(ConfirmOutcome.Confirmed));
            if (recovery != null)
                codes.CopyTo(recovery, 0);
            return key;
        }

        private string Code(byte[] key, int stepOffset = 0) => Totp.Code(key, m_clock.Unix + stepOffset * 30);

        // The state

        [Test]
        public void AnAccountThatNeverBeganIsNotOnAndAsksNothing()
        {
            Assert.That(m_service.Status(m_alice).State, Is.EqualTo(TwoFactorState.None));
            Assert.That(m_service.Verify(m_alice, "123456", Here).Outcome, Is.EqualTo(CodeOutcome.NotOn));
        }

        [Test]
        public void BeginningGivesTheKeyOnceAs32CharactersOfBase32AndWritesAnUnconfirmedRow()
        {
            BeginOutcome outcome = m_service.Begin(m_alice, out string secret);

            Assert.That(outcome, Is.EqualTo(BeginOutcome.Begun));
            Assert.That(secret, Has.Length.EqualTo(32).And.Matches("^[A-Z2-7]{32}$"));
            Assert.That(m_service.Status(m_alice).State, Is.EqualTo(TwoFactorState.Pending));
            Assert.That(m_store.Get(m_alice).Confirmed, Is.EqualTo(0));
        }

        [Test]
        public void AnUnconfirmedRowAsksNothingAtLoginWhateverIsTyped()
        {
            m_service.Begin(m_alice, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);

            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.NotOn), "even a right code of the new key: it is not on until confirmed");
        }

        [Test]
        public void BeginningAgainReplacesTheKeyAndTheOldKeyNoLongerConfirms()
        {
            m_service.Begin(m_alice, out string first);
            m_service.Begin(m_alice, out string second);
            Totp.TryDecodeBase32(first, out byte[] firstKey);
            Totp.TryDecodeBase32(second, out byte[] secondKey);

            Assert.That(second, Is.Not.EqualTo(first));
            Assert.That(m_service.Confirm(m_alice, Code(firstKey), Here, out _), Is.EqualTo(ConfirmOutcome.Wrong));
            Assert.That(m_service.Confirm(m_alice, Code(secondKey), Here, out _), Is.EqualTo(ConfirmOutcome.Confirmed));
        }

        [Test]
        public void BeginningWhileOnIsRefusedAndTheWorkingKeyStays()
        {
            byte[] key = TurnOn(m_alice);

            Assert.That(m_service.Begin(m_alice, out string secret), Is.EqualTo(BeginOutcome.AlreadyOn));
            Assert.That(secret, Is.Null, "no new key is made");
            Tick();
            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));
        }

        [Test]
        public void ConfirmingWithAWrongCodeLeavesItOffAndShowsNoRecoveryCodes()
        {
            m_service.Begin(m_alice, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            string wrong = Code(key) == "000000" ? "000001" : "000000";

            ConfirmOutcome outcome = m_service.Confirm(m_alice, wrong, Here, out string[] codes);

            Assert.That(outcome, Is.EqualTo(ConfirmOutcome.Wrong));
            Assert.That(codes, Is.Null);
            Assert.That(m_service.Status(m_alice).State, Is.EqualTo(TwoFactorState.Pending));
            Assert.That(m_store.UnusedRecoveryCodes(m_alice), Is.EqualTo(0));
        }

        [Test]
        public void ConfirmingWithNothingBegunSaysNotPending()
        {
            Assert.That(m_service.Confirm(m_alice, "123456", Here, out _), Is.EqualTo(ConfirmOutcome.NotPending));
        }

        [Test]
        public void ConfirmingTurnsItOnAndGivesTenRecoveryCodesOnce()
        {
            m_service.Begin(m_alice, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);

            ConfirmOutcome outcome = m_service.Confirm(m_alice, Code(key), Here, out string[] codes);

            Assert.That(outcome, Is.EqualTo(ConfirmOutcome.Confirmed));
            Assert.That(codes, Has.Length.EqualTo(10));
            Assert.That(codes.Distinct().Count(), Is.EqualTo(10));
            TwoFactorStatus status = m_service.Status(m_alice);
            Assert.That((status.State, status.RecoveryCodesLeft, status.Computers, status.LockedUntil), Is.EqualTo((TwoFactorState.On, 10, 0, 0L)));
            Assert.That(status.Confirmed, Is.EqualTo(m_store.Now));
        }

        [Test]
        public void TheCodeThatConfirmedIsSpentAndCannotLogIn()
        {
            m_service.Begin(m_alice, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            string code = Code(key);
            m_service.Confirm(m_alice, code, Here, out _);

            Assert.That(m_service.Verify(m_alice, code, Here).Outcome, Is.EqualTo(CodeOutcome.Wrong), "the same step is not accepted twice");
            Tick();
            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));
        }

        // The window, and a step once

        [Test]
        public void TheStepBeforeTheCurrentOneAndTheNextAreAccepted()
        {
            byte[] key = TurnOn(m_alice);
            // TurnOn spent step-1: the next login may use the current step or the one after.
            Assert.That(m_service.Verify(m_alice, Code(key, 0), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));

            Tick();
            Assert.That(m_service.Verify(m_alice, Code(key, -1), Here).Outcome, Is.EqualTo(CodeOutcome.Wrong), "a step already passed is below the last accepted one");
            Assert.That(m_service.Verify(m_alice, Code(key, 1), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted), "a step ahead of a clock that runs fast");
        }

        [Test]
        public void TwoStepsAwayIsNotAccepted()
        {
            byte[] key = TurnOn(m_alice);

            Assert.That(m_service.Verify(m_alice, Code(key, 2), Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));
            Assert.That(m_service.Verify(m_alice, Code(key, -2), Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));
        }

        [Test]
        public void TheSameCodeAgainFails()
        {
            byte[] key = TurnOn(m_alice);
            string code = Code(key);

            Assert.That(m_service.Verify(m_alice, code, Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));
            Assert.That(m_service.Verify(m_alice, code, Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));
        }

        [Test]
        public async Task TwoChecksAtOnceOfOneCodeHaveOneWinner()
        {
            byte[] key = TurnOn(m_alice);
            string code = Code(key);

            CodeCheck[] results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => m_service.Verify(m_alice, code, IPAddress.Parse("198.51.100." + (i + 1))))));

            Assert.That(results.Count(r => r.Outcome == CodeOutcome.Accepted), Is.EqualTo(1));
        }

        [Test]
        public void ACodeIsTakenWithSpacesAndDashes()
        {
            byte[] key = TurnOn(m_alice);
            string code = Code(key);

            Assert.That(m_service.Verify(m_alice, code.Substring(0, 3) + " " + code.Substring(3), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));
        }

        [Test]
        public void ACodeOfAnotherAccountsKeyIsWrong()
        {
            TurnOn(m_alice);
            byte[] bobKey = TurnOn(m_bob);
            Tick();

            Assert.That(m_service.Verify(m_alice, Code(bobKey), Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("12345")]
        [TestCase("1234567")]
        [TestCase("ABCDEFGHIJKLMNO")]
        [TestCase("hello world, this is not a code at all")]
        public void AnInputThatIsNeitherACodeNorARecoveryCodeIsWrong(string input)
        {
            TurnOn(m_alice);

            Assert.That(m_service.Verify(m_alice, input, Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));
        }

        [Test]
        public void ANullInputIsWrongAndDoesNotThrow()
        {
            TurnOn(m_alice);

            Assert.That(m_service.Verify(m_alice, null, Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));
        }

        // The key at rest

        [Test]
        public void TheRowHoldsTheSealedKeyAndNotTheKeyOrItsText()
        {
            m_service.Begin(m_alice, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);

            TwoFactorRow row = m_store.Get(m_alice);

            string stored = Convert.ToHexString(row.Cipher) + Convert.ToHexString(row.Nonce) + row.KeyId;
            Assert.That(stored, Does.Not.Contain(Convert.ToHexString(key)));
            Assert.That(stored, Does.Not.Contain(secret));
        }

        [Test]
        public void AWrongKeyFileIsCannotBeReadAndNeverNoSecondFactor()
        {
            byte[] key = TurnOn(m_alice);
            AccountTwoFactor otherKeyFile = Service(KeyB);

            CodeCheck check = otherKeyFile.Verify(m_alice, Code(key), Here);

            Assert.That(check.Outcome, Is.EqualTo(CodeOutcome.Unreadable));
            Assert.That(check.Outcome, Is.Not.EqualTo(CodeOutcome.NotOn));
        }

        [Test]
        public void ARowMovedToAnotherAccountCannotBeRead()
        {
            byte[] key = TurnOn(m_alice);
            m_store.Copy(m_alice, m_bob);

            Assert.That(m_service.Verify(m_bob, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Unreadable));
        }

        [Test]
        public void AConfirmedStateWithAnUnreadableKeyIsStillOnForTheStatus()
        {
            TurnOn(m_alice);

            Assert.That(Service(KeyB).Status(m_alice).State, Is.EqualTo(TwoFactorState.On), "the state is a column, not a decryption: an unreadable key is never read as off");
        }

        [Test]
        public void ThePreviousKeyFileReadsAnOldRowAndTheRowIsResealedUnderTheNewKey()
        {
            byte[] key = TurnOn(m_alice);
            string oldId = m_store.Get(m_alice).KeyId;
            AccountTwoFactor rotated = Service(KeyB, KeyA);
            Tick();

            Assert.That(rotated.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));

            string newId = m_store.Get(m_alice).KeyId;
            Assert.That(newId, Is.Not.EqualTo(oldId), "the next copy that has only the new key reads it");
            Tick();
            Assert.That(Service(KeyB).Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));
        }

        [Test]
        public void WithNoPreviousKeyFileAnOldRowCannotBeRead()
        {
            byte[] key = TurnOn(m_alice);

            Assert.That(Service(KeyB).Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Unreadable));
        }

        // Recovery codes

        [Test]
        public void RecoveryCodesAreSixteenCharactersOfBase32InGroupsOfFourAndAreStoredAsKeyedHashes()
        {
            string[] codes = new string[10];
            TurnOn(m_alice, recovery: codes);

            Assert.That(codes, Is.All.Matches("^[A-Z2-7]{4}(-[A-Z2-7]{4}){3}$"));
            IReadOnlyList<string> stored = m_store.CodeHashes(m_alice);
            Assert.That(stored, Has.Count.EqualTo(10));
            Assert.That(stored, Is.All.Matches("^[0-9a-f]{64}$"));
            foreach (string code in codes)
                Assert.That(stored, Does.Not.Contain(code.Replace("-", "")), "what is stored is not the code");
        }

        [Test]
        public void ARecoveryCodeLogsInOnceInAnyCaseWithSpacesOrDashes()
        {
            string[] codes = new string[10];
            TurnOn(m_alice, recovery: codes);

            Assert.That(m_service.Verify(m_alice, codes[0].ToLowerInvariant().Replace('-', ' '), Here).Outcome, Is.EqualTo(CodeOutcome.AcceptedRecovery));
            Assert.That(m_service.Verify(m_alice, codes[0], Here).Outcome, Is.EqualTo(CodeOutcome.Wrong), "used up");
            Assert.That(m_service.Verify(m_alice, codes[1].Replace("-", ""), Here).Outcome, Is.EqualTo(CodeOutcome.AcceptedRecovery));
            Assert.That(m_service.Status(m_alice).RecoveryCodesLeft, Is.EqualTo(8));
        }

        [Test]
        public async Task OneRecoveryCodeUsedManyTimesAtOnceWorksOnce()
        {
            string[] codes = new string[10];
            TurnOn(m_alice, recovery: codes);

            CodeCheck[] results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() => m_service.Verify(m_alice, codes[2], IPAddress.Parse("198.51.100." + (i + 1))))));

            Assert.That(results.Count(r => r.Outcome == CodeOutcome.AcceptedRecovery), Is.EqualTo(1));
        }

        [Test]
        public void ARecoveryCodeOfAnotherAccountIsWrong()
        {
            string[] aliceCodes = new string[10];
            TurnOn(m_alice, recovery: aliceCodes);
            TurnOn(m_bob);

            Assert.That(m_service.Verify(m_bob, aliceCodes[0], Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));
        }

        [Test]
        public void NewRecoveryCodesReplaceAllTheOldOnes()
        {
            string[] old = new string[10];
            TurnOn(m_alice, recovery: old);

            string[] fresh = m_service.NewRecoveryCodes(m_alice);

            Assert.That(fresh, Has.Length.EqualTo(10));
            Assert.That(fresh.Intersect(old), Is.Empty);
            Assert.That(m_service.Verify(m_alice, old[0], Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));
            Assert.That(m_service.Verify(m_alice, fresh[0], Here).Outcome, Is.EqualTo(CodeOutcome.AcceptedRecovery));
            Assert.That(m_service.Status(m_alice).RecoveryCodesLeft, Is.EqualTo(9));
        }

        [Test]
        public void ARecoveryCodeMadeBeforeAKeyChangeStillWorksUnderThePreviousKeyFile()
        {
            string[] codes = new string[10];
            TurnOn(m_alice, recovery: codes);

            Assert.That(Service(KeyB, KeyA).Verify(m_alice, codes[0], Here).Outcome, Is.EqualTo(CodeOutcome.AcceptedRecovery));
        }

        // Turning off, and the operator's reset

        [Test]
        public void TurningOffRemovesTheRowTheCodesAndTheComputers()
        {
            TurnOn(m_alice);
            m_service.RememberComputer(m_alice, "00000000000000000000000000000000", "Firestorm 7");

            Assert.That(m_service.TurnOff(m_alice), Is.True);

            Assert.That(m_store.Get(m_alice), Is.Null);
            Assert.That(m_store.UnusedRecoveryCodes(m_alice), Is.EqualTo(0));
            Assert.That(m_service.Computers(m_alice), Is.Empty);
            Assert.That(m_service.Status(m_alice).State, Is.EqualTo(TwoFactorState.None));
            Assert.That(m_service.TurnOff(m_alice), Is.False, "already off");
        }

        [Test]
        public void TurningOffOneAccountLeavesAnother()
        {
            TurnOn(m_alice);
            TurnOn(m_bob);

            m_service.TurnOff(m_alice);

            Assert.That(m_service.Status(m_bob).State, Is.EqualTo(TwoFactorState.On));
        }

        // The limits

        [Test]
        public void FiveWrongCodesFromOneAddressAreAnsweredAndTheSixthAddressIsRefusedEvenWithTheRightCode()
        {
            byte[] key = TurnOn(m_alice);
            Tick();

            for (int i = 0; i < 5; i++)
                Assert.That(m_service.Verify(m_alice, "000000", Here).Outcome, Is.EqualTo(CodeOutcome.Wrong), "wrong " + (i + 1));

            CodeCheck sixth = m_service.Verify(m_alice, Code(key), Here);

            Assert.That(sixth.Outcome, Is.EqualTo(CodeOutcome.AddressRefused));
            Assert.That(sixth.RetryAfter, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(m_service.Verify(m_alice, Code(key), IPAddress.Parse("198.51.100.7")).Outcome, Is.EqualTo(CodeOutcome.Accepted), "another address is untouched");
        }

        [Test]
        public void TheAddressLimitIsFifteenMinutes()
        {
            byte[] key = TurnOn(m_alice);
            Tick();
            for (int i = 0; i < 6; i++)
                m_service.Verify(m_alice, "000000", Here);

            m_clock.Advance(TimeSpan.FromMinutes(16));
            m_store.Now = m_clock.Unix;

            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));
        }

        [Test]
        public void ARightCodeForgetsTheAddressesFailures()
        {
            byte[] key = TurnOn(m_alice);
            Tick();
            for (int i = 0; i < 4; i++)
                m_service.Verify(m_alice, "000000", Here);
            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));

            for (int i = 0; i < 5; i++)
                Assert.That(m_service.Verify(m_alice, "000000", Here).Outcome, Is.EqualTo(CodeOutcome.Wrong));
        }

        private void TenWrongFromManyAddresses()
        {
            for (int i = 0; i < 10; i++)
                m_service.Verify(m_alice, "000000", IPAddress.Parse("198.51.100." + (i + 1)));
        }

        [Test]
        public void TenWrongCodesAnHourFromAnyAddressesLockTheSecondFactorAndTheEleventhIsRefusedEvenRight()
        {
            byte[] key = TurnOn(m_alice);
            Tick();

            TenWrongFromManyAddresses();

            CodeCheck eleventh = m_service.Verify(m_alice, Code(key), IPAddress.Parse("192.0.2.99"));
            Assert.That(eleventh.Outcome, Is.EqualTo(CodeOutcome.Locked));
            Assert.That(eleventh.RetryAfter, Is.EqualTo(TimeSpan.FromMinutes(15)).Within(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public void TheLockIsInTheRowSoEmptyCountersOrAnotherCopyStillSeeIt()
        {
            byte[] key = TurnOn(m_alice);
            Tick();
            TenWrongFromManyAddresses();

            AccountTwoFactor restarted = Service(KeyA, counters: new MemoryThrottleCounters(m_clock));

            Assert.That(restarted.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Locked));
            Assert.That(m_store.Get(m_alice).LockedUntil, Is.GreaterThan(m_store.Now));
        }

        [Test]
        public void TheLockEndsAndTheNextOneIsTwiceAsLongUpToADay()
        {
            byte[] key = TurnOn(m_alice);
            Tick();
            TenWrongFromManyAddresses();
            m_clock.Advance(TimeSpan.FromMinutes(16));
            m_store.Now = m_clock.Unix;
            m_counters = new MemoryThrottleCounters(m_clock);
            m_service = Service(KeyA);

            for (int i = 0; i < 10; i++)
                m_service.Verify(m_alice, "000000", IPAddress.Parse("192.0.2." + (i + 1)));

            CodeCheck again = m_service.Verify(m_alice, Code(key), Here);
            Assert.That(again.Outcome, Is.EqualTo(CodeOutcome.Locked));
            Assert.That(again.RetryAfter, Is.EqualTo(TimeSpan.FromMinutes(30)).Within(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public void ARightCodeAfterALockEndedBringsTheLockLevelBackToZero()
        {
            byte[] key = TurnOn(m_alice);
            Tick();
            TenWrongFromManyAddresses();
            m_clock.Advance(TimeSpan.FromMinutes(16));
            m_store.Now = m_clock.Unix;

            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));

            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(0));
        }

        [Test]
        public void ARefusedOrLockedTryCountsNoMoreWrongCodes()
        {
            TurnOn(m_alice);
            Tick();
            TenWrongFromManyAddresses();
            int level = m_store.Get(m_alice).LockLevel;

            for (int i = 0; i < 30; i++)
                m_service.Verify(m_alice, "000000", IPAddress.Parse("192.0.2." + (i + 1)));

            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(level), "a lock that is in force is not raised again by tries it refused");
        }

        [Test]
        public void ACounterStoreThatCannotBeReadFailsClosed()
        {
            byte[] key = TurnOn(m_alice);
            AccountTwoFactor broken = Service(KeyA, counters: new BrokenCounters());
            Tick();

            CodeCheck check = broken.Verify(m_alice, Code(key), Here);

            Assert.That(check.Outcome, Is.EqualTo(CodeOutcome.Unavailable));
            Assert.That(m_store.Get(m_alice).LastStep, Is.LessThan(Totp.StepAt(m_clock.Unix)), "no step was spent");
        }

        [Test]
        public void AStoreThatFailsThrowsAndNeverAnswersAsIfTheSecondFactorWereOff()
        {
            TurnOn(m_alice);
            m_store.Fails = new InvalidOperationException("db down");

            Assert.Throws<InvalidOperationException>(() => m_service.Verify(m_alice, "123456", Here));
        }

        [Test]
        public void ConfirmingIsCountedAndLimitedLikeALoginCode()
        {
            m_service.Begin(m_alice, out _);
            for (int i = 0; i < 5; i++)
                Assert.That(m_service.Confirm(m_alice, "000000", Here, out _), Is.EqualTo(ConfirmOutcome.Wrong));

            Assert.That(m_service.Confirm(m_alice, "000000", Here, out _), Is.EqualTo(ConfirmOutcome.AddressRefused));
        }

        // The daily cap: ten wrong answers in a day lock, however slowly they come (owner's decision of 2026-12-11)

        /// <summary>One wrong answer, then two hours pass, and so on (none after the last): an attacker that never reaches the hour's ten.</summary>
        private void WrongThenTwoHours(int count, Func<int, CodeCheck> wrong = null)
        {
            for (int i = 0; i < count; i++)
            {
                if (wrong != null)
                    wrong(i);
                else
                    m_service.Verify(m_alice, "000000", IPAddress.Parse("198.51.100." + (i + 1)));
                if (i < count - 1)
                    m_clock.Advance(TimeSpan.FromHours(2));
                m_store.Now = m_clock.Unix;
            }
        }

        [Test]
        public void TenWrongCodesInADayLockTheSecondFactorHoweverSlowlyTheyComeAndNeverReachTheHoursTen()
        {
            byte[] key = TurnOn(m_alice);
            Tick();

            WrongThenTwoHours(9);
            Assert.That(m_service.Verify(m_alice, Code(key, 1), Here).Outcome, Is.Not.EqualTo(CodeOutcome.Locked), "nine in a day is not a lock");
            Tick();
            m_service.Verify(m_alice, "000000", IPAddress.Parse("198.51.100.200"));

            CodeCheck after = m_service.Verify(m_alice, Code(key, 1), Here);
            Assert.That(after.Outcome, Is.EqualTo(CodeOutcome.Locked), "the tenth wrong answer of the day locked it, as the hour's tenth does");
            Assert.That(after.RetryAfter, Is.EqualTo(TimeSpan.FromMinutes(15)).Within(TimeSpan.FromSeconds(5)));
        }

        [Test]
        public void NineWrongCodesInADayAndTheTenthAfterTheDayHasPassedDoNotLock()
        {
            byte[] key = TurnOn(m_alice);
            Tick();
            WrongThenTwoHours(9);
            m_clock.Advance(TimeSpan.FromHours(10));
            m_store.Now = m_clock.Unix;

            m_service.Verify(m_alice, "000000", IPAddress.Parse("198.51.100.201"));

            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted), "the first of the nine is more than a day old");
        }

        [Test]
        public void ARecoveryCodeStillWorksDuringTheDailyLockAndWrongOnesAndWrongComputersCountForTheDay()
        {
            string[] recovery = new string[10];
            byte[] key = TurnOn(m_alice, recovery: recovery);
            Tick();
            // Four wrong codes, three wrong recovery codes and three wrong remembered-computer values: ten wrong answers of three kinds, two hours apart.
            Func<int, CodeCheck> mixed = i => i < 4 ? m_service.Verify(m_alice, "000000", IPAddress.Parse("198.51.100." + (i + 1)))
                : i < 7 ? m_service.Verify(m_alice, WrongRecoveryCode, IPAddress.Parse("198.51.100." + (i + 1)))
                : m_service.VerifyComputer(m_alice, new string((char)('a' + i - 7), 64), "aa:bb:cc:dd:ee:01", IPAddress.Parse("198.51.100." + (i + 1)));
            WrongThenTwoHours(10, mixed);

            Assert.That(m_service.Verify(m_alice, Code(key, 1), Here).Outcome, Is.EqualTo(CodeOutcome.Locked));
            Assert.That(m_service.Verify(m_alice, recovery[0], Here).Outcome, Is.EqualTo(CodeOutcome.AcceptedRecovery), "a recovery code goes through the daily lock too (M2)");
        }

        [Test]
        public void ARightCodeDoesNotClearTheDaysCountSoTheResidentsOwnSlipsAddUp()
        {
            byte[] key = TurnOn(m_alice);
            Tick();
            WrongThenTwoHours(9);
            m_clock.Advance(TimeSpan.FromMinutes(1));
            m_store.Now = m_clock.Unix;
            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));

            m_service.Verify(m_alice, "000000", IPAddress.Parse("198.51.100.202"));

            Assert.That(m_service.Verify(m_alice, Code(key, 1), Here).Outcome, Is.EqualTo(CodeOutcome.Locked), "ten wrong answers in the last 24 hours, whoever gave them");
        }

        [Test]
        public void TheDailyLockResetsTheDaysCountSoTheNextTenAreNeededForTheNextLock()
        {
            byte[] key = TurnOn(m_alice);
            Tick();
            WrongThenTwoHours(10);
            m_clock.Advance(TimeSpan.FromMinutes(16));
            m_store.Now = m_clock.Unix;
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(1));

            m_service.Verify(m_alice, "000000", IPAddress.Parse("198.51.100.203"));

            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted), "one slip after a lock is a slip, as with the hour's limit");
        }

        // The lock and a recovery code (M2 of the C5 review)

        private static string WrongRecoveryCode => "AAAAAAAAAAAAAAAA";

        [Test]
        public void ARecoveryCodeIsAcceptedWhileTheSecondFactorIsLockedAndEndsTheLock()
        {
            string[] recovery = new string[10];
            byte[] key = TurnOn(m_alice, recovery: recovery);
            Tick();
            TenWrongFromManyAddresses();
            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Locked), "the lock is in force");

            CodeCheck check = m_service.Verify(m_alice, recovery[0], Here);

            Assert.That(check.Outcome, Is.EqualTo(CodeOutcome.AcceptedRecovery), "a password holder cannot keep a resident out who holds a printout");
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(0), "the resident proved who they are: the lock level is cleared");
            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Accepted));
        }

        [Test]
        public void ARecoveryCodeIsNotRefusedByTheAddressLimitEither()
        {
            string[] recovery = new string[10];
            TurnOn(m_alice, recovery: recovery);
            Tick();
            for (int i = 0; i < 5; i++)
                m_service.Verify(m_alice, "000000", Here);

            Assert.That(m_service.Verify(m_alice, recovery[0], Here).Outcome, Is.EqualTo(CodeOutcome.AcceptedRecovery));
        }

        [Test]
        public void AWrongRecoveryCodeDuringALockIsWrongNotLockedAndStillCounts()
        {
            TurnOn(m_alice);
            Tick();
            TenWrongFromManyAddresses();

            Assert.That(m_service.Verify(m_alice, WrongRecoveryCode, Here).Outcome, Is.EqualTo(CodeOutcome.Wrong), "the recovery path ignores the lock: it answers what the code is");
        }

        [Test]
        public void WrongRecoveryCodesCountTowardsTheAccountsTenAnHourLikeWrongCodes()
        {
            byte[] key = TurnOn(m_alice);
            Tick();
            for (int i = 0; i < 9; i++)
                m_service.Verify(m_alice, "000000", IPAddress.Parse("198.51.100." + (i + 1)));

            Assert.That(m_service.Verify(m_alice, WrongRecoveryCode, IPAddress.Parse("198.51.100.99")).Outcome, Is.EqualTo(CodeOutcome.Wrong), "the tenth wrong try, a recovery code, is answered wrong");

            Assert.That(m_service.Verify(m_alice, Code(key), Here).Outcome, Is.EqualTo(CodeOutcome.Locked), "and it counted: the second factor is locked");
        }

        // A lock ends, and the next is as long as the last had grown only while the attack goes on.
        private void LockAndWaitItOut(Guid user)
        {
            m_counters = new MemoryThrottleCounters(m_clock);
            m_service = Service(KeyA);
            for (int i = 0; i < 10; i++)
                m_service.Verify(user, "000000", IPAddress.Parse("192.0.2." + (i + 1)));
            long until = m_store.Get(user).LockedUntil;
            m_clock.Advance(TimeSpan.FromSeconds(until - m_clock.Unix + 1));
            m_store.Now = m_clock.Unix;
        }

        private TimeSpan NextLockLasts(Guid user)
        {
            m_counters = new MemoryThrottleCounters(m_clock);
            m_service = Service(KeyA);
            for (int i = 0; i < 10; i++)
                m_service.Verify(user, "000000", IPAddress.Parse("192.0.2." + (i + 1)));
            return TimeSpan.FromSeconds(m_store.Get(user).LockedUntil - m_clock.Unix);
        }

        [Test]
        public void TheLockLevelFallsOneStepForEachQuietDayAfterTheLastLockEnded()
        {
            TurnOn(m_alice);
            Tick();
            LockAndWaitItOut(m_alice);   // 15 minutes, level 1
            LockAndWaitItOut(m_alice);   // 30 minutes, level 2
            LockAndWaitItOut(m_alice);   // 60 minutes, level 3
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(3));

            m_clock.Advance(TimeSpan.FromHours(48));
            m_store.Now = m_clock.Unix;

            Assert.That(NextLockLasts(m_alice), Is.EqualTo(TimeSpan.FromMinutes(30)).Within(TimeSpan.FromSeconds(5)), "two quiet days took the level from 3 to 1: the next lock is 15 minutes doubled once");
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(2));
        }

        [Test]
        public void LessThanADayQuietDecaysNothingSoAnAttackThatGoesOnClimbs()
        {
            TurnOn(m_alice);
            Tick();
            LockAndWaitItOut(m_alice);
            LockAndWaitItOut(m_alice);
            LockAndWaitItOut(m_alice);

            m_clock.Advance(TimeSpan.FromHours(23));
            m_store.Now = m_clock.Unix;

            Assert.That(NextLockLasts(m_alice), Is.EqualTo(TimeSpan.FromHours(2)).Within(TimeSpan.FromSeconds(5)), "level 3 still: 15 minutes doubled three times");
        }

        [Test]
        public void ALongQuietTimeDecaysTheLevelToZeroAndNoFurther()
        {
            TurnOn(m_alice);
            Tick();
            LockAndWaitItOut(m_alice);
            LockAndWaitItOut(m_alice);
            m_clock.Advance(TimeSpan.FromDays(30));
            m_store.Now = m_clock.Unix;

            Assert.That(NextLockLasts(m_alice), Is.EqualTo(TimeSpan.FromMinutes(15)).Within(TimeSpan.FromSeconds(5)));
            Assert.That(m_store.Get(m_alice).LockLevel, Is.EqualTo(1));
        }

        // Recovery codes that no key can check any more (builders' point 11)

        [Test]
        public void RecoveryCodesMadeUnderAKeyThatWasRemovedAreSaidToBeLostAndNotCounted()
        {
            TurnOn(m_alice);
            AccountTwoFactor changedAndPreviousRemoved = Service(KeyB);

            TwoFactorStatus status = changedAndPreviousRemoved.Status(m_alice);

            Assert.That(status.RecoveryCodesLeft, Is.EqualTo(0), "they cannot be used: the page does not count them as left");
            Assert.That(status.RecoveryCodesLost, Is.EqualTo(10));
        }

        [Test]
        public void WhileThePreviousKeyIsStillSetTheOldCodesStillCount()
        {
            TurnOn(m_alice);

            TwoFactorStatus status = Service(KeyB, previous: KeyA).Status(m_alice);

            Assert.That((status.RecoveryCodesLeft, status.RecoveryCodesLost), Is.EqualTo((10, 0)));
        }

        [Test]
        public void NewRecoveryCodesUnderTheNewKeyEndTheLoss()
        {
            TurnOn(m_alice);
            AccountTwoFactor changed = Service(KeyB);
            Assert.That(changed.Status(m_alice).RecoveryCodesLost, Is.EqualTo(10));

            Assert.That(changed.NewRecoveryCodes(m_alice), Has.Length.EqualTo(10));

            TwoFactorStatus status = changed.Status(m_alice);
            Assert.That((status.RecoveryCodesLeft, status.RecoveryCodesLost), Is.EqualTo((10, 0)));
        }

        [Test]
        public void AUsedLostCodeIsNeitherLeftNorLost()
        {
            string[] recovery = new string[10];
            TurnOn(m_alice, recovery: recovery);
            Tick();
            Assert.That(m_service.Verify(m_alice, recovery[0], Here).Outcome, Is.EqualTo(CodeOutcome.AcceptedRecovery));

            TwoFactorStatus status = Service(KeyB).Status(m_alice);

            Assert.That((status.RecoveryCodesLeft, status.RecoveryCodesLost), Is.EqualTo((0, 9)));
        }

        // The remembered computers

        [Test]
        public void ARememberedComputerHasAValueTheServerKeepsOnlyAsAHashAndExpiresInTheConfiguredDays()
        {
            TurnOn(m_alice);

            string value = m_service.RememberComputer(m_alice, "00:11:22:33:44:55", "Firestorm 7.2.5");

            Assert.That(value, Has.Length.EqualTo(64).And.Matches("^[0-9a-f]{64}$"));
            RememberedComputer computer = m_service.Computers(m_alice).Single();
            Assert.That(computer.Viewer, Is.EqualTo("Firestorm 7.2.5"));
            Assert.That(computer.Expires - computer.Created, Is.EqualTo(30 * 86400L));
        }

        [Test]
        public void TheDaysAreTheGridsSettingAndZeroRemembersNothing()
        {
            AccountTwoFactor lower = Service(KeyA, rememberDays: 7);
            TurnOn(m_alice, lower);
            AccountTwoFactor none = Service(KeyA, rememberDays: 0);

            lower.RememberComputer(m_alice, "00:11:22:33:44:55", "v");
            Assert.That(lower.Computers(m_alice).Single().Expires - lower.Computers(m_alice).Single().Created, Is.EqualTo(7 * 86400L));
            Assert.That(none.RememberComputer(m_bob, "00:11:22:33:44:55", "v"), Is.Null, "no value is issued");
            Assert.That(none.Computers(m_bob), Is.Empty);
        }

        [Test]
        public void ForgettingOneAndForgettingAllAreForTheAccount()
        {
            TurnOn(m_alice);
            TurnOn(m_bob);
            m_service.RememberComputer(m_alice, "aa", "one");
            m_service.RememberComputer(m_alice, "bb", "two");
            m_service.RememberComputer(m_bob, "cc", "three");
            Guid one = m_service.Computers(m_alice).First().Id;

            Assert.That(m_service.ForgetComputer(m_bob, one), Is.False, "another account's computer");
            Assert.That(m_service.ForgetComputer(m_alice, one), Is.True);
            Assert.That(m_service.ForgetComputers(m_alice), Is.EqualTo(1));

            Assert.That(m_service.Computers(m_bob), Has.Count.EqualTo(1));
        }
    }
}

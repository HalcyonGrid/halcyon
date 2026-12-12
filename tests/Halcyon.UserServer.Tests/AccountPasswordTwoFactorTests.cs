using System;
using System.Linq;
using System.Text.Json;
using Halcyon.Framework.Communications.Services;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>account/password</c> for an account with two-factor login on (ADR 0051 decision 11.3, brief 123 item C5 stage 1): the password form asks for a code too, so that a click or a stolen session with the password typed
    /// cannot change the password. An account without a confirmed second factor is asked nothing more, and an unconfirmed key (begun, not confirmed) is no second factor.
    /// </summary>
    [TestFixture]
    public sealed class AccountPasswordTwoFactorTests
    {
        private const string NewPassword = "a brand new password";

        private ResidentRig m_rig;
        private MemoryTwoFactorStore m_store;
        private AccountTwoFactor m_twoFactor;
        private AccountPasswordService m_service;
        private UUID m_alice;

        [SetUp]
        public void SetUp()
        {
            m_rig = new ResidentRig();
            m_alice = m_rig.Add("Alice", "Jones");
            m_store = new MemoryTwoFactorStore { Now = m_rig.Time.GetUtcNow().ToUnixTimeSeconds() };
            m_twoFactor = new AccountTwoFactor(m_store, new TwoFactorKeys(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()), new MemoryThrottleCounters(m_rig.Time), 30, m_rig.Time);
            m_service = new AccountPasswordService(m_rig.Caller, m_rig.Users, new LoginGate(4), m_twoFactor);
            WebSessionEnding.Current = m_rig.Sessions;
        }

        [TearDown]
        public void TearDown()
        {
            WebSessionEnding.Current = null;
        }

        private long Now => m_rig.Time.GetUtcNow().ToUnixTimeSeconds();

        private byte[] TurnOn()
        {
            m_twoFactor.Begin(m_alice.Guid, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            Assert.That(m_twoFactor.Confirm(m_alice.Guid, Totp.Code(key, Now - 30), System.Net.IPAddress.Loopback, out _), Is.EqualTo(ConfirmOutcome.Confirmed));
            return key;
        }

        private AccountServiceAnswer Change(object code = null)
        {
            System.Collections.Generic.Dictionary<string, object> fields = new System.Collections.Generic.Dictionary<string, object>
            {
                ["session"] = m_rig.SessionOf(m_alice), ["address"] = "203.0.113.9", ["password"] = ResidentRig.RightPassword, ["new_password"] = NewPassword,
            };
            if (code != null)
                fields["code"] = code;
            return m_service.Handle(JsonDocument.Parse(JsonSerializer.Serialize(fields)).RootElement.Clone());
        }

        // L4 of the C5 review

        [Test]
        public void ARightPasswordChangeForgetsTheRememberedComputersAndKeepsTheSecondFactor()
        {
            m_rig.Users.TwoFactorStore = m_store;
            byte[] key = TurnOn();
            m_twoFactor.RememberComputer(m_alice.Guid, "0123456789abcdef0123456789abcdef", "Firestorm 7.2.5");
            m_twoFactor.RememberComputer(m_alice.Guid, "00112233445566778899aabbccddeeff", "Firestorm 7.3.0");
            m_rig.Time.Advance(TimeSpan.FromSeconds(30));
            m_store.Now = Now;

            Assert.That(Change(Totp.Code(key, Now)).Outcome, Is.EqualTo("ok"));

            Assert.That(m_twoFactor.Computers(m_alice.Guid), Is.Empty, "a stolen viewer's standing pass does not outlive the password it was given under");
            Assert.That(m_twoFactor.IsOn(m_alice.Guid), Is.True, "the second factor itself stays");
        }

        [Test]
        public void ARefusedPasswordChangeLeavesTheRememberedComputers()
        {
            m_rig.Users.TwoFactorStore = m_store;
            TurnOn();
            m_twoFactor.RememberComputer(m_alice.Guid, "0123456789abcdef0123456789abcdef", "Firestorm 7.2.5");

            Assert.That(Change("000000").Outcome, Is.EqualTo("bad_code"));

            Assert.That(m_twoFactor.Computers(m_alice.Guid), Has.Count.EqualTo(1));
        }

        [Test]
        public void AnAccountWithNoSecondFactorIsAskedNoCode()
        {
            Assert.That(Change().Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public void AnUnconfirmedKeyIsNoSecondFactorSoNoCodeIsAsked()
        {
            m_twoFactor.Begin(m_alice.Guid, out _);

            Assert.That(Change().Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public void AnAccountWithASecondFactorOnNeedsACodeAndWithoutOneNothingChanges()
        {
            TurnOn();

            AccountServiceAnswer answer = Change();

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "code_required")));
            Assert.That(m_rig.Users.PasswordWrites, Is.Empty);
            Assert.That(m_rig.IsAlive(m_rig.SessionOf(m_alice)), Is.True);
        }

        [Test]
        public void AWrongCodeChangesNothing()
        {
            TurnOn();

            Assert.That(Change("000000").Outcome, Is.EqualTo("bad_code"));
            Assert.That(m_rig.Users.PasswordWrites, Is.Empty);
        }

        [Test]
        public void ARightCodeChangesThePassword()
        {
            byte[] key = TurnOn();

            Assert.That(Change(Totp.Code(key, Now)).Outcome, Is.EqualTo("ok"));
            Assert.That(m_rig.Users.PasswordWrites, Has.Count.EqualTo(1));
        }

        [Test]
        public void ARecoveryCodeIsTakenInPlaceOfACode()
        {
            TurnOn();
            string[] codes = m_twoFactor.NewRecoveryCodes(m_alice.Guid);

            Assert.That(Change(codes[0]).Outcome, Is.EqualTo("ok"));
            Assert.That(m_rig.Users.PasswordWrites, Has.Count.EqualTo(1));
        }

        [Test]
        public void ACodeThatIsNotAStringIsABadRequest()
        {
            TurnOn();

            Assert.That(Change(123456).Outcome, Is.EqualTo("bad_request"));
            Assert.That(m_rig.Users.PasswordWrites, Is.Empty);
        }

        [Test]
        public void TheCodeIsAskedAfterThePasswordSoAWrongPasswordCountsNoCodeTry()
        {
            TurnOn();
            System.Collections.Generic.Dictionary<string, object> fields = new System.Collections.Generic.Dictionary<string, object>
            {
                ["session"] = m_rig.SessionOf(m_alice), ["address"] = "203.0.113.9", ["password"] = "guess", ["new_password"] = NewPassword, ["code"] = "000000",
            };

            for (int i = 0; i < 12; i++)
                Assert.That(m_service.Handle(JsonDocument.Parse(JsonSerializer.Serialize(fields)).RootElement.Clone()).Outcome, Is.EqualTo("bad_password"));

            Assert.That(m_store.Get(m_alice.Guid).LockLevel, Is.EqualTo(0));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Halcyon.Framework.Communications.Services;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>account/two-factor</c> of the account service (ADR 0051 decisions 11 and 12, brief 123 item C5 stage 1): what the account page calls to turn two-factor login on and off. The resident is the account the browser
    /// session belongs to and no field of the body names one; beginning, turning off, new recovery codes and forgetting computers ask the password again, and turning off and new recovery codes a code too (a recovery code does
    /// for one); confirming asks the code of the new key. The key and the recovery codes are in exactly one answer each, and in no log line.
    /// </summary>
    [TestFixture]
    public sealed class AccountTwoFactorServiceTests
    {
        private static readonly byte[] SecretKey = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

        private ResidentRig m_rig;
        private MemoryTwoFactorStore m_store;
        private AccountTwoFactor m_twoFactor;
        private AccountTwoFactorService m_service;
        private UUID m_alice;
        private UUID m_bob;

        [SetUp]
        public void SetUp()
        {
            m_rig = new ResidentRig();
            m_alice = m_rig.Add("Alice", "Jones");
            m_bob = m_rig.Add("Bob", "Jones");
            m_store = new MemoryTwoFactorStore { Now = m_rig.Time.GetUtcNow().ToUnixTimeSeconds() };
            m_twoFactor = new AccountTwoFactor(m_store, new TwoFactorKeys(SecretKey), new MemoryThrottleCounters(m_rig.Time), 30, m_rig.Time);
            m_service = new AccountTwoFactorService(m_rig.Caller, m_twoFactor, m_rig.Sessions.EndOtherSessions);
            m_tokensBefore = PrincipalInvalidation.Current;
            m_tokens = new RevokedTokens();
            PrincipalInvalidation.Current = m_tokens;
        }

        private IPrincipalInvalidator m_tokensBefore;
        private RevokedTokens m_tokens;

        [TearDown]
        public void TearDown()
        {
            PrincipalInvalidation.Current = m_tokensBefore;
        }

        private sealed class RevokedTokens : IPrincipalInvalidator
        {
            public readonly List<UUID> Accounts = new List<UUID>();

            public RevocationOutcome InvalidateUser(UUID userId, string reason)
            {
                Accounts.Add(userId);
                return RevocationOutcome.Applied;
            }
        }

        private sealed class Answer
        {
            public int Status;
            public string Body;
            public JsonElement Json => JsonDocument.Parse(Body).RootElement;
            public string Outcome => Json.GetProperty("outcome").GetString();
        }

        private Answer Call(UUID user, string action, object more = null, string password = ResidentRig.RightPassword)
        {
            AccountServiceAnswer answer = m_service.Handle(m_rig.Body(user, action, more, password));
            return new Answer { Status = answer.Status, Body = Encoding.UTF8.GetString(answer.ToUtf8()) };
        }

        private long Now => m_rig.Time.GetUtcNow().ToUnixTimeSeconds();

        private void SyncStore() => m_store.Now = Now;

        private byte[] Begin(UUID user)
        {
            Answer begun = Call(user, "begin");
            Assert.That(begun.Outcome, Is.EqualTo("ok"), begun.Body);
            Totp.TryDecodeBase32(begun.Json.GetProperty("secret").GetString(), out byte[] key);
            return key;
        }

        /// <summary>Turns it on through the calls; returns the key and the recovery codes.</summary>
        private (byte[] Key, string[] Codes) TurnOn(UUID user)
        {
            byte[] key = Begin(user);
            Answer confirmed = Call(user, "confirm", new { code = Totp.Code(key, Now - 30) });
            Assert.That(confirmed.Outcome, Is.EqualTo("ok"), confirmed.Body);
            return (key, confirmed.Json.GetProperty("recovery_codes").EnumerateArray().Select(e => e.GetString()).ToArray());
        }

        // Status

        [Test]
        public void TheStatusSaysOffPendingOrOnWithTheCountsAndNoSecret()
        {
            Assert.That(Call(m_alice, "status").Json.GetProperty("state").GetString(), Is.EqualTo("off"));
            Begin(m_alice);
            Assert.That(Call(m_alice, "status").Json.GetProperty("state").GetString(), Is.EqualTo("pending"));
            TurnOn(m_bob);
            m_rig.PasswordChecks.Clear();

            Answer on = Call(m_bob, "status");

            Assert.That(on.Json.GetProperty("state").GetString(), Is.EqualTo("on"));
            Assert.That(on.Json.GetProperty("recovery_codes_left").GetInt32(), Is.EqualTo(10));
            Assert.That(on.Json.GetProperty("computers").GetInt32(), Is.EqualTo(0));
            Assert.That(on.Json.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "outcome", "state", "recovery_codes_left", "computers" }));
            Assert.That(m_rig.PasswordChecks, Is.Empty, "the status asks for no password");
        }

        [Test]
        public void TheStatusSaysHowManyRecoveryCodesNoKeyCanCheckAnyMoreOnlyWhenThereAreSome()
        {
            TurnOn(m_alice);
            Assert.That(Call(m_alice, "status").Json.TryGetProperty("recovery_codes_lost", out _), Is.False, "none lost: the answer is the one it always was");

            byte[] newKey = Enumerable.Range(101, 32).Select(i => (byte)i).ToArray();
            AccountTwoFactor changed = new AccountTwoFactor(m_store, new TwoFactorKeys(newKey), new MemoryThrottleCounters(m_rig.Time), 30, m_rig.Time);
            AccountTwoFactorService afterTheChange = new AccountTwoFactorService(m_rig.Caller, changed, m_rig.Sessions.EndOtherSessions);

            AccountServiceAnswer answer = afterTheChange.Handle(m_rig.Body(m_alice, "status", null, ResidentRig.RightPassword));

            JsonElement json = JsonDocument.Parse(Encoding.UTF8.GetString(answer.ToUtf8())).RootElement;
            Assert.That(json.GetProperty("recovery_codes_left").GetInt32(), Is.EqualTo(0));
            Assert.That(json.GetProperty("recovery_codes_lost").GetInt32(), Is.EqualTo(10));
        }

        [Test]
        public void TheStatusAnswerIsPinnedByAGolden()
        {
            TurnOn(m_alice);

            GoldenJson.Assert(Call(m_alice, "status").Body, "account-service-account-two-factor-status");
        }

        // Turning on

        [Test]
        public void BeginningAsksThePasswordAndAWrongOneMakesNoRow()
        {
            Answer wrong = Call(m_alice, "begin", password: "guess");
            Answer missing = Call(m_alice, "begin", password: null);

            Assert.That((wrong.Outcome, missing.Outcome), Is.EqualTo(("bad_password", "bad_request")));
            Assert.That(m_store.Get(m_alice.Guid), Is.Null);
            Assert.That(wrong.Body, Does.Not.Contain("secret"));
        }

        [Test]
        public void BeginningWithTheRightPasswordGivesTheKeyOnceAndMakesAnUnconfirmedRow()
        {
            Answer begun = Call(m_alice, "begin");

            Assert.That((begun.Status, begun.Outcome), Is.EqualTo((200, "ok")));
            Assert.That(begun.Json.GetProperty("secret").GetString(), Has.Length.EqualTo(32).And.Matches("^[A-Z2-7]{32}$"));
            Assert.That(begun.Json.GetProperty("digits").GetInt32(), Is.EqualTo(6));
            Assert.That(begun.Json.GetProperty("period").GetInt32(), Is.EqualTo(30));
            Assert.That(m_store.Get(m_alice.Guid).Confirmed, Is.EqualTo(0));
            Assert.That(Call(m_alice, "status").Json.GetProperty("state").GetString(), Is.EqualTo("pending"), "the key is not in the status");
            Assert.That(Call(m_alice, "status").Body, Does.Not.Contain(begun.Json.GetProperty("secret").GetString()));
        }

        [Test]
        public void TheBeginAnswerIsPinnedByAGolden()
        {
            GoldenJson.Assert(Call(m_alice, "begin").Body, "account-service-account-two-factor-begin");
        }

        [Test]
        public void BeginningAgainReplacesThePendingKey()
        {
            string first = Call(m_alice, "begin").Json.GetProperty("secret").GetString();
            string second = Call(m_alice, "begin").Json.GetProperty("secret").GetString();

            Assert.That(second, Is.Not.EqualTo(first));
            Assert.That(m_store.Get(m_alice.Guid), Is.Not.Null);
        }

        [Test]
        public void BeginningWhileOnIsAlreadyOnAndShowsNoKey()
        {
            TurnOn(m_alice);

            Answer again = Call(m_alice, "begin");

            Assert.That(again.Outcome, Is.EqualTo("already_on"));
            Assert.That(again.Body, Does.Not.Contain("secret"));
        }

        [Test]
        public void ConfirmingWithAWrongCodeLeavesItOffAndShowsNoRecoveryCodes()
        {
            byte[] key = Begin(m_alice);
            string wrong = Totp.Code(key, Now) == "000000" ? "000001" : "000000";

            Answer answer = Call(m_alice, "confirm", new { code = wrong });

            Assert.That(answer.Outcome, Is.EqualTo("bad_code"));
            Assert.That(answer.Body, Does.Not.Contain("recovery_codes"));
            Assert.That(Call(m_alice, "status").Json.GetProperty("state").GetString(), Is.EqualTo("pending"));
        }

        [Test]
        public void ConfirmingWithACodeFromTheNewKeyTurnsItOnAndShowsTenRecoveryCodesOnce()
        {
            byte[] key = Begin(m_alice);

            Answer answer = Call(m_alice, "confirm", new { code = Totp.Code(key, Now) });

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "ok")));
            Assert.That(answer.Json.GetProperty("recovery_codes").GetArrayLength(), Is.EqualTo(10));
            Assert.That(Call(m_alice, "status").Json.GetProperty("state").GetString(), Is.EqualTo("on"));
            Assert.That(Call(m_alice, "status").Body, Does.Not.Contain("recovery_codes\""), "the codes are in no later answer");
        }

        [Test]
        public void TheConfirmAnswerIsPinnedByAGolden()
        {
            byte[] key = Begin(m_alice);

            GoldenJson.Assert(Call(m_alice, "confirm", new { code = Totp.Code(key, Now) }).Body, "account-service-account-two-factor-confirm");
        }

        [Test]
        public void ConfirmingNeedsNoPasswordButNeedsAKeyThatWasBegun()
        {
            Assert.That(Call(m_alice, "confirm", new { code = "123456" }, password: null).Outcome, Is.EqualTo("not_pending"));
            byte[] key = Begin(m_alice);
            m_rig.PasswordChecks.Clear();

            Call(m_alice, "confirm", new { code = Totp.Code(key, Now) }, password: null);

            Assert.That(m_rig.PasswordChecks, Is.Empty);
        }

        [Test]
        public void ConfirmingTakesACodeTypedWithASpace()
        {
            byte[] key = Begin(m_alice);
            string code = Totp.Code(key, Now);

            Assert.That(Call(m_alice, "confirm", new { code = code.Substring(0, 3) + " " + code.Substring(3) }).Outcome, Is.EqualTo("ok"));
        }

        // Confirming ends what the account was let in with (L2 of the C5 review)

        [Test]
        public void ConfirmingEndsEveryOtherBrowserSessionOfTheAccountAndItsAdminTokensButNotTheOneItWasDoneFrom()
        {
            string mine = m_rig.SessionOf(m_alice);
            string elsewhere = m_rig.SignIn(m_alice);
            string bobs = m_rig.SessionOf(m_bob);
            byte[] key = Begin(m_alice);
            Assert.That(m_rig.IsAlive(elsewhere), Is.True, "beginning ends nothing");
            Assert.That(m_tokens.Accounts, Is.Empty);

            Answer confirmed = Call(m_alice, "confirm", new { code = Totp.Code(key, Now - 30) });

            Assert.That(confirmed.Outcome, Is.EqualTo("ok"), confirmed.Body);
            Assert.That(m_rig.IsAlive(mine), Is.True, "the browser that turned it on stays signed in: it is showing the recovery codes");
            Assert.That(m_rig.IsAlive(elsewhere), Is.False, "whoever held a session of the account before is out");
            Assert.That(m_rig.IsAlive(bobs), Is.True, "another account is untouched");
            Assert.That(m_tokens.Accounts, Is.EqualTo(new[] { m_alice }), "the admin API tokens of the account are revoked");
        }

        [Test]
        public void AWrongCodeOrANotPendingConfirmEndsNothing()
        {
            string elsewhere = m_rig.SignIn(m_alice);
            byte[] key = Begin(m_alice);

            Assert.That(Call(m_alice, "confirm", new { code = "000000" }).Outcome, Is.EqualTo("bad_code"));
            Assert.That(Call(m_bob, "confirm", new { code = "000000" }).Outcome, Is.EqualTo("not_pending"));

            Assert.That(m_rig.IsAlive(elsewhere), Is.True);
            Assert.That(m_tokens.Accounts, Is.Empty);
        }

        [Test]
        public void TheSessionsEndEvenWhenTheStoreOfSessionsCannotBeReachedTheConfirmationStandsAndSaysSo()
        {
            AccountTwoFactorService failing = new AccountTwoFactorService(m_rig.Caller, m_twoFactor, (account, keep) => throw new InvalidOperationException("Server=cache;Password=hunter2"));
            byte[] key = Begin(m_alice);

            AccountServiceAnswer answer = failing.Handle(m_rig.Body(m_alice, "confirm", new { code = Totp.Code(key, Now - 30) }));

            Assert.That(Encoding.UTF8.GetString(answer.ToUtf8()), Does.Contain("recovery_codes").And.Not.Contain("hunter2"));
            Assert.That(m_twoFactor.IsOn(m_alice.Guid), Is.True, "a failure of the ending never undoes the turning on");
        }

        // Turning off, and new recovery codes

        [Test]
        public void TurningOffNeedsTheRightPasswordAndARightCode()
        {
            (byte[] key, _) = TurnOn(m_alice);
            m_rig.Time.Advance(TimeSpan.FromSeconds(30));
            SyncStore();

            Assert.That(Call(m_alice, "turn_off", new { code = Totp.Code(key, Now) }, password: "guess").Outcome, Is.EqualTo("bad_password"));
            Assert.That(Call(m_alice, "turn_off", new { code = "000000" }).Outcome, Is.EqualTo("bad_code"));
            Assert.That(Call(m_alice, "turn_off", password: null, more: new { code = Totp.Code(key, Now) }).Outcome, Is.EqualTo("bad_request"));
            Assert.That(Call(m_alice, "turn_off").Outcome, Is.EqualTo("bad_request"), "no code at all");
            Assert.That(Call(m_alice, "status").Json.GetProperty("state").GetString(), Is.EqualTo("on"), "none of those changed anything");

            Answer off = Call(m_alice, "turn_off", new { code = Totp.Code(key, Now) });

            Assert.That(off.Outcome, Is.EqualTo("ok"));
            Assert.That(Call(m_alice, "status").Json.GetProperty("state").GetString(), Is.EqualTo("off"));
            Assert.That(m_store.Get(m_alice.Guid), Is.Null);
        }

        [Test]
        public void ARecoveryCodeIsTakenInPlaceOfACodeToTurnOff()
        {
            (_, string[] codes) = TurnOn(m_alice);

            Assert.That(Call(m_alice, "turn_off", new { code = codes[0] }).Outcome, Is.EqualTo("ok"));
            Assert.That(m_store.Get(m_alice.Guid), Is.Null);
        }

        [Test]
        public void ThePasswordIsAskedBeforeTheCodeSoAWrongPasswordCountsNoCodeTry()
        {
            TurnOn(m_alice);

            for (int i = 0; i < 12; i++)
                Call(m_alice, "turn_off", new { code = "000000" }, password: "guess");

            Assert.That(m_store.Get(m_alice.Guid).LockLevel, Is.EqualTo(0));
        }

        [Test]
        public void TurningOffAnAccountThatIsNotOnIsNotOn()
        {
            Assert.That(Call(m_alice, "turn_off", new { code = "123456" }).Outcome, Is.EqualTo("not_on"));
        }

        [Test]
        public void NewRecoveryCodesNeedThePasswordAndACodeAndReplaceTheOldOnes()
        {
            (byte[] key, string[] old) = TurnOn(m_alice);
            m_rig.Time.Advance(TimeSpan.FromSeconds(30));
            SyncStore();

            Assert.That(Call(m_alice, "new_recovery_codes", new { code = Totp.Code(key, Now) }, password: "guess").Outcome, Is.EqualTo("bad_password"));
            Assert.That(Call(m_alice, "new_recovery_codes", new { code = "000000" }).Outcome, Is.EqualTo("bad_code"));
            Answer fresh = Call(m_alice, "new_recovery_codes", new { code = Totp.Code(key, Now) });

            Assert.That(fresh.Outcome, Is.EqualTo("ok"));
            string[] codes = fresh.Json.GetProperty("recovery_codes").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.That(codes, Has.Length.EqualTo(10));
            Assert.That(codes.Intersect(old), Is.Empty);
            Assert.That(m_twoFactor.Verify(m_alice.Guid, old[0], System.Net.IPAddress.Loopback).Outcome, Is.EqualTo(CodeOutcome.Wrong));
        }

        [Test]
        public void ARecoveryCodeIsTakenInPlaceOfACodeForNewRecoveryCodesToo()
        {
            (_, string[] codes) = TurnOn(m_alice);

            Assert.That(Call(m_alice, "new_recovery_codes", new { code = codes[3] }).Outcome, Is.EqualTo("ok"));
        }

        // The guess limits reach the page

        [Test]
        public void SixWrongCodesFromOneAddressAreLockedOutWithATimeToWait()
        {
            TurnOn(m_alice);
            m_rig.Time.Advance(TimeSpan.FromSeconds(30));
            SyncStore();

            for (int i = 0; i < 5; i++)
                Assert.That(Call(m_alice, "turn_off", new { code = "000000" }).Outcome, Is.EqualTo("bad_code"));
            Answer sixth = Call(m_alice, "turn_off", new { code = "000000" });

            Assert.That(sixth.Outcome, Is.EqualTo("locked"));
            Assert.That(sixth.Json.GetProperty("retry_after").GetInt32(), Is.GreaterThan(0));
        }

        [Test]
        public void AKeyThatCannotBeReadIsUnavailableNeverOffAndNothingIsChanged()
        {
            (byte[] key, _) = TurnOn(m_alice);
            m_rig.Time.Advance(TimeSpan.FromSeconds(30));
            SyncStore();
            AccountTwoFactorService other = new AccountTwoFactorService(m_rig.Caller, new AccountTwoFactor(m_store, new TwoFactorKeys(Enumerable.Range(101, 32).Select(i => (byte)i).ToArray()), new MemoryThrottleCounters(m_rig.Time), 30, m_rig.Time));

            AccountServiceAnswer answer = other.Handle(m_rig.Body(m_alice, "turn_off", new { code = Totp.Code(key, Now) }));

            Assert.That(answer.Outcome, Is.EqualTo("unavailable"));
            Assert.That(m_store.Get(m_alice.Guid), Is.Not.Null, "an unreadable second factor is not turned off by the page either");
        }

        // The computers

        [Test]
        public void TheComputersListShowsTheViewerNameAndWhenNeverAHash()
        {
            TurnOn(m_alice);
            m_twoFactor.RememberComputer(m_alice.Guid, "aabbccddeeff00112233445566778899", "Firestorm 7.2.5");

            Answer list = Call(m_alice, "computers");

            JsonElement computer = list.Json.GetProperty("computers")[0];
            Assert.That(computer.GetProperty("viewer").GetString(), Is.EqualTo("Firestorm 7.2.5"));
            Assert.That(computer.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "id", "viewer", "created", "expires", "last_used" }));
            Assert.That(list.Body, Does.Not.Contain("hash").And.Not.Contain("aabbccddeeff"));
            GoldenJson.Assert(list.Body, "account-service-account-two-factor-computers");
        }

        [Test]
        public void ForgettingOneComputerNeedsThePasswordAndItsIdAndOnlyForTheSessionsAccount()
        {
            TurnOn(m_alice);
            TurnOn(m_bob);
            m_twoFactor.RememberComputer(m_alice.Guid, "aa", "one");
            m_twoFactor.RememberComputer(m_alice.Guid, "bb", "two");
            m_twoFactor.RememberComputer(m_bob.Guid, "cc", "bobs");
            string aliceOne = m_twoFactor.Computers(m_alice.Guid).First().Id.ToString();
            string bobs = m_twoFactor.Computers(m_bob.Guid).Single().Id.ToString();

            Assert.That(Call(m_alice, "forget", new { id = aliceOne }, password: "guess").Outcome, Is.EqualTo("bad_password"));
            Assert.That(Call(m_alice, "forget", new { id = bobs }).Outcome, Is.EqualTo("not_found"), "another account's computer");
            Assert.That(Call(m_alice, "forget", new { id = "not-a-guid" }).Outcome, Is.EqualTo("bad_request"));
            Assert.That(Call(m_alice, "forget", new { id = aliceOne }).Outcome, Is.EqualTo("ok"));

            Assert.That(m_twoFactor.Computers(m_alice.Guid), Has.Count.EqualTo(1));
            Assert.That(m_twoFactor.Computers(m_bob.Guid), Has.Count.EqualTo(1));
        }

        [Test]
        public void ForgettingAllNeedsThePasswordAndSaysHowManyWentAndLeavesOthers()
        {
            TurnOn(m_alice);
            TurnOn(m_bob);
            m_twoFactor.RememberComputer(m_alice.Guid, "aa", "one");
            m_twoFactor.RememberComputer(m_alice.Guid, "bb", "two");
            m_twoFactor.RememberComputer(m_bob.Guid, "cc", "bobs");

            Assert.That(Call(m_alice, "forget_all", password: "guess").Outcome, Is.EqualTo("bad_password"));
            Answer all = Call(m_alice, "forget_all");

            Assert.That((all.Outcome, all.Json.GetProperty("forgotten").GetInt32()), Is.EqualTo(("ok", 2)));
            Assert.That(m_twoFactor.Computers(m_bob.Guid), Has.Count.EqualTo(1));
        }

        // Who a call is for

        [Test]
        public void ACallThatNamesAnotherAccountActsOnTheSessionsOwnAccount()
        {
            Answer answer = Call(m_alice, "begin", new { user_id = m_bob.ToString(), account = m_bob.ToString() });

            Assert.That(answer.Outcome, Is.EqualTo("ok"));
            Assert.That(m_store.Get(m_alice.Guid), Is.Not.Null);
            Assert.That(m_store.Get(m_bob.Guid), Is.Null, "never Bob");
        }

        [Test]
        public void ASessionThatIsNotThereIsNoSessionAndChangesNothing()
        {
            JsonElement body = JsonDocument.Parse(JsonSerializer.Serialize(new { action = "begin", session = WebSessionRules.NewValue(), password = ResidentRig.RightPassword, address = "203.0.113.9", user_id = m_alice.ToString() })).RootElement.Clone();

            AccountServiceAnswer answer = m_service.Handle(body);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "no_session")));
            Assert.That(m_store.Get(m_alice.Guid), Is.Null);
            Assert.That(m_rig.PasswordChecks, Is.Empty, "no try is spent");
        }

        [TestCase("{}")]
        [TestCase("{\"action\":\"begin\"}")]
        [TestCase("{\"action\":\"dance\",\"session\":\"x\"}")]
        [TestCase("{\"action\":7,\"session\":\"x\"}")]
        [TestCase("{\"action\":\"begin\",\"session\":7}")]
        public void ABodyThatIsNotACallOfThisRouteIsABadRequest(string json)
        {
            AccountServiceAnswer answer = m_service.Handle(JsonDocument.Parse(json).RootElement.Clone());

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
        }

        [Test]
        public void ACodeOfTheWrongTypeIsABadRequestAndTheStateIsUnchanged()
        {
            TurnOn(m_alice);

            AccountServiceAnswer answer = m_service.Handle(m_rig.Body(m_alice, "turn_off", new { code = 123456 }));

            Assert.That(answer.Outcome, Is.EqualTo("bad_request"));
            Assert.That(m_store.Get(m_alice.Guid), Is.Not.Null);
        }

        // What is never in a log

        [Test]
        public void NoCallLogsAKeyACodeARecoveryCodeOrAPassword()
        {
            using LogCapture log = new LogCapture();
            byte[] key = Begin(m_alice);
            string secret = Totp.Base32(key);
            string code = Totp.Code(key, Now);
            Answer confirmed = Call(m_alice, "confirm", new { code });
            string[] recovery = confirmed.Json.GetProperty("recovery_codes").EnumerateArray().Select(e => e.GetString()).ToArray();
            Call(m_alice, "turn_off", new { code = "000000" });
            Call(m_alice, "turn_off", new { code = recovery[0] }, password: "wrong password text");
            Call(m_alice, "new_recovery_codes", new { code = recovery[1] });

            string all = log.All;

            Assert.That(all, Does.Not.Contain(secret).And.Not.Contain(Convert.ToHexString(key)).And.Not.Contain(code));
            Assert.That(all, Does.Not.Contain("wrong password text").And.Not.Contain(ResidentRig.RightPassword));
            foreach (string recoveryCode in recovery)
                Assert.That(all, Does.Not.Contain(recoveryCode).And.Not.Contain(recoveryCode.Replace("-", "")));
        }
    }
}

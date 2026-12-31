using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>password-reset/redeem</c> of the account service (ADR 0051 decisions 7, 9 and 18): a resident who was given a one-time code by an operator sets a new password with it. The call is
    /// <c>{"first", "last", "code", "new_password", "address"}</c> and the answer is a class from a fixed list:
    /// <list type="bullet">
    /// <item><c>ok</c>: the password is set through the one password path (<see cref="UserProfileManager.ResetUserPassword(UUID, string)"/>), the code is used up (it was claimed by one conditional delete, so two at once have one winner), and what
    /// the old password could open ends: the admin API tokens, the browser sessions, the web login key and the remembered computers; two-factor login stays on.</item>
    /// <item><c>refused</c>: every other reason there is, in one class, after the same work: an unknown name, a wrong, malformed, expired or missing code, a blocked account, an account with a god level, a try over a limit, a code
    /// someone else used a moment before. Each pays <b>one hash's time</b> (the dummy verification the login uses for an unknown name).</item>
    /// <item><c>bad_new_password</c>: the only refusal told apart. It is decided first, from the new password alone, so it says nothing about the name or the code, uses up nothing and counts no try.</item>
    /// <item><c>busy</c> (the hash gate is full, or the counters cannot answer: nothing was looked at), <c>unavailable</c> (an account lookup or the store of codes could not answer: never "no such account"), <c>400 bad_request</c>
    /// and <c>500 error</c> (the password could not be stored: the code is given back).</item>
    /// </list>
    /// The limits are per address and per account, 10 wrong tries an hour each, read <b>before the code is looked at</b>.
    /// </summary>
    [TestFixture]
    public sealed class PasswordResetRedeemTests
    {
        private const string OldPassword = "the old password";
        private const string NewPassword = "a brand new password";
        private static readonly Guid Operator = Guid.Parse("0a1b2c3d-4e5f-4a6b-8c7d-8e9f0a1b2c3d");

        private sealed class EndedSessions : IWebSessionEnder
        {
            public readonly List<UUID> Accounts = new List<UUID>();

            public void EndLoginSession(UUID account, UUID loginSession) { }

            public int EndAccount(UUID account)
            {
                lock (Accounts)
                    Accounts.Add(account);
                return 1;
            }
        }

        private sealed class Revoked : IPrincipalInvalidator
        {
            public readonly List<UUID> Accounts = new List<UUID>();

            public RevocationOutcome InvalidateUser(UUID userId, string reason)
            {
                lock (Accounts)
                    Accounts.Add(userId);
                return RevocationOutcome.Applied;
            }
        }

        /// <summary>Counters that cannot answer.</summary>
        private sealed class BrokenCounters : IThrottleCounters
        {
            public Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { throw new InvalidOperationException("the store is away"); }

            public Task<long> GetAsync(string key) { throw new InvalidOperationException("the store is away"); }

            public Task ResetAsync(string key) { throw new InvalidOperationException("the store is away"); }
        }

        private Argon2idHasher m_hasher;
        private FailableUserStore m_store;
        private IUserDataPlugin m_plugin;
        private readonly List<Guid> m_loggedOff = new List<Guid>();
        private UserDataBaseService m_users;
        private MemoryPasswordResetStore m_resets;
        private PasswordResetCodes m_codes;
        private MemoryThrottleCounters m_counters;
        private ManualTimeProvider m_time;
        private PasswordResetService m_service;
        private MemoryTwoFactorStore m_twoFactorStore;
        private AccountTwoFactor m_twoFactor;
        private EndedSessions m_sessions;
        private Revoked m_tokens;
        private IWebSessionEnder m_sessionsBefore;
        private IPrincipalInvalidator m_tokensBefore;
        private UserProfileData m_alice;
        private string m_code;

        [SetUp]
        public void SetUp()
        {
            m_hasher = new Argon2idHasher();
            (IUserDataPlugin plugin, FailableUserStore store) = FailableUserStore.Make();
            m_store = store;
            m_plugin = plugin;
            m_loggedOff.Clear();
            m_users = new UserDataBaseService(null, UserDataCaching.UserServer(0)) { Passwords = new PasswordVerifier(m_hasher) };
            m_users.AddPlugin(plugin);
            m_alice = Account("Alice", "Jones");

            m_time = new ManualTimeProvider();
            m_resets = new MemoryPasswordResetStore { Now = m_time.GetUtcNow().ToUnixTimeSeconds() };
            m_resets.Holds[m_alice.ID.Guid] = Array.Empty<string>();
            // The operator who makes the codes: an account that can log in and holds users:write, as the admin API's token of a login would carry.
            m_resets.Holds[Operator] = new[] { AdminScopes.AuthLogin, AdminScopes.UsersWrite };
            // The transaction of the redeem reads the account's block under lock, writes the password and forgets the computers; the memory store calls these in its place.
            m_resets.IsBlocked = id => m_store.Accounts.TryGetValue(new UUID(id), out UserProfileData account) && PasswordVerifier.IsBlocked(account);
            m_resets.WritesPassword = (id, hash2, placeholder) => m_plugin.SetUserPassword(new UUID(id), placeholder, String.Empty, hash2, 1, placeholder);
            m_resets.ForgetsComputers = id => m_twoFactorStore.ForgetComputers(id);
            m_codes = new PasswordResetCodes(m_resets, 24);
            m_code = Issue(m_alice);
            m_users.AuthenticateUnknownAccount();   // the dummy verification makes its own hash on first use: after this, one call is one computation

            m_counters = new MemoryThrottleCounters(m_time);
            m_twoFactorStore = new MemoryTwoFactorStore { Now = m_resets.Now };
            m_twoFactor = new AccountTwoFactor(m_twoFactorStore, new TwoFactorKeys(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()), m_counters, 30, m_time);
            m_service = Make(m_counters);

            m_sessions = new EndedSessions();
            m_tokens = new Revoked();
            m_sessionsBefore = WebSessionEnding.Current;
            m_tokensBefore = PrincipalInvalidation.Current;
            WebSessionEnding.Current = m_sessions;
            PrincipalInvalidation.Current = m_tokens;
        }

        [TearDown]
        public void TearDown()
        {
            WebSessionEnding.Current = m_sessionsBefore;
            PrincipalInvalidation.Current = m_tokensBefore;
        }

        private PasswordResetService Make(IThrottleCounters counters, PasswordResetSettings settings = null)
        {
            return new PasswordResetService(m_users, m_resets, settings ?? new PasswordResetSettings(), counters, new LoginGate(32), logOff: LogOff);
        }

        private bool LogOff(Guid account)
        {
            lock (m_loggedOff)
                m_loggedOff.Add(account);
            return true;
        }

        private UserProfileData Account(string first, string last)
        {
            UserProfileData account = new UserProfileData { ID = UUID.Random(), FirstName = first, SurName = last, WebLoginKey = UUID.Random() };
            m_users.Passwords.HashNewPassword(OldPassword, out string phc, out string placeholder);
            account.PasswordHash = placeholder;
            account.PasswordSalt = String.Empty;
            account.PasswordHash2 = phc;
            account.PasswordScheme = 1;
            account.PasswordMarker = placeholder;
            m_store.Accounts[account.ID] = account;
            return account;
        }

        private string Issue(UserProfileData account)
        {
            IssuedResetCode issued = m_codes.Issue(account.ID.Guid, Array.Empty<string>(), Operator);
            Assert.That(issued.Outcome, Is.EqualTo(AccountOutcome.Done));
            return issued.Code;
        }

        private AccountServiceAnswer Redeem(string first, string last, string code, string newPassword = NewPassword, string address = "203.0.113.9", PasswordResetService service = null)
        {
            Dictionary<string, object> fields = new Dictionary<string, object> { ["first"] = first, ["last"] = last, ["code"] = code, ["new_password"] = newPassword };
            if (address != null)
                fields["address"] = address;
            return (service ?? m_service).Redeem(JsonDocument.Parse(JsonSerializer.Serialize(fields)).RootElement.Clone());
        }

        private AccountServiceAnswer RedeemAlice(string code = null, string newPassword = NewPassword, string address = "203.0.113.9")
        {
            return Redeem("Alice", "Jones", code ?? m_code, newPassword, address);
        }

        private bool LogsInWith(string password)
        {
            return m_users.AuthenticatePassword(m_alice, password, out _);
        }

        // ---- the reset ----

        [Test]
        public void ARightNameAndCodeSetThePasswordAndTheAccountLogsInWithItThroughAuthenticatePassword()
        {
            Assert.That(LogsInWith(OldPassword), Is.True);

            AccountServiceAnswer answer = RedeemAlice();

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "ok")));
            Assert.That(LogsInWith(NewPassword), Is.True);
            Assert.That(LogsInWith(OldPassword), Is.False);
            Assert.That(m_store.PasswordWrites.Select(w => w.Account), Is.EqualTo(new[] { m_alice.ID }));
        }

        [Test]
        public void TheCodeIsUsedUpAndASecondUseOfItIsRefused()
        {
            Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"));

            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Null, "the row is gone");
            Assert.That(RedeemAlice(newPassword: "another new password").Outcome, Is.EqualTo("refused"));
            Assert.That(LogsInWith(NewPassword), Is.True, "the second try changed nothing");
        }

        [Test]
        public void TheCodeIsTakenInAnyLetterCaseWithSpacesAndDashesAnywhere()
        {
            string loose = " " + m_code.ToLowerInvariant().Replace("-", " - ") + " ";

            Assert.That(RedeemAlice(loose).Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public void ANameIsTakenComposedAndASingleNameAccountWithItsLastNameLeftOut()
        {
            UserProfileData single = Account("Ada", "Resident");
            m_resets.Holds[single.ID.Guid] = Array.Empty<string>();
            string code = Issue(single);

            Assert.That(Redeem("Ada", "", code).Outcome, Is.EqualTo("ok"));
            Assert.That(m_store.PasswordWrites.Select(w => w.Account), Is.EqualTo(new[] { single.ID }));
        }

        [Test]
        public void TheCodeIsStoredOnlyAsItsHash()
        {
            ResetCodeRow row = m_resets.Row(m_alice.ID.Guid);

            Assert.That(row.CodeHash, Has.Length.EqualTo(64));
            Assert.That(row.CodeHash, Does.Match("^[0-9a-f]+$"));
            Assert.That(row.CodeHash, Is.Not.EqualTo(m_code).And.Not.Contain(m_code.Replace("-", "")));
            Assert.That(row.CodeHash, Is.EqualTo(InviteCodes.Hash(InviteCodes.TryNormalise(m_code, out string normalised) ? normalised : null)));
            Assert.That(row.CreatedBy, Is.EqualTo(Operator));
        }

        [Test]
        public void AResetEndsWhatTheOldPasswordCouldOpenAndLeavesTwoFactorLoginOn()
        {
            m_twoFactor.Begin(m_alice.ID.Guid, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            Assert.That(m_twoFactor.Confirm(m_alice.ID.Guid, Totp.Code(key, m_resets.Now - 30), IPAddress.Loopback, out _), Is.EqualTo(ConfirmOutcome.Confirmed));
            m_twoFactor.RememberComputer(m_alice.ID.Guid, "aabbccddeeff00112233445566778899", "Firestorm 7.2.5");
            m_twoFactor.RememberComputer(m_alice.ID.Guid, "00112233445566778899aabbccddeeff", "Firestorm 7.3.0");
            Assert.That(m_alice.WebLoginKey, Is.Not.EqualTo(UUID.Zero));

            Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"));

            Assert.That(m_tokens.Accounts, Does.Contain(m_alice.ID), "the account's admin API tokens end");
            Assert.That(m_sessions.Accounts, Does.Contain(m_alice.ID), "its browser sessions end");
            Assert.That(m_alice.WebLoginKey, Is.EqualTo(UUID.Zero), "its web login key is the nil id");
            Assert.That(m_twoFactor.Computers(m_alice.ID.Guid), Is.Empty, "its remembered computers are forgotten");
            Assert.That(m_twoFactor.IsOn(m_alice.ID.Guid), Is.True, "two-factor login stays on: a lost authenticator is the operator's other reset");
        }

        // ---- every refusal is one class after the same work ----

        public static IEnumerable<string> Refusals()
        {
            return new[] { "unknown name", "wrong code", "expired code", "blocked account", "god account", "no code issued", "malformed code", "empty code", "another accounts code",
                "account gained a scope", "issuer lost users:write", "issuer gone", "issuer can no longer log in" };
        }

        private string m_bobsCode;

        /// <summary>What a refusal needs made before its cost is measured: another account, with a code of its own.</summary>
        private void Prepare(string kind)
        {
            if (kind != "another accounts code")
                return;

            UserProfileData bob = Account("Bob", "Smith");
            m_resets.Holds[bob.ID.Guid] = Array.Empty<string>();
            m_bobsCode = Issue(bob);
        }

        private AccountServiceAnswer Refuse(string kind)
        {
            switch (kind)
            {
                case "unknown name":
                    return Redeem("Nobody", "Home", m_code);
                case "wrong code":
                    return RedeemAlice(InviteCodes.Generate());
                case "expired code":
                    m_resets.Now += 25 * 3600;
                    return RedeemAlice();
                case "blocked account":
                    m_alice.PasswordHash = PasswordVerifier.NoPassMarker;
                    return RedeemAlice();
                case "god account":
                    m_alice.GodLevel = 250;
                    return RedeemAlice();
                case "no code issued":
                    m_resets.Cancel(m_alice.ID.Guid, Array.Empty<string>());
                    return RedeemAlice();
                case "malformed code":
                    return RedeemAlice("not a code at all");
                case "empty code":
                    return RedeemAlice("");
                case "account gained a scope":
                    m_resets.Holds[m_alice.ID.Guid] = new[] { AdminScopes.GridWrite };
                    return RedeemAlice();
                case "issuer lost users:write":
                    m_resets.Holds[Operator] = new[] { AdminScopes.AuthLogin };
                    return RedeemAlice();
                case "issuer gone":
                    m_resets.Holds.Remove(Operator);
                    return RedeemAlice();
                case "issuer can no longer log in":
                    m_resets.Holds[Operator] = new[] { AdminScopes.UsersWrite };
                    return RedeemAlice();
                default:
                    return Redeem("Alice", "Jones", m_bobsCode);
            }
        }

        [TestCaseSource(nameof(Refusals))]
        public void EveryRefusalIsTheOneClassAndTheOneAnswerAndPaysOneHash(string kind)
        {
            Prepare(kind);
            long before = m_hasher.Computations;

            AccountServiceAnswer answer = Refuse(kind);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "refused")), kind);
            Assert.That(answer.Fields, Is.Null.Or.Empty, "no cause, no field");
            Assert.That(m_hasher.Computations - before, Is.EqualTo(1), kind + " pays the dummy verification's one hash, as an unknown name does");
            Assert.That(m_store.PasswordWrites, Is.Empty, "nothing changed");
            Assert.That(LogsInWith(OldPassword) || kind == "blocked account", Is.True);
        }

        [Test]
        public void AllTheRefusalsAreByteForByteTheSameAnswer()
        {
            string expected = Encoding(new AccountServiceAnswer(200, "refused", null));

            foreach (string kind in Refusals())
            {
                TearDown();
                SetUp();
                Prepare(kind);
                Assert.That(Encoding(Refuse(kind)), Is.EqualTo(expected), kind);
            }
        }

        private static string Encoding(AccountServiceAnswer answer)
        {
            return answer.Status + " " + System.Text.Encoding.UTF8.GetString(answer.ToUtf8());
        }

        [Test]
        public void ABlockedAccountsCodeIsNotUsedUpByARefusal()
        {
            m_alice.PasswordHash = PasswordVerifier.NoPassMarker;

            Assert.That(RedeemAlice().Outcome, Is.EqualTo("refused"));
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Not.Null);
            Assert.That(m_resets.Redeems, Is.EqualTo(0), "a blocked account's code is never even asked of the transaction");
        }

        // ---- the issuer's take-over check is run again when the code is used (M2) ----

        [Test]
        public void AScopeGrantedToTheAccountAfterTheCodeWasMadeRefusesTheRedeemAndEndsTheCode()
        {
            m_resets.Holds[m_alice.ID.Guid] = new[] { AdminScopes.GridWrite };

            AccountServiceAnswer answer = RedeemAlice();

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "refused")));
            Assert.That(LogsInWith(OldPassword), Is.True, "the password is unchanged");
            Assert.That(m_store.PasswordWrites, Is.Empty);
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Null, "the code is deleted: the operator makes a new one, which runs the check again");
            Assert.That(m_tokens.Accounts, Is.Empty, "and nothing of the account's sessions was touched");
        }

        [Test]
        public void AnIssuerWhoLostUsersWriteAfterTheCodeWasMadeRefusesTheRedeemAndEndsTheCode()
        {
            m_resets.Holds[Operator] = new[] { AdminScopes.AuthLogin };

            Assert.That(RedeemAlice().Outcome, Is.EqualTo("refused"));
            Assert.That(LogsInWith(OldPassword), Is.True);
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Null);
        }

        [Test]
        public void AnIssuerWhoIsGoneRefusesTheRedeemAndEndsTheCode()
        {
            m_resets.Holds.Remove(Operator);

            Assert.That(RedeemAlice().Outcome, Is.EqualTo("refused"));
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Null);
        }

        [Test]
        public void AnIssuerWhoStillHoldsEveryScopeTheAccountHoldsRedeemsEvenIfTheAccountGainedOneTheIssuerHas()
        {
            m_resets.Holds[Operator] = new[] { AdminScopes.AuthLogin, AdminScopes.UsersWrite, AdminScopes.GridWrite };
            m_resets.Holds[m_alice.ID.Guid] = new[] { AdminScopes.GridWrite };

            Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"), "the check is the take-over rule, not 'nothing changed'");
        }

        [Test]
        public void ACodeMadeByAServiceTokenIsCheckedAgainstTheScopesTheTokenHeldWhenItMadeIt()
        {
            string code = m_codes.Issue(m_alice.ID.Guid, new[] { AdminScopes.UsersWrite }, Guid.Empty).Code;
            m_resets.Holds[m_alice.ID.Guid] = new[] { AdminScopes.GridWrite };

            Assert.That(RedeemAlice(code).Outcome, Is.EqualTo("refused"), "an account that gained a scope the token lacks");
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Null);

            m_resets.Holds[m_alice.ID.Guid] = new[] { AdminScopes.UsersWrite };
            code = m_codes.Issue(m_alice.ID.Guid, new[] { AdminScopes.UsersWrite }, Guid.Empty).Code;
            Assert.That(RedeemAlice(code).Outcome, Is.EqualTo("ok"), "a scope the token holds is no obstacle");
        }

        [Test]
        public void AServiceTokenWithoutUsersWriteMadeNoUsableCode()
        {
            string code = m_codes.Issue(m_alice.ID.Guid, new[] { AdminScopes.UsersRead }, Guid.Empty).Code;

            Assert.That(RedeemAlice(code).Outcome, Is.EqualTo("refused"));
        }

        // ---- one transaction: a block or a delete that lands first wins, and a failure leaves everything as it was (L1, L6) ----

        [Test]
        public void ABlockThatLandsAfterTheAccountWasReadAndBeforeTheWriteWinsAndTheAccountStaysBlocked()
        {
            m_resets.BeforeRedeemReads = id => m_alice.PasswordHash = PasswordVerifier.NoPassMarker;

            AccountServiceAnswer answer = RedeemAlice();

            Assert.That(answer.Outcome, Is.EqualTo("refused"));
            Assert.That(PasswordVerifier.IsBlocked(m_alice), Is.True, "the redeem did not undo the block");
            Assert.That(m_store.PasswordWrites, Is.Empty);
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Not.Null, "and the code was not used up by a refusal");
        }

        [Test]
        public void AFailureToForgetTheRememberedComputersFailsTheResetAndChangesNothing()
        {
            m_resets.ForgetsComputers = id => throw new InvalidOperationException("the table is away");

            AccountServiceAnswer answer = RedeemAlice();

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((500, "error")));
            Assert.That(LogsInWith(OldPassword), Is.True);
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Not.Null);
            Assert.That(m_tokens.Accounts, Is.Empty);
        }

        // ---- after the write (L4) ----

        [Test]
        public void AResetLogsTheAccountsViewerSessionOffAndARefusalDoesNot()
        {
            RedeemAlice(InviteCodes.Generate());
            Assert.That(m_loggedOff, Is.Empty);

            Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"));

            Assert.That(m_loggedOff, Is.EqualTo(new[] { m_alice.ID.Guid }));
        }

        [Test]
        public void ALogOffThatFailsDoesNotUndoTheReset()
        {
            PasswordResetService service = new PasswordResetService(m_users, m_resets, new PasswordResetSettings(), m_counters, new LoginGate(32), logOff: id => throw new InvalidOperationException("no region"));

            Assert.That(Redeem("Alice", "Jones", m_code, service: service).Outcome, Is.EqualTo("ok"));
            Assert.That(LogsInWith(NewPassword), Is.True);
        }

        // ---- the one refusal that is told apart ----

        [Test]
        public void ABadNewPasswordIsTheOnlyRefusalToldApartItNamesNoReasonAndUsesUpNothing()
        {
            long before = m_hasher.Computations;

            AccountServiceAnswer answer = RedeemAlice(newPassword: "short");

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "bad_new_password")));
            Assert.That(m_hasher.Computations, Is.EqualTo(before), "no hash is paid for it");
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Not.Null, "the code is not used up");
            Assert.That(m_resets.Reads, Is.EqualTo(0), "nor looked at");
            Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"), "the same code then works with a good password");
        }

        [Test]
        public void ABadNewPasswordIsDecidedFromThePasswordAloneSoItTellsAStrangerNothingAboutTheNameOrTheCode()
        {
            Assert.That(Redeem("Nobody", "Home", "xxxxx", "short").Outcome, Is.EqualTo("bad_new_password"));
            Assert.That(RedeemAlice(InviteCodes.Generate(), "short").Outcome, Is.EqualTo("bad_new_password"));
            Assert.That(RedeemAlice(newPassword: "short").Outcome, Is.EqualTo("bad_new_password"));
        }

        [Test]
        public void ABadNewPasswordCountsNoTry()
        {
            for (int i = 0; i < 40; i++)
                Assert.That(RedeemAlice(newPassword: "short").Outcome, Is.EqualTo("bad_new_password"));

            Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"), "forty mistakes with the password rule spent none of the ten tries");
        }

        [TestCase("a password with a \u0007 bell")]
        [TestCase("1234567")]
        public void ThePasswordRuleIsThatOfAnAccount(string password)
        {
            Assert.That(RedeemAlice(newPassword: password).Outcome, Is.EqualTo("bad_new_password"));
        }

        // ---- the limits ----

        [Test]
        public void TheAddressLimitRefusesBeforeTheCodeIsComparedAndEvenARightCodeIsRefused()
        {
            for (int i = 0; i < 10; i++)
                Assert.That(RedeemAlice(InviteCodes.Generate()).Outcome, Is.EqualTo("refused"));
            int reads = m_resets.Reads;
            long hashes = m_hasher.Computations;

            AccountServiceAnswer answer = RedeemAlice();

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "refused")), "over the limit the right code is refused too");
            Assert.That(m_resets.Reads, Is.EqualTo(reads), "the code was not looked at");
            Assert.That(m_hasher.Computations - hashes, Is.EqualTo(1), "and the refusal still paid one hash");
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Not.Null, "the code was not used up");

            UserProfileData bob = Account("Bob", "Smith");
            m_resets.Holds[bob.ID.Guid] = Array.Empty<string>();
            Assert.That(Redeem("Bob", "Smith", Issue(bob), address: "198.51.100.7").Outcome, Is.EqualTo("ok"), "another address, and another account, are untouched");
        }

        // ---- the account's limit refuses a wrong code only ----

        [Test]
        public void TenWrongTriesAtAnAccountFromTenAddressesDoNotKeepTheRightCodeFromSettingThePassword()
        {
            for (int i = 0; i < 10; i++)
                Assert.That(RedeemAlice(InviteCodes.Generate(), address: "198.51.100." + (i + 1)).Outcome, Is.EqualTo("refused"));

            AccountServiceAnswer answer = RedeemAlice(address: "203.0.113.200");

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "ok")), "a stranger's ten wrong tries at her name must not lock the resident out");
            Assert.That(LogsInWith(NewPassword), Is.True);
        }

        [Test]
        public void AWrongCodeOverTheAccountLimitIsStillRefusedAndCountedFromAnyAddress()
        {
            for (int i = 0; i < 12; i++)
                Assert.That(RedeemAlice(InviteCodes.Generate(), address: "198.51.100." + (i + 1)).Outcome, Is.EqualTo("refused"));

            Assert.That(m_counters.GetAsync(PasswordResetService.AccountKeyOf(m_alice.ID.Guid)).Result, Is.EqualTo(12), "every wrong try is counted, over the limit too");
        }

        [Test]
        public void IssuingACodeClearsTheAccountsCounterAndSoDoesCancellingOne()
        {
            PasswordResetIssuer issuer = new PasswordResetIssuer(m_codes, m_counters);
            for (int i = 0; i < 12; i++)
                RedeemAlice(InviteCodes.Generate(), address: "198.51.100." + (i + 1));
            Assert.That(m_counters.GetAsync(PasswordResetService.AccountKeyOf(m_alice.ID.Guid)).Result, Is.EqualTo(12));

            IssuedResetCode made = issuer.Issue(m_alice.ID.Guid, Array.Empty<string>(), Operator);

            Assert.That(made.Outcome, Is.EqualTo(AccountOutcome.Done));
            Assert.That(m_counters.GetAsync(PasswordResetService.AccountKeyOf(m_alice.ID.Guid)).Result, Is.EqualTo(0), "the new code starts from a clean count");
            Assert.That(RedeemAlice(made.Code, address: "203.0.113.77").Outcome, Is.EqualTo("ok"));

            for (int i = 0; i < 3; i++)
                RedeemAlice(InviteCodes.Generate(), address: "198.51.100." + (i + 20));
            Assert.That(issuer.Cancel(m_alice.ID.Guid, Array.Empty<string>()).Outcome, Is.EqualTo(AccountOutcome.Done));
            Assert.That(m_counters.GetAsync(PasswordResetService.AccountKeyOf(m_alice.ID.Guid)).Result, Is.EqualTo(0), "cancelling clears it too");
        }

        [Test]
        public void ARefusedIssueClearsNothing()
        {
            PasswordResetIssuer issuer = new PasswordResetIssuer(m_codes, m_counters);
            RedeemAlice(InviteCodes.Generate());
            m_resets.Holds[m_alice.ID.Guid] = new[] { AdminScopes.GridWrite };

            IssuedResetCode made = issuer.Issue(m_alice.ID.Guid, new[] { AdminScopes.UsersWrite }, Operator);

            Assert.That(made.Outcome, Is.EqualTo(AccountOutcome.Escalation));
            Assert.That(m_counters.GetAsync(PasswordResetService.AccountKeyOf(m_alice.ID.Guid)).Result, Is.EqualTo(1), "an issue that stored nothing is no reason to forget the tries");
        }

        [Test]
        public void TheTryThatReachesTheAccountLimitIsLoggedOnceWithTheAccountsIdAndNothingTyped()
        {
            using LogCapture log = new LogCapture();

            for (int i = 0; i < 12; i++)
                RedeemAlice(InviteCodes.Generate(), address: "198.51.100." + (i + 1));

            string[] lines = log.Lines.Where(l => l.Contains(m_alice.ID.ToString())).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1), "one line when the limit is reached, not one for every try after it");
            Assert.That(lines[0], Does.Not.Contain("198.51.100").And.Not.Contain("Alice").And.Not.Contain("Jones"));
        }

        [Test]
        public void ANameOverTheAccountLimitDoesTheSameWorkAsOneBelowIt()
        {
            foreach (string[] name in new[] { new[] { "Alice", "Jones" }, new[] { "Nobody", "Home" } })
            {
                for (int i = 0; i < 10; i++)
                    Redeem(name[0], name[1], InviteCodes.Generate(), address: "198.51.100." + (i + 1));

                int reads = m_resets.Reads;
                long hashes = m_hasher.Computations;
                Redeem(name[0], name[1], InviteCodes.Generate(), address: "192.0.2.77");

                Assert.That(m_resets.Reads - reads, Is.EqualTo(1), name[0] + ": a name at its limit asks the store once, as one below it does");
                Assert.That(m_hasher.Computations - hashes, Is.EqualTo(1), name[0] + ": and pays one hash");
            }
        }

        [Test]
        public void AnUnknownNamesSpellingsShareOneCounterAsTheSpellingsOfAKnownNameDo()
        {
            string plain = PasswordResetService.AccountKeyOfName("Jose", "Garcia");

            Assert.That(PasswordResetService.AccountKeyOfName("JOSE", "garcia"), Is.EqualTo(plain));
            Assert.That(PasswordResetService.AccountKeyOfName("Jos\u00e9", "Garc\u00eda"), Is.EqualTo(plain), "the database folds accents: so does the key of a name nobody has");
            Assert.That(PasswordResetService.AccountKeyOfName("Josef", "Garcia"), Is.Not.EqualTo(plain));
        }

        [Test]
        public void TheLimitsAreAnHourAndThenTheyEnd()
        {
            for (int i = 0; i < 10; i++)
                RedeemAlice(InviteCodes.Generate());
            Assert.That(RedeemAlice().Outcome, Is.EqualTo("refused"));

            m_time.Advance(TimeSpan.FromMinutes(61));
            m_resets.Now += 61 * 60;

            Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public void TheLimitsAreTheSettings()
        {
            PasswordResetService strict = Make(m_counters, settings: new PasswordResetSettings { AttemptsPerAddressPerHour = 2, AttemptsPerAccountPerHour = 100 });

            Redeem("Alice", "Jones", InviteCodes.Generate(), service: strict);
            Redeem("Alice", "Jones", InviteCodes.Generate(), service: strict);

            Assert.That(Redeem("Alice", "Jones", m_code, service: strict).Outcome, Is.EqualTo("refused"));
        }

        [Test]
        public void ARightCodeCountsNothingAgainstTheLimits()
        {
            for (int i = 0; i < 12; i++)
            {
                m_code = Issue(m_alice);
                Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"), "reset " + i);
            }
        }

        [Test]
        public void CountersThatCannotAnswerAreBusyAndNothingIsLookedAt()
        {
            PasswordResetService broken = Make(new BrokenCounters());

            AccountServiceAnswer answer = Redeem("Alice", "Jones", m_code, service: broken);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "busy")));
            Assert.That(m_resets.Reads, Is.EqualTo(0));
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Not.Null);
        }

        [Test]
        public void AnAddressThatIsNoAddressIsTheOneAddressEveryCallLikeItShares()
        {
            for (int i = 0; i < 10; i++)
                RedeemAlice(InviteCodes.Generate(), address: "not an address");

            Assert.That(RedeemAlice(address: null).Outcome, Is.EqualTo("refused"));
        }

        [Test]
        public void TheGateBeingFullIsBusyBeforeAnythingIsLooked()
        {
            LoginGate full = new LoginGate(1);
            using IDisposable held = full.TryEnter(IPAddress.Loopback, out _);
            PasswordResetService service = new PasswordResetService(m_users, m_resets, new PasswordResetSettings(), m_counters, full, logOff: LogOff);

            AccountServiceAnswer answer = Redeem("Alice", "Jones", m_code, service: service);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "busy")));
            Assert.That(m_resets.Reads, Is.EqualTo(0));
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Not.Null);
        }

        // ---- concurrency ----

        [Test]
        public void TwoRedeemsAtOnceOfOneCodeHaveOneWinner()
        {
            for (int round = 0; round < 5; round++)
            {
                TearDown();
                SetUp();
                using Barrier together = new Barrier(8);
                AccountServiceAnswer[] answers = new AccountServiceAnswer[8];
                Parallel.For(0, 8, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
                {
                    together.SignalAndWait();
                    answers[i] = RedeemAlice(newPassword: "a brand new password " + i, address: "198.51.100." + (i + 1));
                });

                Assert.That(answers.Count(a => a.Outcome == "ok"), Is.EqualTo(1), "exactly one wins (round " + round + ")");
                Assert.That(answers.Count(a => a.Outcome == "refused"), Is.EqualTo(7));
                Assert.That(m_store.PasswordWrites, Has.Count.EqualTo(1), "and one password was written");
            }
        }

        // ---- failures that are not refusals ----

        [Test]
        public void AnAccountLookupThatFailsIsUnavailableNeverRefusedAndCountsNothing()
        {
            m_store.Fail = true;

            AccountServiceAnswer answer = RedeemAlice();

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((503, "unavailable")));
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Not.Null, "the code is not touched");
            Assert.That(m_resets.Reads, Is.EqualTo(0));

            m_store.Fail = false;
            for (int i = 0; i < 9; i++)
                Assert.That(RedeemAlice(InviteCodes.Generate()).Outcome, Is.EqualTo("refused"));
            Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"), "the failed lookup was counted as no try: nine wrong ones and the tenth is right");
        }

        [Test]
        public void AStoreOfCodesThatCannotAnswerIsUnavailableAndTheErrorIsNotQuoted()
        {
            m_resets.Fails = new InvalidOperationException("Server=db;Password=hunter2");

            using LogCapture log = new LogCapture();
            AccountServiceAnswer answer = RedeemAlice();

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((503, "unavailable")));
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("hunter2"));
            Assert.That(LogsInWith(OldPassword), Is.True);
        }

        [Test]
        public void APasswordThatCouldNotBeStoredIsAnErrorAndTheTransactionLeavesTheCodeAndTheOldPassword()
        {
            m_store.PasswordWriteFails = true;

            AccountServiceAnswer answer = RedeemAlice();

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((500, "error")));
            Assert.That(m_resets.Row(m_alice.ID.Guid), Is.Not.Null, "the transaction was rolled back: the resident has not lost the code");
            Assert.That(LogsInWith(OldPassword), Is.True);
            m_store.PasswordWriteFails = false;
            Assert.That(RedeemAlice().Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public void AnExpiredCodeIsNeverRedeemed()
        {
            m_resets.Now += 24 * 3600;

            Assert.That(RedeemAlice().Outcome, Is.EqualTo("refused"));
            Assert.That(m_resets.Redeems, Is.EqualTo(0));
        }

        // ---- the contract of the call ----

        [TestCase("{}")]
        [TestCase("{\"first\":\"Alice\",\"last\":\"Jones\",\"code\":\"x\"}")]
        [TestCase("{\"first\":\"Alice\",\"last\":\"Jones\",\"code\":5,\"new_password\":\"a brand new password\"}")]
        [TestCase("{\"first\":[\"Alice\"],\"last\":\"Jones\",\"code\":\"x\",\"new_password\":\"a brand new password\"}")]
        [TestCase("{\"first\":\"Alice\",\"last\":\"Jones\",\"code\":\"x\",\"new_password\":null}")]
        [TestCase("{\"first\":\"Alice\",\"last\":\"Jones\",\"code\":\"x\",\"new_password\":\"a brand new password\",\"address\":7}")]
        public void ABodyThatIsNotACallOfThisRouteIsABadRequestAndCountsNothing(string json)
        {
            long hashes = m_hasher.Computations;

            AccountServiceAnswer answer = m_service.Redeem(JsonDocument.Parse(json).RootElement.Clone());

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(m_hasher.Computations, Is.EqualTo(hashes));
            Assert.That(m_resets.Reads, Is.EqualTo(0));
            Assert.That(m_service.Redeem(null).Status, Is.EqualTo(400));
        }

        // ---- the page's question ----

        [Test]
        public void ABodyWithNoFieldsIsThePagesQuestionAndIsAnsweredBadRequestWithNoWorkAndNoCount()
        {
            long hashes = m_hasher.Computations;
            Dictionary<string, long> counted = new Dictionary<string, long>();
            using System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Name == "halcyon.passwordreset.attempts")
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) =>
            {
                foreach (KeyValuePair<string, object> tag in tags)
                {
                    lock (counted)
                        counted[(string)tag.Value] = counted.GetValueOrDefault((string)tag.Value) + value;
                }
            });
            listener.Start();

            AccountServiceAnswer question = m_service.Redeem(JsonDocument.Parse("{}").RootElement.Clone());
            AccountServiceAnswer broken = m_service.Redeem(JsonDocument.Parse("{\"first\":\"Alice\"}").RootElement.Clone());
            listener.Dispose();

            Assert.That((question.Status, question.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That((broken.Status, broken.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(m_hasher.Computations, Is.EqualTo(hashes));
            Assert.That(m_resets.Reads, Is.EqualTo(0));
            lock (counted)
                Assert.That(counted, Is.EqualTo(new Dictionary<string, long> { ["bad_request"] = 1 }), "the question every page view asks is not an attempt; a call with a field and no password is");
        }

        [Test]
        public void NothingATypedOrReadIsEverLogged()
        {
            string typedCode = m_code;
            using LogCapture log = new LogCapture();

            RedeemAlice();
            Redeem("Nobody", "Home", typedCode, "another brand new password");
            RedeemAlice(InviteCodes.Generate(), "wrong-password-marker");
            RedeemAlice(newPassword: "short");

            string all = String.Join("\n", log.Lines);
            Assert.That(all, Does.Not.Contain(NewPassword).And.Not.Contain("another brand new password").And.Not.Contain("wrong-password-marker").And.Not.Contain(OldPassword));
            Assert.That(all, Does.Not.Contain(typedCode).And.Not.Contain(typedCode.Replace("-", "")));
            Assert.That(all, Does.Not.Contain("Nobody").And.Not.Contain("203.0.113.9"), "no name a stranger typed and no address");
            Assert.That(all, Does.Not.Contain(m_resets.Row(m_alice.ID.Guid)?.CodeHash ?? "no row"));
            Assert.That(all, Does.Contain(m_alice.ID.ToString()), "the id of the account that was reset is what the log holds");
        }

        // ---- the timing ----

        [Test]
        public void AnUnknownNameAndAWrongCodeTakeAboutTheSameTime()
        {
            // The real hasher at its default cost, every call a different wrong code or name. Each hash takes and frees 19 MiB, so the garbage collector's work falls on every second or third call: the order
            // changes from round to round, so that it does not fall on one kind of call only, and the fastest call of each kind is compared, because more work would be in every call and a pause is not.
            const int Rounds = 8;   // under the ten tries an hour an account allows
            List<double> unknown = new List<double>();
            List<double> wrong = new List<double>();
            List<string> calls = new List<string>();
            for (int i = 0; i < Rounds; i++)
            {
                string address = "198.51.100." + (i + 1);   // a fresh address each time: the limits stay out of it
                string name = "Nobody" + i;
                bool wrongFirst = i % 2 == 1;
                for (int call = 0; call < 2; call++)
                {
                    bool isWrongCode = call == 0 == wrongFirst;
                    string code = InviteCodes.Generate();
                    long hashes = m_hasher.Computations;
                    int collections = GC.CollectionCount(2);
                    Stopwatch watch = Stopwatch.StartNew();
                    if (isWrongCode)
                        RedeemAlice(code, address: address);
                    else
                        Redeem(name, "Home", code, address: address);
                    double milliseconds = watch.Elapsed.TotalMilliseconds;

                    (isWrongCode ? wrong : unknown).Add(milliseconds);
                    calls.Add(String.Format(CultureInfo.InvariantCulture, "{0} {1:F1} ms, {2} full collections", isWrongCode ? "wrong code" : "unknown name", milliseconds, GC.CollectionCount(2) - collections));
                    Assert.That(m_hasher.Computations - hashes, Is.EqualTo(1), "one hash, whichever it is");
                }
            }

            string measured = String.Join("\n", calls);
            TestContext.Out.WriteLine("redeem timing over {0} calls each: unknown name fastest {1:F1} ms, wrong code fastest {2:F1} ms\n{3}", Rounds, unknown.Min(), wrong.Min(), measured);

            Assert.That(wrong.Min() / unknown.Min(), Is.InRange(0.6, 1.67), "a stranger cannot tell the two by the time:\n" + measured);
        }
    }
}

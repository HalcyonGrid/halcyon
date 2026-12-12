using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using Halcyon.Data.MySQL;
using Halcyon.Data;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using Halcyon.Testing;
using Halcyon.Framework.Tests.Health;
using LibreMetaverse;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests.TwoFactor
{
    /// <summary>
    /// Two-factor login in the viewer's login method (ADR 0051 decisions 12 and 13, brief 123 item C5 stage 2), through <see cref="LoginService.XmlRpcLoginMethod"/> with the real <see cref="AccountTwoFactor"/> over an in-memory
    /// store and a clock the test moves. The order is the ADR's: the password, the terms, the second factor, and only then the acceptance of the terms is recorded, the former session ended and the agent made, so a challenge changes
    /// nothing. The login service here has no user store behind it, so a login that passes every check ends in an exception where the agent is made (<c>CreateAgent</c>, after the former session was ended): the tests read
    /// that as "went on". The success answer's <c>mfa_hash</c> is tested through <see cref="LoginService.AddRememberedComputer"/>, which the method calls once the login has succeeded.
    /// </summary>
    [TestFixture]
    public sealed class LoginTwoFactorTests
    {
        private static readonly IPEndPoint Home = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 40000);
        private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        private const string Mac = "0123456789abcdef0123456789abcdef";

        private sealed class ManualClock : TimeProvider
        {
            public DateTimeOffset Time = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => Time;

            public override long GetTimestamp() => Time.UtcTicks;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;

            public long Unix => Time.ToUnixTimeSeconds();
        }

        private sealed class Users : UserProfileManager
        {
            private readonly Action<string> m_note;
            public UserProfileData Stored;

            public Users(Action<string> note) : base(null) { m_note = note; }

            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh) { m_note("profile read again"); return Stored; }

            public override bool EndAgentSession(UUID agent, UUID session, int logoutTime) { m_note("former session ended"); return true; }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private sealed class TestLogin : LoginService
        {
            public UserProfileData Account;
            public bool PasswordAccepted = true;
            public int MinimumLevel { set { m_minLoginLevel = value; } }

            public TestLogin(UserProfileManager users) : base(users, null, null, null, null) { }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
            public override UserProfileData GetTheUser(string firstname, string lastname) { return Account; }

            public override bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
            {
                outcome = PasswordAccepted ? PasswordOutcome.Accepted : PasswordOutcome.Rejected;
                return PasswordAccepted;
            }
        }

        private string m_directory;
        private string m_savedDirectory;
        private ManualClock m_clock;
        private MemoryTwoFactorStore m_store;
        private MemoryThrottleCounters m_counters;
        private AccountTwoFactor m_service;
        private MemoryTermsStore m_terms;
        private List<string> m_events;
        private MetricCollector<long> m_attempts;
        private UserProfileData m_account;

        [SetUp]
        public void SetUp()
        {
            m_savedDirectory = Directory.GetCurrentDirectory();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-login-2fa-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            Directory.SetCurrentDirectory(m_directory);

            m_clock = new ManualClock();
            m_store = new MemoryTwoFactorStore { Now = m_clock.Unix };
            m_counters = new MemoryThrottleCounters(m_clock);
            m_service = new AccountTwoFactor(m_store, new TwoFactorKeys(Key), m_counters, 30, m_clock);
            m_terms = new MemoryTermsStore();
            m_events = new List<string>();
            m_attempts = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.login.attempts");
            m_account = Profile(online: true);
        }

        [TearDown]
        public void TearDown()
        {
            m_attempts.Dispose();
            Directory.SetCurrentDirectory(m_savedDirectory);
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private static UserProfileData Profile(bool online = false)
        {
            return new UserProfileData
            {
                ID = UUID.Random(),
                FirstName = "Factor",
                SurName = "Tester",
                GodLevel = 0,
                CurrentAgent = online ? new UserAgentData { SessionID = UUID.Random(), AgentOnline = true } : null,
            };
        }

        private void Tick(int seconds = 30)
        {
            m_clock.Time += TimeSpan.FromSeconds(seconds);
            m_store.Now = m_clock.Unix;
        }

        /// <summary>Turns the second factor on for the account as the account page does (the confirming code is the previous step's, so the current step's code is free for a login); returns the code key.</summary>
        private byte[] TurnOn(UserProfileData account = null, AccountTwoFactor service = null)
        {
            account ??= m_account;
            service ??= m_service;
            Assert.That(service.Begin(account.ID.Guid, out string secret), Is.EqualTo(BeginOutcome.Begun));
            Totp.TryDecodeBase32(secret, out byte[] key);
            Assert.That(service.Confirm(account.ID.Guid, Totp.Code(key, m_clock.Unix - 30), Home.Address, out string[] codes), Is.EqualTo(ConfirmOutcome.Confirmed));
            m_recovery = codes;
            return key;
        }

        private string[] m_recovery;

        private string Code(byte[] key, int steps = 0) => Totp.Code(key, m_clock.Unix + steps * 30);

        private TestLogin Login(UserProfileData account = null, bool factorOn = true, string[] termsRequire = null)
        {
            account ??= m_account;
            Users users = new Users(note => m_events.Add(note + " (" + m_terms.Recorded.Count + " recorded)"));
            users.Stored = account;
            TestLogin login = new TestLogin(users) { Account = account };
            if (factorOn)
                login.TwoFactor = m_service;
            if (termsRequire != null)
                login.Terms = new AccountTerms(m_terms, termsRequire, () => "2026-12-09", "http://grid.example/terms", null);
            return login;
        }

        private static XmlRpcRequest Request(string token = null, string hash = null, string mac = Mac, object agree = null, string channel = "Firestorm-Release", bool withToken = true)
        {
            Hashtable data = new Hashtable { { "first", "Factor" }, { "last", "Tester" }, { "start", "last" }, { "version", "7.2.5" }, { "channel", channel }, { "passwd", "$1$secret" } };
            if (mac != null)
                data["mac"] = mac;
            if (withToken)
            {
                // A viewer that was never asked sends both fields, empty.
                data["token"] = token ?? String.Empty;
                data["mfa_hash"] = hash ?? String.Empty;
            }
            if (agree != null)
                data["agree_to_tos"] = agree;
            return new XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") });
        }

        private static Hashtable Fields(XmlRpcResponse response) => (Hashtable)response.Value;

        /// <summary>True when the login went on past every check: it ended the former session and then needed a user store it does not have.</summary>
        private static bool WentOn(TestLogin login, XmlRpcRequest request, IPEndPoint from = null)
        {
            try
            {
                login.XmlRpcLoginMethod(request, from ?? Home);
                return false;
            }
            catch (Exception e) when (e is InvalidCastException || e is NullReferenceException)
            {
                return true;
            }
        }

        private List<string> Outcomes() => m_attempts.GetMeasurementSnapshot().Select(m => (string)m.Tags["halcyon.outcome"]).ToList();

        private static IPEndPoint From(int n) => new IPEndPoint(IPAddress.Parse("198.51.100." + n), 40000);

        // The challenge

        [Test]
        public void ARightPasswordWithNoTokenAndNoHashIsAChallengeAndNothingElseIsDone()
        {
            TurnOn();
            TestLogin login = Login();

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(), Home));

            Assert.That((string)answer["login"], Is.EqualTo("false"));
            Assert.That((string)answer["reason"], Is.EqualTo("mfa_challenge"));
            Assert.That((string)answer["message_id"], Is.EqualTo("LoginFailedAuthenticationMFARequired"));
            Assert.That((string)answer["message"], Is.Not.Empty);
            Assert.That(m_events, Is.Empty, "the live session of the account stays live: nothing read again, nothing ended, no agent made: " + String.Join("; ", m_events));
            Assert.That(Outcomes(), Is.EqualTo(new[] { "second_factor_required" }));
        }

        [Test]
        public void ARequestThatCarriesNoSuchFieldsAtAllIsTheSameChallenge()
        {
            TurnOn();

            Hashtable answer = Fields(Login().XmlRpcLoginMethod(Request(withToken: false), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_challenge"));
        }

        [Test]
        public void ARightTokenGoesOnAndTheFormerSessionIsEndedOnlyThen()
        {
            byte[] key = TurnOn();
            TestLogin login = Login();

            Assert.That(WentOn(login, Request(token: Code(key))), Is.True);

            Assert.That(m_events, Does.Contain("former session ended (0 recorded)"));
        }

        [Test]
        public void ACodeTypedWithSpacesIsRead()
        {
            byte[] key = TurnOn();
            string code = Code(key);

            Assert.That(WentOn(Login(), Request(token: code.Substring(0, 3) + " " + code.Substring(3))), Is.True);
        }

        [Test]
        public void TheSameCodeAgainIsWrongAndIsAChallengeAgainCounted()
        {
            byte[] key = TurnOn();
            string code = Code(key);
            Assert.That(WentOn(Login(), Request(token: code)), Is.True);

            Hashtable answer = Fields(Login().XmlRpcLoginMethod(Request(token: code), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_challenge"), "a step is accepted once");
            Assert.That(Outcomes().Where(o => o != "error"), Is.EqualTo(new[] { "second_factor_failed" }), "the first login went on and ended in the test rig's missing user store, which counts as an error");
        }

        [Test]
        public void AWrongTokenIsAChallengeAgainAndEndsNothing()
        {
            TurnOn();
            TestLogin login = Login();

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(token: "000000"), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_challenge"));
            Assert.That((string)answer["message_id"], Is.EqualTo("LoginFailedAuthenticationMFARequired"));
            Assert.That(m_events, Is.Empty);
            Assert.That(Outcomes(), Is.EqualTo(new[] { "second_factor_failed" }));
        }

        [Test]
        public void AWrongPasswordIsTheUsualRefusalAndNoCodeIsLookedAt()
        {
            byte[] key = TurnOn();
            TestLogin login = Login();
            login.PasswordAccepted = false;
            int reads = m_store.Reads;

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(token: Code(key)), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("key"));
            Assert.That(m_store.Reads, Is.EqualTo(reads), "the password is judged first: the second factor is not even looked at");
            Assert.That(Outcomes(), Is.EqualTo(new[] { "bad_credentials" }));
        }

        [Test]
        public void TheLoginLevelComesBeforeTheSecondFactor()
        {
            TurnOn();
            TestLogin login = Login();
            login.MinimumLevel = 5;

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("presence"));
        }

        // Recovery codes

        [Test]
        public void ARecoveryCodeInTheTokenGoesOnAndIsUsedUp()
        {
            TurnOn();
            string recovery = m_recovery[0];
            Assert.That(WentOn(Login(), Request(token: recovery)), Is.True);

            Hashtable again = Fields(Login().XmlRpcLoginMethod(Request(token: recovery), Home));

            Assert.That((string)again["reason"], Is.EqualTo("mfa_challenge"), "a recovery code is used once");
            Assert.That(m_service.Status(m_account.ID.Guid).RecoveryCodesLeft, Is.EqualTo(9));
        }

        [Test]
        public void ALoginThatPassedWithARecoveryCodeRemembersNoComputer()
        {
            TurnOn();
            TestLogin login = Login();

            XmlRpcResponse refusal = Check(login, Request(token: m_recovery[0]), out bool remember);

            Assert.That(refusal, Is.Null);
            Assert.That(remember, Is.False, "a recovery code is for the one who lost the authenticator: no mfa_hash");
        }

        [Test]
        public void ALoginThatPassedWithACodeRemembersAComputer()
        {
            byte[] key = TurnOn();
            TestLogin login = Login();

            XmlRpcResponse refusal = Check(login, Request(token: Code(key)), out bool remember);

            Assert.That(refusal, Is.Null);
            Assert.That(remember, Is.True);
        }

        private XmlRpcResponse Check(TestLogin login, XmlRpcRequest request, out bool remember)
        {
            string outcome = LoginMetrics.Error;
            return login.CheckTheSecondFactor(m_account, (Hashtable)request.Params[0], Home.Address, new LoginResponse(), ref outcome, out remember);
        }

        // The remembered computer

        private string Remembered(string mac = Mac)
        {
            LoginResponse response = new LoginResponse();
            Login().AddRememberedComputer(response, m_account.ID.Guid, (Hashtable)Request(mac: mac).Params[0], "Firestorm-Release 7.2.5");
            return response.MfaHash;
        }

        [Test]
        public void ASuccessAnswerCarriesTheMfaHashOnceAfterACode()
        {
            TurnOn();

            string hash = Remembered();

            Assert.That(hash, Has.Length.EqualTo(64).And.Matches("^[0-9a-f]{64}$"));
            Computer(out RememberedComputer row);
            Assert.That(row.Viewer, Is.EqualTo("Firestorm-Release 7.2.5"), "the viewer's name, never the machine value");
        }

        private void Computer(out RememberedComputer row)
        {
            IReadOnlyList<RememberedComputer> all = m_service.Computers(m_account.ID.Guid);
            Assert.That(all, Has.Count.EqualTo(1));
            row = all[0];
        }

        [Test]
        public void TheMfaHashWithNoTokenIsASuccessAndGivesNoNewHash()
        {
            TurnOn();
            string hash = Remembered();
            TestLogin login = Login();

            XmlRpcResponse refusal = Check(login, Request(hash: hash), out bool remember);

            Assert.That(refusal, Is.Null);
            Assert.That(remember, Is.False, "no new mfa_hash after a login the computer passed");
            Assert.That(WentOn(login, Request(hash: hash)), Is.True);
            Assert.That(m_service.Computers(m_account.ID.Guid), Has.Count.EqualTo(1));
        }

        [Test]
        public void AValidHashIsNotAskedForACodeAndSpendsNoStep()
        {
            byte[] key = TurnOn();
            string hash = Remembered();
            Assert.That(WentOn(Login(), Request(token: Code(key), hash: hash)), Is.True);

            // The code was not spent by the hash's login: it still works alone.
            Assert.That(WentOn(Login(), Request(token: Code(key))), Is.True);
        }

        [Test]
        public void AnExpiredHashIsAChallenge()
        {
            TurnOn();
            string hash = Remembered();
            m_clock.Time += TimeSpan.FromDays(31);
            m_store.Now = m_clock.Unix;

            Hashtable answer = Fields(Login().XmlRpcLoginMethod(Request(hash: hash), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_challenge"));
        }

        [Test]
        public void AForgottenHashIsAChallenge()
        {
            TurnOn();
            string hash = Remembered();
            m_service.ForgetComputers(m_account.ID.Guid);

            Hashtable answer = Fields(Login().XmlRpcLoginMethod(Request(hash: hash), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_challenge"));
        }

        [Test]
        public void AHashOfAnotherAccountIsAChallenge()
        {
            TurnOn();
            string hash = Remembered();
            UserProfileData other = Profile(online: true);
            TurnOn(other);

            Hashtable answer = Fields(Login(other).XmlRpcLoginMethod(Request(hash: hash), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_challenge"), "the hash is bound to the account it was made for");
        }

        [Test]
        public void AHashSentWithAnotherMacThanTheOneRecordedIsAChallenge()
        {
            TurnOn();
            string hash = Remembered(Mac);

            Hashtable answer = Fields(Login().XmlRpcLoginMethod(Request(hash: hash, mac: "ffffffffffffffffffffffffffffffff"), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_challenge"));
            Assert.That(WentOn(Login(), Request(hash: hash, mac: Mac)), Is.True, "the same machine value still passes");
        }

        [Test]
        public void AnAllZeroMacBindsNothingSoAnyMacPasses()
        {
            TurnOn();
            string hash = Remembered("00000000000000000000000000000000");

            Assert.That(WentOn(Login(), Request(hash: hash, mac: "ffffffffffffffffffffffffffffffff")), Is.True);
            Assert.That(WentOn(Login(), Request(hash: hash, mac: null)), Is.True);
        }

        [Test]
        public void AnEleventhComputerDropsTheOldest()
        {
            TurnOn();
            List<string> hashes = new List<string>();
            for (int i = 0; i < 11; i++)
            {
                hashes.Add(Remembered());
                Tick(1);
            }

            Assert.That(m_service.Computers(m_account.ID.Guid), Has.Count.EqualTo(10));
            Assert.That(Fields(Login().XmlRpcLoginMethod(Request(hash: hashes[0]), Home))["reason"], Is.EqualTo("mfa_challenge"));
            Assert.That(WentOn(Login(), Request(hash: hashes[10])), Is.True);
        }

        [Test]
        public void AMalformedHashIsAChallengeNotAnError()
        {
            TurnOn();

            foreach (string bad in new[] { "not-a-hash", new string('z', 64), new string('a', 63), new string('a', 4096) })
                Assert.That(Fields(Login().XmlRpcLoginMethod(Request(hash: bad), Home))["reason"], Is.EqualTo("mfa_challenge"), bad.Length.ToString());
        }

        [Test]
        public void AGridThatRemembersNothingGivesNoHash()
        {
            m_service = new AccountTwoFactor(m_store, new TwoFactorKeys(Key), m_counters, 0, m_clock);
            TurnOn();

            Assert.That(Remembered(), Is.Null);
        }

        // The limits

        [Test]
        public void TheSixthWrongCodeFromOneAddressIsLockedAndTheAnswerIsMfaLockedNotKey()
        {
            byte[] key = TurnOn();
            TestLogin login = Login();
            for (int i = 0; i < 5; i++)
                Assert.That(Fields(login.XmlRpcLoginMethod(Request(token: "00000" + i), Home))["reason"], Is.EqualTo("mfa_challenge"));

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(token: Code(key)), Home));

            Assert.That((string)answer["login"], Is.EqualTo("false"));
            Assert.That((string)answer["reason"], Is.EqualTo("mfa_locked"));
            Assert.That((string)answer["message"], Does.Contain("minute"));
            Assert.That(answer.ContainsKey("message_id"), Is.False);
            Assert.That(Outcomes().Last(), Is.EqualTo("second_factor_locked"));

            // Another address is not refused.
            Assert.That(WentOn(Login(), Request(token: Code(key)), From(7)), Is.True);
        }

        [Test]
        public void TheTenthWrongCodeInAnHourLocksTheAccountsSecondFactorForEveryAddressAndAComputerStillGetsIn()
        {
            byte[] key = TurnOn();
            string hash = Remembered();
            for (int i = 0; i < 10; i++)
                Assert.That(Fields(Login().XmlRpcLoginMethod(Request(token: "00000" + i), From(10 + i)))["reason"], Is.EqualTo("mfa_challenge"));

            Hashtable locked = Fields(Login().XmlRpcLoginMethod(Request(token: Code(key)), From(40)));

            Assert.That((string)locked["reason"], Is.EqualTo("mfa_locked"), "the account's second factor is locked: a right code is refused too");
            Assert.That(WentOn(Login(), Request(hash: hash), From(41)), Is.True, "a remembered computer is not affected by the lock");
        }

        [Test]
        public void TheLockIsInTheDatabaseRowSoANewCounterStoreStillFindsItAndItDoublesTheSecondTime()
        {
            byte[] key = TurnOn();
            for (int i = 0; i < 10; i++)
                Login().XmlRpcLoginMethod(Request(token: "00000" + i), From(10 + i));

            // A restart of the shared store: every counter is forgotten.
            m_service = new AccountTwoFactor(m_store, new TwoFactorKeys(Key), new MemoryThrottleCounters(m_clock), 30, m_clock);
            Assert.That(Fields(Login().XmlRpcLoginMethod(Request(token: Code(key)), From(60)))["reason"], Is.EqualTo("mfa_locked"));
            long first = m_service.Status(m_account.ID.Guid).LockedUntil - m_clock.Unix;
            Assert.That(first, Is.InRange(14 * 60, 15 * 60));

            // The lock ends; ten more wrong codes lock it again for twice as long.
            Tick(16 * 60);
            for (int i = 0; i < 10; i++)
                Login().XmlRpcLoginMethod(Request(token: "00001" + i), From(70 + i));
            long second = m_service.Status(m_account.ID.Guid).LockedUntil - m_clock.Unix;
            Assert.That(second, Is.InRange(29 * 60, 30 * 60));
        }

        // A wrong remembered-computer pair is a wrong try (L1 of the C5 review)

        [Test]
        public void SixWrongRememberedComputerPairsFromOneAddressRefuseTheAddressAsSixWrongCodesDo()
        {
            byte[] key = TurnOn();
            string hash = Remembered(Mac);
            TestLogin login = Login();
            for (int i = 0; i < 5; i++)
                Assert.That(Fields(login.XmlRpcLoginMethod(Request(hash: hash, mac: "ffffffffffffffffffffffffffffffff"), Home))["reason"], Is.EqualTo("mfa_challenge"));

            Hashtable sixth = Fields(login.XmlRpcLoginMethod(Request(hash: hash, mac: Mac), Home));

            Assert.That((string)sixth["reason"], Is.EqualTo("mfa_locked"), "the right pair is refused too: the address has spent its tries");
            Assert.That(WentOn(Login(), Request(token: Code(key)), From(7)), Is.True, "another address is not refused");
        }

        [Test]
        public void AWrongPairIsLoggedOnceWithNoValue()
        {
            TurnOn();
            string hash = Remembered(Mac);
            using LogCapture log = new LogCapture(log4net.Core.Level.All);

            Login().XmlRpcLoginMethod(Request(hash: hash, mac: "ffffffffffffffffffffffffffffffff"), Home);

            string[] lines = log.Events.Select(e => e.RenderedMessage).Where(m => m.Contains("remembered computer")).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(String.Join("\n", log.Events.Select(e => e.RenderedMessage)), Does.Not.Contain(hash).And.Not.Contain("ffffffffffffffffffffffffffffffff"));
        }

        [Test]
        public void ARightPairIsNeverCountedAsAWrongOne()
        {
            TurnOn();
            string hash = Remembered(Mac);

            for (int i = 0; i < 10; i++)
                Assert.That(WentOn(Login(), Request(hash: hash, mac: Mac), From(20)), Is.True);
        }

        // A web login key is a credential: it is not logged (L7 of the C5 review)

        [Test]
        public void AWebLoginKeyIsNeverLoggedRightOrWrongFromTheUrlOrTheBody()
        {
            string viaUrl = UUID.Random().ToString();
            string badBody = "BADBODYKEY" + Guid.NewGuid().ToString("N");
            using LogCapture log = new LogCapture(log4net.Core.Level.All);

            // The key a viewer puts in the URL, with a password that passes.
            Hashtable withPassword = new Hashtable { { "first", "Factor" }, { "last", "Tester" }, { "start", "last" }, { "version", "7.2.5" }, { "passwd", "$1$secret" } };
            WentOn(Login(), new XmlRpcRequest("login_to_simulator", new ArrayList { withPassword, "unused", new Uri("http://localhost:8002/?web_login_key=" + viaUrl) }));

            // A key in the body that is no key at all, with no password.
            Hashtable noPassword = new Hashtable { { "first", "Factor" }, { "last", "Tester" }, { "start", "last" }, { "version", "7.2.5" }, { "web_login_key", badBody } };
            TestLogin login = Login();
            login.PasswordAccepted = false;
            login.XmlRpcLoginMethod(new XmlRpcRequest("login_to_simulator", new ArrayList { noPassword, "unused", new Uri("http://localhost:8002/") }), Home);

            string all = String.Join("\n", log.Events.Select(e => e.RenderedMessage + " " + e.GetExceptionString()));
            Assert.That(all, Does.Not.Contain(viaUrl));
            Assert.That(all, Does.Not.Contain(badBody));
        }

        // A row that cannot be read

        [Test]
        public void ARowTheKeyFileCannotReadIsMfaUnavailableAndNeverALogin()
        {
            TurnOn();
            AccountTwoFactor other = new AccountTwoFactor(m_store, new TwoFactorKeys(Enumerable.Range(101, 32).Select(i => (byte)i).ToArray()), m_counters, 30, m_clock);
            TestLogin login = Login();
            login.TwoFactor = other;

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(token: "123456"), Home));

            Assert.That((string)answer["login"], Is.EqualTo("false"));
            Assert.That((string)answer["reason"], Is.EqualTo("mfa_unavailable"));
            Assert.That((string)answer["message"], Does.Contain("operator"));
            Assert.That(m_events, Is.Empty);
        }

        [Test]
        public void ADatabaseThatCannotBeReadIsMfaUnavailableNeverNoSecondFactor()
        {
            TurnOn();
            m_store.Fails = new InvalidOperationException("Server=db;Password=hunter2");
            TestLogin login = Login();

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(token: "123456"), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_unavailable"));
            Assert.That(WentOn(login, Request(token: "123456")), Is.False);
            Assert.That(m_events, Is.Empty);
        }

        [Test]
        public void ACounterStoreThatCannotBeReadRefusesTheCodeAndEndsNothing()
        {
            byte[] key = TurnOn();
            m_service = new AccountTwoFactor(m_store, new TwoFactorKeys(Key), new BrokenCounters(), 30, m_clock);
            TestLogin login = Login();

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(token: Code(key)), Home));

            Assert.That((string)answer["login"], Is.EqualTo("false"));
            Assert.That((string)answer["reason"], Is.EqualTo("mfa_unavailable"));
            Assert.That(m_events, Is.Empty);
        }

        private sealed class BrokenCounters : IThrottleCounters
        {
            public System.Threading.Tasks.Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) => throw new InvalidOperationException("down");

            public System.Threading.Tasks.Task<long> GetAsync(string key) => throw new InvalidOperationException("down");

            public System.Threading.Tasks.Task ResetAsync(string key) => throw new InvalidOperationException("down");
        }

        // Nothing changes for those who have none

        [Test]
        public void AnAccountWithNoSecondFactorThatSendsATokenOrAHashIsLoggedInAsBefore()
        {
            TestLogin login = Login();

            Assert.That(WentOn(login, Request(token: "123456", hash: new string('a', 64))), Is.True);
            Assert.That(WentOn(login, Request(withToken: false)), Is.True);
            Assert.That(Outcomes(), Is.Empty.Or.All.EqualTo("error"), "no second-factor outcome is counted");
        }

        [Test]
        public void AnAccountThatBeganAndNeverConfirmedIsAskedNothing()
        {
            m_service.Begin(m_account.ID.Guid, out _);

            Assert.That(WentOn(Login(), Request()), Is.True);
        }

        [Test]
        public void WithTheSwitchOffTheServiceIsNeverTouched()
        {
            TestLogin login = Login(factorOn: false);
            int reads = m_store.Reads;

            Assert.That(WentOn(login, Request(token: "123456")), Is.True);

            Assert.That(m_store.Reads, Is.EqualTo(reads));
        }

        // A copy with the switch off (M1 of the C5 review)

        private TestLogin SwitchOffLogin(UserProfileData account = null)
        {
            TestLogin login = Login(account, factorOn: false);
            login.SwitchOffWatch = new TwoFactorSwitchWatch(m_store, m_clock);
            return login;
        }

        [Test]
        public void ACopyWithTheSwitchOffRefusesAnAccountThatAnotherCopyConfirmedAndEndsNothing()
        {
            byte[] key = TurnOn();
            TestLogin login = SwitchOffLogin();

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(token: Code(key)), Home));

            Assert.That((string)answer["login"], Is.EqualTo("false"));
            Assert.That((string)answer["reason"], Is.EqualTo("mfa_unavailable"), "a password alone is never enough for an account with a second factor, whichever copy it reaches");
            Assert.That(m_events, Is.Empty);
            Assert.That(Outcomes(), Is.EqualTo(new[] { "error" }));
        }

        [Test]
        public void ACopyWithTheSwitchOffRefusesEvenARememberedComputer()
        {
            TurnOn();
            string hash = Remembered();

            Hashtable answer = Fields(SwitchOffLogin().XmlRpcLoginMethod(Request(hash: hash), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_unavailable"));
        }

        [Test]
        public void ACopyWithTheSwitchOffLetsAnAccountWithNoSecondFactorInAsBeforeEvenWhileSomeoneElseHasOne()
        {
            TurnOn(Profile(online: true));

            Assert.That(WentOn(SwitchOffLogin(), Request()), Is.True);
        }

        [Test]
        public void ACopyWithTheSwitchOffLetsAnAccountWithOnlyABegunKeyIn()
        {
            m_service.Begin(m_account.ID.Guid, out _);
            TurnOn(Profile(online: true));

            Assert.That(WentOn(SwitchOffLogin(), Request()), Is.True);
        }

        [Test]
        public void ACopyWithTheSwitchOffThatCannotReadTheDatabaseRefusesNeverLetsIn()
        {
            TurnOn();
            TestLogin login = SwitchOffLogin();
            m_store.Fails = new InvalidOperationException("Server=db;Password=hunter2");

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("mfa_unavailable"));
            Assert.That(m_events, Is.Empty);
        }

        [Test]
        public void ACopyWithTheSwitchOffReadsNoRowForAGridThatNeverUsedTheFeature()
        {
            TestLogin login = SwitchOffLogin();
            int reads = m_store.Reads;

            Assert.That(WentOn(login, Request()), Is.True);
            Assert.That(WentOn(login, Request()), Is.True);

            Assert.That(m_store.Reads, Is.EqualTo(reads), "one count, and no row per login");
            Assert.That(m_store.ConfirmedChecks, Is.EqualTo(1));
        }

        [Test]
        public void ACopyWithTheSwitchOffRefusesAWebLoginKeyForAnAccountThatAnotherCopyConfirmed()
        {
            TurnOn();
            m_account.WebLoginKey = UUID.Random();
            TestLogin login = new TestLogin(null) { Account = m_account, SwitchOffWatch = new TwoFactorSwitchWatch(m_store, m_clock) };

            Assert.That(login.AuthenticateUser(m_account, m_account.WebLoginKey), Is.False);
        }

        // The terms and the second factor together

        [Test]
        public void TheTermsAreAskedFirstAndThenTheChallengeAndTheAcceptanceIsRecordedOnlyWhenTheWholeLoginSucceeds()
        {
            byte[] key = TurnOn();
            TestLogin login = Login(termsRequire: new[] { "login" });

            Hashtable terms = Fields(login.XmlRpcLoginMethod(Request(), Home));
            Assert.That((string)terms["reason"], Is.EqualTo("tos"), "tos comes first: no code is spent on a login that stops here");

            Hashtable challenge = Fields(login.XmlRpcLoginMethod(Request(agree: true), Home));
            Assert.That((string)challenge["reason"], Is.EqualTo("mfa_challenge"));
            Assert.That(m_terms.Recorded, Is.Empty, "a login that stops at the second factor records nothing");

            Hashtable wrong = Fields(login.XmlRpcLoginMethod(Request(token: "000000", agree: true), Home));
            Assert.That((string)wrong["reason"], Is.EqualTo("mfa_challenge"));
            Assert.That(m_terms.Recorded, Is.Empty);
            Assert.That(m_events, Is.Empty);

            Assert.That(WentOn(login, Request(token: Code(key), agree: true)), Is.True);
            Assert.That(m_terms.Recorded.Select(r => (r.Version, r.Via)), Is.EqualTo(new[] { ("2026-12-09", 2) }));
            Assert.That(m_events[0], Is.EqualTo("profile read again (1 recorded)"), "recorded after the second factor and before the former session is ended: " + String.Join("; ", m_events));
        }

        // The web login key

        [Test]
        public void AWebLoginKeyIsRefusedForAnAccountWithASecondFactor()
        {
            TurnOn();
            m_account.WebLoginKey = UUID.Random();
            TestLogin login = new TestLogin(null) { Account = m_account, PasswordAccepted = true, TwoFactor = m_service };

            Assert.That(login.AuthenticateUser(m_account, m_account.WebLoginKey), Is.False);
        }

        [Test]
        public void AWebLoginKeyStillWorksForAnAccountWithNoneOrOnlyBegun()
        {
            m_account.WebLoginKey = UUID.Random();
            TestLogin login = new TestLogin(null) { Account = m_account, TwoFactor = m_service };
            Assert.That(login.AuthenticateUser(m_account, m_account.WebLoginKey), Is.True);

            m_service.Begin(m_account.ID.Guid, out _);
            Assert.That(login.AuthenticateUser(m_account, m_account.WebLoginKey), Is.True, "a begun key asks nothing");
        }

        [Test]
        public void AWebLoginKeyIsRefusedWhenTheSecondFactorCannotBeLookedAt()
        {
            TurnOn();
            m_account.WebLoginKey = UUID.Random();
            m_store.Fails = new InvalidOperationException("down");
            TestLogin login = new TestLogin(null) { Account = m_account, TwoFactor = m_service };

            Assert.That(login.AuthenticateUser(m_account, m_account.WebLoginKey), Is.False, "never read as no second factor");
        }

        [Test]
        public void ARequestWithAWebLoginKeyAndNoPasswordIsRefusedForAnAccountWithASecondFactor()
        {
            TurnOn();
            m_account.WebLoginKey = UUID.Random();
            TestLogin login = new TestLogin(null) { Account = m_account, TwoFactor = m_service, PasswordAccepted = false };
            Hashtable data = new Hashtable { { "first", "Factor" }, { "last", "Tester" }, { "start", "last" }, { "version", "7.2.5" }, { "web_login_key", m_account.WebLoginKey.ToString() } };

            Hashtable answer = Fields(login.XmlRpcLoginMethod(new XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") }), Home));

            Assert.That((string)answer["login"], Is.EqualTo("false"));
            Assert.That((string)answer["reason"], Is.EqualTo("key"));
            Assert.That(Outcomes(), Is.EqualTo(new[] { "bad_credentials" }));
        }

        // Nothing is logged that a stranger could use

        [Test]
        public void NoCodeHashOrKeyIsInTheLog()
        {
            byte[] key = TurnOn();
            string hash = Remembered();
            using LogCapture log = new LogCapture(log4net.Core.Level.All);
            string code = Code(key);

            Login().XmlRpcLoginMethod(Request(token: "654321", hash: "b" + new string('c', 63)), Home);
            WentOn(Login(), Request(token: code), From(5));
            WentOn(Login(), Request(token: m_recovery[1]), From(6));
            WentOn(Login(), Request(hash: hash), From(8));

            string all = String.Join("\n", log.Events.Select(e => e.RenderedMessage + " " + e.GetExceptionString()));
            foreach (string secret in new[] { "654321", code, hash, m_recovery[1], m_recovery[1].Replace("-", ""), Totp.Base32(key) })
                Assert.That(all, Does.Not.Contain(secret));
        }
    }
}

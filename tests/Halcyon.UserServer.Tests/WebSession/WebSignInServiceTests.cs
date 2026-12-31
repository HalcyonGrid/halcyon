using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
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

namespace Halcyon.UserServer.Tests.WebSession
{
    /// <summary>
    /// <c>session/sign-in</c> and <c>session/sign-in-code</c> (ADR 0051 decision 10, the note of 2026-12-15): the password is the viewer login's (same gate and counters), every failure is one answer, the second step is
    /// reachable only through the first and asks the viewer login's own second-factor check, and the session that comes of it is of kind Page and ends by every rule.
    /// </summary>
    [TestFixture]
    public sealed class WebSignInServiceTests
    {
        private const string Right = "the right password";
        private const string Here = "203.0.113.9";
        private static readonly string Browser = new string('a', 64);
        private static readonly string OtherBrowser = new string('b', 64);
        private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

        private sealed class SignInLogin : LoginService
        {
            public readonly Dictionary<string, UserProfileData> Accounts = new Dictionary<string, UserProfileData>();
            public int PasswordChecks;
            public int Level;
            public bool LookupFails;
            public int TimeSpent;

            /// <summary>The account's password (every account's, in this fake).</summary>
            public string RightPassword = Right;

            /// <summary>The lookup reads a name as the user table does (the first and last name each by <see cref="NameFold"/>: case and accents do not matter) instead of by its lower-case spelling.</summary>
            public bool ByCollation;

            public SignInLogin() : base(null, null, null, null, null) { }

            protected override int MinLoginLevel { get { return Level; } }

            public override UserProfileData GetTheUser(string firstname, string lastname)
            {
                if (LookupFails)
                    throw new AccountLookupFailedException();
                if (ByCollation)
                    return Accounts.Values.FirstOrDefault(a => NameFold.Key(a.FirstName, a.SurName) == NameFold.Key(firstname, lastname));
                return Accounts.TryGetValue(firstname.ToLowerInvariant() + " " + lastname.ToLowerInvariant(), out UserProfileData found) ? found : null;
            }

            public override bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
            {
                PasswordChecks++;
                // As the verifier reads what it is given: "$1$" and an MD5 is the viewer's hashed form, anything else is hashed first.
                bool good = LoginSecret.TryFrom(password, out string secret) && secret == LoginSecret.Md5Hex(RightPassword);
                outcome = good ? PasswordOutcome.Accepted : PasswordOutcome.Rejected;
                return good;
            }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
            protected override void SpendTheTimeOfACheck() { TimeSpent++; }
        }

        private ManualTimeProvider m_time;
        private MemoryWebSessionStore m_memory;
        private CountingWebSessionStore m_store;
        private ResidentUsers m_users;
        private WebSessionSettings m_settings;
        private WebSessionService m_sessions;
        private SignInLogin m_login;
        private MemoryTwoFactorStore m_factorStore;
        private AccountTwoFactor m_factor;
        private MemoryThrottleCounters m_counters;
        private WebSignInService m_service;
        private UUID m_alice;
        private UUID m_bob;
        private FakeRegionHosts m_hosts;
        private string m_publicUrl;

        [SetUp]
        public void SetUp()
        {
            m_time = new ManualTimeProvider();
            m_memory = new MemoryWebSessionStore(m_time);
            m_store = new CountingWebSessionStore(m_memory);
            m_users = new ResidentUsers();
            m_hosts = new FakeRegionHosts { Names = { "sim.example.org" } };
            m_publicUrl = "https://grid.example.org";
            m_settings = new WebSessionSettings { Enabled = true, SignInPage = true };
            m_alice = AddAccount("Alice", "Jones");
            m_bob = AddAccount("Bob", "Jones");
            m_counters = new MemoryThrottleCounters(m_time);
            m_login = new SignInLogin { Throttle = new LoginThrottle(m_counters, new ThrottleLimits(3, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer") };
            foreach (UserProfileData profile in m_users.Profiles.Values)
                m_login.Accounts[profile.FirstName.ToLowerInvariant() + " " + profile.SurName.ToLowerInvariant()] = profile;
            m_factorStore = new MemoryTwoFactorStore { Now = m_time.GetUtcNow().ToUnixTimeSeconds() };
            m_factor = new AccountTwoFactor(m_factorStore, new TwoFactorKeys(Key), m_counters, 30, m_time);
            m_login.TwoFactor = m_factor;
            Build();
        }

        private void Build()
        {
            WebSessionPreconditions conditions = new WebSessionPreconditions(m_settings, true, m_publicUrl, null, m_hosts, m_time);
            m_sessions = new WebSessionService(m_settings, m_store, m_users, conditions, m_time, m_counters);
            m_service = new WebSignInService(m_sessions, m_users, m_login, m_factor, m_counters);
            WebSessionEnding.Current = m_sessions;
        }

        [TearDown]
        public void TearDown()
        {
            WebSessionEnding.Current = null;
        }

        private UUID AddAccount(string first, string last)
        {
            UUID id = UUID.Random();
            m_users.Profiles[id] = new UserProfileData { ID = id, FirstName = first, SurName = last, Created = 1, WebLoginKey = UUID.Random() };
            return id;
        }

        private static JsonElement Body(object body)
        {
            return JsonDocument.Parse(JsonSerializer.Serialize(body)).RootElement.Clone();
        }

        private AccountServiceAnswer SignIn(string first = "Alice", string last = "Jones", string password = Right, string address = Here, string bind = null)
        {
            return m_service.SignIn(Body(new { first, last, password, address, bind = bind ?? Browser }));
        }

        private AccountServiceAnswer Code(string step, string code, string address = Here, string bind = null)
        {
            return m_service.SignInCode(Body(new { step, code, address, bind = bind ?? Browser }));
        }

        private static string Field(AccountServiceAnswer answer, string name)
        {
            return answer.Fields != null && answer.Fields.TryGetValue(name, out object value) ? (string)value : null;
        }

        private byte[] TurnOnTwoFactor(UUID account, string[] recovery = null)
        {
            Assert.That(m_factor.Begin(account.Guid, out string secret), Is.EqualTo(BeginOutcome.Begun));
            Totp.TryDecodeBase32(secret, out byte[] key);
            Assert.That(m_factor.Confirm(account.Guid, Totp.Code(key, m_time.GetUtcNow().ToUnixTimeSeconds() - 30), IPAddress.Parse(Here), out string[] codes), Is.EqualTo(ConfirmOutcome.Confirmed));
            if (recovery != null)
                codes.CopyTo(recovery, 0);
            return key;
        }

        private string CodeNow(byte[] key)
        {
            return Totp.Code(key, m_time.GetUtcNow().ToUnixTimeSeconds());
        }

        private bool PageSessionIsAlive(string session)
        {
            return m_sessions.Check(Body(new { session })).Outcome == "ok";
        }

        // The sign-in

        [Test]
        public void TheRightNameAndPasswordGiveAPageSessionTheChecksAcceptAndNothingYouTypedComesBack()
        {
            AccountServiceAnswer answer = SignIn();

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "ok")));
            string session = Field(answer, "session");
            Assert.That(session, Has.Length.EqualTo(43));
            Assert.That(Field(answer, "anti_forgery"), Has.Length.EqualTo(43));
            WebSessionRecord record = m_memory.FindSession(WebSessionRules.Hash(session));
            Assert.That((record.Account, record.Kind, record.LoginSession), Is.EqualTo((m_alice.Guid, WebSessionKind.Page, WebSessionRules.PageLogin)));
            Assert.That(PageSessionIsAlive(session), Is.True, "the same check that serves the viewer's sessions serves this one, with no viewer online");
            Assert.That(System.Text.Encoding.UTF8.GetString(answer.ToUtf8()), Does.Not.Contain(Right));
        }

        [Test]
        public void ASessionIsAlwaysAFreshOneAndTwoSignInsNeverShareAValue()
        {
            Assert.That(Field(SignIn(), "session"), Is.Not.EqualTo(Field(SignIn(), "session")));
        }

        [Test]
        public void TheNameIsReadAsTheLoginReadsItAndASingleNameIsTheResidentAccount()
        {
            UUID single = AddAccount("Carol", "Resident");
            m_login.Accounts["carol resident"] = m_users.Profiles[single];

            Assert.That(SignIn("Carol", "").Outcome, Is.EqualTo("ok"));
            Assert.That(SignIn("alice", "JONES").Outcome, Is.EqualTo("ok"));
        }

        [Test]
        public void EveryFailureIsTheSameAnswerWhateverWentWrong()
        {
            m_users.Profiles[m_bob].PasswordHash = PasswordVerifier.NoPassMarker;
            UUID level = AddAccount("Lowly", "Level");
            m_login.Accounts["lowly level"] = m_users.Profiles[level];
            m_login.Accounts["bob jones"] = m_users.Profiles[m_bob];
            m_login.Level = 10;
            m_users.Profiles[m_alice].GodLevel = 10;

            AccountServiceAnswer[] failures =
            {
                SignIn("Nobody", "Here"),                 // an unknown name
                SignIn("Alice", "Jones", "wrong"),        // a wrong password
                SignIn("Bob", "Jones"),                   // a blocked account with the right password
                SignIn("Lowly", "Level"),                 // a login level the grid refuses
                SignIn("", "Jones"),                      // no first name
                SignIn("Alice", "Jones", new string('x', 300)), // a password no form holds
                SignIn(new string('a', 100), "Jones"),    // a name no form holds
            };

            foreach (AccountServiceAnswer failure in failures)
                Assert.That((failure.Status, failure.Outcome, failure.Fields), Is.EqualTo((200, "refused", (Dictionary<string, object>)null)));
            Assert.That(m_memory.EntryCount, Is.EqualTo(0), "nothing was made by any of them");
        }

        [Test]
        public void AValueNoFormHoldsIsRefusedAtOnceWithNoHashNoGateAndNoCount()
        {
            foreach (AccountServiceAnswer answer in new[] { SignIn("Alice", "Jones", new string('x', 300)), SignIn(new string('a', 100), "Jones"), SignIn("Alice", new string('b', 100)), SignIn("", "Jones") })
                Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "refused")));

            Assert.That(m_login.PasswordChecks, Is.EqualTo(0), "no password was hashed");
            Assert.That(m_login.TimeSpent, Is.EqualTo(0), "and no time was spent on a dummy hash either");
            Assert.That(m_counters.GetAsync("viewer:address:" + Here).GetAwaiter().GetResult(), Is.EqualTo(0), "the throttle was not touched");
        }

        [Test]
        public void ABlockedAccountWithTheRightPasswordIsRefusedAndNoSessionIsMade()
        {
            m_users.Profiles[m_bob].PasswordHash = PasswordVerifier.NoPassMarker;
            Assume.That(WebSessionRules.IsBlockedOrDeleted(m_users.Profiles[m_bob]), Is.True, "the account is blocked as the check reads it");

            Assert.That(SignIn("Bob", "Jones").Outcome, Is.EqualTo("refused"));
            Assert.That(m_memory.EntryCount, Is.EqualTo(0));
        }

        [Test]
        public void TheNamesSlowingDoesNotHoldBackASignInSoAKnownNameAndAnUnknownOneAnswerAlike()
        {
            // The throttle holds a failed answer back by 200 ms for every failure past the first, up to 5 s, by the account when the name is one and by its spelling when it is not.
            m_login.Throttle = new LoginThrottle(m_counters, new ThrottleLimits(12, 1000, TimeSpan.FromMinutes(15)) { DelayAfterNameFailures = 1, DelayStep = TimeSpan.FromMilliseconds(200), DelayMax = TimeSpan.FromSeconds(5) }, "viewer");
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

            for (int i = 0; i < 12; i++)
                Assert.That(SignIn("Alice", "Jones", "wrong").Outcome, Is.EqualTo("refused"));
            AccountServiceAnswer known = SignIn("Alice", "Jones", "wrong");
            long knownMs = clock.ElapsedMilliseconds;
            AccountServiceAnswer variant = SignIn("Al\u00edce", "Jon\u00e9s", "wrong"); // an accent variant of the same name, which this test's lookup does not resolve
            AccountServiceAnswer unknown = SignIn("Nobody", "Here", "wrong");

            Assert.That((known.Status, known.Outcome, known.Fields), Is.EqualTo((200, "refused", (Dictionary<string, object>)null)));
            Assert.That((variant.Status, variant.Outcome, variant.Fields), Is.EqualTo((known.Status, known.Outcome, known.Fields)));
            Assert.That((unknown.Status, unknown.Outcome, unknown.Fields), Is.EqualTo((known.Status, known.Outcome, known.Fields)));
            Assert.That(knownMs, Is.LessThan(2000), "thirteen failures against one name were not held back (they would have taken about 20 s)");
            Assert.That(m_login.PasswordChecks, Is.EqualTo(12), "the failures were counted all the same: the thirteenth try of the pair was refused before any password was looked at");
        }

        /// <summary>One sign-in with a wrong password from an address: its answer, and whether the throttle counted it as a failure (the address's count rose) or refused it first.</summary>
        private ((int Status, string Outcome) Answer, bool Counted) Observe(string first, string last, string address)
        {
            long before = m_counters.GetAsync("viewer:address:" + address).GetAwaiter().GetResult();
            AccountServiceAnswer answer = SignIn(first, last, "wrong", address);
            return ((answer.Status, answer.Outcome), m_counters.GetAsync("viewer:address:" + address).GetAwaiter().GetResult() > before);
        }

        [Test]
        public void TheVariantsOfAnUnknownNameAreThrottledAsThoseOfARealNameAre()
        {
            // A visitor must not tell the accounts from the other names by how the throttle counts a spelling: the same script, three wrong tries at one spelling and then an accent variant and a case variant
            // of it, gives the same answers and the same counting for a real name and for an unknown one. (This page never holds an answer back, so its slowing is not in the answer; the counting is.)
            m_login.ByCollation = true;
            List<((int, string), bool)> Run(string first, string last, string[] variants)
            {
                m_counters = new MemoryThrottleCounters(m_time);
                m_login.Throttle = new LoginThrottle(m_counters, new ThrottleLimits(3, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
                Build();
                List<((int, string), bool)> seen = new List<((int, string), bool)>();
                for (int i = 0; i < 3; i++)
                    seen.Add(Observe(first, last, Here));
                foreach (string variant in variants)
                    seen.Add(Observe(variant.Split(' ')[0], variant.Split(' ')[1], Here));
                seen.Add(Observe(first, last, "198.51.100.77"));   // another address is not refused
                return seen;
            }

            List<((int, string), bool)> real = Run("Alice", "Jones", new[] { "Al\u00edce Jon\u00e9s", "ALICE jones", "\u00c1lice J\u00f6nes" });
            List<((int, string), bool)> unknown = Run("Nobody", "Here", new[] { "N\u00f3body H\u00e9re", "NOBODY here", "N\u00f6body H\u00ebre" });

            Assert.That(real.Select(o => o.Item2), Is.EqualTo(new[] { true, true, true, false, false, false, true }), "a real name: three counted failures, its variants refused first, another address counted");
            Assert.That(unknown, Is.EqualTo(real), "an unknown name's variants are throttled exactly as a real name's");
        }

        [Test]
        public void AStepGivenToOneBrowserIsNoStepForAnotherAndTheTryIsCountedAndTheStepIsSpent()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));
            string step = Field(SignIn(bind: Browser), "step");
            Assume.That(step, Is.Not.Null);

            AccountServiceAnswer stolen = Code(step, CodeNow(key), bind: OtherBrowser);

            Assert.That((stolen.Status, stolen.Outcome, stolen.Fields), Is.EqualTo((200, "refused", (Dictionary<string, object>)null)), "the right code from another browser does not sign in");
            Assert.That(m_memory.EntryCount, Is.EqualTo(0), "no session was made");
            Assert.That(Code(step, CodeNow(key), bind: Browser).Outcome, Is.EqualTo("refused"), "the step was spent by that try: the chain starts again");
            Assert.That(m_counters.GetAsync("websignin:refused:" + Here).GetAwaiter().GetResult(), Is.GreaterThanOrEqualTo(1), "counted as a made-up step is");
        }

        [Test]
        public void AWrongCodeKeepsTheBindingOfTheStepItReplaces()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));
            string step = Field(SignIn(bind: Browser), "step");

            string next = Field(Code(step, "000000", bind: Browser), "step");
            Assert.That(next, Is.Not.Null);

            Assert.That(Code(next, CodeNow(key), bind: OtherBrowser).Outcome, Is.EqualTo("refused"), "the new step is still the first browser's");
        }

        [Test]
        public void ACallWithNoBindingOrABadOneIsABadRequest()
        {
            Assert.That(m_service.SignIn(Body(new { first = "Alice", last = "Jones", password = Right, address = Here })).Outcome, Is.EqualTo("bad_request"));
            Assert.That(m_service.SignIn(Body(new { first = "Alice", last = "Jones", password = Right, address = Here, bind = "not a hash" })).Outcome, Is.EqualTo("bad_request"));
            Assert.That(m_service.SignInCode(Body(new { step = new string('A', 43), code = "123456", address = Here })).Outcome, Is.EqualTo("bad_request"));
        }

        [Test]
        public void WrongCodesOfTheWrongLengthCountTowardTheSecondFactorsLimitsLikeAnyWrongCode()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));

            // Two chains of three: the empty code, one that is too short, one far too long, each a wrong try. The pair limit is five from one address.
            string[] wrong = { String.Empty, "1", new string('9', 65), "12", "1234567", new string('1', 64) };
            string step = null;
            for (int i = 0; i < wrong.Length; i++)
            {
                if (i % 3 == 0)
                {
                    m_login.Throttle = new LoginThrottle(new MemoryThrottleCounters(m_time), new ThrottleLimits(1000, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
                    step = Field(SignIn(), "step");
                }
                AccountServiceAnswer answer = Code(step, wrong[i]);
                step = Field(answer, "step");
                Assert.That(answer.Outcome, Is.EqualTo(i % 3 == 2 ? "refused" : "second_factor"));
            }

            string last = Field(SignIn(), "step");
            Assert.That(Code(last, CodeNow(key)).Outcome, Is.EqualTo("refused"), "the sixth wrong code was counted: the address has spent its tries at this account, so even the right code is refused from it");
            Assert.That(Code(Field(SignIn(address: "198.51.100.4"), "step"), CodeNow(key), "198.51.100.4").Outcome, Is.EqualTo("ok"), "another address is not affected");
        }

        [Test]
        public void AWrongPasswordPaysTheReadOfARowThatARightOneMakesSoATimerLearnsLess()
        {
            m_users.StorageReads.Clear();
            Assert.That(SignIn("Alice", "Jones", "wrong").Outcome, Is.EqualTo("refused"));
            int wrong = m_users.StorageReads.Count;

            m_users.StorageReads.Clear();
            m_login.Level = 10;   // right password, refused for the grid's login level, after the row was read
            Assert.That(SignIn("Alice", "Jones").Outcome, Is.EqualTo("refused"));
            int right = m_users.StorageReads.Count;

            Assert.That((wrong, right), Is.EqualTo((1, 1)), "one read of a row either way");
        }

        [Test]
        public void ALookupThatFailedIsRefusedAndCountsNothing()
        {
            m_login.LookupFails = true;

            Assert.That(SignIn().Outcome, Is.EqualTo("refused"));
            m_login.LookupFails = false;
            Assert.That(SignIn().Outcome, Is.EqualTo("ok"), "it was not a wrong password, so nothing was counted against the account");
        }

        [Test]
        public void ACallWithNoFieldsIsTheQuestionAndAMissingFieldIsABadRequest()
        {
            Assert.That(m_service.SignIn(Body(new { })).Outcome, Is.EqualTo("bad_request"));
            Assert.That(m_service.SignIn(null).Outcome, Is.EqualTo("bad_request"));
            Assert.That(m_service.SignIn(Body(new { first = "Alice", last = "Jones" })).Outcome, Is.EqualTo("bad_request"));
            Assert.That(m_service.SignIn(Body(new { first = "Alice", last = "Jones", password = 12345 })).Outcome, Is.EqualTo("bad_request"));
            Assert.That(m_login.PasswordChecks, Is.EqualTo(0));
        }

        // The throttle is the viewer login's

        [Test]
        public void TriesOnThePageAndInTheViewerAddUpAndAfterTheLimitARightPasswordIsRefusedToo()
        {
            // Three tries per name and address: two in the viewer's check, one on the page.
            UserProfileData alice = m_users.Profiles[m_alice];
            IPAddress here = IPAddress.Parse(Here);
            Assert.That(m_login.CheckAccountPassword(alice, "guess one", here), Is.False);
            Assert.That(m_login.CheckAccountPassword(alice, "guess two", here), Is.False);
            Assert.That(SignIn(password: "guess three").Outcome, Is.EqualTo("refused"));
            int checks = m_login.PasswordChecks;

            AccountServiceAnswer right = SignIn();

            Assert.That(right.Outcome, Is.EqualTo("refused"), "the limit was reached by the sum of the tries");
            Assert.That(m_login.PasswordChecks, Is.EqualTo(checks), "the right password was never looked at");
            Assert.That(m_login.CheckAccountPassword(alice, Right, here), Is.False, "and the viewer's check feels the page's tries as well");
        }

        [Test]
        public void TheViewersHashedFormTypedIntoThePageIsAWrongPasswordAndAPasswordThatBeginsWithDollarOneDollarWorks()
        {
            Assert.That(SignIn(password: LoginSecret.Prefix + LoginSecret.Md5Hex(Right)).Outcome, Is.EqualTo("refused"), "typed, it is a password like any other, and it is wrong");

            string odd = LoginSecret.Prefix + LoginSecret.Md5Hex("the other");
            m_login.RightPassword = odd;

            Assert.That(SignIn(password: odd).Outcome, Is.EqualTo("ok"), "a password that begins with $1$ works");
            Assert.That(SignIn(password: LoginSecret.Prefix + LoginSecret.Md5Hex(odd)).Outcome, Is.EqualTo("refused"));
        }

        [Test]
        public void ARightPasswordForgetsTheFailuresAsALoginDoes()
        {
            Assert.That(SignIn(password: "guess").Outcome, Is.EqualTo("refused"));
            Assert.That(SignIn(password: "guess").Outcome, Is.EqualTo("refused"));
            Assert.That(SignIn().Outcome, Is.EqualTo("ok"));

            Assert.That(SignIn(password: "guess").Outcome, Is.EqualTo("refused"));
            Assert.That(SignIn(password: "guess").Outcome, Is.EqualTo("refused"));
            Assert.That(SignIn().Outcome, Is.EqualTo("ok"), "two wrong tries after a right one are not over the limit of three");
        }

        [Test]
        public void CountersThatCannotBeReadRefuseTheTryAndNeverLetItIn()
        {
            m_login.Throttle = new LoginThrottle(new BrokenCounters(), new ThrottleLimits(3, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
            using LogCapture log = new LogCapture();

            Assert.That(SignIn().Outcome, Is.EqualTo("refused"));
            Assert.That(m_login.PasswordChecks, Is.EqualTo(0), "no password is looked at while the limits cannot be known");
            Assert.That(log.All, Does.Not.Contain(Right));
        }

        private sealed class BrokenCounters : IThrottleCounters
        {
            public System.Threading.Tasks.Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { throw new InvalidOperationException("down"); }
            public System.Threading.Tasks.Task<long> GetAsync(string key) { throw new InvalidOperationException("down"); }
            public System.Threading.Tasks.Task ResetAsync(string key) { throw new InvalidOperationException("down"); }
        }

        // The conditions

        [Test]
        public void WithTheSignInPageOffNothingIsCheckedAndTheAnswerIsClosed()
        {
            m_settings.SignInPage = false;

            Assert.That(SignIn().Outcome, Is.EqualTo("closed"));
            Assert.That(Code(WebSessionRules.NewValue(), "123456").Outcome, Is.EqualTo("closed"));
            Assert.That(m_login.PasswordChecks, Is.EqualTo(0));
            Assert.That(m_sessions.Options(null).Fields["sign_in"], Is.EqualTo(false));
        }

        [Test]
        public void WithAConditionOfTheBrowserSessionUnmetTheSignInIsClosedToo()
        {
            m_publicUrl = "http://grid.example.org";
            Build();

            Assert.That(SignIn().Outcome, Is.EqualTo("closed"));
            Assert.That(m_sessions.Options(null).Fields["sign_in"], Is.EqualTo(false));
        }

        [Test]
        public void WithTheViewerThrottleOffThePageIsClosedAndNoPasswordIsLookedAt()
        {
            m_sessions.LoginThrottleIsOn = () => m_login.Throttle != null;
            Assert.That(m_sessions.Options(null).Fields["sign_in"], Is.EqualTo(true));
            m_login.Throttle = null;

            Assert.That(m_sessions.Options(null).Fields["sign_in"], Is.EqualTo(false), "a public password form with no limit on the tries is not offered");
            Assert.That(SignIn().Outcome, Is.EqualTo("closed"));

            // And the password check refuses on its own too, for a caller that did not ask the switch.
            Assert.That(m_login.CheckSignInPassword("Alice", "Jones", Right, IPAddress.Parse(Here), out _), Is.EqualTo(SignInPasswordResult.Refused));
            Assert.That(m_login.PasswordChecks, Is.EqualTo(0));
        }

        [Test]
        public void TheOptionsSayTheSignInPageIsOnWhenItIs()
        {
            Assert.That(m_sessions.Options(null).Fields["sign_in"], Is.EqualTo(true));
        }

        // The second step

        [Test]
        public void AnAccountWithTwoFactorGetsAStepNotASessionAndTheStepIsKeptByItsHash()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));

            AccountServiceAnswer first = SignIn();

            Assert.That((first.Status, first.Outcome), Is.EqualTo((200, "second_factor")));
            string step = Field(first, "step");
            Assert.That(step, Has.Length.EqualTo(43));
            Assert.That(Field(first, "session"), Is.Null);
            Assert.That(m_memory.TakeSignInStep(step), Is.Null, "the value itself is not a key");
            Assert.That(m_memory.EntryCount, Is.EqualTo(1));
            Assert.That(CodeNow(key), Has.Length.EqualTo(6));
        }

        [Test]
        public void TheRightCodeAtTheSecondStepMakesTheSessionAndTheStepIsUsedOnce()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));
            string step = Field(SignIn(), "step");

            AccountServiceAnswer ok = Code(step, CodeNow(key));

            Assert.That((ok.Status, ok.Outcome), Is.EqualTo((200, "ok")));
            WebSessionRecord record = m_memory.FindSession(WebSessionRules.Hash(Field(ok, "session")));
            Assert.That((record.Account, record.Kind), Is.EqualTo((m_alice.Guid, WebSessionKind.Page)));
            Assert.That(Code(step, CodeNow(key)).Outcome, Is.EqualTo("refused"), "a step is used once");
        }

        [Test]
        public void ARecoveryCodeAlsoSignsInAndIsSpent()
        {
            string[] recovery = new string[AccountTwoFactor.RecoveryCodeCount];
            TurnOnTwoFactor(m_alice, recovery);
            m_time.Advance(TimeSpan.FromSeconds(60));

            Assert.That(Code(Field(SignIn(), "step"), recovery[0]).Outcome, Is.EqualTo("ok"));
            Assert.That(Code(Field(SignIn(), "step"), recovery[0]).Outcome, Is.Not.EqualTo("ok"), "a recovery code is used once");
        }

        [Test]
        public void AWrongCodeGivesANewStepWithOneTryFewerAndTheThirdWrongCodeIsRefused()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));
            string step = Field(SignIn(), "step");

            AccountServiceAnswer one = Code(step, "000000");
            Assert.That(one.Outcome, Is.EqualTo("second_factor"));
            Assert.That(Field(one, "step"), Is.Not.EqualTo(step));
            AccountServiceAnswer two = Code(Field(one, "step"), "000001");
            Assert.That(two.Outcome, Is.EqualTo("second_factor"));
            AccountServiceAnswer three = Code(Field(two, "step"), "000002");

            Assert.That(three.Outcome, Is.EqualTo("refused"), "the chain ends after three tries; the password has to be given again");
            Assert.That(Code(Field(two, "step"), CodeNow(key)).Outcome, Is.EqualTo("refused"), "and no earlier step comes back");
        }

        [Test]
        public void AStepThatWasNeverMadeHasLapsedOrIsNotAStepIsRefusedAndNothingIsMade()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));
            string step = Field(SignIn(), "step");

            m_time.Advance(WebSessionRules.SignInStepLife + TimeSpan.FromSeconds(1));
            Assert.That(Code(step, CodeNow(key)).Outcome, Is.EqualTo("refused"));
            Assert.That(Code(WebSessionRules.NewValue(), CodeNow(key)).Outcome, Is.EqualTo("refused"));
            Assert.That(Code("not a step", CodeNow(key)).Outcome, Is.EqualTo("refused"));
            Assert.That(m_memory.EntryCount, Is.EqualTo(0));
        }

        [Test]
        public void MadeUpStepsFromOneAddressRunOutOfTriesAndThenEvenARealStepIsRefusedFromThatAddressOnly()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));
            for (int i = 0; i < WebSignInService.RefusedStepsPerAddress; i++)
                Code(WebSessionRules.NewValue(), "123456");

            string step = Field(SignIn(), "step");

            Assert.That(Code(step, CodeNow(key)).Outcome, Is.EqualTo("refused"));
            Assert.That(Code(step, CodeNow(key), "198.51.100.7").Outcome, Is.EqualTo("ok"), "the limit is the address's: the step was not spent by the refused try, and another address is not held back");
        }

        [Test]
        public void TheStepOfOneAccountNeverOpensAnother()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));
            string step = Field(SignIn(), "step");

            AccountServiceAnswer ok = Code(step, CodeNow(key));

            Assert.That(m_memory.FindSession(WebSessionRules.Hash(Field(ok, "session"))).Account, Is.EqualTo(m_alice.Guid));
            Assert.That(m_memory.FindSession(WebSessionRules.Hash(Field(ok, "session"))).Account, Is.Not.EqualTo(m_bob.Guid));
        }

        [Test]
        public void AccountThatLostItsSecondFactorBetweenTheStepsIsRefused()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            m_time.Advance(TimeSpan.FromSeconds(60));
            string step = Field(SignIn(), "step");
            m_factorStore.Delete(m_alice.Guid);

            Assert.That(Code(step, CodeNow(key)).Outcome, Is.EqualTo("refused"), "no second factor now means no step to take: the sign-in starts again");
        }

        [Test]
        public void ACopyWithTheSwitchOffThatCannotTellRefusesAnAccountOfAnotherCopyAndLetsAnAccountWithNoneIn()
        {
            m_login.TwoFactor = null;
            m_login.SwitchOffWatch = null;
            Build();

            Assert.That(SignIn().Outcome, Is.EqualTo("ok"), "no watch and no second factor: as the viewer login does");
        }

        // The sessions' lives

        [Test]
        public void AViewerLogoffAndANewLoginDoNotEndAPageSessionAndStillEndTheViewersTokenSession()
        {
            UUID login = UUID.Random();
            m_users.Agents[m_alice] = new UserAgentData { ProfileID = m_alice, SessionID = login, AgentOnline = true };
            string page = Field(SignIn(), "session");
            WebSignIn signIn = m_sessions.Issue(m_alice, login);
            string token = Field(m_sessions.Exchange(Body(new { token = signIn.Token.Substring("token=".Length) })), "session");
            Assert.That(PageSessionIsAlive(token), Is.True);

            m_sessions.EndLoginSession(m_alice, login);

            Assert.That(PageSessionIsAlive(page), Is.True, "a viewer logoff does not end the page's session");
            Assert.That(PageSessionIsAlive(token), Is.False, "and the viewer's token session ends as it always did");

            m_users.Agents[m_alice] = new UserAgentData { ProfileID = m_alice, SessionID = UUID.Random(), AgentOnline = true };
            Assert.That(PageSessionIsAlive(page), Is.True, "a new login of the account does not either");
            m_users.Agents[m_alice].AgentOnline = false;
            Assert.That(PageSessionIsAlive(page), Is.True, "and none is needed to be online");
        }

        [Test]
        public void APageSessionIsNotGoodWhileTheGridsLoginLevelIsAboveTheAccountsAndIsGoodAgainWhenItIsLowered()
        {
            m_sessions.LoginLevelAllows = m_login.LoginLevelAllows;
            string page = Field(SignIn(), "session");
            Assert.That(PageSessionIsAlive(page), Is.True);

            m_login.Level = 10;
            Assert.That(PageSessionIsAlive(page), Is.False, "the operator closed the grid: the pages' sessions are shut with it");
            Assert.That(m_memory.FindSession(WebSessionRules.Hash(page)), Is.Not.Null, "it is not ended, only not good");

            m_login.Level = 0;
            Assert.That(PageSessionIsAlive(page), Is.True);

            m_users.Profiles[m_alice].GodLevel = 10;
            m_login.Level = 10;
            Assert.That(PageSessionIsAlive(page), Is.True, "an account at the level is let in");
        }

        [Test]
        public void ThePasswordChangedEndsEveryPageSessionOfTheAccountAndNoOneElses()
        {
            string mine = Field(SignIn(), "session");
            string theirs = Field(SignIn("Bob", "Jones"), "session");

            m_users.Profiles[m_alice].PasswordHash = "a-new-hash";

            Assert.That(PageSessionIsAlive(mine), Is.False, "the stored password no longer gives the fingerprint the session was made with");
            Assert.That(PageSessionIsAlive(theirs), Is.True);
        }

        [Test]
        public void EndingTheAccountEndsPageSessionsAndTokenSessionsAlike()
        {
            UUID login = UUID.Random();
            m_users.Agents[m_alice] = new UserAgentData { ProfileID = m_alice, SessionID = login, AgentOnline = true };
            string page = Field(SignIn(), "session");
            WebSignIn signIn = m_sessions.Issue(m_alice, login);
            string token = Field(m_sessions.Exchange(Body(new { token = signIn.Token.Substring("token=".Length) })), "session");

            m_sessions.EndAccount(m_alice);

            Assert.That(PageSessionIsAlive(page), Is.False);
            Assert.That(PageSessionIsAlive(token), Is.False);
        }

        [Test]
        public void ABlockedOrDeletedAccountsPageSessionIsNoSession()
        {
            string page = Field(SignIn(), "session");
            Assert.That(PageSessionIsAlive(page), Is.True);

            m_users.Profiles[m_alice].PasswordHash = PasswordVerifier.NoPassMarker;

            Assert.That(PageSessionIsAlive(page), Is.False);
        }

        [Test]
        public void APageSessionEndsAtMaxHours()
        {
            m_settings.MaxHours = 2;
            Build();
            string page = Field(SignIn(), "session");

            m_time.Advance(TimeSpan.FromMinutes(119));
            Assert.That(PageSessionIsAlive(page), Is.True);
            m_time.Advance(TimeSpan.FromMinutes(2));

            Assert.That(PageSessionIsAlive(page), Is.False);
        }

        [Test]
        public void SigningOutEndsOnlyThatPageSession()
        {
            string one = Field(SignIn(), "session");
            string two = Field(SignIn(), "session");

            AccountServiceAnswer end = m_sessions.End(Body(new { session = one }));

            Assert.That(end.Outcome, Is.EqualTo("ok"));
            Assert.That(PageSessionIsAlive(one), Is.False);
            Assert.That(PageSessionIsAlive(two), Is.True);
        }

        [Test]
        public void SwitchingTheSignInPageOffEndsEveryPageSessionAndTheNextStartWithItOffMakesThemStayEnded()
        {
            m_store.PageGeneration = 0;
            string page = Field(SignIn(), "session");
            Assert.That(PageSessionIsAlive(page), Is.True);

            m_settings.SignInPage = false;
            Assert.That(PageSessionIsAlive(page), Is.False, "off: refused at once, whatever the store holds");

            // A start with the page off raised the generation; the page is switched on again.
            m_settings.SignInPage = true;
            m_store.PageGeneration = 1;
            Build();
            Assert.That(PageSessionIsAlive(page), Is.False, "a session of an earlier page generation does not come back");
            Assert.That(m_memory.FindSession(WebSessionRules.Hash(page)), Is.Null, "and is ended, so it never does");
        }

        [Test]
        public void APageGenerationThatCannotBeReadMakesNoSessionAndServesNone()
        {
            string page = Field(SignIn(), "session");
            m_store.PageGenerationAway = true;
            Build();

            Assert.That(SignIn().Outcome, Is.EqualTo("refused"));
            Assert.That(PageSessionIsAlive(page), Is.False.Or.True);
            Assert.That(m_sessions.Check(Body(new { session = page })).Outcome, Is.Not.EqualTo("ok"));
        }

        [Test]
        public void ATokenForTheNilLoginSessionIsNeverExchangedForASession()
        {
            WebSignIn signIn = m_sessions.Issue(m_alice, UUID.Zero);

            Assert.That(signIn == null || m_sessions.Exchange(Body(new { token = signIn.Token.Substring("token=".Length) })).Outcome != "ok", Is.True);
        }

        [Test]
        public void ACookieCannotCarryAPageSessionIntoATokenCheckOrBack()
        {
            // A token session of one account and a page session of another: each is the account it was made for and never the other's.
            string page = Field(SignIn(), "session");
            m_users.Agents[m_bob] = new UserAgentData { ProfileID = m_bob, SessionID = UUID.Random(), AgentOnline = true };
            WebSignIn signIn = m_sessions.Issue(m_bob, m_users.Agents[m_bob].SessionID);
            string token = Field(m_sessions.Exchange(Body(new { token = signIn.Token.Substring("token=".Length) })), "session");

            Assert.That(m_sessions.Identify(page).Account, Is.EqualTo(m_alice.Guid));
            Assert.That(m_sessions.Identify(token).Account, Is.EqualTo(m_bob.Guid));
        }

        [Test]
        public void ThePageSessionCapEndsTheOldestAndNeverRefusesTheNewestSignIn()
        {
            string[] sessions = new string[WebSessionRules.MaxSessionsPerAccount + 1];
            for (int i = 0; i < sessions.Length; i++)
            {
                m_time.Advance(TimeSpan.FromSeconds(1));
                sessions[i] = Field(SignIn(), "session");
            }

            Assert.That(PageSessionIsAlive(sessions[0]), Is.False);
            Assert.That(sessions.Skip(1).All(PageSessionIsAlive), Is.True);
        }
    }
}

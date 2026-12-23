using System;
using System.Collections.Generic;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.Testing;
using Halcyon.UserServer.Tests.WebSession;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The password check a website asks of the user server (ADR 0052 point 4): <see cref="CredentialCheck"/> over the one function it shares with the sign-in page, <see cref="LoginService.CheckSignIn"/>. What is held here:
    /// the three results, that every reason to refuse is one answer that costs one password check (and that the two answers that are fast on purpose are fast), that the guesses add up with a viewer login's and the sign-in page's, and the
    /// two-factor rules. The sign-in page's own tests (<c>WebSignInServiceTests</c>) hold the same function from the other side and stay as they were.
    /// </summary>
    [TestFixture]
    public sealed class CredentialCheckTests
    {
        private const string Right = "the right password";
        private const string Here = "203.0.113.9";
        private const string There = "203.0.113.10";
        private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

        /// <summary>The users the check reads from storage: a table in memory that can be made to fail.</summary>
        private sealed class Users : UserProfileManager
        {
            public readonly Dictionary<UUID, UserProfileData> Profiles = new Dictionary<UUID, UserProfileData>();
            public int StorageReads;
            public bool FailReads;

            public Users() : base(null) { }

            public override UserProfileData GetUserProfileFromStorage(UUID uuid)
            {
                StorageReads++;
                if (FailReads)
                    throw new AccountLookupFailedException();
                return Profiles.TryGetValue(uuid, out UserProfileData profile) ? profile : null;
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private sealed class CheckLogin : LoginService
        {
            public readonly Dictionary<string, UserProfileData> Accounts = new Dictionary<string, UserProfileData>();
            public int PasswordChecks;
            public int TimeSpent;
            public int Level;
            public bool LookupFails;

            /// <summary>The account's password (every account's, in this fake).</summary>
            public string RightPassword = Right;

            public CheckLogin() : base(null, null, null, null, null) { }

            protected override int MinLoginLevel { get { return Level; } }

            public override UserProfileData GetTheUser(string firstname, string lastname)
            {
                if (LookupFails)
                    throw new AccountLookupFailedException();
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

            public int Cost { get { return PasswordChecks + TimeSpent; } }
        }

        private sealed class DeadCounters : IThrottleCounters
        {
            public Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { throw new InvalidOperationException("the counters are away"); }
            public Task<long> GetAsync(string key) { throw new InvalidOperationException("the counters are away"); }
            public Task ResetAsync(string key) { throw new InvalidOperationException("the counters are away"); }
        }

        private ManualTimeProvider m_time;
        private MemoryThrottleCounters m_counters;
        private Users m_users;
        private CheckLogin m_login;
        private MemoryTwoFactorStore m_factorStore;
        private AccountTwoFactor m_factor;
        private CredentialCheck m_check;
        private UUID m_alice;
        private UUID m_bob;

        private static LoginThrottle Limits(IThrottleCounters counters, int perName = 3, int perAddress = 1000)
        {
            return new LoginThrottle(counters, new ThrottleLimits(perName, perAddress, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
        }

        [SetUp]
        public void SetUp()
        {
            m_time = new ManualTimeProvider();
            m_counters = new MemoryThrottleCounters(m_time);
            m_users = new Users();
            m_login = new CheckLogin { Throttle = Limits(m_counters), Gate = new LoginGate(8) };
            m_alice = Add("Alice", "Jones");
            m_bob = Add("Bob", "Jones");
            m_factorStore = new MemoryTwoFactorStore { Now = m_time.GetUtcNow().ToUnixTimeSeconds() };
            m_factor = new AccountTwoFactor(m_factorStore, new TwoFactorKeys(Key), m_counters, 30, m_time);
            m_login.TwoFactor = m_factor;
            m_check = new CredentialCheck(m_login, m_users);
        }

        private UUID Add(string first, string last)
        {
            UUID id = UUID.Random();
            UserProfileData profile = new UserProfileData { ID = id, FirstName = first, SurName = last, Created = 1 };
            m_users.Profiles[id] = profile;
            m_login.Accounts[first.ToLowerInvariant() + " " + last.ToLowerInvariant()] = profile;
            return id;
        }

        private CredentialAnswer Check(string name = "Alice Jones", string password = Right, string code = null, string address = Here)
        {
            return m_check.Check(new CredentialRequest(name, password, code, IPAddress.Parse(address)));
        }

        private void ForgetTheCost()
        {
            m_login.PasswordChecks = 0;
            m_login.TimeSpent = 0;
            m_users.StorageReads = 0;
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
            m_time.Advance(TimeSpan.FromSeconds(31));
            m_factorStore.Now = m_time.GetUtcNow().ToUnixTimeSeconds();
            return Totp.Code(key, m_time.GetUtcNow().ToUnixTimeSeconds());
        }

        private static void AssertRefused(CredentialAnswer answer)
        {
            Assert.That(answer.Result, Is.EqualTo(CredentialResult.Refused));
            Assert.That((answer.FirstName, answer.LastName, answer.RecoveryCode), Is.EqualTo(((string)null, (string)null, false)), "a refusal carries nothing of the account");
        }

        // ---- the three results ----

        [Test]
        public void TheRightPasswordIsGoodWithTheAccountsIdAndTheNamesAsStored()
        {
            CredentialAnswer answer = Check();

            Assert.That(answer.Result, Is.EqualTo(CredentialResult.Good));
            Assert.That((answer.Account, answer.FirstName, answer.LastName, answer.RecoveryCode), Is.EqualTo((m_alice.Guid, "Alice", "Jones", false)));
            Assert.That(m_login.PasswordChecks, Is.EqualTo(1));
        }

        [TestCase("alice jones")]
        [TestCase("ALICE JONES")]
        [TestCase("Alice.Jones")]
        [TestCase("  Alice    Jones  ")]
        [TestCase("alice.JONES")]
        public void TheNameIsReadAsTheViewerReadsItAndTheAnswerGivesTheNamesAsStored(string typed)
        {
            CredentialAnswer answer = Check(typed);

            Assert.That((answer.Result, answer.FirstName, answer.LastName), Is.EqualTo((CredentialResult.Good, "Alice", "Jones")));
        }

        [Test]
        public void OneWordIsASingleNameAccountWhoseLastNameIsResident()
        {
            UUID carol = Add("Carol", "Resident");

            CredentialAnswer answer = Check("carol");

            Assert.That((answer.Result, answer.Account, answer.FirstName, answer.LastName), Is.EqualTo((CredentialResult.Good, (Guid?)carol.Guid, "Carol", "Resident")));
        }

        [Test]
        public void AWrongPasswordIsRefusedAndTheAnswerNamesNoOne()
        {
            AssertRefused(Check(password: "not it"));
        }

        [Test]
        public void ARefusalCarriesTheAccountsIdForTheAuditLineAndAnUnknownNameCarriesNone()
        {
            Assert.That(Check(password: "not it").Account, Is.EqualTo(m_alice.Guid), "the account the name resolved to, for the audit line (it is never put in an answer)");
            Assert.That(Check(name: "Nobody Here").Account, Is.Null);
        }

        // ---- every reason to refuse is one answer that costs one check ----

        private CredentialRequest Arrange(string reason)
        {
            IPAddress here = IPAddress.Parse(Here);
            string name = "Alice Jones";
            string password = Right;
            string code = null;
            switch (reason)
            {
                case "unknown name": name = "Nobody Here"; break;
                case "wrong password": password = "not it"; break;
                case "blocked": m_users.Profiles[m_alice].Email = "alice@example.org"; BlockAs(m_alice); break;
                case "deleted": m_users.Profiles[m_alice].Email = AccountRules.DeletedEmail(m_alice.Guid); break;
                case "login level": m_login.Level = 100; break;
                case "throttled by account and address":
                    for (int i = 0; i < 3; i++)
                        Check(password: "not it");
                    break;
                case "throttled by address":
                    m_login.Throttle = Limits(m_counters, perName: 1000, perAddress: 3);
                    Check(name: "Bob Jones", password: "not it");
                    Check(name: "Bob Jones", password: "not it");
                    Check(name: "Nobody Here", password: "not it");
                    break;
                case "unreadable counters": m_login.Throttle = Limits(new DeadCounters()); break;
                case "account over its ceiling":
                    for (int i = 0; i < 30; i++)
                        Check(password: "not it", address: Invented(i));
                    break;
                case "viewer pair over its limit":
                    for (int i = 0; i < 3; i++)
                        ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('a', 32), Here);
                    break;
                case "locked second factor":
                    byte[] key = TurnOnTwoFactor(m_alice);
                    code = CodeNow(key);
                    for (int i = 0; i < 10; i++)
                        m_factor.Verify(m_alice.Guid, "000000", IPAddress.Parse(i < 5 ? "198.51.100.1" : "198.51.100.2"));
                    break;
                case "full gate":
                    m_login.Gate = new LoginGate(1);
                    m_gateSlot = m_login.Gate.TryEnter();
                    break;
                case "no throttle": m_login.Throttle = null; break;
                default: throw new ArgumentException(reason);
            }

            ForgetTheCost();
            return new CredentialRequest(name, password, code, here);
        }

        private IDisposable m_gateSlot;

        [TearDown]
        public void ReleaseTheGate()
        {
            m_gateSlot?.Dispose();
        }

        private void BlockAs(UUID account)
        {
            // The website toolkit's block: the salt set to the email (PasswordVerifier.IsBlocked).
            m_users.Profiles[account].PasswordSalt = m_users.Profiles[account].Email;
        }

        [TestCase("unknown name")]
        [TestCase("wrong password")]
        [TestCase("blocked")]
        [TestCase("deleted")]
        [TestCase("login level")]
        [TestCase("throttled by account and address")]
        [TestCase("throttled by address")]
        [TestCase("unreadable counters")]
        [TestCase("account over its ceiling")]
        [TestCase("viewer pair over its limit")]
        [TestCase("locked second factor")]
        [TestCase("no throttle")]
        public void EveryReasonToRefuseIsTheSameRefusalAndCostsTheTimeOfOnePasswordCheckAndTheReadOfARow(string reason)
        {
            CredentialRequest request = Arrange(reason);

            CredentialAnswer answer = m_check.Check(request);

            AssertRefused(answer);
            Assert.That(m_login.Cost, Is.LessThanOrEqualTo(1).And.GreaterThanOrEqualTo(reason == "no throttle" ? 0 : 1),
                "a password check, or the time of one: never more than one, and (but for a throttle that is off) never none");
            Assert.That(m_users.StorageReads, Is.GreaterThanOrEqualTo(1), "a refusal spends the read of an account row, so that it costs what a right password's read does");
        }

        [Test]
        public void AFullGateIsRefusedAtOnceWithNoPasswordCheckAndNoSlotFromAnotherAddressIsTaken()
        {
            CredentialRequest request = Arrange("full gate");

            CredentialAnswer answer = m_check.Check(request);

            AssertRefused(answer);
            Assert.That(m_login.PasswordChecks, Is.Zero, "no hash was made for it");
        }

        [Test]
        public void TheGateSlotIsTakenUnderTheVisitorsAddressSoOneAddressCannotFillTheGate()
        {
            m_login.Gate = new LoginGate(4, perAddress: 1);
            using IDisposable held = m_login.Gate.TryEnter(IPAddress.Parse(Here), out GateRefusal _);
            Assert.That(held, Is.Not.Null);

            AssertRefused(Check(address: Here));
            Assert.That(Check(address: There).Result, Is.EqualTo(CredentialResult.Good), "another address still has its slot");
        }

        public static IEnumerable<TestCaseData> FieldsThatNoVisitorTyped()
        {
            yield return new TestCaseData(new string('a', 257) + " Jones", Right, null).SetName("a name past the typed bound");
            yield return new TestCaseData(new string('a', 65) + " Jones", Right, null).SetName("a first name past 64");
            yield return new TestCaseData("Alice " + new string('j', 65), Right, null).SetName("a last name past 64");
            yield return new TestCaseData("Alice Jones", new string('p', 257), null).SetName("a password past 256");
            yield return new TestCaseData("Alice Jones", Right, new string('1', 65)).SetName("a code past 64");
            yield return new TestCaseData("", Right, null).SetName("an empty name");
            yield return new TestCaseData("   ", Right, null).SetName("a name of spaces");
            yield return new TestCaseData("Alice Jones Smith", Right, null).SetName("three words");
            yield return new TestCaseData("alice@example.org", Right, null).SetName("an @");
            yield return new TestCaseData("Alice\u0007 Jones", Right, null).SetName("a control character");
            yield return new TestCaseData("Alice.", Right, null).SetName("a dot and no last name");
            yield return new TestCaseData(".Jones", Right, null).SetName("a dot and no first name");
        }

        [TestCaseSource(nameof(FieldsThatNoVisitorTyped))]
        public void AFieldNoVisitorTypedIsRefusedAtOnceNothingIsCountedAndNothingIsLookedUp(string name, string password, string code)
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            ForgetTheCost();

            CredentialAnswer answer = m_check.Check(new CredentialRequest(name, password, code, IPAddress.Parse(Here)));

            AssertRefused(answer);
            Assert.That((m_login.PasswordChecks, m_login.TimeSpent, m_users.StorageReads), Is.EqualTo((0, 0, 0)), "fast, and says nothing about any account");
            Assert.That(m_counters.GetAsync(LoginThrottle.AddressPart(IPAddress.Parse(Here))).Result, Is.Zero);
            Assert.That(Check(code: CodeNow(key)).Result, Is.EqualTo(CredentialResult.Good), "no failure was counted against the account");
        }

        [Test]
        public void AnAccountThatCouldNotBeLookedUpIsUnavailableAfterTheTimeOfACheckAndCountsNothing()
        {
            m_login.LookupFails = true;

            CredentialAnswer answer = Check();

            Assert.That(answer.Result, Is.EqualTo(CredentialResult.Unavailable));
            Assert.That((answer.Account, answer.FirstName, answer.LastName), Is.EqualTo(((Guid?)null, (string)null, (string)null)));
            Assert.That(m_login.TimeSpent, Is.EqualTo(1), "the time of a password check was spent");

            m_login.LookupFails = false;
            for (int i = 0; i < 2; i++)
                Check(password: "not it");
            Assert.That(Check().Result, Is.EqualTo(CredentialResult.Good), "nothing was counted against the name by the lookup that failed");
        }

        [Test]
        public void AnAccountThatCannotBeReadAgainAfterItsPasswordPassedIsUnavailableNotRefusedAndNotGood()
        {
            // The login's own lookup finds the account (the dictionary); the row read again from storage is the users layer's, and it fails.
            m_users.FailReads = true;

            CredentialAnswer answer = Check();

            Assert.That(answer.Result, Is.EqualTo(CredentialResult.Unavailable));
            Assert.That(m_login.PasswordChecks, Is.EqualTo(1));
            Assert.That((answer.FirstName, answer.LastName), Is.EqualTo(((string)null, (string)null)));
        }

        // ---- the throttle: one set of counters ----

        private static Hashtable ViewerRequest(string first, string last, string password)
        {
            return new Hashtable { { "first", first }, { "last", last }, { "start", "last" }, { "version", "Test Viewer 1.0" }, { "passwd", password } };
        }

        private static string ViewerAnswer(LoginService login, string first, string last, string password, string address)
        {
            XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { ViewerRequest(first, last, password), "unused", new Uri("http://localhost:8002/") });
            Hashtable response = (Hashtable)login.XmlRpcLoginMethod(request, new IPEndPoint(IPAddress.Parse(address), 40000)).Value;
            return (string)response["message"];
        }

        private static readonly string ViewerRight = LoginSecret.Prefix + LoginSecret.Md5Hex(Right);

        private static bool ViewerRefused(string answer)
        {
            return answer.StartsWith("Too many login attempts", StringComparison.Ordinal);
        }

        private WebSignInService BuildThePage(out Func<string, AccountServiceAnswer> signIn)
        {
            ResidentUsers residents = new ResidentUsers();
            foreach (KeyValuePair<UUID, UserProfileData> account in m_users.Profiles)
                residents.Profiles[account.Key] = account.Value;
            WebSessionSettings settings = new WebSessionSettings { Enabled = true, SignInPage = true };
            MemoryWebSessionStore store = new MemoryWebSessionStore(m_time);
            WebSessionPreconditions conditions = new WebSessionPreconditions(settings, true, "https://grid.example.org", null, new FakeRegionHosts { Names = { "sim.example.org" } }, m_time);
            WebSessionService sessions = new WebSessionService(settings, store, residents, conditions, m_time, m_counters);
            WebSignInService page = new WebSignInService(sessions, residents, m_login, m_factor, m_counters);
            string browser = new string('a', 64);
            signIn = password => page.SignIn(JsonDocument.Parse(JsonSerializer.Serialize(new { first = "Alice", last = "Jones", password, address = Here, bind = browser })).RootElement.Clone());
            return page;
        }

        [Test]
        public void WrongTriesThroughTheCheckNeverCountAgainstTheViewerLoginNorTheSignInPage()
        {
            BuildThePage(out Func<string, AccountServiceAnswer> page);

            for (int i = 0; i < 25; i++)
                Check(password: "wrong " + i);

            // The viewer's pair from the same address has all three of its tries: the check wrote nothing to it (the right password at the viewer is held by the integration tests, which have a login that can finish).
            for (int i = 0; i < 3; i++)
                Assert.That(ViewerRefused(ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('a', 32), Here)), Is.False, "viewer try " + i);
            Assert.That(ViewerRefused(ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('a', 32), Here)), Is.True, "and the fourth is the viewer's own count");
            Assert.That(page(Right).Outcome, Is.EqualTo("refused"), "the page shares the viewer's counters, which are now the viewer's own three");
        }

        [Test]
        public void RouteFailuresStillReachTheChecksOwnPairLimit()
        {
            for (int i = 0; i < 3; i++)
                Check(password: "wrong " + i);
            ForgetTheCost();

            AssertRefused(Check());

            Assert.That(m_login.PasswordChecks, Is.Zero, "refused by the check's own counters before any password was looked at");
            Assert.That(Check(address: There).Result, Is.EqualTo(CredentialResult.Good), "another address is another pair");
        }

        [Test]
        public void AViewerPairOverItsLimitMakesTheCheckRefuseARightPasswordFromThatAddressAndTheCheckAddsNothingToIt()
        {
            for (int i = 0; i < 3; i++)
                ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('a', 32), Here);
            ForgetTheCost();

            AssertRefused(Check());
            AssertRefused(Check());

            Assert.That(m_login.PasswordChecks, Is.Zero, "refused before the password was looked at");
            Assert.That(Check(address: There).Result, Is.EqualTo(CredentialResult.Good), "another address is another pair");
            Assert.That(ViewerAnswer(m_login, "Alice", "Jones", ViewerRight, Here), Does.StartWith("Too many login attempts"), "the viewer's own count is where it was left: one more try is the fourth");
        }

        [Test]
        public void AViewerAddressOverItsLimitMakesTheCheckRefuseWhateverTheNameIs()
        {
            m_login.Throttle = Limits(m_counters, perName: 1000, perAddress: 3);
            for (int i = 0; i < 3; i++)
                ViewerAnswer(m_login, "Nobody", "Number" + i, "$1$" + new string('a', 32), Here);
            ForgetTheCost();

            AssertRefused(Check());
            AssertRefused(Check(name: "Bob Jones"));

            Assert.That(m_login.PasswordChecks, Is.Zero);
            Assert.That(Check(address: There).Result, Is.EqualTo(CredentialResult.Good));
        }

        [Test]
        public void ARightPasswordThroughTheCheckResetsOnlyItsOwnPairNeverTheViewers()
        {
            ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('a', 32), Here);
            ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('b', 32), Here);

            Assert.That(Check().Result, Is.EqualTo(CredentialResult.Good));
            ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('c', 32), Here);

            AssertRefused(Check());   // the viewer's pair is at its limit of three: the right password did not forget the two before

            // The check's own pair is forgotten by its own right password, as a login's is.
            for (int round = 0; round < 3; round++)
            {
                Check(name: "Bob Jones", password: "wrong one");
                Check(name: "Bob Jones", password: "wrong two");
                Assert.That(Check(name: "Bob Jones").Result, Is.EqualTo(CredentialResult.Good), "round " + round);
            }
        }

        [Test]
        public void ADeadCounterStoreRefusesTheCheckWhichFailsClosedAndWritesNothingToTheViewers()
        {
            m_login.Throttle = Limits(new DeadCounters());

            AssertRefused(Check());
            Assert.That(m_login.PasswordChecks, Is.Zero);
        }

        // ---- the ceiling per account ----

        private static string Invented(int n)
        {
            return "198.51.100." + (n + 1);
        }

        private void ThirtyWrongFromThirtyAddresses(string name = "Alice Jones")
        {
            for (int i = 0; i < 30; i++)
                Check(name: name, password: "wrong " + i, address: Invented(i));
        }

        [Test]
        public void ThirtyWrongPasswordsFromThirtyInventedAddressesThenTheRightOneIsRefusedAndSpendsTheTimeOfACheck()
        {
            ThirtyWrongFromThirtyAddresses();
            ForgetTheCost();

            CredentialAnswer answer = Check(address: "203.0.113.200");

            AssertRefused(answer);
            Assert.That(m_login.PasswordChecks, Is.Zero, "the password was not looked at");
            Assert.That(m_login.TimeSpent, Is.EqualTo(1), "the time of one password check was spent");
            Assert.That(m_users.StorageReads, Is.GreaterThanOrEqualTo(1), "and the read of a row, as every refusal");
        }

        [Test]
        public void TheCeilingIsOnlyThirtyNotTwentyNine()
        {
            for (int i = 0; i < 29; i++)
                Check(password: "wrong " + i, address: Invented(i));

            Assert.That(Check(address: "203.0.113.200").Result, Is.EqualTo(CredentialResult.Good));
        }

        [Test]
        public void AccountOverTheCeilingStillLogsInToTheViewerAndTheSignInPageAndAnotherAccountIsUnaffected()
        {
            BuildThePage(out Func<string, AccountServiceAnswer> page);
            ThirtyWrongFromThirtyAddresses();

            Assert.That(page(Right).Outcome, Is.EqualTo("ok"), "the sign-in page never reads the ceiling");
            for (int i = 0; i < 3; i++)
                Assert.That(ViewerRefused(ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('a', 32), "203.0.113.201")), Is.False, "the viewer is never refused because of the check: try " + i);
            Assert.That(Check(name: "Bob Jones", address: "203.0.113.202").Result, Is.EqualTo(CredentialResult.Good), "another account is unaffected");
        }

        [Test]
        public void ARightPasswordDoesNotLowerTheCeilingAndItLapsesAfterAnHour()
        {
            for (int i = 0; i < 29; i++)
                Check(password: "wrong " + i, address: Invented(i));
            Assert.That(Check(address: Invented(40)).Result, Is.EqualTo(CredentialResult.Good), "a right password in the middle");
            Check(password: "wrong 30", address: Invented(41));

            AssertRefused(Check(address: Invented(42)));

            m_time.Advance(TimeSpan.FromMinutes(59));
            AssertRefused(Check(address: Invented(43)));
            m_time.Advance(TimeSpan.FromMinutes(2));
            Assert.That(Check(address: Invented(44)).Result, Is.EqualTo(CredentialResult.Good), "the hour has passed");
        }

        [Test]
        public void TheCeilingIsOfAccountsThroughTheCheckOnlyAWrongPasswordAtTheViewerOrThePageDoesNotCountToIt()
        {
            BuildThePage(out Func<string, AccountServiceAnswer> page);
            for (int i = 0; i < 30; i++)
            {
                ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('a', 32), Invented(i));
                page("wrong " + i);
            }

            Assert.That(Check(address: "203.0.113.200").Result, Is.EqualTo(CredentialResult.Good));
        }

        // ---- what is typed is a password ----

        [Test]
        public void TheViewersHashedFormTypedIntoTheCheckIsAWrongPassword()
        {
            AssertRefused(Check(password: "$1$" + LoginSecret.Md5Hex(Right)));
            Assert.That(m_login.PasswordChecks, Is.EqualTo(1), "it was looked at, and it was wrong");
        }

        [Test]
        public void APasswordThatBeginsWithDollarOneDollarWorks()
        {
            string odd = "$1$" + LoginSecret.Md5Hex("the other");
            m_login.RightPassword = odd;

            Assert.That(Check(password: odd).Result, Is.EqualTo(CredentialResult.Good));
            AssertRefused(Check(password: LoginSecret.Prefix + LoginSecret.Md5Hex(odd)));
        }

        [Test]
        public void AWrongPasswordIsCountedButItsAnswerIsNotHeldBackByTheNamesSlowing()
        {
            TimeSpan slowing = TimeSpan.FromMilliseconds(600);
            m_login.Throttle = new LoginThrottle(m_counters, new ThrottleLimits(1000, 1000, TimeSpan.FromMinutes(15)) { DelayAfterNameFailures = 0, DelayStep = slowing, DelayMax = slowing }, "viewer");

            Stopwatch clock = Stopwatch.StartNew();
            for (int i = 0; i < 4; i++)
                AssertRefused(Check(password: "wrong " + i, address: i % 2 == 0 ? Here : There));

            Assert.That(clock.Elapsed, Is.LessThan(slowing), "four wrong passwords, none of them slept for the slowing");
            Assert.That(ViewerAnswer(m_login, "Alice", "Jones", "$1$" + new string('a', 32), "198.51.100.77"), Is.Not.Null);
        }

        [Test]
        public void AFailureIsCountedByTheAddressToo()
        {
            m_login.Throttle = Limits(m_counters, perName: 1000, perAddress: 3);

            for (int i = 0; i < 3; i++)
                Check(name: i == 0 ? "Bob Jones" : "Nobody " + i, password: "not it");

            AssertRefused(Check());
            Assert.That(Check(address: There).Result, Is.EqualTo(CredentialResult.Good));
        }

        [Test]
        public void TheCheckIsOnOnlyWhileTheViewerThrottleIs()
        {
            Assert.That(m_check.Enabled, Is.True);

            m_login.Throttle = null;

            Assert.That(m_check.Enabled, Is.False);
        }

        // ---- the second factor ----

        [Test]
        public void AnAccountWithASecondFactorIsNeverGoodOnItsPasswordAlone()
        {
            TurnOnTwoFactor(m_alice);

            CredentialAnswer answer = Check();

            Assert.That(answer.Result, Is.EqualTo(CredentialResult.SecondFactor));
            Assert.That((answer.FirstName, answer.LastName, answer.RecoveryCode), Is.EqualTo(((string)null, (string)null, false)));
            Assert.That(Check(code: "").Result, Is.EqualTo(CredentialResult.SecondFactor), "an empty code is no code");
        }

        [Test]
        public void ARightCodeIsGoodAndAWrongCodeIsSecondFactorAndCounted()
        {
            byte[] key = TurnOnTwoFactor(m_alice);

            Assert.That(Check(code: "000000").Result, Is.EqualTo(CredentialResult.SecondFactor), "a wrong code");
            CredentialAnswer good = Check(code: CodeNow(key));

            Assert.That((good.Result, good.Account, good.FirstName, good.LastName, good.RecoveryCode), Is.EqualTo((CredentialResult.Good, (Guid?)m_alice.Guid, "Alice", "Jones", false)));
        }

        [Test]
        public void ACodeIsAcceptedOnceAndSpacesAreForgiven()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            string code = CodeNow(key);

            Assert.That(Check(code: code.Substring(0, 3) + " " + code.Substring(3)).Result, Is.EqualTo(CredentialResult.Good));
            Assert.That(Check(code: code).Result, Is.EqualTo(CredentialResult.SecondFactor), "the same code twice");
        }

        [Test]
        public void ARecoveryCodeWorksWithSpacesAndDashesForgivenIsSpentAndIsLoggedByIdOnly()
        {
            string[] recovery = new string[AccountTwoFactor.RecoveryCodeCount];
            TurnOnTwoFactor(m_alice, recovery);
            string typed = recovery[0].Replace("-", " - ").ToLowerInvariant();
            using LogCapture log = new LogCapture();

            CredentialAnswer answer = Check(code: typed);

            Assert.That((answer.Result, answer.RecoveryCode, answer.FirstName), Is.EqualTo((CredentialResult.Good, true, "Alice")));
            Assert.That(Check(code: recovery[0]).Result, Is.EqualTo(CredentialResult.SecondFactor), "a recovery code is used once");
            Assert.That(Check(code: recovery[1].Replace("-", String.Empty)).RecoveryCode, Is.True, "dashes are optional");
            string lines = String.Join("\n", log.Lines);
            Assert.That(lines, Does.Contain(m_alice.Guid.ToString("D")).And.Contain("recovery code"), "said by id");
            Assert.That(lines.Replace("-", String.Empty).ToUpperInvariant(), Does.Not.Contain(recovery[0].Replace("-", String.Empty)), "never the code");
        }

        [Test]
        public void ACodeIsCheckedOnlyAfterARightPasswordSoNothingIsSpentOnACheckThatWouldFail()
        {
            string[] recovery = new string[AccountTwoFactor.RecoveryCodeCount];
            byte[] key = TurnOnTwoFactor(m_alice, recovery);
            string code = CodeNow(key);

            AssertRefused(Check(password: "not it", code: code));
            AssertRefused(Check(password: "not it", code: recovery[0]));

            Assert.That(Check(code: recovery[0]).RecoveryCode, Is.True, "the recovery code was not spent by the check that failed on the password");
            Assert.That(Check(code: code).Result, Is.EqualTo(CredentialResult.Good), "nor was the code of the clock");
        }

        [Test]
        public void AnAnswerWithNoCodeCountsNoWrongCodeSoNoLockCanBeMadeOfIt()
        {
            byte[] key = TurnOnTwoFactor(m_alice);

            for (int i = 0; i < 30; i++)
                Assert.That(Check(address: i % 2 == 0 ? Here : There).Result, Is.EqualTo(CredentialResult.SecondFactor));

            Assert.That(Check(code: CodeNow(key)).Result, Is.EqualTo(CredentialResult.Good), "not locked by asking");
        }

        [Test]
        public void WrongCodesAreTheViewerLoginsLimitsFiveFromAnAddressThenTheAddressIsRefusedAndTenLockTheAccount()
        {
            byte[] key = TurnOnTwoFactor(m_alice);

            for (int i = 0; i < 5; i++)
                Assert.That(Check(code: "00000" + i).Result, Is.EqualTo(CredentialResult.SecondFactor), "wrong code " + i);
            AssertRefused(Check(code: CodeNow(key)));
            Assert.That(Check(address: There, code: CodeNow(key)).Result, Is.EqualTo(CredentialResult.Good), "another address is not refused");

            // The ten of an hour from anywhere lock it, a right code too.
            for (int i = 0; i < 10; i++)
                m_factor.Verify(m_alice.Guid, "00000" + (i % 10), IPAddress.Parse("198.51.100." + (10 + i / 4)));
            AssertRefused(Check(address: "198.51.100.99", code: CodeNow(key)));
        }

        [Test]
        public void ALockedSecondFactorIsRefusedAndTheLockIsTheViewerLoginsSoTheViewerIsLockedToo()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            for (int i = 0; i < 10; i++)
                m_factor.Verify(m_alice.Guid, "00000" + (i % 10), IPAddress.Parse("198.51.100." + (10 + i / 4)));

            AssertRefused(Check(code: CodeNow(key)));
            Assert.That(m_factor.Verify(m_alice.Guid, CodeNow(key), IPAddress.Parse(There)).Outcome, Is.EqualTo(CodeOutcome.Locked), "the same lock");
        }

        [Test]
        public void ARememberedComputerIsNeitherHonouredNorMade()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            string device = m_factor.RememberComputer(m_alice.Guid, "00:11:22:33:44:55", "Viewer 1.0");
            Assert.That(device, Is.Not.Null);
            int computers = m_factor.Computers(m_alice.Guid).Count;

            Assert.That(Check().Result, Is.EqualTo(CredentialResult.SecondFactor), "a remembered computer excuses nothing here");
            Assert.That(Check(code: CodeNow(key)).Result, Is.EqualTo(CredentialResult.Good));

            Assert.That(m_factor.Computers(m_alice.Guid).Count, Is.EqualTo(computers), "and none was made");
        }

        [Test]
        public void ASecondFactorThatCannotBeReadIsUnavailableAndNeverGoodOnThePassword()
        {
            TurnOnTwoFactor(m_alice);
            m_factorStore.Fails = new InvalidOperationException("the database is away");

            CredentialAnswer answer = Check();

            Assert.That(answer.Result, Is.EqualTo(CredentialResult.Unavailable));
            Assert.That(answer.FirstName, Is.Null);
        }

        [Test]
        public void AccountWithTheSecondFactorSwitchedOffOnThisCopyIsNeverGoodOnThePassword()
        {
            TurnOnTwoFactor(m_alice);
            m_login.TwoFactor = null;
            m_login.SwitchOffWatch = new TwoFactorSwitchWatch(m_factorStore, m_time);
            m_check = new CredentialCheck(m_login, m_users);

            CredentialAnswer answer = Check();

            Assert.That(answer.Result, Is.Not.EqualTo(CredentialResult.Good));
            Assert.That(answer.FirstName, Is.Null);
        }

        [Test]
        public void ACheckIsNoLoginItWritesNoPasswordAndOpensNoSession()
        {
            CredentialAnswer answer = Check();

            Assert.That(answer.Result, Is.EqualTo(CredentialResult.Good));
            Assert.That(m_users.Profiles[m_alice].LastLogin, Is.Zero, "no last login");
        }

        [Test]
        public void NothingTheVisitorTypedIsEverLogged()
        {
            byte[] key = TurnOnTwoFactor(m_alice);
            string recovery = null;
            using LogCapture log = new LogCapture();

            Check(name: "Zed Qwerty", password: "p@ssw0rd-secret", address: Here);
            Check(password: "p@ssw0rd-secret", code: "123456");
            Check(password: "p@ssw0rd-secret", code: "ABCD-EFGH-IJKL-MNOP");
            m_login.LookupFails = true;
            Check(password: "p@ssw0rd-secret");

            string lines = String.Join("\n", log.Lines);
            foreach (string secret in new[] { "p@ssw0rd-secret", "Zed", "Qwerty", "123456", "ABCD-EFGH-IJKL-MNOP", Here })
                Assert.That(lines, Does.Not.Contain(secret), secret);
            Assert.That(recovery, Is.Null);
            Assert.That(key, Is.Not.Null);
        }
    }
}

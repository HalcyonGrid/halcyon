using System;
using System.Collections.Generic;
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
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// Who a resident call is for, and that the password was asked again (ADR 0051 decision 11, brief 123 item C4 stage 3, review M2 of item C1). The account service's resident calls
    /// (<c>account/invites</c>, <c>account/terms</c>, <c>account/password</c>) trust nothing in the body about who the resident is: the account is the one the <b>session value</b> belongs to,
    /// as <c>session/check</c> says it, and a change also checks the resident's password, through the login throttle.
    /// </summary>
    [TestFixture]
    public sealed class AccountCallerTests
    {
        private ResidentRig m_rig;
        private UUID m_alice;
        private UUID m_bob;

        [SetUp]
        public void SetUp()
        {
            m_rig = new ResidentRig();
            m_alice = m_rig.Add("Alice", "Jones");
            m_bob = m_rig.Add("Bob", "Jones");
        }

        private static JsonElement Json(object body)
        {
            return JsonDocument.Parse(JsonSerializer.Serialize(body)).RootElement.Clone();
        }

        [Test]
        public void TheAccountIsTheOneTheSessionBelongsToWhateverTheBodyNames()
        {
            JsonElement body = m_rig.Body(m_alice, "make", new { user_id = m_bob.ToString(), account = m_bob.ToString(), userId = m_bob.ToString(), id = m_bob.ToString(), target = m_bob.ToString() });

            AccountServiceAnswer refusal = m_rig.Caller.Identify(body, out ResidentSession resident);

            Assert.That(refusal, Is.Null);
            Assert.That(resident.Account, Is.EqualTo(m_alice.Guid), "Alice's session, so Alice, however many ways the body names Bob");
            Assert.That(resident.Profile.FirstName, Is.EqualTo("Alice"));
        }

        [Test]
        public void ASessionThatIsNotThereIsNoSessionAndSoAreOneThatIsEndedAndOneWhoseLoginSessionIsGone()
        {
            string alice = m_rig.SessionOf(m_alice);
            string bob = m_rig.SessionOf(m_bob);
            m_rig.Sessions.End(Json(new { session = alice }));
            m_rig.Users.Agents[m_bob].AgentOnline = false;

            foreach (string session in new[] { alice, bob, WebSessionRules.NewValue() })
            {
                AccountServiceAnswer refusal = m_rig.Caller.Identify(Json(new { action = "list", session }), out ResidentSession resident);

                Assert.That((refusal.Status, refusal.Outcome), Is.EqualTo((200, "no_session")));
                Assert.That(resident, Is.Null);
            }
        }

        [TestCase("{\"action\":\"list\"}")]
        [TestCase("{\"action\":\"list\",\"session\":null}")]
        [TestCase("{\"action\":\"list\",\"session\":5}")]
        [TestCase("{\"action\":\"list\",\"session\":[\"x\"]}")]
        public void ACallWithNoSessionValueAtAllIsABadRequestAndTheUserIdIsNotASubstitute(string text)
        {
            JsonElement body = JsonDocument.Parse(text).RootElement.Clone();

            AccountServiceAnswer refusal = m_rig.Caller.Identify(body, out ResidentSession resident);

            Assert.That((refusal.Status, refusal.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(resident, Is.Null);
        }

        [TestCase("")]
        [TestCase("short")]
        [TestCase("not a session value, with spaces and far too long to be one of ours.")]
        public void ASessionValueOfTheWrongShapeIsNoSession(string session)
        {
            AccountServiceAnswer refusal = m_rig.Caller.Identify(Json(new { action = "list", session, user_id = m_alice.ToString() }), out ResidentSession resident);

            Assert.That(refusal.Outcome, Is.EqualTo("no_session"));
            Assert.That(resident, Is.Null);
        }

        [Test]
        public void TheRightPasswordLetsTheChangeThroughAndTheAddressIsTheCallers()
        {
            m_rig.Caller.Identify(m_rig.Body(m_alice, "make", address: "198.51.100.7"), out ResidentSession resident);

            AccountServiceAnswer refusal = m_rig.Caller.AskAgain(m_rig.Body(m_alice, "make", address: "198.51.100.7"), resident);

            Assert.That(refusal, Is.Null);
            (UUID account, string password, IPAddress address) = m_rig.PasswordChecks.Single();
            Assert.That((account, password, address), Is.EqualTo((m_alice, ResidentRig.RightPassword, IPAddress.Parse("198.51.100.7"))));
        }

        [Test]
        public void AWrongPasswordAnEmptyOneAndAMissingOneAreAllRefusedAndOnlyTheFirstAndTheLastWereChecked()
        {
            m_rig.Caller.Identify(m_rig.Body(m_alice, "make"), out ResidentSession resident);

            AccountServiceAnswer wrong = m_rig.Caller.AskAgain(m_rig.Body(m_alice, "make", password: "guess"), resident);
            AccountServiceAnswer empty = m_rig.Caller.AskAgain(m_rig.Body(m_alice, "make", password: ""), resident);
            AccountServiceAnswer missing = m_rig.Caller.AskAgain(m_rig.Body(m_alice, "make", password: null), resident);

            Assert.That((wrong.Status, wrong.Outcome), Is.EqualTo((200, "bad_password")));
            Assert.That((empty.Status, empty.Outcome), Is.EqualTo((200, "bad_password")), "a password that cannot be right costs no check");
            Assert.That((missing.Status, missing.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(m_rig.PasswordChecks.Select(c => c.Password), Is.EqualTo(new[] { "guess" }));
        }

        [Test]
        public void ABadOrMissingAddressIsCountedAsNoAddressAtAllSoItIsNoWayPastTheLimit()
        {
            m_rig.Caller.Identify(m_rig.Body(m_alice, "make"), out ResidentSession resident);

            m_rig.Caller.AskAgain(m_rig.Body(m_alice, "make", address: "not an address"), resident);
            m_rig.Caller.AskAgain(m_rig.Body(m_alice, "make", address: null), resident);

            Assert.That(m_rig.PasswordChecks.Select(c => c.Address), Is.EqualTo(new[] { IPAddress.None, IPAddress.None }));
        }

        [Test]
        public void ThePasswordIsNeverInAnAnswer()
        {
            m_rig.Caller.Identify(m_rig.Body(m_alice, "make"), out ResidentSession resident);

            AccountServiceAnswer wrong = m_rig.Caller.AskAgain(m_rig.Body(m_alice, "make", password: "guess-0123"), resident);

            Assert.That(System.Text.Encoding.UTF8.GetString(wrong.ToUtf8()), Does.Not.Contain("guess-0123"));
        }
    }

    /// <summary>
    /// The password asked again goes through the login's own gate and throttle (ADR 0051 decision 11.3): <see cref="LoginService.CheckAccountPassword"/> counts a try by the account and by the address before the
    /// password is looked at, so the page is no new place to guess a password, and a try over a limit is refused whatever the password is.
    /// </summary>
    [TestFixture]
    public sealed class AccountPasswordThrottleTests
    {
        private string m_directory;
        private string m_savedDirectory;

        private sealed class PageLogin : LoginService
        {
            public bool PasswordAccepted;
            public int PasswordChecks;
            public int TimeSpent;

            public PageLogin() : base(null, null, null, null, null) { }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }

            public override bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
            {
                PasswordChecks++;
                outcome = PasswordAccepted ? PasswordOutcome.Accepted : PasswordOutcome.Rejected;
                return PasswordAccepted;
            }

            protected override void SpendTheTimeOfACheck() { TimeSpent++; }
        }

        [SetUp]
        public void SetUp()
        {
            m_savedDirectory = System.IO.Directory.GetCurrentDirectory();
            m_directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halcyon-account-password-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(m_directory);
            System.IO.Directory.SetCurrentDirectory(m_directory);
        }

        [TearDown]
        public void TearDown()
        {
            System.IO.Directory.SetCurrentDirectory(m_savedDirectory);
            try { System.IO.Directory.Delete(m_directory, true); } catch (System.IO.IOException) { }
        }

        private static UserProfileData Profile()
        {
            return new UserProfileData { ID = UUID.Random(), FirstName = "Page", SurName = "Tester" };
        }

        private static LoginThrottle Limit(int perPair, int perAddress = 1000)
        {
            return new LoginThrottle(new MemoryThrottleCounters(), new ThrottleLimits(perPair, perAddress, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
        }

        [Test]
        public void ATryPastTheLimitIsRefusedBeforeItsPasswordIsCheckedSoARightPasswordIsRefusedToo()
        {
            PageLogin login = new PageLogin { Throttle = Limit(2) };
            UserProfileData account = Profile();
            IPAddress address = IPAddress.Parse("203.0.113.5");

            Assert.That(login.CheckAccountPassword(account, "guess one", address), Is.False);
            Assert.That(login.CheckAccountPassword(account, "guess two", address), Is.False);
            login.PasswordAccepted = true;
            bool right = login.CheckAccountPassword(account, "the right one", address);

            Assert.That(right, Is.False, "over the limit, the right password is refused too");
            Assert.That(login.PasswordChecks, Is.EqualTo(2), "and it was never looked at");
        }

        [Test]
        public void TheCountIsThePerAccountOnesOfTheLoginSoAGuessOnThePageAndOneInTheViewerAddUp()
        {
            LoginThrottle shared = Limit(2);
            PageLogin login = new PageLogin { Throttle = shared };
            UserProfileData account = Profile();

            Assert.That(login.CheckAccountPassword(account, "guess", IPAddress.Parse("203.0.113.5")), Is.False);
            Assert.That(login.CheckAccountPassword(account, "guess", IPAddress.Parse("203.0.113.5")), Is.False);
            login.PasswordAccepted = true;

            Assert.That(login.CheckAccountPassword(account, "right", IPAddress.Parse("203.0.113.5")), Is.False, "this address is out of tries at that account");
            Assert.That(login.CheckAccountPassword(account, "right", IPAddress.Parse("192.0.2.80")), Is.True, "the owner's own address is not");
        }

        [Test]
        public void ARightPasswordWithinTheLimitIsAcceptedAndForgetsTheFailures()
        {
            PageLogin login = new PageLogin { Throttle = Limit(2) };
            UserProfileData account = Profile();
            IPAddress address = IPAddress.Parse("203.0.113.5");

            login.CheckAccountPassword(account, "guess", address);
            login.PasswordAccepted = true;
            Assert.That(login.CheckAccountPassword(account, "right", address), Is.True);
            login.PasswordAccepted = false;

            Assert.That(login.CheckAccountPassword(account, "guess", address), Is.False);
            Assert.That(login.PasswordChecks, Is.EqualTo(3), "the success cleared the count, so the next guess was checked, not refused");
        }

        [Test]
        public void WhenTheGateIsFullThePasswordIsRefusedUnlookedAt()
        {
            PageLogin login = new PageLogin { Throttle = Limit(100), Gate = new LoginGate(1) };
            login.PasswordAccepted = true;
            using (login.Gate.TryEnter(IPAddress.Parse("198.51.100.1"), out _))
            {
                Assert.That(login.CheckAccountPassword(Profile(), "right", IPAddress.Parse("203.0.113.5")), Is.False);
            }

            Assert.That(login.PasswordChecks, Is.EqualTo(0));
        }

        [Test]
        public void AnAddressWithNoTruthInItIsCountedUnderNoAddress()
        {
            PageLogin login = new PageLogin { Throttle = Limit(100, perAddress: 1) };

            login.PasswordAccepted = false;
            Assert.That(login.CheckAccountPassword(Profile(), "guess", IPAddress.None), Is.False);
            login.PasswordAccepted = true;
            Assert.That(login.CheckAccountPassword(Profile(), "right", IPAddress.None), Is.False, "every caller with no address shares one count, so the limit of one is spent");
            Assert.That(login.PasswordChecks, Is.EqualTo(1), "and the second try was refused before its password was looked at");
        }

        private sealed class AwayCounters : IThrottleCounters
        {
            public Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { throw new InvalidOperationException("the counter store is away"); }
            public Task<long> GetAsync(string key) { throw new InvalidOperationException("the counter store is away"); }
            public Task ResetAsync(string key) { throw new InvalidOperationException("the counter store is away"); }
        }

        [Test]
        public void WithTheCounterStoreAwayThePasswordAskedAgainIsRefusedUnlookedAtAndSaidOnce()
        {
            PageLogin login = new PageLogin { Throttle = new LoginThrottle(new AwayCounters(), new ThrottleLimits(20, 120, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer") };
            login.PasswordAccepted = true;
            using LogCapture log = new LogCapture();

            Assert.That(login.CheckAccountPassword(Profile(), "right", IPAddress.Parse("203.0.113.5")), Is.False, "a counter that cannot be read is no licence to guess: review L4 of item C4");
            Assert.That(login.CheckAccountPassword(Profile(), "right", IPAddress.Parse("203.0.113.5")), Is.False);

            Assert.That(login.PasswordChecks, Is.EqualTo(0), "the password was never looked at");
            Assert.That(log.Lines.Count(l => l.Contains("[LOGIN]") && l.Contains("password check")), Is.EqualTo(1), "said once, not for every try");
        }

        [Test]
        public void WithTheViewerThrottleOffThePasswordAskedAgainHasNoLimitAtAll()
        {
            PageLogin login = new PageLogin { Throttle = null };
            UserProfileData account = Profile();

            for (int i = 0; i < 50; i++)
                Assert.That(login.CheckAccountPassword(account, "guess " + i, IPAddress.Parse("203.0.113.5")), Is.False);

            Assert.That(login.PasswordChecks, Is.EqualTo(50), "[Security] throttle_viewer_logins = false removes this limit too (docs/security.md says so)");
        }

        [Test]
        public void TheFailuresOnThePageAreCappedPerAccountWhateverTheAddressesAreAndARightPasswordIsRefusedPastTheCap()
        {
            PageLogin login = new PageLogin { Throttle = Limit(5) };
            UserProfileData account = Profile();

            int cap = login.Throttle.Limits.PageFailuresPerAccount;
            Assert.That(cap, Is.EqualTo(10), "twice the pair limit");
            for (int i = 0; i < cap; i++)
                Assert.That(login.CheckAccountPassword(account, "guess", IPAddress.Parse("203.0.113." + (10 + i))), Is.False, "ten addresses, one failure each: no pair is over its limit");
            login.PasswordAccepted = true;

            Assert.That(login.CheckAccountPassword(account, "right", IPAddress.Parse("203.0.113.99")), Is.False, "the eleventh address is refused: the account's own page failures are at the cap");
            Assert.That(login.PasswordChecks, Is.EqualTo(cap), "and its password was never looked at");
            Assert.That(login.CheckAccountPassword(Profile(), "right", IPAddress.Parse("203.0.113.99")), Is.True, "another account is not affected");
        }

        [Test]
        public void ARightPasswordOnThePageForgetsTheAccountsPageFailures()
        {
            PageLogin login = new PageLogin { Throttle = Limit(5) };
            UserProfileData account = Profile();
            for (int i = 0; i < 9; i++)
                login.CheckAccountPassword(account, "guess", IPAddress.Parse("203.0.113." + (10 + i)));
            login.PasswordAccepted = true;
            Assert.That(login.CheckAccountPassword(account, "right", IPAddress.Parse("203.0.113.50")), Is.True);
            login.PasswordAccepted = false;

            for (int i = 0; i < 9; i++)
                login.CheckAccountPassword(account, "guess", IPAddress.Parse("203.0.113." + (60 + i)));
            login.PasswordAccepted = true;

            Assert.That(login.CheckAccountPassword(account, "right", IPAddress.Parse("203.0.113.70")), Is.True, "the count began again after the right password");
        }

        [Test]
        public void FailuresOfTheViewerLoginDoNotCountAgainstThePageCap()
        {
            LoginThrottle throttle = Limit(5);
            PageLogin login = new PageLogin { Throttle = throttle };
            UserProfileData account = Profile();
            for (int i = 0; i < 20; i++)
                throttle.FailedAsync(LoginSubject.ForAccount(account.ID.Guid), IPAddress.Parse("203.0.113." + (10 + i))).GetAwaiter().GetResult();
            login.PasswordAccepted = true;

            Assert.That(login.CheckAccountPassword(account, "right", IPAddress.Parse("198.51.100.4")), Is.True, "a stranger guessing at the viewer login cannot lock the resident out of the page");
        }
    }
}

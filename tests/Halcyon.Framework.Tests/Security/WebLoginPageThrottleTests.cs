using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Net;
using Halcyon.Data;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests.Security
{
    /// <summary>
    /// The user server's old <c>/login</c> page (<see cref="LoginService.ProcessHTMLLogin"/>, brief 123 item C3 stage 0, ADR 0051 "Found in passing"): its password check goes through the same
    /// <see cref="LoginThrottle"/> as the viewer's XML-RPC login, before any password is checked, counted by the account and the address the handler resolved. A throttled try is answered as a wrong
    /// password is, after the same work. The page's address is the one the handler resolved (<c>headers["remote_addr"]</c>), never a header the visitor sends.
    /// </summary>
    [TestFixture]
    public class WebLoginPageThrottleTests
    {
        private string m_directory;
        private string m_savedDirectory;

        /// <summary>A login service with no user store: the account, the password check, the check's time and the key's storage are the test's to watch.</summary>
        private sealed class PageLogin : LoginService
        {
            public UserProfileData Account;
            public bool PasswordAccepted;
            public int PasswordChecks;
            public int TimeSpent;
            public readonly List<(UUID Account, UUID Key)> Keys = new List<(UUID, UUID)>();

            public PageLogin() : base(null, null, null, null, null) { }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }

            public override UserProfileData GetTheUser(string firstname, string lastname) { return Account; }

            public override bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
            {
                PasswordChecks++;
                outcome = PasswordAccepted ? PasswordOutcome.Accepted : PasswordOutcome.Rejected;
                return PasswordAccepted;
            }

            protected override void SpendTheTimeOfACheck() { TimeSpent++; }

            protected override void StoreWebLoginKey(UUID account, UUID key) { Keys.Add((account, key)); }
        }

        [SetUp]
        public void SetUp()
        {
            m_savedDirectory = Directory.GetCurrentDirectory();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-web-login-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            Directory.SetCurrentDirectory(m_directory);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.SetCurrentDirectory(m_savedDirectory);
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private static UserProfileData Profile()
        {
            return new UserProfileData { ID = UUID.Random(), FirstName = "Web", SurName = "Tester" };
        }

        private static LoginThrottle Limit(int perPair, int perAddress = 1000, IThrottleCounters counters = null)
        {
            return new LoginThrottle(counters ?? new MemoryThrottleCounters(), new ThrottleLimits(perPair, perAddress, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
        }

        /// <summary>What the handler gives the page: the query's keys, and the headers with the address it resolved.</summary>
        private static Hashtable Page(string remote = "192.0.2.10:40000", string first = "Web", string last = "Tester", string password = "a password")
        {
            Hashtable headers = new Hashtable();
            if (remote != null)
                headers["remote_addr"] = remote;
            return new Hashtable
            {
                ["show_login_form"] = "TRUE", ["username"] = first, ["lastname"] = last, ["password"] = password, ["headers"] = headers,
            };
        }

        private static string Answer(Hashtable response)
        {
            Assert.That(response["int_response_code"], Is.EqualTo(200));
            return (string)response["str_response_string"];
        }

        private static bool IsAKey(string answer)
        {
            return UUID.TryParse(answer, out UUID key) && key != UUID.Zero;
        }

        [Test]
        public void ATryPastTheLimitIsRefusedBeforeItsPasswordIsCheckedWhateverItIsAndAnswersAsAWrongPasswordDoes()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(2) };

            string wrong = Answer(login.ProcessHTMLLogin(Page()));
            login.ProcessHTMLLogin(Page());
            Assert.That(login.PasswordChecks, Is.EqualTo(2));
            Assert.That(login.TimeSpent, Is.EqualTo(0), "a wrong password costs a check, and nothing more");

            login.PasswordAccepted = true;
            string throttled = Answer(login.ProcessHTMLLogin(Page()));

            Assert.That(login.PasswordChecks, Is.EqualTo(2), "the right password is never looked at");
            Assert.That(login.Keys, Is.Empty, "and no key is made");
            Assert.That(IsAKey(throttled), Is.False);
            Assert.That(throttled, Is.EqualTo(wrong), "the answer is a wrong password's, to the letter");
            Assert.That(login.TimeSpent, Is.EqualTo(1), "after the time of a check, so that the time says nothing");
        }

        [Test]
        public void TheCountIsPerAddressSoTheOwnersAddressIsNotTouched()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(1) };

            login.ProcessHTMLLogin(Page("203.0.113.5:1000"));
            login.PasswordAccepted = true;
            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page("203.0.113.5:1001")))), Is.False, "the attacker's address is out of tries at that name");
            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page("192.0.2.77:1000")))), Is.True, "the owner's address is not");
        }

        [Test]
        public void TheCountIsPerAccountSoAnotherSpellingOfTheNameIsTheSameCount()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(2) };
            string address = "203.0.113.5:1000";

            login.ProcessHTMLLogin(Page(address, "Web", "Tester"));
            login.ProcessHTMLLogin(Page(address, "web", "TESTER"));
            login.PasswordAccepted = true;

            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page(address, "WEB", "tester")))), Is.False);
            Assert.That(login.PasswordChecks, Is.EqualTo(2));
        }

        [Test]
        public void AnAddressOverItsLimitIsRefusedWhateverTheName()
        {
            PageLogin login = new PageLogin { Throttle = Limit(100, perAddress: 2) };

            login.Account = Profile();
            login.ProcessHTMLLogin(Page(first: "One"));
            login.Account = Profile();
            login.ProcessHTMLLogin(Page(first: "Two"));
            login.Account = Profile();
            login.PasswordAccepted = true;

            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page(first: "Three")))), Is.False);
            Assert.That(login.PasswordChecks, Is.EqualTo(2));
        }

        [Test]
        public void ANameThatIsNoAccountIsAnsweredAsAWrongPasswordAfterTheTimeOfACheck()
        {
            PageLogin login = new PageLogin { Account = null, Throttle = Limit(1) };

            string first = Answer(login.ProcessHTMLLogin(Page()));
            Assert.That(login.TimeSpent, Is.EqualTo(1), "no account: the time of a check is spent instead of one");
            string second = Answer(login.ProcessHTMLLogin(Page()));

            Assert.That(second, Is.EqualTo(first));
            Assert.That(login.TimeSpent, Is.EqualTo(2), "throttled or not, the same");
            Assert.That(login.PasswordChecks, Is.EqualTo(0));
        }

        [Test]
        public void ARightPasswordWithinTheLimitGetsAKeyAndForgetsThePairsCount()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(2) };

            login.ProcessHTMLLogin(Page());
            login.PasswordAccepted = true;
            string answer = Answer(login.ProcessHTMLLogin(Page()));

            Assert.That(IsAKey(answer), Is.True);
            Assert.That(login.Keys, Has.Count.EqualTo(1));
            Assert.That(login.Keys[0].Account, Is.EqualTo(login.Account.ID));
            Assert.That(login.Keys[0].Key.ToString(), Is.EqualTo(answer));

            login.PasswordAccepted = false;
            login.ProcessHTMLLogin(Page());
            login.ProcessHTMLLogin(Page());
            login.PasswordAccepted = true;
            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page()))), Is.False, "two failures since the success: at the limit again");
        }

        [Test]
        public void ThePageAndTheViewersLoginShareTheSameCounts()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(1) };
            login.ProcessHTMLLogin(Page("192.0.2.10:40000"));

            Hashtable data = new Hashtable { { "first", "Web" }, { "last", "Tester" }, { "passwd", "$1$secret" }, { "start", "last" }, { "version", "Test Viewer 1.0" } };
            XmlRpcRequest request = new XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") });
            XmlRpcResponse viewer = login.XmlRpcLoginMethod(request, new IPEndPoint(IPAddress.Parse("192.0.2.10"), 40001));

            Assert.That(((Hashtable)viewer.Value)["message"] as string, Does.StartWith("Too many login attempts"), "the viewer's login from that address is already counted");
            Assert.That(login.PasswordChecks, Is.EqualTo(1), "only the page's first try was checked");
        }

        [Test]
        public void ThePagesAddressIsTheOneTheHandlerResolvedAnIPv6OneByItsSixtyFourth()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(1) };

            login.ProcessHTMLLogin(Page("[2001:db8:1:2:aaaa::7]:40000"));
            login.PasswordAccepted = true;

            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page("[2001:db8:1:2:bbbb::9]:40001")))), Is.False, "the same /64");
            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page("[2001:db8:1:3::1]:40001")))), Is.True, "another /64");
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not an address")]
        public void APageWithNoUsableAddressIsCountedTogetherNotWaveredThrough(string remote)
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(1) };

            login.ProcessHTMLLogin(Page(remote));
            login.PasswordAccepted = true;

            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page(remote)))), Is.False);
            Assert.That(login.PasswordChecks, Is.EqualTo(1));
        }

        [Test]
        public void APageWithNoHeadersAtAllIsNotWaveredThroughEither()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(1) };
            Hashtable bare = Page();
            bare.Remove("headers");

            login.ProcessHTMLLogin(bare);
            login.PasswordAccepted = true;

            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(bare))), Is.False);
        }

        [Test]
        public void AForwardedForHeaderTheVisitorSendsChangesNothing()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(1) };
            Hashtable first = Page("203.0.113.5:1000");
            ((Hashtable)first["headers"])["X-Forwarded-For"] = "198.51.100.1";
            Hashtable second = Page("203.0.113.5:1001");
            ((Hashtable)second["headers"])["X-Forwarded-For"] = "198.51.100.2";

            login.ProcessHTMLLogin(first);
            login.PasswordAccepted = true;

            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(second))), Is.False);
        }

        [Test]
        public void APageThePasswordGateTurnsAwayIsAnsweredAsAWrongPasswordAndNothingIsChecked()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(100), Gate = new LoginGate(1, 1) };
            login.PasswordAccepted = true;

            using (login.Gate.TryEnter(IPAddress.Parse("192.0.2.200"), out _))
            {
                string answer = Answer(login.ProcessHTMLLogin(Page("192.0.2.10:40000")));

                Assert.That(IsAKey(answer), Is.False);
                Assert.That(login.PasswordChecks, Is.EqualTo(0));
            }

            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page("192.0.2.10:40000")))), Is.True, "and the slot is given back: the next try is checked");
            Assert.That(login.Gate.InUse, Is.EqualTo(0));
        }

        [Test]
        public void WithTheThrottleSwitchedOffThePageIsAsItWas()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = null };

            for (int i = 0; i < 50; i++)
                login.ProcessHTMLLogin(Page());
            login.PasswordAccepted = true;

            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page()))), Is.True);
            Assert.That(login.PasswordChecks, Is.EqualTo(51));
        }

        [Test]
        public void ACounterStoreThatIsAwayLetsThePageGoAheadAndTheLogSaysNothingOfTheAccount()
        {
            PageLogin login = new PageLogin { Account = Profile(), ThrottleTimeout = TimeSpan.FromMilliseconds(100) };
            login.Throttle = Limit(1, counters: new ThrowingCounters());
            login.PasswordAccepted = true;

            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page()))), Is.True, "fails open, as the viewer's login does");
        }

        private sealed class ThrowingCounters : IThrottleCounters
        {
            public System.Threading.Tasks.Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { throw new InvalidOperationException("the token store is away"); }
            public System.Threading.Tasks.Task<long> GetAsync(string key) { throw new InvalidOperationException("the token store is away"); }
            public System.Threading.Tasks.Task ResetAsync(string key) { throw new InvalidOperationException("the token store is away"); }
        }

        [Test]
        public void TheFormWithoutAPostIsUntouchedByTheThrottle()
        {
            PageLogin login = new PageLogin { Account = Profile(), Throttle = Limit(1) };
            Hashtable formOnly = Page();
            formOnly.Remove("show_login_form");

            for (int i = 0; i < 5; i++)
                Assert.That(Answer(login.ProcessHTMLLogin(formOnly)), Does.Contain("<form"));

            Assert.That(login.PasswordChecks, Is.EqualTo(0));
            login.PasswordAccepted = true;
            Assert.That(IsAKey(Answer(login.ProcessHTMLLogin(Page()))), Is.True, "showing the form counted nothing");
        }
    }
}

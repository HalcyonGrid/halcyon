using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using Halcyon.Data;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;
using XmlRpcCore;

namespace Halcyon.Framework.Tests.Terms
{
    /// <summary>
    /// The terms at login (ADR 0051 decisions 8 and 13, brief 123 item C2), through <see cref="LoginService.XmlRpcLoginMethod"/> with a fake store. Asked once the password has passed and the login level has let the
    /// account in, and <b>before the former session is ended</b> and any agent is made; an acceptance is recorded (via 2) when the login goes on, in front of the end of the former session; a wrong password with
    /// <c>agree_to_tos</c> true records nothing. The login service here has no user store behind it and the request carries no viewer address, so a login that passes the check ends in an <see cref="InvalidCastException"/> where the agent
    /// is made (<c>CreateAgent</c>: after the former session was ended): the tests read that as "went on".
    /// </summary>
    [TestFixture]
    public sealed class LoginTermsTests
    {
        private static readonly IPEndPoint Home = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 40000);

        private string m_directory;
        private string m_savedDirectory;
        private MemoryTermsStore m_store;
        private string m_version;
        private List<string> m_events;
        private MetricCollector<long> m_attempts;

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

        [SetUp]
        public void SetUp()
        {
            m_savedDirectory = Directory.GetCurrentDirectory();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-login-terms-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            Directory.SetCurrentDirectory(m_directory);

            m_store = new MemoryTermsStore();
            m_version = "2026-12-09";
            m_events = new List<string>();
            m_attempts = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.login.attempts");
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
                FirstName = "Terms",
                SurName = "Tester",
                GodLevel = 0,
                CurrentAgent = online ? new UserAgentData { SessionID = UUID.Random(), AgentOnline = true } : null,
            };
        }

        private TestLogin Login(string[] require, UserProfileData account = null, string address = "http://grid.example/terms", string message = null)
        {
            Users users = new Users(note =>
            {
                // What was in the store when the former session ended: the acceptance has to be in it already.
                m_events.Add(note + " (" + m_store.Recorded.Count + " recorded)");
            });
            account = account ?? Profile(online: true);
            users.Stored = account;
            TestLogin login = new TestLogin(users) { Account = account };
            if (require != null)
                login.Terms = new AccountTerms(m_store, require, () => m_version, address, message);
            return login;
        }

        private static XmlRpcRequest Request(object agree = null, bool withAgree = true, string password = "$1$secret")
        {
            Hashtable data = new Hashtable { { "first", "Terms" }, { "last", "Tester" }, { "start", "last" }, { "version", "Test Viewer 1.0" }, { "passwd", password } };
            if (withAgree)
                data["agree_to_tos"] = agree;
            return new XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") });
        }

        private static Hashtable Fields(XmlRpcResponse response)
        {
            return (Hashtable)response.Value;
        }

        /// <summary>True when the login went on past the terms: it ended the former session and then needed a user store it does not have.</summary>
        private static bool WentOn(TestLogin login, XmlRpcRequest request)
        {
            try
            {
                login.XmlRpcLoginMethod(request, Home);
                return false;
            }
            catch (InvalidCastException)
            {
                // CreateAgent reads the viewer's address from the request, which this one does not carry: the login got there.
                return true;
            }
        }

        private List<string> Outcomes()
        {
            return m_attempts.GetMeasurementSnapshot().Select(m => (string)m.Tags["halcyon.outcome"]).ToList();
        }

        // Asked

        [TestCase(null)]
        [TestCase(false)]
        [TestCase("false")]
        [TestCase("0")]
        [TestCase("")]
        [TestCase("no")]
        [TestCase(0)]
        public void WithLoginRequiredAnAccountThatNeverAcceptedIsAnsweredTosWhateverFalseOrNothingTheViewerSent(object agree)
        {
            TestLogin login = Login(new[] { "login" });

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(agree, withAgree: agree != null), Home));

            Assert.That((string)answer["login"], Is.EqualTo("false"));
            Assert.That((string)answer["reason"], Is.EqualTo("tos"));
            Assert.That((string)answer["message"], Is.EqualTo("http://grid.example/terms"));
            Assert.That(Outcomes(), Is.EqualTo(new[] { "terms_required" }));
        }

        [Test]
        public void ATosAnswerEndsNoSessionMakesNoAgentAndRecordsNothing()
        {
            TestLogin login = Login(new[] { "login" });

            login.XmlRpcLoginMethod(Request(false), Home);

            Assert.That(m_events, Is.Empty, "the former session is not ended and the profile is not read again: " + String.Join("; ", m_events));
            Assert.That(m_store.Count, Is.EqualTo(0));
            Assert.That(m_store.Recorded, Is.Empty);
        }

        [Test]
        public void TheMessageOnAnHttpsGridCarriesTheFragmentTheViewerNeeds()
        {
            TestLogin login = Login(new[] { "login" }, address: "https://grid.example/terms");

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(false), Home));

            Assert.That((string)answer["message"], Is.EqualTo("https://grid.example/terms#http://"));
        }

        [Test]
        public void TheOperatorsLoginMessageReplacesIt()
        {
            TestLogin login = Login(new[] { "login" }, message: "Accept the house rules.");

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(false), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("tos"));
            Assert.That((string)answer["message"], Is.EqualTo("Accept the house rules."));
        }

        // Accepted

        [TestCase(true)]
        [TestCase("true")]
        [TestCase("True")]
        [TestCase(" TRUE ")]
        [TestCase("1")]
        [TestCase("yes")]
        [TestCase(1)]
        [TestCase(1L)]
        public void WithAgreeToTosTrueInAnySpellingTheLoginGoesOnAndTheAcceptanceIsRecordedViaLoginBeforeTheFormerSessionEnds(object agree)
        {
            TestLogin login = Login(new[] { "login" });

            Assert.That(WentOn(login, Request(agree)), Is.True);

            Assert.That(m_store.Recorded.Select(r => (r.Version, r.Via)), Is.EqualTo(new[] { ("2026-12-09", 2) }), "one row, via 2");
            Assert.That(m_events.Count, Is.GreaterThan(0));
            Assert.That(m_events[0], Is.EqualTo("profile read again (1 recorded)"), "recorded before the session logic touches the account: " + String.Join("; ", m_events));
            Assert.That(m_events, Does.Contain("former session ended (1 recorded)"));
        }

        [Test]
        public void ARightPasswordWithAgreeToTosMakesExactlyOneRowAndAnotherLoginAsksNothing()
        {
            Guid id = Guid.NewGuid();
            UserProfileData account = Profile(online: true);
            account.ID = new UUID(id);
            TestLogin login = Login(new[] { "login" }, account);

            Assert.That(WentOn(login, Request(true)), Is.True);
            m_store.Recorded.Clear();
            Assert.That(WentOn(login, Request(null, withAgree: false)), Is.True, "accepted: not asked, and the login went on");

            Assert.That(m_store.Count, Is.EqualTo(1));
            Assert.That(m_store.Recorded, Is.Empty, "an account that has accepted is not written again");
        }

        [Test]
        public void AWrongPasswordWithAgreeToTosRecordsNothingAndIsTheUsualRefusalNotTos()
        {
            TestLogin login = Login(new[] { "login" });
            login.PasswordAccepted = false;

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(true), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("key"));
            Assert.That((string)answer["message"], Does.Contain("Could not authenticate"));
            Assert.That(m_store.Recorded, Is.Empty);
            Assert.That(m_store.Reads, Is.EqualTo(0), "the password is judged first; the terms are not even looked at");
            Assert.That(Outcomes(), Is.EqualTo(new[] { "bad_credentials" }));
        }

        [Test]
        public void AnAccountThatAcceptedTheCurrentVersionIsNotAskedAndTheLoginGoesOn()
        {
            Guid id = Guid.NewGuid();
            m_store.Record(id, "2026-12-09", 1);
            UserProfileData account = Profile(online: true);
            account.ID = new UUID(id);

            Assert.That(WentOn(Login(new[] { "login" }, account), Request(false)), Is.True);
        }

        [Test]
        public void AfterTheVersionChangesTheSameAccountIsAskedAgainAndTheOldRowStays()
        {
            Guid id = Guid.NewGuid();
            m_store.Record(id, "2026-12-09", 1);
            UserProfileData account = Profile(online: true);
            account.ID = new UUID(id);
            TestLogin login = Login(new[] { "login" }, account);

            m_version = "2027-01-01";
            Hashtable asked = Fields(login.XmlRpcLoginMethod(Request(false), Home));
            Assert.That((string)asked["reason"], Is.EqualTo("tos"));

            Assert.That(WentOn(login, Request(true)), Is.True);
            Assert.That(m_store.List(id).Select(a => a.Version), Is.EquivalentTo(new[] { "2026-12-09", "2027-01-01" }));
        }

        // Off

        [Test]
        public void WithNoTermsSetUpTheLoginIsWhatItWasAndNeverTouchesTheStore()
        {
            TestLogin login = Login(null);

            Assert.That(WentOn(login, Request(false)), Is.True, "no terms: a false agree_to_tos asks nothing");
            Assert.That(WentOn(Login(null), Request(null, withAgree: false)), Is.True);

            Assert.That(m_store.Reads, Is.EqualTo(0));
            Assert.That(m_store.Recorded, Is.Empty);
        }

        [Test]
        public void RequireSignupAloneAsksNothingAtLogin()
        {
            TestLogin login = Login(new[] { "signup" });

            Assert.That(WentOn(login, Request(false)), Is.True);

            Assert.That(m_store.Reads, Is.EqualTo(0));
            Assert.That(m_store.Recorded, Is.Empty);
        }

        // Order

        [Test]
        public void TheLoginLevelComesBeforeTheTerms()
        {
            TestLogin login = Login(new[] { "login" });
            login.MinimumLevel = 5;

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(false), Home));

            Assert.That((string)answer["reason"], Is.EqualTo("presence"), "logins are restricted: said before the terms are");
            Assert.That(Outcomes(), Is.EqualTo(new[] { "blocked" }));
            Assert.That(m_store.Reads, Is.EqualTo(0));
        }

        // A store that fails

        [Test]
        public void AStoreThatCannotAnswerRefusesTheLoginAndLetsNoOneBy()
        {
            TestLogin login = Login(new[] { "login" });
            m_store.Fails = new InvalidOperationException("the database is away");

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(true), Home));

            Assert.That((string)answer["login"], Is.EqualTo("false"));
            Assert.That((string)answer["message"], Does.Not.Contain("database is away"));
            Assert.That(m_events, Is.Empty, "no session was touched");
            Assert.That(Outcomes(), Is.EqualTo(new[] { "error" }));
        }

        [Test]
        public void AnAcceptanceThatCannotBeStoredRefusesTheLoginBeforeAnySessionIsTouched()
        {
            TestLogin login = Login(new[] { "login" });
            m_store.FailsOnRecord = new InvalidOperationException("the database is away");

            Hashtable answer = Fields(login.XmlRpcLoginMethod(Request(true), Home));

            Assert.That((string)answer["login"], Is.EqualTo("false"));
            Assert.That(m_events, Is.Empty);
            Assert.That(Outcomes(), Is.EqualTo(new[] { "error" }));
        }
    }
}

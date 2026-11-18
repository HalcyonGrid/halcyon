using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.Security;
using Halcyon.Simulator.Tests.Metrics;
using LibreMetaverse;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Framework.Communications.Services;
using XmlRpcCore;

namespace Halcyon.Framework.Tests.Metrics
{
    /// <summary>
    /// The login's instruments (ADR 0038, docs/metrics.md, brief 45 stage B): a login refused for each outcome that does not need a
    /// grid behind it, counted and timed under that outcome and no other. The outcomes that need a user store, an inventory service
    /// and a region (success, inventory failed, no region) are not unit-tested here: the success path is what every viewer login in the
    /// integration tests goes through, and the container test of brief 45 stage C reads <c>halcyon_login_attempts_total{outcome="success"}</c>.
    /// </summary>
    [TestFixture]
    public class LoginMetricsTests
    {
        private string m_directory;
        private string m_savedDirectory;
        private MetricCollector<long> m_attempts;
        private MetricCollector<double> m_durations;

        /// <summary>A login service with no user store: the account and the password check are the test's to give.</summary>
        private sealed class TestLogin : LoginService
        {
            public UserProfileData Account;
            public PasswordOutcome PasswordResult = PasswordOutcome.Rejected;
            public bool PasswordAccepted;
            public ManualResetEventSlim HoldPasswordCheck;
            public ManualResetEventSlim InPasswordCheck = new ManualResetEventSlim();

            public TestLogin() : base(null, null, null, null, null) { }

            public int MinimumLevel { set { m_minLoginLevel = value; } }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }

            public override UserProfileData GetTheUser(string firstname, string lastname) { return Account; }

            public override bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
            {
                InPasswordCheck.Set();
                HoldPasswordCheck?.Wait(TimeSpan.FromSeconds(10));
                outcome = PasswordResult;
                return PasswordAccepted;
            }
        }

        [SetUp]
        public void SetUp()
        {
            // The login reads bans.txt and badviewers.txt from the working directory: a directory of the test's own.
            m_savedDirectory = Directory.GetCurrentDirectory();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-login-metrics-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            Directory.SetCurrentDirectory(m_directory);

            m_attempts = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.login.attempts");
            m_durations = new MetricCollector<double>(null, LoginMetrics.MeterName, "halcyon.login.duration");
        }

        [TearDown]
        public void TearDown()
        {
            m_attempts.Dispose();
            m_durations.Dispose();
            Directory.SetCurrentDirectory(m_savedDirectory);
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private static readonly IPEndPoint Home = new IPEndPoint(IPAddress.Parse("192.0.2.10"), 40000);

        private static XmlRpcRequest Request(string first = "Metrics", string last = "Tester", bool withPassword = true, string version = "Test Viewer 1.0")
        {
            Hashtable data = new Hashtable { { "first", first }, { "last", last }, { "start", "last" }, { "version", version } };
            if (withPassword)
                data["passwd"] = "$1$secret";
            return new XmlRpcRequest("login_to_simulator", new ArrayList { data, "unused", new Uri("http://localhost:8002/") });
        }

        private static UserProfileData Profile()
        {
            return new UserProfileData { ID = UUID.Random(), FirstName = "Metrics", SurName = "Tester", GodLevel = 0 };
        }

        private List<string> Outcomes()
        {
            return m_attempts.GetMeasurementSnapshot().Select(m => (string)m.Tags["halcyon.outcome"]).ToList();
        }

        private void AssertOneAttempt(string outcome)
        {
            Assert.That(Outcomes(), Is.EqualTo(new[] { outcome }), "attempts");
            CollectedMeasurement<long> attempt = m_attempts.GetMeasurementSnapshot().Single();
            Assert.That(attempt.Value, Is.EqualTo(1));
            Assert.That(attempt.Tags.Keys, Is.EquivalentTo(new[] { "halcyon.outcome" }));

            CollectedMeasurement<double> duration = m_durations.GetMeasurementSnapshot().Single();
            Assert.That((string)duration.Tags["halcyon.outcome"], Is.EqualTo(outcome));
            Assert.That(duration.Value, Is.GreaterThanOrEqualTo(0).And.LessThan(30));
        }


        /// <summary>A listener on a meter whose every measurement callback throws, as a faulty exporter or test listener could.</summary>
        private static System.Diagnostics.Metrics.MeterListener ThrowingListener(string meterName)
        {
            System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == meterName)
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => throw new InvalidOperationException("a faulty listener"));
            listener.SetMeasurementEventCallback<double>((instrument, value, tags, state) => throw new InvalidOperationException("a faulty listener"));
            listener.SetMeasurementEventCallback<int>((instrument, value, tags, state) => throw new InvalidOperationException("a faulty listener"));
            listener.Start();
            return listener;
        }

        [Test]
        public void AFaultyMetricsListenerNeitherReplacesALoginsAnswerNorFailsALogout()
        {
            using System.Diagnostics.Metrics.MeterListener listener = ThrowingListener(LoginMetrics.MeterName);

            XmlRpcResponse answer = null;
            Assert.DoesNotThrow(() => answer = new TestLogin().XmlRpcLoginMethod(Request(withPassword: false), Home));
            Assert.That(answer, Is.Not.Null);
            Assert.DoesNotThrow(() => new NoUsers().LogOffUser(UUID.Random(), UUID.Zero, 0, Vector3.Zero, Vector3.Zero));
        }

        [Test]
        public void ARequestWithoutAPasswordIsABadRequest()
        {
            new TestLogin().XmlRpcLoginMethod(Request(withPassword: false), Home);

            AssertOneAttempt("bad_request");
        }

        [Test]
        public void AnAddressOnTheBanListIsBanned()
        {
            File.WriteAllText("bans.txt", "192.0.2.\n");

            new TestLogin().XmlRpcLoginMethod(Request(), Home);

            AssertOneAttempt("ip_banned");
        }

        [Test]
        public void AViewerOnTheBlacklistIsBlocked()
        {
            File.WriteAllText("badviewers.txt", "Bad Viewer\n");

            new TestLogin().XmlRpcLoginMethod(Request(version: "Bad Viewer 9.9"), Home);

            AssertOneAttempt("viewer_blocked");
        }

        [Test]
        public void AnUnknownNameOrAWrongPasswordIsBadCredentials()
        {
            TestLogin unknown = new TestLogin();
            unknown.XmlRpcLoginMethod(Request(), Home);
            AssertOneAttempt("bad_credentials");
        }

        [Test]
        public void AWrongPasswordForAKnownAccountIsBadCredentialsToo()
        {
            TestLogin login = new TestLogin { Account = Profile(), PasswordAccepted = false, PasswordResult = PasswordOutcome.Rejected };

            login.XmlRpcLoginMethod(Request(), Home);

            AssertOneAttempt("bad_credentials");
        }

        [Test]
        public void ALegacyHashThatMustBeResetIsItsOwnOutcome()
        {
            TestLogin login = new TestLogin { Account = Profile(), PasswordAccepted = false, PasswordResult = PasswordOutcome.LegacyDenied };

            login.XmlRpcLoginMethod(Request(), Home);

            AssertOneAttempt("password_reset_required");
        }

        [Test]
        public void AnAccountBelowTheMinimumLevelIsBlocked()
        {
            TestLogin login = new TestLogin { Account = Profile(), PasswordAccepted = true, PasswordResult = PasswordOutcome.Accepted, MinimumLevel = 5 };

            login.XmlRpcLoginMethod(Request(), Home);

            AssertOneAttempt("blocked");
        }

        [Test]
        public void ALoginPastTheGatesCapacityIsBusy()
        {
            TestLogin login = new TestLogin { Account = Profile(), Gate = new LoginGate(1) };
            using (login.Gate.TryEnter())
            {
                login.XmlRpcLoginMethod(Request(), Home);
            }

            AssertOneAttempt("busy");
        }

        [Test]
        public void ALoginAtTheThrottlesLimitIsThrottled()
        {
            TestLogin login = new TestLogin { Account = Profile(), PasswordAccepted = false };
            login.Throttle = new LoginThrottle(new MemoryThrottleCounters(), new ThrottleLimits(1, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");

            login.XmlRpcLoginMethod(Request(), Home);
            login.XmlRpcLoginMethod(Request(), Home);

            Assert.That(Outcomes(), Is.EqualTo(new[] { "bad_credentials", "throttled" }));
        }

        [Test]
        public void ASecondLoginOfANameThatIsBeingCheckedIsAlreadyLoggedIn()
        {
            TestLogin login = new TestLogin { Account = Profile(), PasswordAccepted = false, HoldPasswordCheck = new ManualResetEventSlim() };

            Task first = Task.Run(() => login.XmlRpcLoginMethod(Request(), Home));
            Assert.That(login.InPasswordCheck.Wait(TimeSpan.FromSeconds(10)), Is.True, "the first login reached the password check");

            login.XmlRpcLoginMethod(Request(), Home);
            login.HoldPasswordCheck.Set();
            first.GetAwaiter().GetResult();

            Assert.That(Outcomes(), Is.EqualTo(new[] { "already_logged_in", "bad_credentials" }));
        }

        [Test]
        public void ALoginThatThrowsIsAnError()
        {
            TestLogin login = new TestLogin { Account = Profile(), PasswordAccepted = true, PasswordResult = PasswordOutcome.Accepted };

            // Past the password the login needs a user manager, which this service has none of: whatever that throws is an error.
            Assert.Throws<NullReferenceException>(() => login.XmlRpcLoginMethod(Request(), Home));

            AssertOneAttempt("error");
        }

        [Test]
        public void EveryOutcomeInTheCodeIsInTheCatalogAndNothingElseIsRecorded()
        {
            // The catalog's list of outcomes is the contract: it equals the constants here.
            string row = File.ReadAllLines(Path.Combine(MetricsCatalog.RepositoryRoot(), "docs", "metrics.md")).First(l => l.Contains("`halcyon.login.attempts`"));
            string[] fixedList =
            {
                LoginMetrics.Success, LoginMetrics.BadRequest, LoginMetrics.IpBanned, LoginMetrics.ViewerBlocked, LoginMetrics.Busy,
                LoginMetrics.Throttled, LoginMetrics.BadCredentials, LoginMetrics.PasswordResetRequired, LoginMetrics.Blocked,
                LoginMetrics.AlreadyLoggedIn, LoginMetrics.InventoryFailed, LoginMetrics.RegionUnavailable, LoginMetrics.Error,
            };
            foreach (string outcome in fixedList)
                Assert.That(row, Does.Contain("`" + outcome + "`"), outcome);

            // An outcome that is not on the list is recorded as an error, never as itself.
            LoginMetrics.Record("someone@example.com tried", LoginMetrics.Begin());
            Assert.That(Outcomes(), Is.EqualTo(new[] { "error" }));
        }

        [Test]
        public void EveryAttributeKeyTheLoginRecordsIsListedInTheCatalog()
        {
            File.WriteAllText("bans.txt", "192.0.2.\n");
            new TestLogin().XmlRpcLoginMethod(Request(), Home);

            List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.login.attempts", m_attempts.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys)), Is.Empty);
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.login.duration", m_durations.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys)), Is.Empty);
        }

        /// <summary>A user manager with no store: a logout of an agent it does not know.</summary>
        private sealed class NoUsers : Halcyon.Framework.Communications.UserProfileManager
        {
            public NoUsers() : base(null) { }
            public override UserProfileData GetUserProfile(UUID uuid, bool forceRefresh) { return null; }
            public override UserProfileData SetupMasterUser(string firstName, string lastName) { return null; }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { return null; }
            public override UserProfileData SetupMasterUser(UUID uuid) { return null; }
        }

        [Test]
        public void ALogoutIsCountedWithNoAttributes()
        {
            using MetricCollector<long> logouts = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.logouts");

            new NoUsers().LogOffUser(UUID.Random(), UUID.Zero, 0, Vector3.Zero, Vector3.Zero);

            CollectedMeasurement<long> counted = logouts.GetMeasurementSnapshot().Single();
            Assert.That(counted.Value, Is.EqualTo(1));
            Assert.That(counted.Tags, Is.Empty);
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument()), "halcyon.logouts", counted.Tags.Keys), Is.Empty);
        }
    }
}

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

        private static string Answer(XmlRpcResponse response)
        {
            Hashtable values = (Hashtable)response.Value;
            return string.Join(";", values.Keys.Cast<object>().Select(k => k + "=" + values[k]).OrderBy(x => x, StringComparer.Ordinal));
        }

        [Test]
        public void ALoginFromAnAddressAtItsShareIsBusyAddressAndAnswersLikeBusy()
        {
            IPEndPoint client = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 40000);
            IPEndPoint neighbour = new IPEndPoint(IPAddress.Parse("203.0.113.8"), 40000);
            TestLogin login = new TestLogin { Account = Profile(), PasswordAccepted = false, Gate = new LoginGate(8, 1) };

            XmlRpcResponse overShare;
            using (login.Gate.TryEnter(client.Address, out _))
            {
                overShare = login.XmlRpcLoginMethod(Request(), client);
                login.XmlRpcLoginMethod(Request(), neighbour);
            }

            LoginGate full = new LoginGate(1, 1);
            XmlRpcResponse busy;
            using (full.TryEnter())
            {
                busy = new TestLogin { Account = Profile(), Gate = full }.XmlRpcLoginMethod(Request(), client);
            }

            Assert.That(Outcomes(), Is.EqualTo(new[] { "busy_address", "bad_credentials", "busy" }), "the neighbour got a slot and its password was checked");
            Assert.That(Answer(overShare), Is.EqualTo(Answer(busy)), "the viewer is told the same thing");
            Assert.That(Answer(overShare), Does.Contain("busy"));
            Assert.That(m_attempts.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys).Distinct(), Is.EquivalentTo(new[] { "halcyon.outcome" }), "no address in a label");
            Assert.That(login.Gate.InUse, Is.EqualTo(0));
        }

        [Test]
        public void TheLoginsSlotIsGivenBackWhateverHappensToTheLogin()
        {
            IPEndPoint client = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 40000);

            // Refused (wrong password), refused (a legacy hash), accepted but then failing for want of a user manager (an exception).
            foreach (TestLogin login in new[]
            {
                new TestLogin { Account = Profile(), PasswordAccepted = false, Gate = new LoginGate(4, 2) },
                new TestLogin { Account = Profile(), PasswordAccepted = false, PasswordResult = PasswordOutcome.LegacyDenied, Gate = new LoginGate(4, 2) },
            })
            {
                login.XmlRpcLoginMethod(Request(), client);
                Assert.That(login.Gate.InUse, Is.EqualTo(0));
                Assert.That(login.Gate.AddressesHolding, Is.EqualTo(0));
            }

            TestLogin throwing = new TestLogin { Account = Profile(), PasswordAccepted = true, PasswordResult = PasswordOutcome.Accepted, Gate = new LoginGate(4, 2) };
            Assert.Throws<NullReferenceException>(() => throwing.XmlRpcLoginMethod(Request(), client));
            Assert.That(throwing.Gate.InUse, Is.EqualTo(0));
            Assert.That(throwing.Gate.AddressesHolding, Is.EqualTo(0));
        }

        /// <summary>The password check throws, as a store that fails would.</summary>
        private sealed class ThrowingCheck : LoginService
        {
            public ThrowingCheck() : base(null, null, null, null, null) { }

            protected override RegionInfo RequestClosestRegion(string region) { return null; }
            protected override RegionInfo GetRegionInfo(ulong homeRegionHandle) { return null; }
            protected override RegionInfo GetRegionInfo(UUID homeRegionId) { return null; }
            protected override bool PrepareLoginToRegion(RegionInfo regionInfo, UserProfileData user, LoginResponse response, string clientVersion) { return false; }
            public override UserProfileData GetTheUser(string firstname, string lastname) { throw new InvalidOperationException("the user store is away"); }
        }

        [Test]
        public void TheSlotIsGivenBackWhenTheUserStoreThrowsAndWhenTheThrottleDoesNotAnswer()
        {
            IPEndPoint client = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 40000);

            ThrowingCheck storeAway = new ThrowingCheck { Gate = new LoginGate(4, 2), Throttle = null };
            Assert.Throws<InvalidOperationException>(() => storeAway.XmlRpcLoginMethod(Request(), client));
            Assert.That(storeAway.Gate.InUse, Is.EqualTo(0));
            Assert.That(storeAway.Gate.AddressesHolding, Is.EqualTo(0));

            // A throttle whose counters never answer: the wait is bounded, the login goes on unthrottled, and the slot is given back.
            TestLogin hung = new TestLogin { Account = Profile(), PasswordAccepted = false, Gate = new LoginGate(4, 2), ThrottleTimeout = TimeSpan.FromMilliseconds(100) };
            hung.Throttle = new LoginThrottle(new HangingCounters(), new ThrottleLimits(5, 5, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");
            hung.XmlRpcLoginMethod(Request(), client);
            Assert.That(hung.Gate.InUse, Is.EqualTo(0));
            Assert.That(hung.Gate.AddressesHolding, Is.EqualTo(0));
        }

        private sealed class HangingCounters : IThrottleCounters
        {
            public Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { return new TaskCompletionSource<(long, TimeSpan)>().Task; }
            public Task<long> GetAsync(string key) { return new TaskCompletionSource<long>().Task; }
            public Task ResetAsync(string key) { return new TaskCompletionSource().Task; }
        }

        /// <summary>Counters that remember every key they were asked about.</summary>
        private sealed class RecordingCounters : IThrottleCounters
        {
            private readonly MemoryThrottleCounters m_inner = new MemoryThrottleCounters();
            public readonly List<string> Keys = new List<string>();

            public Task<(long Count, TimeSpan RetryAfter)> IncrementAsync(string key, TimeSpan window) { lock (Keys) Keys.Add(key); return m_inner.IncrementAsync(key, window); }
            public Task<long> GetAsync(string key) { lock (Keys) Keys.Add(key); return m_inner.GetAsync(key); }
            public Task ResetAsync(string key) { return m_inner.ResetAsync(key); }
        }

        [Test]
        public void TheGateAndTheThrottleCountTheSameAddressTheOneTheHandlerResolved()
        {
            // The handler gives the login the address it resolved (the client behind a trusted proxy, OSHttpRequest.RemoteIPEndPoint), and the login
            // gives that one address to both: here the client (an IPv6 one, counted by its /64), not the proxy 10.0.0.1 it came through.
            IPAddress client = IPAddress.Parse("2001:db8:1:2:aaaa::7");
            IPAddress proxy = IPAddress.Parse("10.0.0.1");
            RecordingCounters counters = new RecordingCounters();
            TestLogin login = new TestLogin { Account = Profile(), PasswordAccepted = false, Gate = new LoginGate(4, 2), HoldPasswordCheck = new ManualResetEventSlim() };
            login.Throttle = new LoginThrottle(counters, new ThrottleLimits(5, 5, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer");

            Task task = Task.Run(() => login.XmlRpcLoginMethod(Request(), new IPEndPoint(client, 0)));
            Assert.That(login.InPasswordCheck.Wait(TimeSpan.FromSeconds(10)), Is.True);

            Assert.That(login.Gate.InUseBy(client), Is.EqualTo(1));
            Assert.That(login.Gate.InUseBy(proxy), Is.EqualTo(0), "not the proxy's");
            login.HoldPasswordCheck.Set();
            task.GetAwaiter().GetResult();

            string throttled = LoginThrottle.AddressPart(client);
            Assert.That(counters.Keys, Has.Some.EndsWith(":address:" + throttled), "the throttle counts the same key the gate does");
            Assert.That(counters.Keys, Has.None.Contains("10.0.0.1"));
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
                LoginMetrics.Success, LoginMetrics.BadRequest, LoginMetrics.IpBanned, LoginMetrics.ViewerBlocked, LoginMetrics.Busy, LoginMetrics.BusyAddress,
                LoginMetrics.Throttled, LoginMetrics.BadCredentials, LoginMetrics.PasswordResetRequired, LoginMetrics.Blocked,
                LoginMetrics.AlreadyLoggedIn, LoginMetrics.InventoryFailed, LoginMetrics.RegionUnavailable, LoginMetrics.TermsRequired, LoginMetrics.Error,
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

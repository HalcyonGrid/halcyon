using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>account/password</c> of the account service (ADR 0051 decision 11, brief 123 item C4 stage 3): a resident changes its own password on the account page. The resident is the account the session value belongs to
    /// (never one the body names); the current password is asked again, through the login's gate and throttle; the new password follows the rules of an account; and the change is <b>the one password path</b> of
    /// the user data layer, so the web login key is cleared with the password and every browser session of the account ends. Two-factor login (item C5) has not merged: no code is asked.
    /// </summary>
    [TestFixture]
    public sealed class AccountPasswordServiceTests
    {
        private const string NewPassword = "a brand new password";

        private ResidentRig m_rig;
        private AccountPasswordService m_service;
        private UUID m_alice;
        private UUID m_bob;
        private LoginGate m_gate;

        [SetUp]
        public void SetUp()
        {
            m_rig = new ResidentRig();
            m_alice = m_rig.Add("Alice", "Jones");
            m_bob = m_rig.Add("Bob", "Jones");
            m_gate = new LoginGate(4);
            m_service = new AccountPasswordService(m_rig.Caller, m_rig.Users, m_gate);
            WebSessionEnding.Current = m_rig.Sessions;
        }

        [TearDown]
        public void TearDown()
        {
            WebSessionEnding.Current = null;
        }

        private AccountServiceAnswer Change(UUID user, string password = ResidentRig.RightPassword, string newPassword = NewPassword, object more = null)
        {
            System.Collections.Generic.Dictionary<string, object> fields = new System.Collections.Generic.Dictionary<string, object>
            {
                ["session"] = m_rig.SessionOf(user), ["address"] = "203.0.113.9", ["new_password"] = newPassword,
            };
            if (password != null)
                fields["password"] = password;
            if (more != null)
                foreach (System.Reflection.PropertyInfo property in more.GetType().GetProperties())
                    fields[property.Name] = property.GetValue(more);
            return m_service.Handle(JsonDocument.Parse(JsonSerializer.Serialize(fields)).RootElement.Clone());
        }

        [Test]
        public void TheRightPasswordChangesItThroughTheOnePasswordPathAndSaysSo()
        {
            AccountServiceAnswer answer = Change(m_alice);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "ok")));
            (UUID account, string hash, int scheme) = m_rig.Users.PasswordWrites.Single();
            Assert.That(account, Is.EqualTo(m_alice));
            Assert.That(scheme, Is.EqualTo(1), "Argon2id, as every password writer");
            Assert.That(hash, Does.StartWith("$argon2id$"));
            Assert.That(Encoding.UTF8.GetString(answer.ToUtf8()), Does.Not.Contain(NewPassword).And.Not.Contain(ResidentRig.RightPassword));
        }

        [Test]
        public void TheWebLoginKeyIsClearedAndEveryBrowserSessionOfTheAccountEndsTheOnesOfOthersDoNot()
        {
            string second = m_rig.SignIn(m_alice);
            string aliceFirst = m_rig.SessionOf(m_alice);
            string bob = m_rig.SessionOf(m_bob);
            Assert.That(m_rig.Users.Profiles[m_alice].WebLoginKey, Is.Not.EqualTo(UUID.Zero));

            Assert.That(Change(m_alice).Outcome, Is.EqualTo("ok"));

            Assert.That(m_rig.Users.Profiles[m_alice].WebLoginKey, Is.EqualTo(UUID.Zero), "the web login key goes with the password");
            Assert.That(m_rig.IsAlive(aliceFirst), Is.False);
            Assert.That(m_rig.IsAlive(second), Is.False, "the other browsers are signed out");
            Assert.That(m_rig.IsAlive(bob), Is.True, "nobody else is");
        }

        [Test]
        public void AWrongPasswordChangesNothingAndEndsNothing()
        {
            AccountServiceAnswer wrong = Change(m_alice, "guess");
            AccountServiceAnswer empty = Change(m_alice, "");
            AccountServiceAnswer missing = Change(m_alice, null);

            Assert.That((wrong.Outcome, empty.Outcome, missing.Outcome), Is.EqualTo(("bad_password", "bad_password", "bad_request")));
            Assert.That(m_rig.Users.PasswordWrites, Is.Empty);
            Assert.That(m_rig.IsAlive(m_rig.SessionOf(m_alice)), Is.True);
        }

        [TestCase("short")]
        [TestCase("")]
        [TestCase("a password with a\ttab in it")]
        public void ANewPasswordThatBreaksTheRulesIsRefusedBeforeTheCurrentOneIsCheckedAndNothingChanges(string newPassword)
        {
            AccountServiceAnswer answer = Change(m_alice, newPassword: newPassword);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "bad_new_password")));
            Assert.That(m_rig.Users.PasswordWrites, Is.Empty);
            Assert.That(m_rig.PasswordChecks, Is.Empty, "a bad new password costs no hash and no try");
        }

        [Test]
        public void ANewPasswordOfTheWrongTypeIsABadRequest()
        {
            AccountServiceAnswer answer = m_service.Handle(JsonDocument.Parse(JsonSerializer.Serialize(new { session = m_rig.SessionOf(m_alice), password = ResidentRig.RightPassword, new_password = 12345678, address = "203.0.113.9" })).RootElement.Clone());

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
        }

        [Test]
        public void ACallThatNamesAnotherAccountChangesTheSessionsOwnPasswordOnly()
        {
            AccountServiceAnswer answer = Change(m_alice, more: new { user_id = m_bob.ToString(), account = m_bob.ToString(), target = m_bob.ToString() });

            Assert.That(answer.Outcome, Is.EqualTo("ok"));
            Assert.That(m_rig.Users.PasswordWrites.Single().Account, Is.EqualTo(m_alice), "never Bob");
        }

        [Test]
        public void ASessionThatIsNotThereChangesNothingAndSpendsNoTry()
        {
            AccountServiceAnswer answer = m_service.Handle(JsonDocument.Parse(JsonSerializer.Serialize(new { session = WebSessionRules.NewValue(), password = ResidentRig.RightPassword, new_password = NewPassword, address = "203.0.113.9", user_id = m_alice.ToString() })).RootElement.Clone());

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "no_session")));
            Assert.That(m_rig.Users.PasswordWrites, Is.Empty);
            Assert.That(m_rig.PasswordChecks, Is.Empty);
        }

        [Test]
        public void WhenTheGateIsFullTheNewPasswordIsNotHashedAndTheAnswerIsBusy()
        {
            LoginGate full = new LoginGate(1);
            m_service = new AccountPasswordService(m_rig.Caller, m_rig.Users, full);
            using (full.TryEnter(IPAddress.Parse("198.51.100.1"), out _))
            {
                AccountServiceAnswer answer = Change(m_alice);

                Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "busy")));
            }

            Assert.That(m_rig.Users.PasswordWrites, Is.Empty);
            Assert.That(m_rig.IsAlive(m_rig.SessionOf(m_alice)), Is.True);
        }

        [Test]
        public void AStoreThatCouldNotWriteIsAnErrorAndEndsNothing()
        {
            m_rig.Users.StorePasswords = false;

            AccountServiceAnswer answer = Change(m_alice);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((500, "error")));
            Assert.That(m_rig.IsAlive(m_rig.SessionOf(m_alice)), Is.True, "the password is unchanged, so the sessions stand");
        }
    }

    /// <summary>
    /// The password route over HTTP, with the real login throttle behind the check (ADR 0051 decision 11.3): tries on the page are counted as a login's are, and after the limit a right password is refused too.
    /// </summary>
    [TestFixture]
    public sealed class AccountPasswordRouteTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string Path = "/account-service/v1/account/password";

        private BaseHttpServer m_server;
        private int m_port;
        private string m_directory;
        private string m_savedDirectory;

        private sealed class PageLogin : LoginService
        {
            public bool PasswordAccepted;
            public int PasswordChecks;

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

            protected override void SpendTheTimeOfACheck() { }
        }

        [SetUp]
        public void SetUp()
        {
            m_savedDirectory = System.IO.Directory.GetCurrentDirectory();
            m_directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "halcyon-account-password-route-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(m_directory);
            System.IO.Directory.SetCurrentDirectory(m_directory);
        }

        [TearDown]
        public void TearDown()
        {
            m_server?.Stop();
            WebSessionEnding.Current = null;
            System.IO.Directory.SetCurrentDirectory(m_savedDirectory);
            try { System.IO.Directory.Delete(m_directory, true); } catch (System.IO.IOException) { }
        }

        [Test]
        public async Task AfterTheLimitTheRouteRefusesARightPasswordTooAndChangesNothing()
        {
            ResidentRig rig = new ResidentRig();
            UUID alice = rig.Add("Alice", "Jones");
            PageLogin login = new PageLogin
            {
                Throttle = new LoginThrottle(new MemoryThrottleCounters(), new ThrottleLimits(2, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer"),
            };
            AccountCaller caller = new AccountCaller(rig.Sessions, login.CheckAccountPassword);
            WebSessionEnding.Current = rig.Sessions;
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), new[] { "invite" }, TimeSpan.Zero);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes, webSessions: rig.Sessions,
                accountPassword: new AccountPasswordService(caller, rig.Users, new LoginGate(4)));
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            routes.Register(m_server);
            m_server.Start();

            async Task<string> Post(string password)
            {
                using HttpClient http = new HttpClient();
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + Path)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { session = rig.SessionOf(alice), password, new_password = "another good password", address = "203.0.113.9" }), Encoding.UTF8, "application/json"),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
                using HttpResponseMessage answer = await http.SendAsync(request);
                return JsonDocument.Parse(await answer.Content.ReadAsStringAsync()).RootElement.GetProperty("outcome").GetString();
            }

            string first = await Post("guess one");
            string second = await Post("guess two");
            login.PasswordAccepted = true;
            string third = await Post("the right one");

            Assert.That((first, second, third), Is.EqualTo(("bad_password", "bad_password", "bad_password")));
            Assert.That(login.PasswordChecks, Is.EqualTo(2), "the third try was refused before the password was looked at");
            Assert.That(rig.Users.PasswordWrites, Is.Empty);
        }
    }
}

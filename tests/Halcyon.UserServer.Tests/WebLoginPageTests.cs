using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Halcyon.Data;
using Halcyon.Framework;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The user server's old <c>/login</c> page on the real HTTP server (brief 123 item C3 stage 0, ADR 0051): it is throttled from the address the server resolved, and it is deprecated, which the
    /// log says once at start-up when the page is served (10.1; removed in 11.0).
    /// </summary>
    [TestFixture]
    public class WebLoginPageTests
    {
        private sealed class Accounts : Halcyon.Framework.Communications.UserProfileManager
        {
            public Accounts() : base(null) { }
            public override UserProfileData SetupMasterUser(string a, string b) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string a, string b, string c) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private sealed class PageService : UserLoginService
        {
            public int PasswordChecks;
            public readonly List<UUID> Keys = new List<UUID>();

            public PageService()
                : base(new Accounts(), null, null, null, new UserConfig { GridSendKey = "k", GridRecvKey = "r", GridServerURL = new Uri("http://127.0.0.1:1/") }, "welcome", null)
            {
            }

            private readonly UUID m_account = UUID.Random();

            public Guid Account => m_account.Guid;

            public override UserProfileData GetTheUser(string firstname, string lastname) { return new UserProfileData { ID = m_account, FirstName = firstname, SurName = lastname }; }

            public override bool AuthenticateUser(UserProfileData profile, string password, out PasswordOutcome outcome)
            {
                PasswordChecks++;
                outcome = password == "right" ? PasswordOutcome.Accepted : PasswordOutcome.Rejected;
                return password == "right";
            }

            protected override void StoreWebLoginKey(UUID account, UUID key) { Keys.Add(key); }
        }

        private string m_directory;
        private string m_savedDirectory;
        private BaseHttpServer m_server;
        private int m_port;

        [SetUp]
        public void SetUp()
        {
            m_savedDirectory = Directory.GetCurrentDirectory();
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-web-login-http-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
            Directory.SetCurrentDirectory(m_directory);

            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
        }

        [TearDown]
        public void TearDown()
        {
            m_server.Stop();
            Directory.SetCurrentDirectory(m_savedDirectory);
            try { Directory.Delete(m_directory, true); } catch (IOException) { }
        }

        private async Task<string> Get(string password)
        {
            using HttpClient http = new HttpClient();
            return await http.GetStringAsync("http://127.0.0.1:" + m_port + "/?method=login&show_login_form=TRUE&username=Web&lastname=Tester&password=" + password);
        }

        [Test]
        public async Task ThePageIsThrottledFromTheAddressTheServerResolvedBeforeItsPasswordIsChecked()
        {
            PageService service = new PageService
            {
                Throttle = new LoginThrottle(new MemoryThrottleCounters(), new ThrottleLimits(2, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer"),
            };
            service.RegisterHandlers(m_server);
            m_server.Start();

            string wrong = await Get("wrong1");
            await Get("wrong2");
            string throttled = await Get("right");

            Assert.That(service.PasswordChecks, Is.EqualTo(2), "the third try, with the right password, was not checked");
            Assert.That(service.Keys, Is.Empty);
            Assert.That(UUID.TryParse(throttled, out _), Is.False);
            Assert.That(throttled, Does.Contain("did not match our records"));
            Assert.That(wrong, Does.Contain("did not match our records"));
        }

        [Test]
        public async Task APageOfAnAddressWithinItsLimitStillGetsAKey()
        {
            PageService service = new PageService
            {
                Throttle = new LoginThrottle(new MemoryThrottleCounters(), new ThrottleLimits(2, 1000, TimeSpan.FromMinutes(15)) { DelayMax = TimeSpan.Zero }, "viewer"),
            };
            service.RegisterHandlers(m_server);
            m_server.Start();

            await Get("wrong1");
            string answer = await Get("right");

            Assert.That(UUID.TryParse(answer, out UUID key), Is.True);
            Assert.That(service.Keys, Is.EqualTo(new[] { key }));
        }

        private static (Halcyon.Testing.MemoryTwoFactorStore Store, Halcyon.Framework.Communications.Services.AccountTwoFactor Service) TwoFactorOver(Guid account)
        {
            Halcyon.Testing.MemoryTwoFactorStore store = new Halcyon.Testing.MemoryTwoFactorStore { Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            Halcyon.Framework.Communications.Services.AccountTwoFactor service = new Halcyon.Framework.Communications.Services.AccountTwoFactor(store,
                new TwoFactorKeys(Convert.FromHexString(new string('1', 64))), new MemoryThrottleCounters(), 30, TimeProvider.System);
            service.Begin(account, out string secret);
            Totp.TryDecodeBase32(secret, out byte[] key);
            service.Confirm(account, Totp.Code(key, store.Now - 30), IPAddress.Loopback, out _);
            return (store, service);
        }

        [Test]
        public async Task APageForAnAccountWithASecondFactorStoresNoKeyAndAnswersAsAWrongPassword()
        {
            PageService service = new PageService();
            service.TwoFactor = TwoFactorOver(service.Account).Service;
            service.RegisterHandlers(m_server);
            m_server.Start();

            string answer = await Get("right");

            Assert.That(service.PasswordChecks, Is.EqualTo(1), "the password was checked: that is the throttle's and the page's business");
            Assert.That(service.Keys, Is.Empty, "no key is written into users.webLoginKey: a toolkit that reads it would take it for a password-only login");
            Assert.That(UUID.TryParse(answer, out _), Is.False);
            Assert.That(answer, Does.Contain("did not match our records"), "it answers as for a wrong password: no password oracle");
        }

        [Test]
        public async Task APageOnACopyWithTheSwitchOffStoresNoKeyForAnAccountAnotherCopyConfirmed()
        {
            PageService service = new PageService();
            (Halcyon.Testing.MemoryTwoFactorStore store, _) = TwoFactorOver(service.Account);
            service.SwitchOffWatch = new Halcyon.Framework.Communications.Services.TwoFactorSwitchWatch(store);
            service.RegisterHandlers(m_server);
            m_server.Start();

            string answer = await Get("right");

            Assert.That(service.Keys, Is.Empty);
            Assert.That(answer, Does.Contain("did not match our records"));
        }

        [Test]
        public void ServingThePageLogsItsDeprecationOnceNamingTheVersionsAndNoValue()
        {
            using LogCapture log = new LogCapture();

            new PageService().RegisterHandlers(m_server);

            List<string> lines = new List<string>(log.Warnings);
            lines.RemoveAll(l => !l.Contains("/login"));
            Assert.That(lines, Has.Count.EqualTo(1));
            Assert.That(lines[0], Does.Contain("deprecated").And.Contain("10.1").And.Contain("11.0"));
            Assert.That(lines[0], Does.Contain("web login key"));
            Assert.That(lines[0], Does.Not.Contain("http://").And.Not.Contain("127.0.0.1"));
        }
    }
}

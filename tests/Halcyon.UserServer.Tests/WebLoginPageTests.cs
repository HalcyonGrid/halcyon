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

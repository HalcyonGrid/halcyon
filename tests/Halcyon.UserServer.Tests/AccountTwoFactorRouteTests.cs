using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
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
    /// <c>account/two-factor</c> on the account service's port (ADR 0051 decisions 1.3 and 12, brief 123 item C5 stage 1): registered only with the service behind it (the second factor switch on and the browser session on),
    /// behind the channel's token like every route, and the server's own 404 where it is not there.
    /// </summary>
    [TestFixture]
    public sealed class AccountTwoFactorRouteTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string Path = "/account-service/v1/account/two-factor";

        private BaseHttpServer m_server;
        private int m_port;
        private ResidentRig m_rig;
        private UUID m_alice;

        [TearDown]
        public void TearDown()
        {
            m_server?.Stop();
        }

        private void Start(bool withService)
        {
            m_rig = new ResidentRig();
            m_alice = m_rig.Add("Alice", "Jones");
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), new[] { "invite" }, TimeSpan.Zero);
            AccountTwoFactorService service = withService
                ? new AccountTwoFactorService(m_rig.Caller, new AccountTwoFactor(new MemoryTwoFactorStore(), new TwoFactorKeys(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()), new MemoryThrottleCounters(), 30, TimeProvider.System))
                : null;
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes, webSessions: m_rig.Sessions, accountTwoFactor: service);
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            routes.Register(m_server);
            m_server.Start();
        }

        private async Task<(HttpStatusCode Status, string Body)> Post(string token, object body)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + Path)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return (answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }

        [Test]
        public async Task WithTheServiceBehindItTheRouteAnswersTheChannelsTokenAndNoOtherCaller()
        {
            Start(withService: true);
            object call = new { action = "status", session = m_rig.SessionOf(m_alice), address = "203.0.113.9" };

            (HttpStatusCode status, string body) = await Post(Token, call);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("state").GetString(), Is.EqualTo("off"));
            Assert.That((await Post(null, call)).Status, Is.EqualTo(HttpStatusCode.NotFound), "no token: the server's own 404");
            Assert.That((await Post("another-token-0123456789-abcdefghijklmn", call)).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        [Test]
        public async Task WithNoServiceTheRouteIsNotThere()
        {
            Start(withService: false);

            (HttpStatusCode status, _) = await Post(Token, new { action = "status", session = m_rig.SessionOf(m_alice) });

            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }
}

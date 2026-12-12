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
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// <c>password-reset/redeem</c> on the account service's port (ADR 0051 decisions 1.3 and 9, brief 123 item C3 stage 1): registered only with the service behind it (a channel configured in <c>[PasswordReset] channels</c>),
    /// behind the channel's token like every route, and the server's own 404 where it is not there. The three answers a page tells apart are pinned by golden files.
    /// </summary>
    [TestFixture]
    public sealed class PasswordResetRouteTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string Path = "/account-service/v1/password-reset/redeem";
        private const string NewPassword = "a brand new password";

        private BaseHttpServer m_server;
        private int m_port;
        private MemoryPasswordResetStore m_resets;
        private string m_code;

        [TearDown]
        public void TearDown()
        {
            m_server?.Stop();
        }

        private void Start(bool withService)
        {
            Argon2idHasher hasher = new Argon2idHasher();
            (IUserDataPlugin plugin, FailableUserStore store) = FailableUserStore.Make();
            UserDataBaseService users = new UserDataBaseService(null, UserDataCaching.UserServer(0)) { Passwords = new PasswordVerifier(hasher) };
            users.AddPlugin(plugin);
            UserProfileData alice = new UserProfileData { ID = UUID.Random(), FirstName = "Alice", SurName = "Jones" };
            users.Passwords.HashNewPassword("the old password", out string phc, out string placeholder);
            alice.PasswordHash = placeholder;
            alice.PasswordSalt = String.Empty;
            alice.PasswordHash2 = phc;
            alice.PasswordScheme = 1;
            alice.PasswordMarker = placeholder;
            store.Accounts[alice.ID] = alice;

            m_resets = new MemoryPasswordResetStore { Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            m_resets.Holds[alice.ID.Guid] = Array.Empty<string>();
            m_code = new PasswordResetCodes(m_resets, 24).Issue(alice.ID.Guid, new[] { AdminScopes.UsersWrite }, Guid.Empty).Code;   // a service token that holds users:write

            PasswordResetService service = withService ? new PasswordResetService(users, m_resets, new PasswordResetSettings(), new MemoryThrottleCounters(), new LoginGate(8), null) : null;

            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), new[] { "invite" }, TimeSpan.Zero);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes, passwordReset: service);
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

        private object Call(string code, string password = NewPassword)
        {
            return new { first = "Alice", last = "Jones", code, new_password = password, address = "203.0.113.9" };
        }

        [Test]
        public async Task WithTheServiceBehindItTheRouteAnswersTheChannelsTokenAndNoOtherCaller()
        {
            Start(withService: true);

            Assert.That((await Post(null, Call(m_code))).Status, Is.EqualTo(HttpStatusCode.NotFound), "no token: the server's own 404");
            Assert.That((await Post("another-token-0123456789-abcdefghijklmn", Call(m_code))).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(m_resets.Count, Is.EqualTo(1), "a call without the token reached nothing");

            (HttpStatusCode status, string body) = await Post(Token, Call(m_code));

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("outcome").GetString(), Is.EqualTo("ok"));
            Assert.That(m_resets.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task WithNoServiceTheRouteIsNotThereAndAnswersAsAnyPathThatIsNotThere()
        {
            Start(withService: false);

            (HttpStatusCode with, string withBody) = await Post(Token, Call(m_code));
            (HttpStatusCode without, string withoutBody) = await Post(null, Call(m_code));
            using HttpClient http = new HttpClient();
            using HttpRequestMessage other = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + "/account-service/v1/nothing") { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            other.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            using HttpResponseMessage elsewhere = await http.SendAsync(other);

            Assert.That(with, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(without, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(withBody, Is.EqualTo(await elsewhere.Content.ReadAsStringAsync()), "the same answer as any path that is not there");
            Assert.That(m_resets.Count, Is.EqualTo(1));
            Assert.That(withoutBody, Is.Not.Empty);
        }

        [Test]
        public async Task TheAnswersAHandlerGivesAreTheDocumentedShapes()
        {
            Start(withService: true);

            (_, string refused) = await Post(Token, Call(InviteCodes.Generate()));
            (_, string badPassword) = await Post(Token, Call(m_code, "short"));
            (_, string ok) = await Post(Token, Call(m_code));

            GoldenJson.Assert(refused, "account-service-password-reset-redeem-refused");
            GoldenJson.Assert(badPassword, "account-service-password-reset-redeem-bad-new-password");
            GoldenJson.Assert(ok, "account-service-password-reset-redeem-ok");
        }

        [Test]
        public async Task ABodyThatIsNotACallIs400BadRequest()
        {
            Start(withService: true);

            (HttpStatusCode status, string body) = await Post(Token, new { first = 5 });

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("outcome").GetString(), Is.EqualTo("bad_request"));
        }
    }
}

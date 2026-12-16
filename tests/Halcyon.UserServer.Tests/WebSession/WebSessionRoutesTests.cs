using System;
using System.Linq;
using System.Net;
using System.Net.Http;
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
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests.WebSession
{
    /// <summary>
    /// The three routes of the browser session on the account service (ADR 0051 decision 10, brief 123 item C4 stage 1): <c>session/exchange</c>, <c>session/check</c> and <c>session/end</c>, behind the channel's token like the
    /// others, registered only when the login service issues sign-in tokens; the answers are pinned by golden files of shape, and nothing a stranger sent or a session holds is ever logged.
    /// </summary>
    [TestFixture]
    public class WebSessionRoutesTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";

        private BaseHttpServer m_server;
        private int m_port;
        private ManualTimeProvider m_time;
        private WebSessionService m_service;
        private UUID m_account, m_login;

        [SetUp]
        public void SetUp()
        {
            m_time = new ManualTimeProvider();
            m_account = UUID.Random();
            m_login = UUID.Random();
        }

        private void Start(bool withService = true)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            WebSessionSettings settings = new WebSessionSettings { Enabled = true };
            FakeSessionUsers users = new FakeSessionUsers
            {
                Profile = new UserProfileData { ID = m_account, FirstName = "Alice", SurName = "Jones" },
                Agent = new UserAgentData { ProfileID = m_account, SessionID = m_login, AgentOnline = true },
            };
            m_service = new WebSessionService(settings, new MemoryWebSessionStore(m_time), users,
                new WebSessionPreconditions(settings, true, "https://grid.example.org", null, new FakeRegionHosts { Names = { "sim.example.org" } }, m_time), m_time);

            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), new[] { "invite" }, TimeSpan.Zero);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes, webSessions: withService ? m_service : null);
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            routes.Register(m_server);
            m_server.Start();
        }

        [TearDown]
        public void StopServer()
        {
            m_server?.Stop();
        }

        private async Task<(int Status, string Body)> Post(string name, string body, string token = Token)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + "/account-service/v1/" + name)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (token != null)
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }

        private static string RawOf(WebSignIn signIn)
        {
            return signIn.Token.Substring("token=".Length);
        }

        [Test]
        public async Task WithNoServiceTheThreeRoutesAreNotThere()
        {
            Start(withService: false);

            foreach (string route in new[] { "session/exchange", "session/check", "session/end" })
                Assert.That((await Post(route, "{}")).Status, Is.EqualTo(404), route);
        }

        [Test]
        public async Task WithNoSignInServiceThePageRoutesAreNotThereButTheOptionsAre()
        {
            Start();

            Assert.That((await Post("session/sign-in", "{}")).Status, Is.EqualTo(404));
            Assert.That((await Post("session/sign-in-code", "{}")).Status, Is.EqualTo(404));
            (int status, string body) = await Post("session/options", "{}");
            Assert.That(status, Is.EqualTo(200));
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("sign_in").GetBoolean(), Is.False);
        }

        [Test]
        public async Task TheTokenIsCheckedBeforeTheBodyOfEachRoute()
        {
            Start();

            foreach (string route in new[] { "session/exchange", "session/check", "session/end" })
            {
                Assert.That((await Post(route, "{}", token: null)).Status, Is.EqualTo(404), route + ": no token");
                Assert.That((await Post(route, "{}", token: "not-the-token")).Status, Is.EqualTo(404), route + ": a wrong token");
            }
        }

        [Test]
        public async Task ASignInTokenIsExchangedOverTheRouteAndTheSessionIsCheckedAndEnded()
        {
            Start();
            WebSignIn signIn = m_service.Issue(m_account, m_login);

            (int status, string body) = await Post("session/exchange", JsonSerializer.Serialize(new { token = RawOf(signIn) }));
            Assert.That(status, Is.EqualTo(200));
            GoldenJson.Assert(body, "account-service-session-exchange-ok");
            string session = JsonDocument.Parse(body).RootElement.GetProperty("session").GetString();

            (status, body) = await Post("session/check", JsonSerializer.Serialize(new { session }));
            Assert.That(status, Is.EqualTo(200));
            GoldenJson.Assert(body, "account-service-session-check-ok");
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("name").GetString(), Is.EqualTo("Alice Jones"));

            (status, body) = await Post("session/end", JsonSerializer.Serialize(new { session }));
            Assert.That(status, Is.EqualTo(200));
            GoldenJson.Assert(body, "account-service-session-end-ok");

            (status, body) = await Post("session/check", JsonSerializer.Serialize(new { session }));
            Assert.That(status, Is.EqualTo(200));
            GoldenJson.Assert(body, "account-service-session-no-session");
        }

        [Test]
        public async Task ASecondExchangeOfTheSameTokenIsNoSessionAndEndsTheFirstSession()
        {
            Start();
            WebSignIn signIn = m_service.Issue(m_account, m_login);
            string request = JsonSerializer.Serialize(new { token = RawOf(signIn) });

            (int _, string first) = await Post("session/exchange", request);
            string session = JsonDocument.Parse(first).RootElement.GetProperty("session").GetString();
            (int status, string second) = await Post("session/exchange", request);

            Assert.That(status, Is.EqualTo(200));
            GoldenJson.Assert(second, "account-service-session-no-session");
            (int _, string check) = await Post("session/check", JsonSerializer.Serialize(new { session }));
            Assert.That(JsonDocument.Parse(check).RootElement.GetProperty("outcome").GetString(), Is.EqualTo("no_session"));
        }

        [TestCase("session/exchange", "{}")]
        [TestCase("session/exchange", "{\"token\":5}")]
        [TestCase("session/exchange", "{\"token\":null}")]
        [TestCase("session/check", "{}")]
        [TestCase("session/check", "{\"session\":[]}")]
        [TestCase("session/end", "{}")]
        [TestCase("session/end", "{\"session\":{}}")]
        [TestCase("session/exchange", "{not json")]
        public async Task AMalformedBodyIsABadRequestThatQuotesNothing(string route, string body)
        {
            Start();

            (int status, string answer) = await Post(route, body);

            Assert.That(status, Is.EqualTo(400));
            Assert.That(JsonDocument.Parse(answer).RootElement.GetProperty("outcome").GetString(), Is.EqualTo("bad_request"));
            Assert.That(answer, Does.Not.Contain("not json"));
        }

        [Test]
        public async Task AValueOfTheWrongShapeIsNoSessionAndNeverAnError()
        {
            Start();

            foreach (string route in new[] { "session/exchange", "session/check", "session/end" })
            {
                string field = route == "session/exchange" ? "token" : "session";
                (int status, string answer) = await Post(route, "{\"" + field + "\":\"Alice Jones typed this\"}");

                Assert.That(status, Is.EqualTo(200), route);
                Assert.That(JsonDocument.Parse(answer).RootElement.GetProperty("outcome").GetString(), Is.EqualTo(route == "session/end" ? "ok" : "no_session"), route);
                Assert.That(answer, Does.Not.Contain("Alice"));
            }
        }

        [Test]
        public async Task NoLogLineHoldsTheTokenTheSessionOrWhatAStrangerTyped()
        {
            Start();
            WebSignIn signIn = m_service.Issue(m_account, m_login);
            using LogCapture log = new LogCapture();

            (int _, string body) = await Post("session/exchange", JsonSerializer.Serialize(new { token = RawOf(signIn) }));
            string session = JsonDocument.Parse(body).RootElement.GetProperty("session").GetString();
            await Post("session/check", JsonSerializer.Serialize(new { session }));
            await Post("session/exchange", JsonSerializer.Serialize(new { token = "Mallory Stranger typed this" }));
            await Post("session/end", JsonSerializer.Serialize(new { session }));

            string all = String.Join("\n", log.Lines);
            Assert.That(all, Does.Not.Contain(RawOf(signIn)));
            Assert.That(all, Does.Not.Contain(session));
            Assert.That(all, Does.Not.Contain("Mallory"));
            Assert.That(all, Does.Not.Contain(WebSessionRules.Hash(RawOf(signIn))));
            Assert.That(all, Does.Not.Contain(WebSessionRules.Hash(session)));
        }

        [Test]
        public void TheThreeRoutesAreOneHandlerLikeTheOthers()
        {
            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), Array.Empty<string>(), TimeSpan.Zero);
            Start();
            BaseHttpServer http = new BaseHttpServer(1, IPAddress.Loopback);

            Assert.That(new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes, webSessions: m_service).Register(http), Is.True);
            Assert.That(http.GetStreamHandlerKeys().Count(k => k.Contains("account-service")), Is.EqualTo(1));
        }
    }
}

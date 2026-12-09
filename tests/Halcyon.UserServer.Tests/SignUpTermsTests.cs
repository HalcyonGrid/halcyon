using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Names;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The terms box of sign-up (ADR 0051 decision 8.3, brief 123 item C2): with <c>"signup"</c> in <c>[Terms] require</c> the account is made only when the call says <c>agree_to_terms</c> true, the acceptance is
    /// recorded with the account (<c>via</c> 1), and a call without it is answered <c>terms_required</c> before a hash is paid for, a use of a code is taken or an account is made. With terms off, or on at login
    /// only, nothing changes and the field is ignored.
    /// </summary>
    [TestFixture]
    public sealed class SignUpTermsTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string CreatePath = "/account-service/v1/signup/create";
        private const string Password = "a-good-password";

        private BaseHttpServer m_server;
        private int m_port;
        private FakeAccountUsers m_users;
        private Argon2idHasher m_hasher;
        private MemoryTermsStore m_store;
        private MemoryInviteStore m_invites;
        private MemoryThrottleCounters m_counters;
        private string m_version;

        [SetUp]
        public void SetUp()
        {
            m_version = "2026-12-09";
        }

        [TearDown]
        public void StopServer()
        {
            m_server?.Stop();
        }

        private void Start(string[] require = null, string[] modes = null)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            ManualTimeProvider clock = new ManualTimeProvider();
            m_counters = new MemoryThrottleCounters(clock);
            m_store = new MemoryTermsStore();
            m_invites = new MemoryInviteStore();
            m_hasher = new Argon2idHasher();
            m_users = new FakeAccountUsers { Passwords = new PasswordVerifier(m_hasher) };
            m_users.Names = new NameGuard(new MemoryNameStore(), new NamePolicySettings { Mode = ConfusablesMode.Refuse });

            AccountTerms terms = new AccountTerms(m_store, require ?? new[] { "signup" }, () => m_version, "https://grid.example/terms", null);
            SignUpModesSetting modeSetting = new SignUpModesSetting(new FakeGridSettings(), modes ?? new[] { "open" }, TimeSpan.Zero);
            SignUpService service = new SignUpService(m_users, modeSetting, new SignUpSettings(), m_counters, new LoginGate(8), m_invites, terms: terms);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modeSetting, service);
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            routes.Register(m_server);
            m_server.Start();
        }

        private sealed class Answer
        {
            public int Status;
            public string Body;
            public string Outcome => JsonDocument.Parse(Body).RootElement.GetProperty("outcome").GetString();
        }

        private async Task<Answer> SignUp(string first, object agree = null, bool send = true, string code = null)
        {
            Dictionary<string, object> body = new Dictionary<string, object> { ["first"] = first, ["last"] = "Jones", ["password"] = Password, ["address"] = "203.0.113.7" };
            if (send)
                body["agree_to_terms"] = agree;
            if (code != null)
                body["code"] = code;
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + CreatePath)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return new Answer { Status = (int)answer.StatusCode, Body = await answer.Content.ReadAsStringAsync() };
        }

        [Test]
        public async Task WithTheBoxTickedTheAccountIsMadeAndTheAcceptanceIsRecordedWithItViaSignUp()
        {
            Start();

            Answer answer = await SignUp("Alice", agree: true);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "created")));
            FakeAccountUsers.Call made = m_users.Calls.Single();
            Assert.That(m_store.Recorded.Single(), Is.EqualTo((made.Id.Guid, "2026-12-09", TermsRules.ViaSignUp)));
        }

        [TestCase(null)]
        [TestCase(false)]
        public async Task WithoutTheBoxTheAnswerIsTermsRequiredAndNothingIsMadeOrPaidFor(object agree)
        {
            Start();

            Answer answer = await SignUp("Alice", agree: agree);
            Answer absent = await SignUp("Alice", send: false);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "terms_required")));
            Assert.That(absent.Outcome, Is.EqualTo("terms_required"));
            Assert.That(m_users.Calls, Is.Empty, "no account");
            Assert.That(m_hasher.Computations, Is.EqualTo(0), "no hash was paid for");
            Assert.That(m_store.Recorded, Is.Empty);
        }

        [Test]
        public async Task TheTermsRefusalIsAGolden()
        {
            Start();

            GoldenJson.Assert((await SignUp("Alice")).Body, "account-service-signup-create-terms-required");
        }

        [TestCase("true")]
        [TestCase(1)]
        public async Task OnlyAnActualTrueIsAnAgreementSoAStringOrANumberIsABadRequest(object agree)
        {
            Start();

            Answer answer = await SignUp("Alice", agree: agree);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(m_users.Calls, Is.Empty);
        }

        [Test]
        public async Task ACodeIsNotUsedUpByACallThatRefusedTheTerms()
        {
            Start(modes: new[] { "invite" });
            string code = InviteIssuing.Issue(m_invites, Guid.NewGuid(), new InviteRequest(), m_invites.Now).Code;

            Answer refused = await SignUp("Alice", agree: false, code: code);
            Answer accepted = await SignUp("Alice", agree: true, code: code);

            Assert.That(refused.Outcome, Is.EqualTo("terms_required"));
            Assert.That(accepted.Outcome, Is.EqualTo("created"), "the single use was still there");
            Assert.That(m_invites.Uses.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task AGridThatAsksOnlyAtLoginMakesTheAccountAndRecordsNothingAndIgnoresTheField()
        {
            Start(require: new[] { "login" });

            Answer answer = await SignUp("Alice", agree: false);

            Assert.That(answer.Outcome, Is.EqualTo("created"));
            Assert.That(m_store.Recorded, Is.Empty, "the account will be asked at its first login");
        }

        [Test]
        public async Task AGridWithNoTermsAtAllIsAsItWas()
        {
            Start(require: Array.Empty<string>());

            Answer answer = await SignUp("Alice", send: false);

            Assert.That(answer.Outcome, Is.EqualTo("created"));
            Assert.That(m_store.Recorded, Is.Empty);
        }

        [Test]
        public async Task AStoreThatCannotRecordDoesNotUnmakeTheAccountAndTheLogNamesTheIdAndNeverTheName()
        {
            using LogCapture log = new LogCapture();
            Start();
            m_store.FailsOnRecord = new InvalidOperationException("Server=db;Password=hunter2");

            Answer answer = await SignUp("Zelda", agree: true);

            Assert.That(answer.Outcome, Is.EqualTo("created"), "the account exists; a login that asks for terms will ask once more");
            Assert.That(log.All, Does.Contain("terms").IgnoreCase.And.Contain(m_users.Calls.Single().Id.ToString()));
            Assert.That(log.All, Does.Not.Contain("hunter2").And.Not.Contain("Zelda").And.Not.Contain(Password));
        }

        [Test]
        public async Task ARefusalOfTheTermsDoesNotCountAsAnAccountMade()
        {
            Start();

            await SignUp("Alice");

            Assert.That(await m_counters.GetAsync(SignUpService.GridKey), Is.EqualTo(0));
        }
    }
}

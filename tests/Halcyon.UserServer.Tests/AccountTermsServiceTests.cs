using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.Framework;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Framework.Servers.HttpServer;
using Halcyon.Grid.UserServer.Modules;
using Halcyon.ServiceHost.Tests.Contract;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The terms calls of the account service (ADR 0051 decision 8, brief 123 item C2). <c>terms/current</c> tells the grid pages whether sign-up asks, and which version, so the sign-up box is shown only when it
    /// is asked; it takes no user and answers every caller alike. <c>account/terms</c> is the account page's (<c>list</c> the history, <c>accept</c> the current version, <c>via</c> 3): like <c>account/invites</c> it
    /// takes the resident from the call's <c>user_id</c> and is written and tested but <b>not registered</b> until the signed-in browser stage (C4 stage 3) asks for the session and the password.
    /// </summary>
    [TestFixture]
    public sealed class AccountTermsServiceTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string CurrentPath = "/account-service/v1/terms/current";

        private BaseHttpServer m_server;
        private int m_port;
        private MemoryTermsStore m_store;
        private FakeAccountUsers m_users;
        private AccountTermsService m_service;
        private AccountTerms m_terms;
        private string m_version;
        private UUID m_alice;

        [SetUp]
        public void SetUp()
        {
            m_version = "2026-12-09";
            m_store = new MemoryTermsStore();
            m_users = new FakeAccountUsers();
            m_alice = UUID.Random();
            m_users.Profiles[m_alice] = new UserProfileData { ID = m_alice, FirstName = "Alice", SurName = "Jones", Created = 1 };
            m_terms = new AccountTerms(m_store, new[] { "signup", "login" }, () => m_version, "https://grid.example/terms", null);
            m_service = new AccountTermsService(m_users, m_terms);
        }

        [TearDown]
        public void StopServer()
        {
            m_server?.Stop();
        }

        private sealed class Answer
        {
            public int Status;
            public string Body;
            public JsonElement Json => JsonDocument.Parse(Body).RootElement;
            public string Outcome => Json.GetProperty("outcome").GetString();
        }

        private Answer Call(object body)
        {
            JsonElement element = JsonDocument.Parse(body as string ?? JsonSerializer.Serialize(body)).RootElement.Clone();
            AccountServiceAnswer answer;
            try
            {
                answer = m_service.Handle(element);
            }
            catch (Exception)
            {
                answer = new AccountServiceAnswer(500, "error", null);
            }
            return new Answer { Status = answer.Status, Body = Encoding.UTF8.GetString(answer.ToUtf8()) };
        }

        private Answer List(UUID user) => Call(new { action = "list", user_id = user.ToString() });

        private Answer Accept(UUID user) => Call(new { action = "accept", user_id = user.ToString() });

        // The account page's calls

        [Test]
        public void ListSaysTheCurrentVersionWhetherItWasAcceptedAndTheHistoryNewestFirst()
        {
            m_terms.Record(m_alice.Guid, TermsRules.ViaSignUp);
            m_version = "2027-01-01";

            Answer answer = List(m_alice);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "ok")));
            Assert.That(answer.Json.GetProperty("version").GetString(), Is.EqualTo("2027-01-01"));
            Assert.That(answer.Json.GetProperty("accepted_current").GetBoolean(), Is.False);
            JsonElement history = answer.Json.GetProperty("history");
            Assert.That(history.GetArrayLength(), Is.EqualTo(1));
            Assert.That((history[0].GetProperty("version").GetString(), history[0].GetProperty("via").GetString()), Is.EqualTo(("2026-12-09", "sign-up")));
        }

        [Test]
        public void TheListAnswerIsPinnedByAGolden()
        {
            m_store.Now = 1800000000;
            m_terms.Record(m_alice.Guid, TermsRules.ViaSignUp);
            m_version = "2027-01-01";
            m_terms.Record(m_alice.Guid, TermsRules.ViaAccountPage);

            GoldenJson.Assert(List(m_alice).Body, "account-service-account-terms-list");
        }

        [Test]
        public void AcceptingTheCurrentVersionRecordsItWithTheAccountPageAndSaysSo()
        {
            Answer answer = Accept(m_alice);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "ok")));
            Assert.That(answer.Json.GetProperty("version").GetString(), Is.EqualTo("2026-12-09"));
            Assert.That(m_store.Recorded.Single(), Is.EqualTo((m_alice.Guid, "2026-12-09", TermsRules.ViaAccountPage)));
            Assert.That(List(m_alice).Json.GetProperty("accepted_current").GetBoolean(), Is.True);
        }

        [Test]
        public void AcceptingTwiceIsStillOkAndKeepsTheFirstTime()
        {
            Accept(m_alice);
            m_store.Now = 1900000000;

            Answer again = Accept(m_alice);

            Assert.That(again.Outcome, Is.EqualTo("ok"));
            Assert.That(m_store.Count, Is.EqualTo(1));
            Assert.That(m_terms.History(m_alice.Guid).Single().Accepted, Is.EqualTo(1800000000));
        }

        [Test]
        public void AnAccountThatIsNotThereIsNotFoundAndNothingIsRecorded()
        {
            Answer answer = Accept(UUID.Random());

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "not_found")));
            Assert.That(m_store.Recorded, Is.Empty);
            Assert.That(List(UUID.Random()).Outcome, Is.EqualTo("not_found"));
        }

        [Test]
        public void WithNoVersionThereIsNothingToAccept()
        {
            m_version = null;
            m_terms = new AccountTerms(m_store, Array.Empty<string>(), () => m_version, null, null);
            m_service = new AccountTermsService(m_users, m_terms);

            Answer answer = Accept(m_alice);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "no_terms")));
            Assert.That(m_store.Recorded, Is.Empty);
            Assert.That(List(m_alice).Outcome, Is.EqualTo("ok"), "the history of an account is still readable");
        }

        [TestCase("{}")]
        [TestCase("{\"action\":\"accept\"}")]
        [TestCase("{\"action\":\"accept\",\"user_id\":\"not-a-guid\"}")]
        [TestCase("{\"action\":\"delete\",\"user_id\":\"00000000-0000-0000-0000-000000000001\"}")]
        [TestCase("{\"action\":7,\"user_id\":\"00000000-0000-0000-0000-000000000001\"}")]
        [TestCase("{\"action\":\"list\",\"user_id\":5}")]
        public void ABodyThatIsNotACallOfTheRouteIs400AndEchoesNothing(string body)
        {
            Answer answer = Call(body);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(answer.Body, Does.Not.Contain("not-a-guid"));
        }

        [Test]
        public void AStoreThatFailsIsTheRouteTablesErrorAndNothingOfTheFailureIsInTheAnswer()
        {
            m_store.Fails = new InvalidOperationException("Server=db;Password=hunter2");

            Answer answer = Accept(m_alice);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((500, "error")));
            Assert.That(answer.Body, Does.Not.Contain("hunter2"));
        }

        // terms/current

        private async Task<(int Status, string Body)> Post(string path, params string[] authorization)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + path)
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            foreach (string value in authorization)
                request.Headers.TryAddWithoutValidation("Authorization", value);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }

        private void Start(AccountTerms terms)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), new[] { "open" }, TimeSpan.Zero);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes, terms: terms);
            m_server = new BaseHttpServer((uint)m_port, IPAddress.Loopback);
            routes.Register(m_server);
            m_server.Start();
        }

        [Test]
        public async Task TheCurrentTermsAreWhatSignUpAsksAndWhichVersion()
        {
            Start(m_terms);

            (int status, string body) = await Post(CurrentPath, "Bearer " + Token);

            Assert.That(status, Is.EqualTo(200));
            GoldenJson.Assert(body, "account-service-terms-current");
        }

        [Test]
        public async Task TheCurrentTermsOfAGridThatAsksOnlyAtLoginSayNoToSignUp()
        {
            Start(new AccountTerms(m_store, new[] { "login" }, () => m_version, null, null));

            (_, string body) = await Post(CurrentPath, "Bearer " + Token);

            JsonElement json = JsonDocument.Parse(body).RootElement;
            Assert.That((json.GetProperty("signup").GetBoolean(), json.GetProperty("login").GetBoolean()), Is.EqualTo((false, true)));
        }

        [Test]
        public async Task TheCurrentTermsOfAGridWithNoTermsAreNoToBothAndNoVersion()
        {
            Start(new AccountTerms(m_store, Array.Empty<string>(), () => null, null, null));

            (_, string body) = await Post(CurrentPath, "Bearer " + Token);

            GoldenJson.Assert(body, "account-service-terms-current-off");
        }

        [Test]
        public async Task WithNoTermsObjectAtAllTheRouteStillAnswersAsOff()
        {
            Start(null);

            (int status, string body) = await Post(CurrentPath, "Bearer " + Token);

            Assert.That(status, Is.EqualTo(200));
            GoldenJson.Assert(body, "account-service-terms-current-off");
        }

        [Test]
        public async Task TheSignUpOptionsCarryTermsTrueOnlyWhileSignUpAsksForThem()
        {
            Start(m_terms);
            (_, string asking) = await Post("/account-service/v1/signup/options", "Bearer " + Token);
            m_server.Stop();
            Start(new AccountTerms(m_store, new[] { "login" }, () => m_version, null, null));
            (_, string loginOnly) = await Post("/account-service/v1/signup/options", "Bearer " + Token);
            m_server.Stop();
            Start(null);
            (_, string none) = await Post("/account-service/v1/signup/options", "Bearer " + Token);

            Assert.That(JsonDocument.Parse(asking).RootElement.GetProperty("terms").GetBoolean(), Is.True);
            Assert.That(JsonDocument.Parse(loginOnly).RootElement.TryGetProperty("terms", out _), Is.False, "a sign-up that does not ask carries no key: what a page of the earlier stages reads has not changed");
            Assert.That(JsonDocument.Parse(none).RootElement.TryGetProperty("terms", out _), Is.False);
            GoldenJson.Assert(none, "account-service-signup-options-open");
        }

        [Test]
        public async Task TheCurrentRouteIsBehindTheTokenLikeEveryOther()
        {
            Start(m_terms);

            (int withoutStatus, string withoutBody) = await Post(CurrentPath);
            (int wrongStatus, _) = await Post(CurrentPath, "Bearer not-the-token");
            (_, string otherBody) = await Post("/account-service/v1/nothing");

            Assert.That((withoutStatus, wrongStatus), Is.EqualTo((404, 404)));
            Assert.That(withoutBody, Is.EqualTo(otherBody));
        }

        [Test]
        public void TheAccountTermsRouteIsNotOnTheRoutesAndTheirConstructorsTakeNoServiceForIt()
        {
            foreach (System.Reflection.ConstructorInfo constructor in typeof(AccountServiceRoutes).GetConstructors())
            {
                Assert.That(constructor.GetParameters().Select(p => p.ParameterType), Has.None.EqualTo(typeof(AccountTermsService)),
                    "the signed-in browser stage (C4 stage 3) adds the parameter with the session check; until then there is none");
            }
        }

        [Test]
        public async Task AccountTermsIsAnUnknownPathEvenWithTheToken()
        {
            Start(m_terms);

            (int status, string body) = await Post("/account-service/v1/account/terms", "Bearer " + Token);
            (_, string other) = await Post("/account-service/v1/account/nothing", "Bearer " + Token);

            Assert.That(status, Is.EqualTo(404));
            Assert.That(body, Is.EqualTo(other));
            Assert.That(m_store.Recorded, Is.Empty);
        }
    }
}

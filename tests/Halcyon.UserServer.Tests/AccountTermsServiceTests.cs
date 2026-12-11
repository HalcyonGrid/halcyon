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
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using Halcyon.Testing;
using LibreMetaverse;
using NUnit.Framework;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// The terms calls of the account service (ADR 0051 decision 8, brief 123 item C2). <c>terms/current</c> tells the grid pages whether sign-up asks, and which version, so the sign-up box is shown only when it
    /// is asked; it takes no user and answers every caller alike. <c>account/terms</c> is the account page's (<c>list</c> the history, <c>accept</c> the current version, <c>via</c> 3): like <c>account/invites</c> it
    /// is registered with the browser session (C4 stage 3): the resident is the account the call's <b>session value</b> belongs to, never a <c>user_id</c> in the body, and accepting asks the password again.
    /// </summary>
    [TestFixture]
    public sealed class AccountTermsServiceTests
    {
        private const string Token = "account-service-token-0123456789-abcdefghij";
        private const string CurrentPath = "/account-service/v1/terms/current";

        private BaseHttpServer m_server;
        private int m_port;
        private MemoryTermsStore m_store;
        private ResidentRig m_rig;
        private ResidentUsers m_users;
        private AccountTermsService m_service;
        private AccountTerms m_terms;
        private string m_version;
        private UUID m_alice;
        private UUID m_bob;

        [SetUp]
        public void SetUp()
        {
            m_version = "2026-12-09";
            m_store = new MemoryTermsStore();
            m_rig = new ResidentRig();
            m_users = m_rig.Users;
            m_alice = m_rig.Add("Alice", "Jones");
            m_bob = m_rig.Add("Bob", "Jones");
            m_terms = new AccountTerms(m_store, new[] { "signup", "login" }, () => m_version, "https://grid.example/terms", null);
            m_service = new AccountTermsService(m_rig.Caller, m_terms);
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
            string text = body is string raw ? raw.Replace("{ALICE}", m_rig.SessionOf(m_alice)) : JsonSerializer.Serialize(body);
            JsonElement element = JsonDocument.Parse(text).RootElement.Clone();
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

        private Answer List(UUID user, string named = null) => Call(new { action = "list", session = m_rig.SessionOf(user), user_id = named ?? user.ToString() });

        private Answer Accept(UUID user, string password = ResidentRig.RightPassword, string named = null, string version = "current")
            => Call(new { action = "accept", session = m_rig.SessionOf(user), password, address = "203.0.113.9", user_id = named ?? user.ToString(), version = version == "current" ? m_version : version });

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
        public void ASessionThatIsNotThereIsNoSessionAndNothingIsRecordedWhateverAccountTheBodyNames()
        {
            Answer answer = Call(new { action = "accept", session = WebSessionRules.NewValue(), password = ResidentRig.RightPassword, address = "203.0.113.9", user_id = m_alice.ToString() });

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "no_session")));
            Assert.That(m_store.Recorded, Is.Empty);
            Assert.That(m_rig.PasswordChecks, Is.Empty);
            Assert.That(Call(new { action = "list", session = WebSessionRules.NewValue(), user_id = m_alice.ToString() }).Outcome, Is.EqualTo("no_session"));
        }

        // Review M2: the account is the session's, never the body's

        [Test]
        public void AnAcceptThatNamesAnotherAccountRecordsForTheSessionsAccountAndForNoOneElse()
        {
            Answer answer = Accept(m_alice, named: m_bob.ToString());

            Assert.That(answer.Outcome, Is.EqualTo("ok"));
            Assert.That(m_store.Recorded.Single().User, Is.EqualTo(m_alice.Guid), "Alice's session, so Alice's acceptance");
            Assert.That(m_terms.HasAccepted(m_bob.Guid), Is.False);
        }

        [Test]
        public void AListThatNamesAnotherAccountIsTheSessionsOwnHistory()
        {
            m_terms.Record(m_bob.Guid, TermsRules.ViaSignUp);

            Answer answer = List(m_alice, m_bob.ToString());

            Assert.That(answer.Json.GetProperty("history").GetArrayLength(), Is.EqualTo(0), "Bob accepted; Alice did not");
            Assert.That(answer.Json.GetProperty("accepted_current").GetBoolean(), Is.False);
        }

        [Test]
        public void AcceptingAsksThePasswordAgainAndAWrongOrMissingOneRecordsNothing()
        {
            Answer wrong = Accept(m_alice, "guess");
            Answer empty = Accept(m_alice, "");
            Answer missing = Call(new { action = "accept", session = m_rig.SessionOf(m_alice), address = "203.0.113.9" });

            Assert.That((wrong.Outcome, empty.Outcome, missing.Outcome), Is.EqualTo(("bad_password", "bad_password", "bad_request")));
            Assert.That(m_store.Recorded, Is.Empty);
        }

        [Test]
        public void ListingTheHistoryAsksNoPassword()
        {
            Assert.That(List(m_alice).Outcome, Is.EqualTo("ok"));
            Assert.That(m_rig.PasswordChecks, Is.Empty);
        }

        [Test]
        public void AcceptingNamesTheVersionTheResidentSawAndAnotherOneIsStaleAndRecordsNothingAndSpendsNoPasswordTry()
        {
            string shown = m_version;
            m_version = "2027-01-01";   // the operator raised the version while the page was open

            Answer answer = Accept(m_alice, version: shown);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "stale")));
            Assert.That(m_store.Recorded, Is.Empty, "the resident did not see the version in force, so did not accept it");
            Assert.That(m_rig.PasswordChecks, Is.Empty, "a stale form asks for no password check");
            Assert.That(Accept(m_alice, version: m_version).Outcome, Is.EqualTo("ok"), "the version in force is accepted when it is the one named");
        }

        [Test]
        public void AnAcceptThatNamesNoVersionOrOneThatIsNotAStringIs400()
        {
            Answer none = Call(new { action = "accept", session = m_rig.SessionOf(m_alice), password = ResidentRig.RightPassword, address = "203.0.113.9" });
            Answer number = Call("{\"action\":\"accept\",\"session\":\"{ALICE}\",\"password\":\"" + ResidentRig.RightPassword + "\",\"address\":\"203.0.113.9\",\"version\":5}");

            Assert.That((none.Status, none.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That((number.Status, number.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(m_store.Recorded, Is.Empty);
        }

        [Test]
        public void WithNoVersionThereIsNothingToAccept()
        {
            m_version = null;
            m_terms = new AccountTerms(m_store, Array.Empty<string>(), () => m_version, null, null);
            m_service = new AccountTermsService(m_rig.Caller, m_terms);

            Answer answer = Accept(m_alice, version: "2026-12-09");

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((200, "no_terms")));
            Assert.That(m_store.Recorded, Is.Empty);
            Assert.That(List(m_alice).Outcome, Is.EqualTo("ok"), "the history of an account is still readable");
        }

        [TestCase("{}")]
        [TestCase("{\"action\":\"accept\"}")]
        [TestCase("{\"action\":\"accept\",\"user_id\":\"00000000-0000-0000-0000-000000000001\"}")]
        [TestCase("{\"action\":\"delete\",\"session\":\"{ALICE}\"}")]
        [TestCase("{\"action\":7,\"session\":\"{ALICE}\"}")]
        [TestCase("{\"action\":\"list\",\"session\":5}")]
        public void ABodyThatIsNotACallOfTheRouteIs400AndEchoesNothing(string body)
        {
            Answer answer = Call(body);

            Assert.That((answer.Status, answer.Outcome), Is.EqualTo((400, "bad_request")));
            Assert.That(answer.Body, Does.Not.Contain("not-a-session"));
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

        private void Start(AccountTerms terms, AccountTermsService accountTerms = null)
        {
            TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            m_port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            SignUpModesSetting modes = new SignUpModesSetting(new FakeGridSettings(), new[] { "open" }, TimeSpan.Zero);
            AccountServiceRoutes routes = new AccountServiceRoutes(new AccountServiceSettings { Token = Token }, modes, terms: terms, webSessions: m_rig.Sessions, accountTerms: accountTerms);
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
        public async Task AccountTermsIsServedWithTheSessionsServiceAndIsAnUnknownPathWithoutOne()
        {
            Start(m_terms, new AccountTermsService(m_rig.Caller, m_terms));

            string listing = System.Text.Json.JsonSerializer.Serialize(new { action = "list", session = m_rig.SessionOf(m_alice), user_id = m_bob.ToString() });
            (int status, string body) = await PostBody("/account-service/v1/account/terms", listing);
            (int noToken, string refused) = await PostBody("/account-service/v1/account/terms", listing, bearer: null);
            (_, string other) = await PostBody("/account-service/v1/account/nothing", "{}", bearer: null);

            Assert.That(status, Is.EqualTo(200));
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("outcome").GetString(), Is.EqualTo("ok"));
            Assert.That(noToken, Is.EqualTo(404));
            Assert.That(refused, Is.EqualTo(other));

            m_server.Stop();
            Start(m_terms, null);
            (int absent, string absentBody) = await PostBody("/account-service/v1/account/terms", listing);
            (_, string otherAbsent) = await PostBody("/account-service/v1/account/nothing", "{}");
            Assert.That(absent, Is.EqualTo(404), "with no service given, nothing is served");
            Assert.That(absentBody, Is.EqualTo(otherAbsent));
        }

        private async Task<(int Status, string Body)> PostBody(string path, string json, string bearer = Token)
        {
            using HttpClient http = new HttpClient();
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + m_port + path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (bearer != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using HttpResponseMessage answer = await http.SendAsync(request);
            return ((int)answer.StatusCode, await answer.Content.ReadAsStringAsync());
        }
    }
}

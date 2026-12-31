using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.Data;
using Halcyon.Data.Inventory.MySQL;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// <c>PUT</c> and <c>DELETE /v1/users/{id}/partner</c> (ADR 0052 point 5) over the real core database, the real user data layer and an in-process listener: the two-row write (both rows or neither), the order of the
    /// refusals, the takeover rule on each account, a partner that is taken, a half-written pair completed, a repeat, the end of a partnership, partnerships made at once (one wins, none deadlocks), the audit line
    /// with both ids, the profiles dropped and the 503 of a database that cannot be reached.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class AdminApiPartnerTests
    {
        private const string Password = "a long enough password";
        private static readonly string Zero = Guid.Empty.ToString();

        private sealed class TestUsers : UserProfileManager
        {
            public TestUsers(MySQLUserData users) : base(null, UserDataCaching.Region)
            {
                AddPlugin(users);
                Passwords = new PasswordVerifier(new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 1, Parallelism = 1, MaxConcurrent = 8, AllowLegacyHashes = true }));
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        private static readonly string[] AllScopes = AdminScopes.AccountGrantable.OrderBy(s => s, StringComparer.Ordinal).ToArray();

        private LogCapture m_log;
        private MemoryTokenStore m_store;
        private AdminApiServer m_server;
        private AdminApiServer m_brokenServer;
        private HttpClient m_http;
        private HttpClient m_brokenHttp;
        private MySQLAdminAccess m_access;
        private MySQLUserData m_data;
        private TestUsers m_users;
        private Guid m_reserve;
        private string m_writer;
        private string m_reader;

        [OneTimeSetUp]
        public async Task StartTheApi()
        {
            m_log = new LogCapture();
            m_data = new MySQLUserData();
            m_data.Initialize(HalcyonDatabase.CoreConnectionString);
            m_users = new TestUsers(m_data);
            m_users.Names = new NameGuard(new MySQLNameStore(HalcyonDatabase.CoreConnectionString), new NamePolicySettings { Mode = ConfusablesMode.Refuse });
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString)));
            m_access = AdminAccessSupport.Open();
            m_store = new MemoryTokenStore();

            AdminAccounts accounts = AdminAccounts.From(m_users, null, AdminApiHosting.GrantsFrom(HalcyonDatabase.CoreConnectionString));
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            AdminLogin login = new AdminLogin(accounts, settings) { FailureFloor = TimeSpan.Zero };
            List<AdminApiRouteGroup> groups = new List<AdminApiRouteGroup> { AuthRoutes.Group(login), TokenRoutes.Group() };
            groups.AddRange(AdminApiHosting.AccessGroups(accounts, HalcyonDatabase.CoreConnectionString, m_users));
            m_server = new AdminApiServer(settings, groups, null, m_store);
            m_server.Start();
            m_http = new HttpClient { BaseAddress = new Uri(m_server.Addresses.First()), Timeout = TimeSpan.FromSeconds(60) };

            // The same routes over a database nobody answers on: the 503 of a change that cannot be made.
            List<AdminApiRouteGroup> broken = new List<AdminApiRouteGroup>(AdminApiHosting.AccessGroups(accounts, "Server=127.0.0.1;Port=1;Database=none;User ID=none;Password=none;Connection Timeout=2", m_users));
            m_brokenServer = new AdminApiServer(new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" }, broken, null, m_store);
            m_brokenServer.Start();
            m_brokenHttp = new HttpClient { BaseAddress = new Uri(m_brokenServer.Addresses.First()), Timeout = TimeSpan.FromSeconds(60) };

            // Someone who always holds every scope, so the lock the account writes take has rows to lock and a token is never the last holder's.
            m_reserve = WebsiteAccount();
            m_access.Grant(m_reserve, AllScopes, MySQLAdminAccess.NobodyGranted, null);
            m_reader = await Token(AdminScopes.UsersRead);
        }

        /// <summary>A caller of its own for each test: the write rate class counts per administrator.</summary>
        [SetUp]
        public async Task AFreshWriter()
        {
            m_writer = await Token(AdminScopes.UsersWrite);
        }

        [OneTimeTearDown]
        public void StopTheApi()
        {
            m_brokenHttp?.Dispose();
            m_brokenServer?.Dispose();
            m_http?.Dispose();
            m_server?.Dispose();
            m_store?.Dispose();
            m_log?.Dispose();
        }

        // ---- helpers ----

        private static Guid WebsiteAccount()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            return WebsiteAccountTests.RegisterLikeTheWebsite("Acc", last, Password, "acc-" + last + "@example.org").Guid;
        }

        /// <summary>A resident with a first name of its own, so that a test can look for the name in a log line.</summary>
        private static Guid Person(string first = null, int godLevel = 0)
        {
            string last = WebsiteAccountTests.UniqueSurname();
            return WebsiteAccountTests.RegisterLikeTheWebsite(first ?? "Par" + Letters(), last, Password, "par-" + last + "@example.org", godLevel).Guid;
        }

        private static string Letters()
        {
            return new string(Guid.NewGuid().ToByteArray().Take(8).Select(b => (char)('a' + b % 26)).ToArray());
        }

        private async Task<string> Token(params string[] scopes)
        {
            return (await Issue(WebsiteAccount(), PrincipalKind.User, scopes)).Token;
        }

        private async Task<IssuedToken> Issue(Guid user, PrincipalKind kind, params string[] scopes)
        {
            return await m_store.CreateAsync(new NewPrincipal
            {
                Kind = kind,
                UserId = user,
                UserName = "Test Caller",
                Scopes = scopes,
                Label = kind == PrincipalKind.User ? "login" : "service",
                Origin = "test",
                IdleTimeout = kind == PrincipalKind.User ? TimeSpan.FromHours(1) : null,
                Lifetime = kind == PrincipalKind.User ? TimeSpan.FromHours(12) : null,
            });
        }

        private async Task<string> Service(params string[] scopes)
        {
            return (await Issue(m_reserve, PrincipalKind.Service, scopes)).Token;
        }

        private static async Task<(HttpStatusCode Status, JsonElement Body)> Send(HttpClient http, HttpMethod method, string path, string token, object json)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json is string raw)
                request.Content = new StringContent(raw, System.Text.Encoding.UTF8, "application/json");
            else if (json != null)
                request.Content = JsonContent.Create(json);
            using HttpResponseMessage response = await http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            using JsonDocument body = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
            return (response.StatusCode, body.RootElement.Clone());
        }

        private Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpMethod method, string path, string token, object json = null)
        {
            return Send(m_http, method, path, token, json);
        }

        private Task<(HttpStatusCode Status, JsonElement Body)> Partner(string token, Guid id, Guid partner)
        {
            return Call(HttpMethod.Put, "/v1/users/" + id + "/partner", token, new { partnerId = partner });
        }

        private Task<(HttpStatusCode Status, JsonElement Body)> End(string token, Guid id)
        {
            return Call(HttpMethod.Delete, "/v1/users/" + id + "/partner", token);
        }

        private static List<Dictionary<string, string>> Rows(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    using (MySqlDataReader reader = command.ExecuteReader())
                    {
                        List<Dictionary<string, string>> rows = new List<Dictionary<string, string>>();
                        while (reader.Read())
                        {
                            Dictionary<string, string> row = new Dictionary<string, string>();
                            for (int i = 0; i < reader.FieldCount; i++)
                                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
                            rows.Add(row);
                        }
                        return rows;
                    }
                }
            }
        }

        private static void Sql(string sql, params (string Name, object Value)[] parameters)
        {
            using (MySqlConnection connection = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                connection.Open();
                using (MySqlCommand command = new MySqlCommand(sql, connection))
                {
                    foreach ((string name, object value) in parameters)
                        command.Parameters.AddWithValue(name, value);
                    command.ExecuteNonQuery();
                }
            }
        }

        /// <summary>What the account's <c>partner</c> column holds.</summary>
        private static string Stored(Guid id)
        {
            return Rows("SELECT partner FROM users WHERE UUID = @id", ("@id", id.ToString())).Single()["partner"];
        }

        private static void Write(Guid id, Guid partner)
        {
            Sql("UPDATE users SET partner = @p WHERE UUID = @id", ("@id", id.ToString()), ("@p", partner.ToString()));
        }

        private static string Error(JsonElement body)
        {
            return body.TryGetProperty("error", out JsonElement error) ? error.GetString() : null;
        }

        private static bool Changed(JsonElement body)
        {
            return body.GetProperty("changed").GetBoolean();
        }

        private string[] AuditLines(string op, Guid id)
        {
            return m_log.Text().Split('\n').Where(l => l.Contains(" op " + op + " ", StringComparison.Ordinal) && l.Contains(id.ToString("D"), StringComparison.Ordinal)).ToArray();
        }

        // ---- who may call, and what a request must look like ----

        [Test]
        public async Task TheScopeIsUsersWriteAndAReadTokenIs403AndNoTokenIs401ForBothRoutes()
        {
            Guid a = Person();
            Guid b = Person();

            Assert.That((await Partner(m_reader, a, b)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Partner(null, a, b)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await End(m_reader, a)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await End(null, a)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(Stored(a), Is.EqualTo(Zero));

            (HttpStatusCode status, JsonElement body) = await Partner(m_writer, a, b);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That((await End(m_writer, a)).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task AnIdThatIsNoIdAndABodyThatIsNoBodyAre400AndNothingIsWritten()
        {
            Guid a = Person();
            Guid b = Person();

            Assert.That((await Call(HttpMethod.Put, "/v1/users/not-an-id/partner", m_writer, new { partnerId = b })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await Call(HttpMethod.Put, "/v1/users/" + Guid.Empty + "/partner", m_writer, new { partnerId = b })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await Call(HttpMethod.Delete, "/v1/users/not-an-id/partner", m_writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            foreach (object body in new object[] { "{ not json", "[1,2]", "{}", "{\"partnerId\": null}", "{\"partnerId\": \"not-an-id\"}", "{\"partnerId\": 5}", "{\"partnerId\": \"" + Guid.Empty + "\"}" })
                Assert.That((await Call(HttpMethod.Put, "/v1/users/" + a + "/partner", m_writer, body)).Status, Is.EqualTo(HttpStatusCode.BadRequest), body.ToString());
            Assert.That((await Call(HttpMethod.Put, "/v1/users/" + a + "/partner", m_writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest), "no body");

            Assert.That(Stored(a), Is.EqualTo(Zero));
            Assert.That(Stored(b), Is.EqualTo(Zero));
        }

        [Test]
        public async Task AnAccountCannotBeItsOwnPartner()
        {
            Guid a = Person();

            (HttpStatusCode status, JsonElement body) = await Partner(m_writer, a, a);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.GetRawText());
            Assert.That(Stored(a), Is.EqualTo(Zero));
        }

        [Test]
        public async Task AMalformedRequestIsRefusedBeforeTheDatabaseIsAsked()
        {
            Guid a = Person();
            Guid missing = Guid.NewGuid();

            (HttpStatusCode self, _) = await Partner(m_writer, missing, missing);
            (HttpStatusCode bad, _) = await Call(HttpMethod.Put, "/v1/users/" + missing + "/partner", m_writer, "{ not json");

            Assert.That(self, Is.EqualTo(HttpStatusCode.BadRequest), "the account itself is 400 whether or not it exists");
            Assert.That(bad, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Stored(a), Is.EqualTo(Zero));
        }

        // ---- PUT: the partnership ----

        [Test]
        public async Task APartnershipSetsBothRowsAndTheAnswerIsChangedAndThePartnerId()
        {
            Guid a = Person();
            Guid b = Person();

            (HttpStatusCode status, JsonElement body) = await Partner(m_writer, a, b);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "changed", "partnerId" }));
            Assert.That(Changed(body), Is.True);
            Assert.That(body.GetProperty("partnerId").GetGuid(), Is.EqualTo(b));
            Assert.That(Stored(a), Is.EqualTo(b.ToString()));
            Assert.That(Stored(b), Is.EqualTo(a.ToString()));
            Assert.That((await Call(HttpMethod.Get, "/v1/users/" + a, m_reader)).Body.GetProperty("partnerId").GetGuid(), Is.EqualTo(b));
            Assert.That((await Call(HttpMethod.Get, "/v1/users/" + b, m_reader)).Body.GetProperty("partnerId").GetGuid(), Is.EqualTo(a));
        }

        [Test]
        public async Task TwoAccountsAlreadyPartneredAnswerChangedFalseFromEitherSideAndTouchNothing()
        {
            Guid a = Person();
            Guid b = Person();
            Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode first, JsonElement same) = await Partner(m_writer, a, b);
            (HttpStatusCode second, JsonElement reverse) = await Partner(m_writer, b, a);

            Assert.That(first, Is.EqualTo(HttpStatusCode.OK), same.GetRawText());
            Assert.That(Changed(same), Is.False);
            Assert.That(same.GetProperty("partnerId").GetGuid(), Is.EqualTo(b));
            Assert.That(second, Is.EqualTo(HttpStatusCode.OK), reverse.GetRawText());
            Assert.That(Changed(reverse), Is.False);
            Assert.That(reverse.GetProperty("partnerId").GetGuid(), Is.EqualTo(a));
            Assert.That(Stored(a), Is.EqualTo(b.ToString()));
            Assert.That(Stored(b), Is.EqualTo(a.ToString()));
        }

        [TestCase(true, TestName = "ARowThatPointsAtTheOtherWhileTheOthersPointsAtNobodyIsCompletedFromTheSideThatPoints")]
        [TestCase(false, TestName = "ARowThatPointsAtTheOtherWhileTheOthersPointsAtNobodyIsCompletedFromTheOtherSide")]
        public async Task AHalfWrittenPairIsCompleted(bool fromTheSideThatPoints)
        {
            Guid a = Person();
            Guid b = Person();
            Write(a, b);

            (HttpStatusCode status, JsonElement body) = fromTheSideThatPoints ? await Partner(m_writer, a, b) : await Partner(m_writer, b, a);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Changed(body), Is.True, "a row was written");
            Assert.That(Stored(a), Is.EqualTo(b.ToString()));
            Assert.That(Stored(b), Is.EqualTo(a.ToString()));
        }

        [Test]
        public async Task AnAccountThatIsNotThereIs404OnEitherSideWithOneBodyAndNothingIsWritten()
        {
            Guid a = Person();
            Guid missing = Guid.NewGuid();

            (HttpStatusCode first, JsonElement path) = await Partner(m_writer, missing, a);
            (HttpStatusCode second, JsonElement partner) = await Partner(m_writer, a, missing);

            Assert.That(first, Is.EqualTo(HttpStatusCode.NotFound), path.GetRawText());
            Assert.That(second, Is.EqualTo(HttpStatusCode.NotFound), partner.GetRawText());
            Assert.That(Error(path), Is.EqualTo("user_not_found"));
            Assert.That(path.GetRawText(), Is.EqualTo(partner.GetRawText()), "the body does not say which account is missing");
            Assert.That(path.GetRawText(), Does.Not.Contain(missing.ToString("D")).And.Not.Contain(a.ToString("D")));
            Assert.That(Stored(a), Is.EqualTo(Zero));
        }

        [Test]
        public async Task ASoftDeletedAccountOnEitherSideIs409UserDeletedAndNothingIsWritten()
        {
            Guid a = Person();
            Guid b = Person();
            Guid gone = Person();
            Assert.That((await Call(HttpMethod.Delete, "/v1/users/" + gone, m_writer)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode first, JsonElement path) = await Partner(m_writer, gone, a);
            (HttpStatusCode second, JsonElement partner) = await Partner(m_writer, b, gone);

            Assert.That(first, Is.EqualTo(HttpStatusCode.Conflict), path.GetRawText());
            Assert.That(second, Is.EqualTo(HttpStatusCode.Conflict), partner.GetRawText());
            Assert.That(Error(path), Is.EqualTo("user_deleted"));
            Assert.That(Error(partner), Is.EqualTo("user_deleted"));
            Assert.That(new[] { Stored(a), Stored(b), Stored(gone) }, Is.All.EqualTo(Zero));
        }

        [Test]
        public async Task AnAccountWithAPartnerCannotTakeAnotherAndNeitherRowIsTouched()
        {
            Guid a = Person();
            Guid b = Person();
            Guid c = Person();
            Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode fromTheTaken, JsonElement one) = await Partner(m_writer, a, c);
            (HttpStatusCode toTheTaken, JsonElement two) = await Partner(m_writer, c, a);
            (HttpStatusCode theOtherOfThePair, JsonElement three) = await Partner(m_writer, c, b);

            foreach ((HttpStatusCode status, JsonElement body) in new[] { (fromTheTaken, one), (toTheTaken, two), (theOtherOfThePair, three) })
            {
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
                Assert.That(Error(body), Is.EqualTo("partner_taken"));
                Assert.That(body.GetRawText(), Does.Not.Contain(a.ToString("D")).And.Not.Contain(b.ToString("D")).And.Not.Contain(c.ToString("D")), "no account is named");
            }

            Assert.That(Stored(a), Is.EqualTo(b.ToString()));
            Assert.That(Stored(b), Is.EqualTo(a.ToString()));
            Assert.That(Stored(c), Is.EqualTo(Zero));
        }

        [Test]
        public async Task APartnerWhoseOwnRowPointsAtSomeoneElseIsTakenWhateverTheOtherRowSays()
        {
            Guid a = Person();
            Guid b = Person();
            Guid c = Person();
            Write(b, c);

            (HttpStatusCode status, JsonElement body) = await Partner(m_writer, a, b);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("partner_taken"));
            Assert.That(Stored(a), Is.EqualTo(Zero));
            Assert.That(Stored(b), Is.EqualTo(c.ToString()));
        }

        [Test]
        public async Task ABlockedAccountAndAnAccountWithAGodLevelMayBePartnered()
        {
            Guid blocked = Person();
            Guid god = Person(godLevel: 250);
            Assert.That((await Call(HttpMethod.Post, "/v1/users/" + blocked + "/block", m_writer)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode status, JsonElement body) = await Partner(m_writer, blocked, god);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Stored(blocked), Is.EqualTo(god.ToString()));
            Assert.That(Stored(god), Is.EqualTo(blocked.ToString()));
            Assert.That((await Call(HttpMethod.Get, "/v1/users/" + blocked, m_reader)).Body.GetProperty("state").GetString(), Is.EqualTo("blocked"), "it is still blocked");
        }

        [Test]
        public async Task NoTokenIsEndedByAPartnership()
        {
            Guid a = Person();
            Guid b = Person();
            IssuedToken own = await Issue(a, PrincipalKind.User, AdminScopes.UsersRead);
            IssuedToken service = await Issue(m_reserve, PrincipalKind.Service, AdminScopes.UsersWrite);

            Assert.That((await Partner(service.Token, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await End(service.Token, a)).Status, Is.EqualTo(HttpStatusCode.OK));

            Assert.That((await m_store.ValidateAsync(own.Token)).IsValid, Is.True, "the account's own token still works");
            Assert.That((await m_store.ValidateAsync(service.Token)).IsValid, Is.True);
        }

        // ---- the takeover rule, on each account ----

        [TestCase(true, TestName = "AServiceTokenCannotPartnerAPlayerWithAnAccountThatMayLogInToTheApi")]
        [TestCase(false, TestName = "AServiceTokenCannotPartnerAnAccountThatMayLogInToTheApiWithAPlayer")]
        public async Task TheTakeoverRuleHoldsOnTheAccountInThePathAndOnThePartner(bool adminIsThePartner)
        {
            Guid player = Person();
            Guid admin = Person();
            m_access.Grant(admin, new[] { AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
            string service = await Service(AdminScopes.UsersWrite);

            (HttpStatusCode status, JsonElement body) = adminIsThePartner ? await Partner(service, player, admin) : await Partner(service, admin, player);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("forbidden"));
            Assert.That(body.GetRawText(), Does.Not.Contain(AdminScopes.AuthLogin), "no scope is named");
            Assert.That(Stored(player), Is.EqualTo(Zero));
            Assert.That(Stored(admin), Is.EqualTo(Zero));

            (HttpStatusCode allowed, JsonElement done) = adminIsThePartner ? await Partner(m_writer, player, admin) : await Partner(m_writer, admin, player);
            Assert.That(allowed, Is.EqualTo(HttpStatusCode.OK), "a login holds auth:login for the rule: " + done.GetRawText());
            Assert.That(Stored(player), Is.EqualTo(admin.ToString()));
        }

        [Test]
        public async Task AnAccountThatIsNotThereIs404BeforeTheTakeoverRuleIsJudged()
        {
            Guid admin = Person();
            m_access.Grant(admin, new[] { AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
            string service = await Service(AdminScopes.UsersWrite);

            (HttpStatusCode status, JsonElement body) = await Partner(service, admin, Guid.NewGuid());

            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("user_not_found"), "the account the route found missing, not a missing route");
        }

        // ---- the two rows are written together ----

        [TestCase(true, TestName = "WhenTheWriteOfTheAccountInThePathFailsNeitherRowChanges")]
        [TestCase(false, TestName = "WhenTheWriteOfThePartnerFailsNeitherRowChanges")]
        public async Task WhenOneOfTheTwoWritesFailsNeitherRowChanges(bool failOnThePathAccount)
        {
            Guid a = Person();
            Guid b = Person();
            Guid refuses = failOnThePathAccount ? a : b;
            string trigger = "partner_test_" + Guid.NewGuid().ToString("N").Substring(0, 12);

            // Whichever of the two rows is written second, the database refuses to change this one's partner: the write of the other must be taken back.
            Sql("CREATE TRIGGER " + trigger + " BEFORE UPDATE ON users FOR EACH ROW BEGIN IF NEW.UUID = '" + refuses + "' AND NEW.partner <> OLD.partner THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'refused for the test'; END IF; END");
            try
            {
                (HttpStatusCode status, JsonElement body) = await Partner(m_writer, a, b);

                Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body.GetRawText());
                Assert.That(Error(body), Is.EqualTo("unavailable"));
                Assert.That(Stored(a), Is.EqualTo(Zero), "neither row is written");
                Assert.That(Stored(b), Is.EqualTo(Zero), "neither row is written");
            }
            finally
            {
                Sql("DROP TRIGGER IF EXISTS " + trigger);
            }
        }

        [TestCase(true, TestName = "WhenOneOfTheTwoEndingWritesFailsNeitherRowChangesStartingWithThePathAccount")]
        [TestCase(false, TestName = "WhenOneOfTheTwoEndingWritesFailsNeitherRowChangesStartingWithThePartner")]
        public async Task WhenOneOfTheTwoWritesOfAnEndFailsNeitherRowChanges(bool failOnThePathAccount)
        {
            Guid a = Person();
            Guid b = Person();
            Write(a, b);
            Write(b, a);
            Guid refuses = failOnThePathAccount ? a : b;
            string trigger = "partner_test_" + Guid.NewGuid().ToString("N").Substring(0, 12);

            Sql("CREATE TRIGGER " + trigger + " BEFORE UPDATE ON users FOR EACH ROW BEGIN IF NEW.UUID = '" + refuses + "' AND NEW.partner <> OLD.partner THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'refused for the test'; END IF; END");
            try
            {
                (HttpStatusCode status, JsonElement body) = await End(m_writer, a);

                Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body.GetRawText());
                Assert.That(Stored(a), Is.EqualTo(b.ToString()));
                Assert.That(Stored(b), Is.EqualTo(a.ToString()));
            }
            finally
            {
                Sql("DROP TRIGGER IF EXISTS " + trigger);
            }
        }

        [Test]
        public async Task ADatabaseThatCannotBeReachedIs503ForBothRoutesAndChangesNothing()
        {
            Guid a = Person();
            Guid b = Person();
            string token = await Service(AdminScopes.UsersWrite);

            (HttpStatusCode put, JsonElement putBody) = await Send(m_brokenHttp, HttpMethod.Put, "/v1/users/" + a + "/partner", token, new { partnerId = b });
            (HttpStatusCode delete, JsonElement deleteBody) = await Send(m_brokenHttp, HttpMethod.Delete, "/v1/users/" + a + "/partner", token, null);

            Assert.That(put, Is.EqualTo(HttpStatusCode.ServiceUnavailable), putBody.GetRawText());
            Assert.That(delete, Is.EqualTo(HttpStatusCode.ServiceUnavailable), deleteBody.GetRawText());
            Assert.That(Error(putBody), Is.EqualTo("unavailable"));
            Assert.That(Stored(a), Is.EqualTo(Zero));
        }

        // ---- partnerships made at once ----

        private async Task<(HttpStatusCode Status, JsonElement Body)[]> AtOnce(params (Guid Id, Guid Partner)[] requests)
        {
            TaskCompletionSource gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            List<Task<(HttpStatusCode Status, JsonElement Body)>> calls = new List<Task<(HttpStatusCode Status, JsonElement Body)>>();
            foreach ((Guid id, Guid partner) in requests)
            {
                string token = await Token(AdminScopes.UsersWrite);
                calls.Add(Task.Run(async () =>
                {
                    await gate.Task;
                    return await Partner(token, id, partner);
                }));
            }

            gate.SetResult();
            return await Task.WhenAll(calls);
        }

        [TestCase(true, true, TestName = "ThePartnershipLocksTheLowerIdFirstWhenTheRequestNamesTheLowerFirst")]
        [TestCase(true, false, TestName = "ThePartnershipLocksTheLowerIdFirstWhenTheRequestNamesTheHigherFirst")]
        [TestCase(false, true, TestName = "TheEndLocksTheLowerIdFirstWhenTheRequestNamesTheLower")]
        [TestCase(false, false, TestName = "TheEndLocksTheLowerIdFirstWhenTheRequestNamesTheHigher")]
        public async Task TheTwoRowsAreLockedInIdOrderWhicheverAccountTheRequestNamesFirst(bool partnership, bool namesTheLower)
        {
            Guid x = Person();
            Guid y = Person();
            (Guid lower, Guid higher) = string.CompareOrdinal(x.ToString("D"), y.ToString("D")) < 0 ? (x, y) : (y, x);
            if (!partnership)
            {
                Write(lower, higher);
                Write(higher, lower);
            }

            using MySqlConnection holder = new MySqlConnection(HalcyonDatabase.CoreConnectionString);
            holder.Open();
            using MySqlTransaction held = holder.BeginTransaction();
            using (MySqlCommand lockLower = new MySqlCommand("SELECT UUID FROM users WHERE UUID = @id FOR UPDATE", holder, held))
            {
                lockLower.Parameters.AddWithValue("@id", lower.ToString());
                lockLower.ExecuteScalar();
            }

            Guid named = namesTheLower ? lower : higher;
            Guid other = namesTheLower ? higher : lower;
            Task<(HttpStatusCode Status, JsonElement Body)> request = Task.Run(() => partnership ? Partner(m_writer, named, other) : End(m_writer, named));

            // The request has the lower row to wait for. Given time to take its locks, it must not hold the higher one: a request that took the rows in the order it was given them would hold it here, and two requests that name the two accounts the
            // other way round could wait for each other.
            await Task.Delay(1500);
            Assert.That(request.IsCompleted, Is.False, "the request waits for the lower row");
            using (MySqlConnection probe = new MySqlConnection(HalcyonDatabase.CoreConnectionString))
            {
                probe.Open();
                using MySqlTransaction probing = probe.BeginTransaction();
                using MySqlCommand lockHigher = new MySqlCommand("SELECT UUID FROM users WHERE UUID = @id FOR UPDATE NOWAIT", probe, probing);
                lockHigher.Parameters.AddWithValue("@id", higher.ToString());
                Assert.That(lockHigher.ExecuteScalar(), Is.EqualTo(higher.ToString()), "the higher row is free while the request waits for the lower");
                probing.Rollback();
            }

            held.Rollback();
            (HttpStatusCode status, JsonElement body) = await request;
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Stored(lower), Is.EqualTo(partnership ? higher.ToString() : Zero));
        }

        [Test]
        public async Task OfAWithBAndBWithCAtOnceExactlyOneWinsTheOtherIs409AndNothingDeadlocks()
        {
            for (int round = 0; round < 12; round++)
            {
                Guid a = Person();
                Guid b = Person();
                Guid c = Person();

                (HttpStatusCode Status, JsonElement Body)[] results = await AtOnce((a, b), (b, c));

                string text = round + ": " + string.Join(" | ", results.Select(r => (int)r.Status + " " + r.Body.GetRawText()));
                Assert.That(results.Select(r => r.Status).OrderBy(s => s), Is.EqualTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }), text);
                Assert.That(Error(results.Single(r => r.Status == HttpStatusCode.Conflict).Body), Is.EqualTo("partner_taken"), text);
                if (results[0].Status == HttpStatusCode.OK)
                {
                    Assert.That((Stored(a), Stored(b), Stored(c)), Is.EqualTo((b.ToString(), a.ToString(), Zero)), text);
                }
                else
                {
                    Assert.That((Stored(a), Stored(b), Stored(c)), Is.EqualTo((Zero, c.ToString(), b.ToString())), text);
                }
            }
        }

        [Test]
        public async Task OfAWithBAndCWithAAtOnceExactlyOneWinsTheOtherIs409AndNothingDeadlocks()
        {
            for (int round = 0; round < 12; round++)
            {
                Guid a = Person();
                Guid b = Person();
                Guid c = Person();

                (HttpStatusCode Status, JsonElement Body)[] results = await AtOnce((a, b), (c, a));

                string text = round + ": " + string.Join(" | ", results.Select(r => (int)r.Status + " " + r.Body.GetRawText()));
                Assert.That(results.Select(r => r.Status).OrderBy(s => s), Is.EqualTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }), text);
                Assert.That(Error(results.Single(r => r.Status == HttpStatusCode.Conflict).Body), Is.EqualTo("partner_taken"), text);
                if (results[0].Status == HttpStatusCode.OK)
                {
                    Assert.That((Stored(a), Stored(b), Stored(c)), Is.EqualTo((b.ToString(), a.ToString(), Zero)), text);
                }
                else
                {
                    Assert.That((Stored(a), Stored(b), Stored(c)), Is.EqualTo((c.ToString(), Zero, a.ToString())), text);
                }
            }
        }

        [Test]
        public async Task TheSamePairFromBothSidesAtOnceIsOneChangeAndOneRepeat()
        {
            for (int round = 0; round < 8; round++)
            {
                Guid a = Person();
                Guid b = Person();

                (HttpStatusCode Status, JsonElement Body)[] results = await AtOnce((a, b), (b, a));

                string text = round + ": " + string.Join(" | ", results.Select(r => (int)r.Status + " " + r.Body.GetRawText()));
                Assert.That(results.Select(r => r.Status), Is.All.EqualTo(HttpStatusCode.OK), text);
                Assert.That(results.Count(r => Changed(r.Body)), Is.EqualTo(1), text);
                Assert.That((Stored(a), Stored(b)), Is.EqualTo((b.ToString(), a.ToString())), text);
            }
        }

        [Test]
        public async Task PartnershipsThatDoNotTouchEachOtherAreAllMadeAtOnce()
        {
            Guid[] people = Enumerable.Range(0, 8).Select(_ => Person()).ToArray();

            (HttpStatusCode Status, JsonElement Body)[] results = await AtOnce((people[0], people[1]), (people[2], people[3]), (people[4], people[5]), (people[7], people[6]));

            Assert.That(results.Select(r => r.Status), Is.All.EqualTo(HttpStatusCode.OK), string.Join(" | ", results.Select(r => r.Body.GetRawText())));
            Assert.That(Stored(people[1]), Is.EqualTo(people[0].ToString()));
            Assert.That(Stored(people[3]), Is.EqualTo(people[2].ToString()));
            Assert.That(Stored(people[5]), Is.EqualTo(people[4].ToString()));
            Assert.That(Stored(people[6]), Is.EqualTo(people[7].ToString()));
        }

        [Test]
        public async Task AnEndAndAPartnershipAtOnceLeaveEveryRowAsOneOfTheTwoOrdersWouldHaveLeftIt()
        {
            for (int round = 0; round < 8; round++)
            {
                Guid a = Person();
                Guid b = Person();
                Guid c = Person();
                Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));
                string ender = await Token(AdminScopes.UsersWrite);
                string maker = await Token(AdminScopes.UsersWrite);
                TaskCompletionSource gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<(HttpStatusCode Status, JsonElement Body)> end = Task.Run(async () => { await gate.Task; return await End(ender, b); });
                Task<(HttpStatusCode Status, JsonElement Body)> make = Task.Run(async () => { await gate.Task; return await Partner(maker, c, a); });

                gate.SetResult();
                (HttpStatusCode Status, JsonElement Body) ended = await end;
                (HttpStatusCode Status, JsonElement Body) made = await make;

                string text = round + ": " + ended.Body.GetRawText() + " | " + made.Body.GetRawText();
                Assert.That(ended.Status, Is.EqualTo(HttpStatusCode.OK), text);
                Assert.That(Stored(b), Is.EqualTo(Zero), text);
                if (made.Status == HttpStatusCode.OK)
                    Assert.That((Stored(a), Stored(c)), Is.EqualTo((c.ToString(), a.ToString())), "the end came first: " + text);
                else
                    Assert.That((made.Status, Error(made.Body), Stored(a), Stored(c)), Is.EqualTo((HttpStatusCode.Conflict, "partner_taken", Zero, Zero)), "the partnership came first: " + text);
            }
        }

        // ---- DELETE: the end of a partnership ----

        [Test]
        public async Task EndingClearsBothRowsAndAnswersChangedAndTheFormerPartner()
        {
            Guid a = Person();
            Guid b = Person();
            Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode status, JsonElement body) = await End(m_writer, a);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "changed", "formerPartnerId" }));
            Assert.That(Changed(body), Is.True);
            Assert.That(body.GetProperty("formerPartnerId").GetGuid(), Is.EqualTo(b));
            Assert.That(Stored(a), Is.EqualTo(Zero));
            Assert.That(Stored(b), Is.EqualTo(Zero));
            Assert.That((await Call(HttpMethod.Get, "/v1/users/" + a, m_reader)).Body.GetProperty("partnerId").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task EndingOnTheWordOfThePartnerClearsBothRowsToo()
        {
            Guid a = Person();
            Guid b = Person();
            Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode status, JsonElement body) = await End(m_writer, b);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("formerPartnerId").GetGuid(), Is.EqualTo(a));
            Assert.That(Stored(a), Is.EqualTo(Zero));
            Assert.That(Stored(b), Is.EqualTo(Zero));
        }

        [Test]
        public async Task AnEndThatFindsOnlyOneRowPointingBackClearsTheOneRow()
        {
            Guid a = Person();
            Guid b = Person();
            Write(a, b);

            (HttpStatusCode status, JsonElement body) = await End(m_writer, a);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Changed(body), Is.True);
            Assert.That(body.GetProperty("formerPartnerId").GetGuid(), Is.EqualTo(b));
            Assert.That(Stored(a), Is.EqualTo(Zero));
            Assert.That(Stored(b), Is.EqualTo(Zero));
        }

        [Test]
        public async Task AnEndLeavesAPartnersRowThatPointsAtSomeoneElseAlone()
        {
            Guid a = Person();
            Guid b = Person();
            Guid c = Person();
            Write(a, b);
            Write(b, c);
            Write(c, b);

            (HttpStatusCode status, JsonElement body) = await End(m_writer, a);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Changed(body), Is.True);
            Assert.That(Stored(a), Is.EqualTo(Zero));
            Assert.That(Stored(b), Is.EqualTo(c.ToString()), "b's own partnership is not a's to end");
            Assert.That(Stored(c), Is.EqualTo(b.ToString()));
        }

        [Test]
        public async Task AnEndForAnAccountWithNoPartnerIsChangedFalseWithNoFormerPartner()
        {
            Guid a = Person();

            (HttpStatusCode status, JsonElement body) = await End(m_writer, a);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Changed(body), Is.False);
            Assert.That(body.GetProperty("formerPartnerId").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(Stored(a), Is.EqualTo(Zero));
        }

        [Test]
        public async Task AnEndIsASetStateSoAnotherEndIsChangedFalse()
        {
            Guid a = Person();
            Guid b = Person();
            Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Changed((await End(m_writer, a)).Body), Is.True);

            (HttpStatusCode status, JsonElement body) = await End(m_writer, a);
            (HttpStatusCode other, JsonElement otherBody) = await End(m_writer, b);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Changed(body), Is.False);
            Assert.That(other, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Changed(otherBody), Is.False);
        }

        [Test]
        public async Task AFormerPairMayPartnerOthersAfterTheEnd()
        {
            Guid a = Person();
            Guid b = Person();
            Guid c = Person();
            Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await End(m_writer, a)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode status, JsonElement body) = await Partner(m_writer, a, c);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Stored(a), Is.EqualTo(c.ToString()));
            Assert.That(Stored(c), Is.EqualTo(a.ToString()));
        }

        [Test]
        public async Task EndingForAnAccountThatIsNotThereIs404AndForASoftDeletedOneIs409()
        {
            Guid gone = Person();
            Guid partner = Person();
            Write(gone, partner);
            Write(partner, gone);
            Assert.That((await Call(HttpMethod.Delete, "/v1/users/" + gone, m_writer)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode missing, JsonElement missingBody) = await End(m_writer, Guid.NewGuid());
            (HttpStatusCode deleted, JsonElement deletedBody) = await End(m_writer, gone);

            Assert.That(missing, Is.EqualTo(HttpStatusCode.NotFound), missingBody.GetRawText());
            Assert.That(Error(missingBody), Is.EqualTo("user_not_found"));
            Assert.That(deleted, Is.EqualTo(HttpStatusCode.Conflict), deletedBody.GetRawText());
            Assert.That(Error(deletedBody), Is.EqualTo("user_deleted"));
            Assert.That(Stored(gone), Is.EqualTo(partner.ToString()));
            Assert.That(Stored(partner), Is.EqualTo(gone.ToString()));
        }

        [Test]
        public async Task ASurvivorCanEndAPartnershipWithAnAccountThatWasDeleted()
        {
            Guid survivor = Person();
            Guid gone = Person();
            Write(survivor, gone);
            Write(gone, survivor);
            Assert.That((await Call(HttpMethod.Delete, "/v1/users/" + gone, m_writer)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode status, JsonElement body) = await End(m_writer, survivor);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Changed(body), Is.True);
            Assert.That(Stored(survivor), Is.EqualTo(Zero), "the survivor is free to partner again");
            Assert.That(Stored(gone), Is.EqualTo(Zero));
        }

        [Test]
        public async Task APartnerRowThatNoAccountHasIsClearedFromTheOneRowThatPointsAtIt()
        {
            Guid a = Person();
            Write(a, Guid.NewGuid());

            (HttpStatusCode status, JsonElement body) = await End(m_writer, a);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Changed(body), Is.True);
            Assert.That(Stored(a), Is.EqualTo(Zero));
        }

        [TestCase(true, TestName = "AServiceTokenCannotEndAPartnershipOfAnAccountThatMayLogInToTheApi")]
        [TestCase(false, TestName = "AServiceTokenCannotEndAPartnershipWithAnAccountThatMayLogInToTheApiFromThePlayersSide")]
        public async Task EndingFollowsTheTakeoverRuleOnEveryRowItChanges(bool callOnTheAdmin)
        {
            Guid player = Person();
            Guid admin = Person();
            Write(player, admin);
            Write(admin, player);
            m_access.Grant(admin, new[] { AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
            string service = await Service(AdminScopes.UsersWrite);

            (HttpStatusCode status, JsonElement body) = await End(service, callOnTheAdmin ? admin : player);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("forbidden"));
            Assert.That(body.GetRawText(), Does.Not.Contain(AdminScopes.AuthLogin));
            Assert.That(Stored(player), Is.EqualTo(admin.ToString()), "nothing is cleared, not even the row the caller may change");
            Assert.That(Stored(admin), Is.EqualTo(player.ToString()));

            (HttpStatusCode allowed, JsonElement done) = await End(m_writer, player);
            Assert.That(allowed, Is.EqualTo(HttpStatusCode.OK), "a login holds auth:login for the rule: " + done.GetRawText());
            Assert.That(Stored(admin), Is.EqualTo(Zero));
        }

        [Test]
        public async Task EndingLeavesAnAdministratorsRowThatDoesNotPointBackAloneSoAServiceTokenMayEndTheOneRowItMayChange()
        {
            Guid player = Person();
            Guid admin = Person();
            Write(player, admin);
            m_access.Grant(admin, new[] { AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
            string service = await Service(AdminScopes.UsersWrite);

            (HttpStatusCode status, JsonElement body) = await End(service, player);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "the administrator's row is not one this request changes: " + body.GetRawText());
            Assert.That(Stored(player), Is.EqualTo(Zero));
        }

        // ---- the audit line ----

        [Test]
        public async Task TheAuditLinesNameBothAccountsByIdAndHoldNoNameOrAddress()
        {
            string firstA = "Audita" + Letters();
            string firstB = "Auditb" + Letters();
            Guid a = Person(firstA);
            Guid b = Person(firstB);

            Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await End(m_writer, a)).Status, Is.EqualTo(HttpStatusCode.OK));

            string[] made = AuditLines("user.partner", a);
            string[] ended = AuditLines("user.partner-end", a);
            Assert.That(made, Has.Length.EqualTo(1));
            Assert.That(made[0], Does.Contain("outcome ok").And.Contain("target " + a.ToString("D")).And.Contain("subject " + b.ToString("D")));
            Assert.That(ended, Has.Length.EqualTo(1));
            Assert.That(ended[0], Does.Contain("outcome ok").And.Contain("target " + a.ToString("D")).And.Contain("subject " + b.ToString("D")), "the former partner is the subject");
            foreach (string line in made.Concat(ended))
                Assert.That(line, Does.Not.Contain(firstA).And.Not.Contain(firstB).And.Not.Contain("@").And.Not.Contain("Resident"));
        }

        [Test]
        public async Task ARefusedPartnershipIsAuditedAsRefusedWithBothIds()
        {
            Guid a = Person();
            Guid b = Person();
            Guid c = Person();
            Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));

            Assert.That((await Partner(m_writer, c, a)).Status, Is.EqualTo(HttpStatusCode.Conflict));

            string[] lines = AuditLines("user.partner", c);
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0], Does.Contain("outcome refused").And.Contain("subject " + a.ToString("D")));
        }

        [Test]
        public async Task AnEndThatChangesNothingIsAuditedWithNoSubject()
        {
            Guid a = Person();

            Assert.That((await End(m_writer, a)).Status, Is.EqualTo(HttpStatusCode.OK));

            string[] lines = AuditLines("user.partner-end", a);
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0], Does.Contain("outcome ok").And.Not.Contain("subject"));
        }

        // ---- the profiles ----

        [Test]
        public async Task TheProfilesThisProcessHoldsAreDroppedForBothAccountsAfterASetAndAnEnd()
        {
            Guid a = Person();
            Guid b = Person();
            Assert.That(m_users.GetUserProfile(new UUID(a), true).Partner, Is.EqualTo(UUID.Zero));
            Assert.That(m_users.GetUserProfile(new UUID(b), true).Partner, Is.EqualTo(UUID.Zero));
            Assert.That(m_users.GetUserProfile(new UUID(a), false), Is.Not.Null, "it is kept now");

            Assert.That((await Partner(m_writer, a, b)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(m_users.GetUserProfile(new UUID(a), false).Partner.Guid, Is.EqualTo(b), "no read of the kept copy answers with no partner");
            Assert.That(m_users.GetUserProfile(new UUID(b), false).Partner.Guid, Is.EqualTo(a));

            Assert.That((await End(m_writer, b)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(m_users.GetUserProfile(new UUID(a), false).Partner, Is.EqualTo(UUID.Zero));
            Assert.That(m_users.GetUserProfile(new UUID(b), false).Partner, Is.EqualTo(UUID.Zero));
        }

        // ---- the rate class ----

        [TestCase(true, TestName = "APartnershipIsCountedInTheWriteRateClassAndAMalformedOneCountsNothing")]
        [TestCase(false, TestName = "AnEndIsCountedInTheWriteRateClassAndAMalformedOneCountsNothing")]
        public async Task TheWriteRateClassCountsEachRoute(bool put)
        {
            Guid a = Person();
            Guid b = Person();
            string token = await Token(AdminScopes.UsersWrite);

            for (int i = 0; i < AdminApiSettings.DefaultRateLimitWritePerMinute; i++)
                Assert.That((await Call(put ? HttpMethod.Put : HttpMethod.Delete, "/v1/users/not-an-id/partner", token, put ? "{ not json" : null)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((put ? await Partner(token, a, b) : await End(token, a)).Status, Is.EqualTo(HttpStatusCode.OK), "malformed requests used none of the budget");

            HttpStatusCode last = HttpStatusCode.OK;
            for (int i = 0; i < AdminApiSettings.DefaultRateLimitWritePerMinute; i++)
            {
                last = (put ? await Partner(token, a, b) : await End(token, a)).Status;
                if (last == HttpStatusCode.TooManyRequests)
                    break;
            }

            Assert.That(last, Is.EqualTo(HttpStatusCode.TooManyRequests), "past the write budget the answer is 429");
        }
    }
}

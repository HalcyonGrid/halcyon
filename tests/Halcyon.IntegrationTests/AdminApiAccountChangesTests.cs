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
    /// <c>PUT /v1/users/{id}/email</c>, <c>/home</c> and <c>/preferences</c>, and the new members of <c>GET /v1/users/{id}</c> (ADR 0052 point 5), over the real core database, the real user data layer and an in-process listener: the shared rules of an
    /// account change (scope, the order of the refusals, the takeover rule, a deleted account, a blocked account, the dropped profile, no token ended, the audit line by id, the rate class, the 503), each route's own input rules, the
    /// home looked up through the grid server, what a region and the regions' preferences call see, and the answer of the read.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class AdminApiAccountChangesTests
    {
        private const string Password = "a long enough password";

        private sealed class TestUsers : UserProfileManager
        {
            public TestUsers(MySQLUserData users, UserDataCaching caching = null) : base(null, caching ?? UserDataCaching.Region)
            {
                AddPlugin(users);
                Passwords = new PasswordVerifier(new Argon2idHasher(new Argon2Settings { MemoryKib = 256, Iterations = 1, Parallelism = 1, MaxConcurrent = 8, AllowLegacyHashes = true }));
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        /// <summary>A clock a test moves by hand, in milliseconds.</summary>
        private sealed class FakeClock
        {
            private ulong m_now = 1000000;
            public ulong Now() { return m_now; }
            public void Advance(int seconds) { m_now += (ulong)seconds * 1000; }
        }

        /// <summary>One route under test: its path, a body that changes an account that is new, and the body of the same change again.</summary>
        public sealed class Route
        {
            public string Attribute;
            public Func<object> Change;
            public string Op;

            public override string ToString() { return Attribute; }
        }

        private static readonly Route[] Routes =
        {
            new Route { Attribute = "email", Op = "user.email", Change = () => new { email = "new-" + Letters() + "@example.org" } },
            new Route { Attribute = "home", Op = "user.home", Change = () => new { regionId = Region.Id, position = new { x = 100, y = 101, z = 102 } } },
            new Route { Attribute = "preferences", Op = "user.preferences", Change = () => new { imToEmail = false, listedInDirectory = true } },
        };

        /// <summary>The grid server's one region, as the fake lookup answers for it.</summary>
        private static readonly HomeRegion Region = new HomeRegion(Guid.Parse("7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d"), ((ulong)(1000 * 256) << 32) | (ulong)(1001 * 256));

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
        private readonly List<Guid> m_lookups = new List<Guid>();
        private bool m_gridDown;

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
            groups.AddRange(AdminApiHosting.AccessGroups(accounts, HalcyonDatabase.CoreConnectionString, m_users, homeRegion: GridServer));
            m_server = new AdminApiServer(settings, groups, null, m_store);
            m_server.Start();
            m_http = new HttpClient { BaseAddress = new Uri(m_server.Addresses.First()), Timeout = TimeSpan.FromSeconds(60) };

            // The same routes over a database nobody answers on: the 503 of a change that cannot be made.
            List<AdminApiRouteGroup> broken = new List<AdminApiRouteGroup>(AdminApiHosting.AccessGroups(accounts, "Server=127.0.0.1;Port=1;Database=none;User ID=none;Password=none;Connection Timeout=2", m_users, homeRegion: GridServer));
            m_brokenServer = new AdminApiServer(new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" }, broken, null, m_store);
            m_brokenServer.Start();
            m_brokenHttp = new HttpClient { BaseAddress = new Uri(m_brokenServer.Addresses.First()), Timeout = TimeSpan.FromSeconds(60) };

            // Someone who always holds every scope, so the lock the account writes take has rows to lock and a token is never the last holder's.
            m_reserve = WebsiteAccount();
            m_access.Grant(m_reserve, AllScopes, MySQLAdminAccess.NobodyGranted, null);
            m_reader = await Token(AdminScopes.UsersRead);
        }

        /// <summary>A caller of its own for each test: the write rate class counts per administrator, and a test that makes accounts and changes them spends a good part of the default budget.</summary>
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

        /// <summary>The grid server as the user server asks it for a region by id: the one region, nothing for any other id, and an exception while the grid server is away.</summary>
        private HomeRegion GridServer(Guid regionId)
        {
            lock (m_lookups)
                m_lookups.Add(regionId);
            if (m_gridDown)
                throw new HttpRequestException("the grid server does not answer");
            return regionId == Region.Id ? Region : null;
        }

        // ---- helpers ----

        private static Guid WebsiteAccount()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            return WebsiteAccountTests.RegisterLikeTheWebsite("Acc", last, Password, "acc-" + last + "@example.org").Guid;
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

        private Task<(HttpStatusCode Status, JsonElement Body)> Put(string attribute, string token, Guid id, object body)
        {
            return Call(HttpMethod.Put, "/v1/users/" + id + "/" + attribute, token, body);
        }

        private Task<(HttpStatusCode Status, JsonElement Body)> Get(Guid id, string token = null)
        {
            return Call(HttpMethod.Get, "/v1/users/" + id, token ?? m_reader);
        }

        private Task<(HttpStatusCode Status, JsonElement Body)> Unblock(Guid id)
        {
            return Call(HttpMethod.Post, "/v1/users/" + id + "/unblock", m_writer, new { });
        }

        private PasswordOutcome ViewerLogin(Guid account, string password)
        {
            UserProfileData profile = m_data.GetUserByUUID(new UUID(account));
            m_users.AuthenticatePassword(profile, LoginSecret.Prefix + LoginSecret.Md5Hex(password), out PasswordOutcome outcome);
            return outcome;
        }

        private async Task<Guid> Account(string first = null, string last = null)
        {
            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users", m_writer, new { firstName = first ?? "Chg" + Letters(), lastName = last ?? "Name", password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
            return body.GetProperty("id").GetGuid();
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

        private static string Email(Guid id)
        {
            return Rows("SELECT email FROM users WHERE UUID = @id", ("@id", id.ToString())).Single()["email"];
        }

        private static Dictionary<string, string> HomeColumns(Guid id)
        {
            return Rows("SELECT homeRegion, homeRegionID, homeLocationX, homeLocationY, homeLocationZ, homeLookAtX, homeLookAtY, homeLookAtZ FROM users WHERE UUID = @id", ("@id", id.ToString())).Single();
        }

        private static List<Dictionary<string, string>> PreferenceRows(Guid id)
        {
            return Rows("SELECT recv_ims_via_email, listed_in_directory FROM userpreferences WHERE user_id = @id", ("@id", id.ToString()));
        }

        private static string Error(JsonElement body)
        {
            return body.TryGetProperty("error", out JsonElement error) ? error.GetString() : null;
        }

        private static string Snapshot(Guid id)
        {
            return string.Join("|", Rows("SELECT email, passwordHash, passwordSalt, homeRegion, homeRegionID, homeLocationX, homeLocationY, homeLocationZ, homeLookAtX, homeLookAtY, homeLookAtZ FROM users WHERE UUID = @id", ("@id", id.ToString()))
                .Single().Values) + "#" + string.Join("|", PreferenceRows(id).SelectMany(r => r.Values));
        }

        // ---- the rules every account change shares ----

        [TestCaseSource(nameof(Routes))]
        public async Task TheScopeIsUsersWriteAndAReadTokenIs403AndNoTokenIs401(Route route)
        {
            Guid id = await Account();

            (HttpStatusCode read, _) = await Put(route.Attribute, m_reader, id, route.Change());
            (HttpStatusCode anonymous, _) = await Put(route.Attribute, null, id, route.Change());
            (HttpStatusCode status, JsonElement body) = await Put(route.Attribute, m_writer, id, route.Change());

            Assert.That(read, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(anonymous, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
        }

        [TestCaseSource(nameof(Routes))]
        public async Task AnIdThatIsNoIdAndABodyThatIsNoBodyAre400(Route route)
        {
            (HttpStatusCode badId, _) = await Call(HttpMethod.Put, "/v1/users/not-an-id/" + route.Attribute, m_writer, route.Change());
            Assert.That(badId, Is.EqualTo(HttpStatusCode.BadRequest));

            Guid id = await Account();
            (HttpStatusCode noBody, _) = await Call(HttpMethod.Put, "/v1/users/" + id + "/" + route.Attribute, m_writer);
            (HttpStatusCode notJson, _) = await Call(HttpMethod.Put, "/v1/users/" + id + "/" + route.Attribute, m_writer, "{ not json");
            (HttpStatusCode notObject, _) = await Call(HttpMethod.Put, "/v1/users/" + id + "/" + route.Attribute, m_writer, "[1,2]");
            Assert.That(noBody, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(notJson, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(notObject, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [TestCaseSource(nameof(Routes))]
        public async Task AnAccountThatIsNotThereIs404AfterTheInputIsCheckedAndBeforeAnyOtherLookup(Route route)
        {
            lock (m_lookups)
                m_lookups.Clear();

            (HttpStatusCode missing, JsonElement body) = await Put(route.Attribute, m_writer, Guid.NewGuid(), route.Change());

            Assert.That(missing, Is.EqualTo(HttpStatusCode.NotFound), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("user_not_found"));
            lock (m_lookups)
                Assert.That(m_lookups, Is.Empty, "the grid server is not asked about an account that is not there");
        }

        [TestCaseSource(nameof(Routes))]
        public async Task ARepeatIs200ChangedFalseAndTouchesNothing(Route route)
        {
            Guid id = await Account();
            object body = route.Change();

            (HttpStatusCode first, JsonElement a) = await Put(route.Attribute, m_writer, id, body);
            string after = Snapshot(id);
            (HttpStatusCode second, JsonElement b) = await Put(route.Attribute, m_writer, id, body);

            Assert.That(first, Is.EqualTo(HttpStatusCode.OK), a.GetRawText());
            Assert.That(a.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(second, Is.EqualTo(HttpStatusCode.OK), b.GetRawText());
            Assert.That(b.GetProperty("changed").GetBoolean(), Is.False);
            Assert.That(Snapshot(id), Is.EqualTo(after));
        }

        [TestCaseSource(nameof(Routes))]
        public async Task AServiceTokenCannotChangeAnAccountThatMayLogInToTheApiButALoginCan(Route route)
        {
            Guid admin = await Account();
            m_access.Grant(admin, new[] { AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
            string service = await Service(AdminScopes.UsersWrite);
            string before = Snapshot(admin);

            (HttpStatusCode status, JsonElement body) = await Put(route.Attribute, service, admin, route.Change());

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("forbidden"));
            Assert.That(body.GetRawText(), Does.Not.Contain(AdminScopes.AuthLogin), "no scope is named");
            Assert.That(Snapshot(admin), Is.EqualTo(before));

            (HttpStatusCode allowed, JsonElement done) = await Put(route.Attribute, m_writer, admin, route.Change());
            Assert.That(allowed, Is.EqualTo(HttpStatusCode.OK), "a login holds auth:login for the rule: " + done.GetRawText());
        }

        [TestCaseSource(nameof(Routes))]
        public async Task ASoftDeletedAccountIs409UserDeletedAndNothingChanges(Route route)
        {
            Guid id = await Account();
            Assert.That((await Call(HttpMethod.Delete, "/v1/users/" + id, m_writer)).Status, Is.EqualTo(HttpStatusCode.OK));
            string before = Snapshot(id);
            lock (m_lookups)
                m_lookups.Clear();

            (HttpStatusCode status, JsonElement body) = await Put(route.Attribute, m_writer, id, route.Change());

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("user_deleted"));
            Assert.That(Snapshot(id), Is.EqualTo(before));
            lock (m_lookups)
                Assert.That(m_lookups, Is.Empty, "the grid server is not asked about an account that is deleted");
        }

        [TestCaseSource(nameof(Routes))]
        public async Task ABlockedAccountAndAnAccountWithAGodLevelMayBeChanged(Route route)
        {
            string suffix = Letters();
            Guid blocked = await Account();
            Assert.That((await Call(HttpMethod.Post, "/v1/users/" + blocked + "/block", m_writer)).Status, Is.EqualTo(HttpStatusCode.OK));
            Guid god = WebsiteAccountTests.RegisterLikeTheWebsite("God" + suffix, "Name", Password, "god-" + suffix + "@example.org", godLevel: 250).Guid;

            (HttpStatusCode first, JsonElement a) = await Put(route.Attribute, m_writer, blocked, route.Change());
            (HttpStatusCode second, JsonElement b) = await Put(route.Attribute, m_writer, god, route.Change());

            Assert.That(first, Is.EqualTo(HttpStatusCode.OK), a.GetRawText());
            Assert.That(second, Is.EqualTo(HttpStatusCode.OK), b.GetRawText());
            Assert.That(Rows("SELECT passwordHash FROM users WHERE UUID = @id", ("@id", blocked.ToString())).Single()["passwordHash"], Is.EqualTo("NoPass"), "it is still blocked");
        }

        [TestCaseSource(nameof(Routes))]
        public async Task NoTokenIsEndedNotTheCallersNorTheChangedAccountsOwn(Route route)
        {
            Guid id = await Account();
            IssuedToken own = await Issue(id, PrincipalKind.User, AdminScopes.UsersRead);
            IssuedToken service = await Issue(m_reserve, PrincipalKind.Service, AdminScopes.UsersWrite);

            (HttpStatusCode status, _) = await Put(route.Attribute, service.Token, id, route.Change());

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await m_store.ValidateAsync(own.Token)).IsValid, Is.True, "the account's own token still works");
            Assert.That((await m_store.ValidateAsync(service.Token)).IsValid, Is.True);
        }

        [TestCaseSource(nameof(Routes))]
        public async Task AChangeIsCountedInTheWriteRateClassAndAMalformedOneCountsNothing(Route route)
        {
            Guid id = await Account();
            string token = await Token(AdminScopes.UsersWrite);
            object body = route.Change();

            for (int i = 0; i < AdminApiSettings.DefaultRateLimitWritePerMinute; i++)
                Assert.That((await Call(HttpMethod.Put, "/v1/users/" + id + "/" + route.Attribute, token, "{ not json")).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await Put(route.Attribute, token, id, body)).Status, Is.EqualTo(HttpStatusCode.OK), "malformed requests used none of the budget");

            HttpStatusCode last = HttpStatusCode.OK;
            for (int i = 0; i < AdminApiSettings.DefaultRateLimitWritePerMinute; i++)
            {
                last = (await Put(route.Attribute, token, id, body)).Status;
                if (last == HttpStatusCode.TooManyRequests)
                    break;
            }

            Assert.That(last, Is.EqualTo(HttpStatusCode.TooManyRequests), "past the write budget the answer is 429");
        }

        [TestCaseSource(nameof(Routes))]
        public async Task TheAuditLineNamesTheAccountByIdAndHoldsNoValue(Route route)
        {
            Guid id = await Account();
            string email = "audit-" + Letters() + "@example.org";
            object body = route.Attribute == "email" ? new { email } : route.Change();

            (HttpStatusCode ok, _) = await Put(route.Attribute, m_writer, id, body);

            Assert.That(ok, Is.EqualTo(HttpStatusCode.OK));
            string[] lines = m_log.Text().Split('\n').Where(l => l.Contains("op " + route.Op, StringComparison.Ordinal) && l.Contains(id.ToString("D"), StringComparison.Ordinal)).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0], Does.Contain("outcome ok").And.Contain("target " + id.ToString("D")));
            Assert.That(lines[0], Does.Not.Contain(email).And.Not.Contain("@").And.Not.Contain(Region.Id.ToString("D")));
        }

        [TestCaseSource(nameof(Routes))]
        public async Task ADatabaseThatCannotBeReachedIs503AndChangesNothing(Route route)
        {
            Guid id = await Account();
            string token = await Service(AdminScopes.UsersWrite);
            string before = Snapshot(id);

            (HttpStatusCode status, JsonElement body) = await Send(m_brokenHttp, HttpMethod.Put, "/v1/users/" + id + "/" + route.Attribute, token, route.Change());

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("unavailable"));
            Assert.That(Snapshot(id), Is.EqualTo(before));
        }

        [Test]
        public async Task TheProfileThisProcessHoldsIsDroppedSoTheNextReadHasTheNewEmailAndTheNewHome()
        {
            Guid id = await Account();
            Assert.That(m_users.GetUserProfile(new UUID(id), true).HomeRegionID, Is.Not.EqualTo(new UUID(Region.Id)));
            Assert.That(m_users.GetUserProfile(new UUID(id), false).Email, Is.Not.Null, "it is kept now");

            Assert.That((await Put("email", m_writer, id, new { email = "kept-" + Letters() + "@example.org" })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(m_users.GetUserProfile(new UUID(id), false).Email, Is.EqualTo(Email(id)), "no read of the kept copy answers with the old address");

            Assert.That((await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x = 10, y = 20, z = 30 } })).Status, Is.EqualTo(HttpStatusCode.OK));
            UserProfileData fresh = m_users.GetUserProfile(new UUID(id), false);
            Assert.That(fresh.HomeRegionID.Guid, Is.EqualTo(Region.Id));
            Assert.That(fresh.HomeRegion, Is.EqualTo(Region.Handle));
        }

        // ---- the email ----

        [Test]
        public async Task AnEmailIsStoredAndTheAnswerIsChangedAloneWithoutTheAddress()
        {
            Guid id = await Account();
            string email = "Jane." + Letters() + "@Example.org";

            (HttpStatusCode status, JsonElement body) = await Put("email", m_writer, id, new { email });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "changed" }));
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(Email(id), Is.EqualTo(email), "stored as given");
            Assert.That((await Get(id)).Body.GetProperty("email").GetString(), Is.EqualTo(email));
        }

        [Test]
        public async Task NullClearsTheEmailAndARepeatIsChangedFalse()
        {
            Guid id = await Account();
            Assert.That((await Put("email", m_writer, id, new { email = "to-clear-" + Letters() + "@example.org" })).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode status, JsonElement body) = await Put("email", m_writer, id, "{\"email\": null}");
            (HttpStatusCode again, JsonElement repeat) = await Put("email", m_writer, id, "{\"email\": null}");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(Email(id) ?? string.Empty, Is.Empty);
            Assert.That(again, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(repeat.GetProperty("changed").GetBoolean(), Is.False);
        }

        [Test]
        public async Task TwoAccountsMayShareOneEmail()
        {
            string shared = "shared-" + Letters() + "@example.org";
            Guid one = await Account();
            Guid two = await Account();

            Assert.That((await Put("email", m_writer, one, new { email = shared })).Status, Is.EqualTo(HttpStatusCode.OK));
            (HttpStatusCode status, JsonElement body) = await Put("email", m_writer, two, new { email = shared });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(Email(two), Is.EqualTo(shared));
        }

        [TestCase("{}", TestName = "NoEmailMember")]
        [TestCase("{\"email\": \"\"}", TestName = "AnEmptyEmail")]
        [TestCase("{\"email\": 5}", TestName = "ANumber")]
        [TestCase("{\"email\": true}", TestName = "ABoolean")]
        [TestCase("{\"email\": [\"a@b.c\"]}", TestName = "AnArray")]
        [TestCase("{\"email\": \"nobody.example.org\"}", TestName = "NoAt")]
        [TestCase("{\"email\": \"a@b@example.org\"}", TestName = "TwoAts")]
        [TestCase("{\"email\": \"a@localhost\"}", TestName = "NoDottedDomain")]
        [TestCase("{\"email\": \"a@.example.org\"}", TestName = "ADomainThatStartsWithADot")]
        [TestCase("{\"email\": \"a@example..org\"}", TestName = "ADomainWithTwoDots")]
        [TestCase("{\"email\": \"a b@example.org\"}", TestName = "ASpace")]
        [TestCase("{\"email\": \"j\\u00fcrgen@example.org\"}", TestName = "NonAscii")]
        [TestCase("{\"email\": \"tab\\t@example.org\"}", TestName = "AControlCharacter")]
        [TestCase("{\"email\": \"a@b.c\", \"other\": 1}", TestName = "AMemberItDoesNotKnow")]
        [TestCase("{\"email\": \"a@b.c\", \"email\": \"d@e.f\"}", TestName = "TheMemberTwice")]
        public async Task AnEmailThatIsNoEmailIs400AndNothingChanges(string json)
        {
            Guid id = await Account();
            string before = Snapshot(id);

            (HttpStatusCode status, JsonElement body) = await Put("email", m_writer, id, json);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("invalid_request"));
            Assert.That(Snapshot(id), Is.EqualTo(before));
            Assert.That(body.GetRawText(), Does.Not.Contain("example.org").And.Not.Contain("nobody"), "the message names the field, never the value");
        }

        [Test]
        public async Task AnEmailOf250CharactersIsTakenAndOf251Is400()
        {
            Guid id = await Account();
            string longest = new string('a', 64) + "@" + new string('b', 250 - 64 - 1 - 4) + ".org";
            Assert.That(longest, Has.Length.EqualTo(250));

            (HttpStatusCode ok, JsonElement body) = await Put("email", m_writer, id, new { email = longest });
            (HttpStatusCode tooLong, _) = await Put("email", m_writer, id, new { email = longest + "x" });

            Assert.That(ok, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Email(id), Is.EqualTo(longest));
            Assert.That(tooLong, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task TheFormOfADeletedAccountsAddressIs400WhosoeverIdItHolds()
        {
            Guid id = await Account();
            string before = Snapshot(id);

            (HttpStatusCode own, _) = await Put("email", m_writer, id, new { email = "deleted+" + id.ToString("N") + "@deleted.invalid" });
            (HttpStatusCode other, _) = await Put("email", m_writer, id, new { email = "deleted+" + Guid.NewGuid().ToString("N") + "@deleted.invalid" });
            (HttpStatusCode upper, _) = await Put("email", m_writer, id, new { email = "Deleted+" + id.ToString("N").ToUpperInvariant() + "@Deleted.Invalid" });

            Assert.That(own, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(other, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(upper, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Snapshot(id), Is.EqualTo(before));
        }

        [Test]
        public async Task AnEmailIsJudgedBeforeTheAccountIsLookedFor()
        {
            (HttpStatusCode status, _) = await Put("email", m_writer, Guid.NewGuid(), new { email = "no-at-sign" });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task ChangingTheEmailOfAnAccountTheWebsiteBlockedWithItsSaltKeepsItBlockedWhileTheAddressFitsTheSalt()
        {
            // The website's block: the salt is set to the email. An email change that left the salt alone would unblock the account.
            string suffix = Letters();
            string oldEmail = "salt-" + suffix + "@example.org";
            Guid id = WebsiteAccountTests.RegisterLikeTheWebsite("Salt" + suffix, "Name", Password, oldEmail).Guid;
            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", ("@id", id.ToString()));
            Assert.That((await Get(id)).Body.GetProperty("state").GetString(), Is.EqualTo("blocked"));

            (HttpStatusCode short1, JsonElement a) = await Put("email", m_writer, id, new { email = "s2-" + suffix + "@x.org" });
            Assert.That(short1, Is.EqualTo(HttpStatusCode.OK), a.GetRawText());
            Assert.That((await Get(id)).Body.GetProperty("state").GetString(), Is.EqualTo("blocked"), "the new address still fits the salt column and carries the block");
            Assert.That(Rows("SELECT passwordSalt, email FROM users WHERE UUID = @id", ("@id", id.ToString())).Single().Values.Distinct().Count(), Is.EqualTo(1), "salt and email are one");

            Assert.That((await Unblock(id)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(ViewerLogin(id, Password), Is.EqualTo(PasswordOutcome.Accepted), "the old password signs in again after the unblock");
        }

        [TestCase("a-much-longer-address-than-32-{0}@example.org", TestName = "ALegacyHashBlockedByTheWebsiteIsNotChangedToAnAddressTooLongForTheSalt")]
        [TestCase(null, TestName = "ALegacyHashBlockedByTheWebsiteIsNotChangedToNoAddress")]
        public async Task AnEmailThatCannotCarryTheWebsitesBlockIsRefusedWhenTheOnlyHashIsALegacyOneAndNothingChanges(string address)
        {
            string suffix = Letters();
            Guid id = WebsiteAccountTests.RegisterLikeTheWebsite("Salt" + suffix, "Name", Password, "salt-" + suffix + "@example.org").Guid;
            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", ("@id", id.ToString()));
            string before = Snapshot(id);

            (HttpStatusCode status, JsonElement body) = await Put("email", m_writer, id, address == null ? "{\"email\": null}" : new { email = string.Format(address, suffix) });

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("password_would_be_lost"));
            Assert.That(body.GetRawText(), Does.Not.Contain("example.org"), "the answer repeats no address");
            Assert.That(Snapshot(id), Is.EqualTo(before), "nothing changed");
            Assert.That(Rows("SELECT passwordHash2 FROM users WHERE UUID = @id", ("@id", id.ToString())).Single()["passwordHash2"], Is.Null);
            Assert.That((await Get(id)).Body.GetProperty("state").GetString(), Is.EqualTo("blocked"));

            Assert.That((await Unblock(id)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(ViewerLogin(id, Password), Is.EqualTo(PasswordOutcome.Accepted), "the legacy password is still there");
        }

        [TestCase("a-much-longer-address-than-32-{0}@example.org", TestName = "AnArgon2idAccountBlockedByTheWebsitesSaltBecomesNoPassForAnAddressTooLong")]
        [TestCase(null, TestName = "AnArgon2idAccountBlockedByTheWebsitesSaltBecomesNoPassForNoAddress")]
        public async Task AnArgon2idHashIsKeptWhenTheWebsitesBlockCannotBeCarriedAndAnUnblockRestoresTheOldPassword(string address)
        {
            Guid id = await Account();
            Dictionary<string, string> hashes = Rows("SELECT passwordHash2, passwordMarker FROM users WHERE UUID = @id", ("@id", id.ToString())).Single();
            // An account made through the API has no address to carry the website's marker: the website's block is the salt set to a short email.
            Sql("UPDATE users SET email = @e, passwordSalt = @e WHERE UUID = @id", ("@id", id.ToString()), ("@e", "salt-" + Letters() + "@example.org"));
            Assert.That((await Get(id)).Body.GetProperty("state").GetString(), Is.EqualTo("blocked"));

            (HttpStatusCode status, JsonElement body) = await Put("email", m_writer, id, address == null ? "{\"email\": null}" : new { email = string.Format(address, Letters()) });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Dictionary<string, string> row = Rows("SELECT passwordHash, passwordSalt, passwordHash2, passwordMarker FROM users WHERE UUID = @id", ("@id", id.ToString())).Single();
            Assert.That(row["passwordHash"], Is.EqualTo("NoPass"));
            Assert.That(row["passwordHash2"], Is.EqualTo(hashes["passwordHash2"]), "the Argon2id hash is kept");
            Assert.That(row["passwordMarker"], Is.EqualTo(hashes["passwordMarker"]));
            Assert.That((await Get(id)).Body.GetProperty("state").GetString(), Is.EqualTo("blocked"));

            Assert.That((await Unblock(id)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(ViewerLogin(id, Password), Is.EqualTo(PasswordOutcome.Accepted), "the old password signs in again after the unblock");
        }

        [Test]
        public async Task AnAccountWithAStaleArgon2idHashAndANewerLegacyOneIsTreatedAsALegacyAccount()
        {
            // The website reset the password after the upgrade: the legacy hash is the credential and the Argon2id columns are stale, so NoPass would lose it.
            string suffix = Letters();
            Guid id = WebsiteAccountTests.RegisterLikeTheWebsite("Salt" + suffix, "Name", Password, "salt-" + suffix + "@example.org").Guid;
            Sql("UPDATE users SET passwordSalt = email, passwordHash2 = @h2, passwordScheme = 'argon2id', passwordMarker = @marker WHERE UUID = @id", ("@id", id.ToString()), ("@h2", "$argon2id$stale"), ("@marker", new string('a', 64)));
            string before = Snapshot(id);

            (HttpStatusCode status, JsonElement body) = await Put("email", m_writer, id, "{\"email\": null}");

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("password_would_be_lost"));
            Assert.That(Snapshot(id), Is.EqualTo(before));
        }

        [Test]
        public async Task ChangingTheEmailOfAnAccountThatIsNotBlockedLeavesItsPasswordAndSaltAlone()
        {
            Guid id = await Account();
            Dictionary<string, string> before = Rows("SELECT passwordHash, passwordSalt, passwordHash2, passwordMarker FROM users WHERE UUID = @id", ("@id", id.ToString())).Single();

            Assert.That((await Put("email", m_writer, id, new { email = "same-" + Letters() + "@example.org" })).Status, Is.EqualTo(HttpStatusCode.OK));

            Assert.That(Rows("SELECT passwordHash, passwordSalt, passwordHash2, passwordMarker FROM users WHERE UUID = @id", ("@id", id.ToString())).Single(), Is.EqualTo(before));
            Assert.That((await Get(id)).Body.GetProperty("state").GetString(), Is.EqualTo("active"));
        }

        // ---- the home ----

        [Test]
        public async Task AHomeIsStoredInTheColumnsAnInWorldSetHomeWritesAndTheAnswerHasTheRegionPositionAndLookAt()
        {
            Guid id = await Account();

            (HttpStatusCode status, JsonElement body) = await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x = 128.5, y = 64, z = 25.25 }, lookAt = new { x = 0, y = 3, z = 4 } });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("regionId").GetGuid(), Is.EqualTo(Region.Id));
            Assert.That(body.GetProperty("position").GetProperty("x").GetDouble(), Is.EqualTo(128.5));
            Assert.That(body.GetProperty("position").GetProperty("y").GetDouble(), Is.EqualTo(64));
            Assert.That(body.GetProperty("position").GetProperty("z").GetDouble(), Is.EqualTo(25.25));
            Assert.That(body.GetProperty("lookAt").GetProperty("x").GetDouble(), Is.EqualTo(0).Within(1e-6));
            Assert.That(body.GetProperty("lookAt").GetProperty("y").GetDouble(), Is.EqualTo(0.6).Within(1e-6), "stored normalised");
            Assert.That(body.GetProperty("lookAt").GetProperty("z").GetDouble(), Is.EqualTo(0.8).Within(1e-6));

            Dictionary<string, string> columns = HomeColumns(id);
            Assert.That(columns["homeRegion"], Is.EqualTo(Region.Handle.ToString(CultureInfo.InvariantCulture)), "the handle the grid server gave");
            Assert.That(columns["homeRegionID"], Is.EqualTo(Region.Id.ToString("D")));
            Assert.That(double.Parse(columns["homeLocationX"], CultureInfo.InvariantCulture), Is.EqualTo(128.5));
            Assert.That(double.Parse(columns["homeLocationZ"], CultureInfo.InvariantCulture), Is.EqualTo(25.25));
            Assert.That(double.Parse(columns["homeLookAtY"], CultureInfo.InvariantCulture), Is.EqualTo(0.6).Within(1e-6));

            JsonElement read = (await Get(id)).Body.GetProperty("home");
            Assert.That(read.GetProperty("regionId").GetGuid(), Is.EqualTo(Region.Id));
            Assert.That(read.GetProperty("position").GetProperty("z").GetDouble(), Is.EqualTo(25.25));
            Assert.That(read.GetProperty("lookAt").GetProperty("y").GetDouble(), Is.EqualTo(body.GetProperty("lookAt").GetProperty("y").GetDouble()), "the read shows what the write answered");
        }

        [Test]
        public async Task ALookAtLeftOutIsOneZeroZeroAndANormalisedOneRepeatsAsChangedFalse()
        {
            Guid id = await Account();
            object body = new { regionId = Region.Id, position = new { x = 1, y = 2, z = 3 }, lookAt = new { x = 1, y = 1, z = 1 } };

            (HttpStatusCode first, JsonElement a) = await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x = 1, y = 2, z = 3 } });
            Assert.That(first, Is.EqualTo(HttpStatusCode.OK), a.GetRawText());
            Assert.That(a.GetProperty("lookAt").GetProperty("x").GetDouble(), Is.EqualTo(1));
            Assert.That(a.GetProperty("lookAt").GetProperty("y").GetDouble(), Is.EqualTo(0));
            Assert.That(a.GetProperty("lookAt").GetProperty("z").GetDouble(), Is.EqualTo(0));

            (HttpStatusCode second, JsonElement b) = await Put("home", m_writer, id, body);
            (HttpStatusCode third, JsonElement c) = await Put("home", m_writer, id, body);
            Assert.That(second, Is.EqualTo(HttpStatusCode.OK), b.GetRawText());
            Assert.That(b.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(b.GetProperty("lookAt").GetProperty("x").GetDouble(), Is.EqualTo(1 / Math.Sqrt(3)).Within(1e-6));
            Assert.That(c.GetProperty("changed").GetBoolean(), Is.False, "the values the column reads back are the ones the answer showed");
            Assert.That(third, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode scaled, JsonElement d) = await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x = 1, y = 2, z = 3 }, lookAt = new { x = 5, y = 5, z = 5 } });
            Assert.That(scaled, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(d.GetProperty("changed").GetBoolean(), Is.False, "the same direction at another length is the same home");
        }

        [Test]
        public async Task ARegionTheGridServerDoesNotKnowIs404RegionNotFoundAndNothingChanges()
        {
            Guid id = await Account();
            string before = Snapshot(id);
            Guid unknown = Guid.NewGuid();
            lock (m_lookups)
                m_lookups.Clear();

            (HttpStatusCode status, JsonElement body) = await Put("home", m_writer, id, new { regionId = unknown, position = new { x = 1, y = 2, z = 3 } });

            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("region_not_found"));
            Assert.That(Snapshot(id), Is.EqualTo(before));
            lock (m_lookups)
                Assert.That(m_lookups, Is.EqualTo(new[] { unknown }), "the grid server was asked once, by the region's id");
        }

        [Test]
        public async Task AGridServerThatDoesNotAnswerIs503AndNothingChanges()
        {
            Guid id = await Account();
            string before = Snapshot(id);
            m_gridDown = true;
            try
            {
                (HttpStatusCode status, JsonElement body) = await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x = 1, y = 2, z = 3 } });

                Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body.GetRawText());
                Assert.That(Error(body), Is.EqualTo("unavailable"));
            }
            finally
            {
                m_gridDown = false;
            }

            Assert.That(Snapshot(id), Is.EqualTo(before));
        }

        [TestCase(0, 0, 0, TestName = "TheLowEdgeOfTheRegion")]
        [TestCase(256, 256, 10000, TestName = "TheHighEdgeOfTheRegionAndTheHeight")]
        [TestCase(0.5, 255.75, 0.1, TestName = "FractionsInside")]
        public async Task APositionOnTheEdgesIsTaken(double x, double y, double z)
        {
            Guid id = await Account();

            (HttpStatusCode status, JsonElement body) = await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x, y, z } });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("position").GetProperty("x").GetDouble(), Is.EqualTo(x).Within(1e-5));
            Assert.That(body.GetProperty("position").GetProperty("y").GetDouble(), Is.EqualTo(y).Within(1e-5));
            Assert.That(body.GetProperty("position").GetProperty("z").GetDouble(), Is.EqualTo(z).Within(1e-5));
        }

        [TestCase(-0.01, 10, 10, TestName = "XBelowZero")]
        [TestCase(256.01, 10, 10, TestName = "XAbove256")]
        [TestCase(10, -0.01, 10, TestName = "YBelowZero")]
        [TestCase(10, 256.01, 10, TestName = "YAbove256")]
        [TestCase(10, 10, -0.01, TestName = "ZBelowZero")]
        [TestCase(10, 10, 10000.01, TestName = "ZAbove10000")]
        public async Task APositionOutsideTheRangeIs400AndNothingChanges(double x, double y, double z)
        {
            Guid id = await Account();
            string before = Snapshot(id);

            (HttpStatusCode status, JsonElement body) = await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x, y, z } });

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("invalid_request"));
            Assert.That(Snapshot(id), Is.EqualTo(before));
        }

        [TestCase("{\"position\": {\"x\":1,\"y\":2,\"z\":3}}", TestName = "NoRegionId")]
        [TestCase("{\"regionId\": \"not-a-guid\", \"position\": {\"x\":1,\"y\":2,\"z\":3}}", TestName = "ARegionIdThatIsNoId")]
        [TestCase("{\"regionId\": \"00000000-0000-0000-0000-000000000000\", \"position\": {\"x\":1,\"y\":2,\"z\":3}}", TestName = "TheNullRegionId")]
        [TestCase("{\"regionId\": null, \"position\": {\"x\":1,\"y\":2,\"z\":3}}", TestName = "ANullRegionId")]
        [TestCase("{\"regionId\": \"7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d\"}", TestName = "NoPosition")]
        [TestCase("{\"regionId\": \"7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d\", \"position\": null}", TestName = "ANullPosition")]
        [TestCase("{\"regionId\": \"7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d\", \"position\": {\"x\":1,\"y\":2}}", TestName = "APositionWithNoZ")]
        [TestCase("{\"regionId\": \"7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d\", \"position\": {\"x\":1e999,\"y\":2,\"z\":3}}", TestName = "APositionThatIsNotAFiniteNumber")]
        [TestCase("{\"regionId\": \"7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d\", \"position\": {\"x\":1,\"y\":2,\"z\":3}, \"lookAt\": {\"x\":0,\"y\":0,\"z\":0}}", TestName = "ALookAtOfZeroLength")]
        [TestCase("{\"regionId\": \"7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d\", \"position\": {\"x\":1,\"y\":2,\"z\":3}, \"lookAt\": {\"x\":1,\"y\":0}}", TestName = "ALookAtWithNoZ")]
        [TestCase("{\"regionId\": \"7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d\", \"position\": {\"x\":1,\"y\":2,\"z\":3}, \"lookAt\": {\"x\":1e999,\"y\":0,\"z\":0}}", TestName = "ALookAtThatIsNotAFiniteNumber")]
        [TestCase("{\"regionId\": \"7a1c0f0e-5b0a-4c4e-9d3b-0e5f6a7b8c9d\", \"position\": {\"x\":1,\"y\":2,\"z\":3}, \"lookAt\": []}", TestName = "ALookAtThatIsAnArray")]
        public async Task AHomeThatIsNoHomeIs400AndTheGridServerIsNotAsked(string json)
        {
            Guid id = await Account();
            string before = Snapshot(id);
            lock (m_lookups)
                m_lookups.Clear();

            (HttpStatusCode status, JsonElement body) = await Put("home", m_writer, id, json);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.GetRawText());
            Assert.That(Snapshot(id), Is.EqualTo(before));
            lock (m_lookups)
                Assert.That(m_lookups, Is.Empty);
        }

        [Test]
        public async Task ALookAtOfTinyOrHugeNumbersIsStillADirection()
        {
            Guid id = await Account();

            (HttpStatusCode tiny, JsonElement a) = await Put("home", m_writer, id, "{\"regionId\": \"" + Region.Id + "\", \"position\": {\"x\":1,\"y\":2,\"z\":3}, \"lookAt\": {\"x\":0,\"y\":1e-300,\"z\":0}}");
            (HttpStatusCode huge, JsonElement b) = await Put("home", m_writer, id, "{\"regionId\": \"" + Region.Id + "\", \"position\": {\"x\":1,\"y\":2,\"z\":3}, \"lookAt\": {\"x\":1e300,\"y\":0,\"z\":0}}");

            Assert.That(tiny, Is.EqualTo(HttpStatusCode.OK), a.GetRawText());
            Assert.That(a.GetProperty("lookAt").GetProperty("y").GetDouble(), Is.EqualTo(1));
            Assert.That(huge, Is.EqualTo(HttpStatusCode.OK), b.GetRawText());
            Assert.That(b.GetProperty("lookAt").GetProperty("x").GetDouble(), Is.EqualTo(1));
        }

        [Test]
        public async Task OfAnInWorldSetHomeAndTheRouteTheLaterWinsBecauseBothWriteTheSameColumns()
        {
            Guid id = await Account();
            Assert.That((await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x = 11, y = 12, z = 13 } })).Status, Is.EqualTo(HttpStatusCode.OK));

            // What a region's "set home" sends: the profile with its home changed, and Home as the field.
            UserProfileData profile = m_data.GetUserByUUID(new UUID(id));
            profile.HomeRegion = Region.Handle;
            profile.HomeRegionID = new UUID(Region.Id);
            profile.HomeLocation = new Vector3(21, 22, 23);
            profile.HomeLookAt = new Vector3(0, 1, 0);
            m_users.UpdateUserProfile(profile, UserProfileFields.Home);

            Assert.That(double.Parse(HomeColumns(id)["homeLocationX"], CultureInfo.InvariantCulture), Is.EqualTo(21), "the in-world write is the later one");

            (HttpStatusCode status, JsonElement body) = await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x = 11, y = 12, z = 13 } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(double.Parse(HomeColumns(id)["homeLocationX"], CultureInfo.InvariantCulture), Is.EqualTo(11), "and now the route's is");
        }

        [Test]
        public async Task ARegionsProfileCopyHasTheNewHomeOnlyAfterItsFiveMinuteCache()
        {
            Guid id = await Account();
            FakeClock clock = new FakeClock();
            TestUsers region = new TestUsers(m_data, UserDataCaching.RegionWithClock(clock.Now));
            Assert.That(region.GetUserProfile(new UUID(id), false).HomeRegionID.Guid, Is.Not.EqualTo(Region.Id), "fills the region's copy");

            Assert.That((await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x = 31, y = 32, z = 33 } })).Status, Is.EqualTo(HttpStatusCode.OK));

            clock.Advance(299);
            Assert.That(region.GetUserProfile(new UUID(id), false).HomeRegionID.Guid, Is.Not.EqualTo(Region.Id), "within the five minutes the region still has the old home");
            clock.Advance(2);
            UserProfileData later = region.GetUserProfile(new UUID(id), false);
            Assert.That(later.HomeRegionID.Guid, Is.EqualTo(Region.Id), "after them it reads the user server again");
            Assert.That(later.HomeLocation.X, Is.EqualTo(31f));
        }

        // ---- the preferences ----

        private static void DeletePreferences(Guid id)
        {
            Sql("DELETE FROM userpreferences WHERE user_id = @id", ("@id", id.ToString()));
        }

        [Test]
        public async Task WithNoRowAMemberLeftOutTakesTheInWorldDefaultAndOneUpsertNamesBothColumns()
        {
            Guid id = await Account();
            DeletePreferences(id);

            (HttpStatusCode status, JsonElement body) = await Put("preferences", m_writer, id, new { imToEmail = false });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("imToEmail").GetBoolean(), Is.False);
            Assert.That(body.GetProperty("listedInDirectory").GetBoolean(), Is.EqualTo(UserPreferencesData.GetDefaultPreferences(new UUID(id)).ListedInDirectory), "the default of the member left out");
            Dictionary<string, string> row = PreferenceRows(id).Single();
            Assert.That(row["recv_ims_via_email"], Is.EqualTo("0").Or.EqualTo("False"));
            Assert.That(row["listed_in_directory"], Is.EqualTo("0").Or.EqualTo("False"));
        }

        [Test]
        public async Task AMemberLeftOutKeepsItsStoredValue()
        {
            Guid id = await Account();
            Assert.That((await Put("preferences", m_writer, id, new { imToEmail = true, listedInDirectory = true })).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode status, JsonElement body) = await Put("preferences", m_writer, id, new { imToEmail = false });
            (HttpStatusCode other, JsonElement second) = await Put("preferences", m_writer, id, new { listedInDirectory = false });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("listedInDirectory").GetBoolean(), Is.True, "kept");
            Assert.That(other, Is.EqualTo(HttpStatusCode.OK), second.GetRawText());
            Assert.That(second.GetProperty("imToEmail").GetBoolean(), Is.False, "kept");
            Assert.That(second.GetProperty("listedInDirectory").GetBoolean(), Is.False);
        }

        [Test]
        public async Task AnAskThatIsTheDefaultOfAnAccountWithNoRowIsChangedFalseAndWritesNoRow()
        {
            Guid id = await Account();
            DeletePreferences(id);
            UserPreferencesData defaults = UserPreferencesData.GetDefaultPreferences(new UUID(id));

            (HttpStatusCode status, JsonElement body) = await Put("preferences", m_writer, id, new { imToEmail = defaults.ReceiveIMsViaEmail, listedInDirectory = defaults.ListedInDirectory });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.False);
            Assert.That(PreferenceRows(id), Is.Empty);
        }

        [TestCase("{}", TestName = "NeitherMember")]
        [TestCase("{\"imToEmail\": null, \"listedInDirectory\": null}", TestName = "BothNull")]
        [TestCase("{\"imToEmail\": \"yes\"}", TestName = "TextForABoolean")]
        [TestCase("{\"imToEmail\": 1}", TestName = "ANumberForABoolean")]
        [TestCase("{\"listedInDirectory\": [true]}", TestName = "AnArrayForABoolean")]
        public async Task PreferencesThatAreNoPreferencesAre400AndNothingChanges(string json)
        {
            Guid id = await Account();
            string before = Snapshot(id);

            (HttpStatusCode status, JsonElement body) = await Put("preferences", m_writer, id, json);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.GetRawText());
            Assert.That(Snapshot(id), Is.EqualTo(before));
        }

        [Test]
        public async Task ThePreferencesTheRegionsAskForAreTheNewOnesAtOnceAndAnInWorldSaveIsMergedNotLost()
        {
            Guid id = await Account();
            Assert.That((await Put("preferences", m_writer, id, new { imToEmail = true, listedInDirectory = false })).Status, Is.EqualTo(HttpStatusCode.OK));
            UserPreferencesData before = m_users.RetrieveUserPreferences(new UUID(id));
            Assert.That(before.ReceiveIMsViaEmail, Is.True);
            Assert.That(before.ListedInDirectory, Is.False);

            // What get_user_preferences answers from: the user data layer's read, with no cache between it and the table.
            Assert.That((await Put("preferences", m_writer, id, new { imToEmail = false, listedInDirectory = true })).Status, Is.EqualTo(HttpStatusCode.OK));
            UserPreferencesData after = m_users.RetrieveUserPreferences(new UUID(id));
            Assert.That(after.ReceiveIMsViaEmail, Is.False, "seen at once");
            Assert.That(after.ListedInDirectory, Is.True, "seen at once");

            // A resident's in-world save writes both columns; a route that names one of them keeps the other as that save left it.
            m_users.SaveUserPreferences(new UserPreferencesData(new UUID(id), true, false));
            (HttpStatusCode status, JsonElement body) = await Put("preferences", m_writer, id, new { listedInDirectory = true });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("imToEmail").GetBoolean(), Is.True, "the in-world save's value, kept");
            Assert.That(m_users.RetrieveUserPreferences(new UUID(id)).ListedInDirectory, Is.True);
        }

        // ---- reading what these routes set ----

        [Test]
        public async Task TheReadHasTheHomeThePartnerAndThePreferencesAndTheListDoesNot()
        {
            Guid id = await Account();
            DeletePreferences(id);
            Guid partner = await Account();

            (HttpStatusCode status, JsonElement body) = await Get(id);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.TryGetProperty("home", out JsonElement home), Is.True);
            Assert.That(home.TryGetProperty("regionId", out _), Is.True);
            Assert.That(home.GetProperty("position").EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "x", "y", "z" }));
            Assert.That(home.GetProperty("lookAt").EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "x", "y", "z" }));
            Assert.That(body.TryGetProperty("partnerId", out JsonElement none), Is.True, "present, and null with no partner");
            Assert.That(none.ValueKind, Is.EqualTo(JsonValueKind.Null));
            UserPreferencesData defaults = UserPreferencesData.GetDefaultPreferences(new UUID(id));
            Assert.That(body.GetProperty("preferences").GetProperty("imToEmail").GetBoolean(), Is.EqualTo(defaults.ReceiveIMsViaEmail), "the defaults when no row is stored");
            Assert.That(body.GetProperty("preferences").GetProperty("listedInDirectory").GetBoolean(), Is.EqualTo(defaults.ListedInDirectory));
            Assert.That(PreferenceRows(id), Is.Empty, "a read writes nothing");

            Sql("UPDATE users SET partner = @p WHERE UUID = @id", ("@p", partner.ToString()), ("@id", id.ToString()));
            Assert.That((await Get(id)).Body.GetProperty("partnerId").GetGuid(), Is.EqualTo(partner));

            (HttpStatusCode listStatus, JsonElement list) = await Call(HttpMethod.Get, "/v1/users?name=" + Uri.EscapeDataString((await Get(id)).Body.GetProperty("firstName").GetString()), m_reader);
            Assert.That(listStatus, Is.EqualTo(HttpStatusCode.OK), list.GetRawText());
            foreach (JsonElement row in list.GetProperty("users").EnumerateArray())
                Assert.That(row.EnumerateObject().Select(p => p.Name), Does.Not.Contain("home").And.Not.Contain("partnerId").And.Not.Contain("preferences"), "the list is unchanged");
        }

        [Test]
        public async Task TheReadShowsTheStoredPreferencesAndTheHomeJustSet()
        {
            Guid id = await Account();
            Assert.That((await Put("preferences", m_writer, id, new { imToEmail = false, listedInDirectory = true })).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Put("home", m_writer, id, new { regionId = Region.Id, position = new { x = 7, y = 8, z = 9 } })).Status, Is.EqualTo(HttpStatusCode.OK));

            JsonElement body = (await Get(id)).Body;

            Assert.That(body.GetProperty("preferences").GetProperty("imToEmail").GetBoolean(), Is.False);
            Assert.That(body.GetProperty("preferences").GetProperty("listedInDirectory").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("home").GetProperty("regionId").GetGuid(), Is.EqualTo(Region.Id));
            Assert.That(body.GetProperty("home").GetProperty("position").GetProperty("x").GetDouble(), Is.EqualTo(7));
        }

        [Test]
        public async Task TheReadOfAnAccountThatIsNotThereIs404AndNeedsUsersRead()
        {
            Guid id = await Account();

            Assert.That((await Get(Guid.NewGuid())).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await Get(id, await Token(AdminScopes.UsersWrite))).Status, Is.EqualTo(HttpStatusCode.Forbidden));
        }
    }
}

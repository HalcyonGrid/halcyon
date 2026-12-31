using System;
using System.Collections.Generic;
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
using Halcyon.Region.CoreModules.Avatar.DisplayNames;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// <c>PUT /v1/users/{id}/name</c> (ADR 0052 point 5) over the real core database, the real user data layer and an in-process listener: the shared rules of an account change (the order of the refusals, the takeover rule,
    /// a deleted account, the profile this process holds, no token ended), the name rules of a new account, the same name and a change of case, a real rename checked as a new name is (taken, a look-alike, a reserved pattern, the
    /// override), the skeleton keys (the new name's claimed before the write, the old name's kept, only this request's released after a failure), an account that is logged in, a race of two renames to one name, the region's
    /// display-name lookup, the audit line and the 503 of a database that cannot be reached.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class AdminApiRenameTests
    {
        private const string Password = "a long enough password";

        private sealed class TestUsers : UserProfileManager
        {
            public TestUsers(MySQLUserData users) : base(null)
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
        private MySQLNameStore m_names;
        private Guid m_reserve;
        private string m_writer;

        [OneTimeSetUp]
        public async Task StartTheApi()
        {
            m_log = new LogCapture();
            m_data = new MySQLUserData();
            m_data.Initialize(HalcyonDatabase.CoreConnectionString);
            m_users = new TestUsers(m_data);
            m_names = new MySQLNameStore(HalcyonDatabase.CoreConnectionString);
            m_users.Names = new NameGuard(m_names, new NamePolicySettings { Mode = ConfusablesMode.Refuse });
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

        /// <summary>A short lower-case letters suffix: no digit, so the skeleton of a name made with it is the name itself.</summary>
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
            if (json != null)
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

        private Task<(HttpStatusCode Status, JsonElement Body)> Rename(string token, Guid id, object body)
        {
            return Call(HttpMethod.Put, "/v1/users/" + id + "/name", token, body);
        }

        private Task<(HttpStatusCode Status, JsonElement Body)> Rename(string token, Guid id, string first, string last = null, bool? allowReserved = null)
        {
            if (allowReserved != null)
                return Rename(token, id, new { firstName = first, lastName = last, allowReservedName = allowReserved });
            return Rename(token, id, last == null ? (object)new { firstName = first } : new { firstName = first, lastName = last });
        }

        /// <summary>Makes an account through the API, so that its name's keys are claimed as a new account's are.</summary>
        private async Task<Guid> Account(string first, string last = null, string token = null, bool allowReserved = false)
        {
            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users", token ?? m_writer,
                allowReserved ? new { firstName = first, lastName = last, password = Password, allowReservedName = true }
                : last == null ? (object)new { firstName = first, password = Password } : new { firstName = first, lastName = last, password = Password });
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
                                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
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

        private static (string First, string Last) Stored(Guid id)
        {
            Dictionary<string, string> row = Rows("SELECT username, lastname FROM users WHERE UUID = @id", ("@id", id.ToString())).Single();
            return (row["username"], row["lastname"]);
        }

        private static string Canonical(string first, string last)
        {
            return AccountRules.CanonicalUserName(first, last ?? "Resident");
        }

        /// <summary>The accounts that hold a key of this name in the table of skeleton keys.</summary>
        private IReadOnlyList<string> KeyHolders(string first, string last = null)
        {
            return m_names.OwnersOf(NameSet.Account, ConfusableSkeleton.Keys(Canonical(first, last)));
        }

        private static void SetOnline(Guid id, bool online)
        {
            Sql("INSERT INTO agents (UUID, sessionID, secureSessionID, agentIP, agentPort, agentOnline, loginTime, logoutTime, currentRegion, currentHandle, currentPos, currentLookAt) " +
                "VALUES (@id, @s, @ss, '127.0.0.1', 0, @on, UNIX_TIMESTAMP(), 0, @z, 0, '<128,128,20>', '') ON DUPLICATE KEY UPDATE agentOnline = @on",
                ("@id", id.ToString()), ("@s", Guid.NewGuid().ToString()), ("@ss", Guid.NewGuid().ToString()), ("@z", Guid.Empty.ToString()), ("@on", online ? 1 : 0));
        }

        private static string Error(JsonElement body)
        {
            return body.TryGetProperty("error", out JsonElement error) ? error.GetString() : null;
        }

        private static void AssertNeutral(JsonElement body)
        {
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("name_unavailable"), body.GetRawText());
            Assert.That(body.GetProperty("message").GetString(), Is.EqualTo("That name cannot be used."));
        }

        // ---- the change itself ----

        [Test]
        public async Task ARenameChangesTheNameAndAnswersChangedAndTheNameAsStored()
        {
            string suffix = Letters();
            Guid id = await Account("Old" + suffix, "Name");

            (HttpStatusCode status, JsonElement body) = await Rename(m_writer, id, "New" + suffix, "Surname");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(body.GetProperty("firstName").GetString(), Is.EqualTo("New" + suffix));
            Assert.That(body.GetProperty("lastName").GetString(), Is.EqualTo("Surname"));
            Assert.That(body.GetProperty("name").GetString(), Is.EqualTo("New" + suffix + " Surname"));
            Assert.That(Stored(id), Is.EqualTo(("New" + suffix, "Surname")));
            Assert.That(m_users.GetUserProfile("Old" + suffix, "Name", true), Is.Null, "the old name finds no account");
            Assert.That(m_users.GetUserProfile("New" + suffix, "Surname", true)?.ID.Guid, Is.EqualTo(id));
        }

        [Test]
        public async Task AFirstNameAloneMakesTheAccountASingleNameAccountWhoseLastNameIsResident()
        {
            string suffix = Letters();
            Guid id = await Account("Duo" + suffix, "Pair");

            (HttpStatusCode status, JsonElement body) = await Rename(m_writer, id, "Solo" + suffix);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("lastName").GetString(), Is.EqualTo("Resident"));
            Assert.That(Stored(id), Is.EqualTo(("Solo" + suffix, "Resident")));

            (HttpStatusCode empty, JsonElement again) = await Rename(m_writer, id, new { firstName = "Solo" + suffix, lastName = "" });
            Assert.That(empty, Is.EqualTo(HttpStatusCode.OK), again.GetRawText());
            Assert.That(again.GetProperty("changed").GetBoolean(), Is.False, "an empty last name is the same single name");
        }

        [Test]
        public async Task ANameIsStoredComposed()
        {
            string suffix = Letters();
            Guid id = await Account("Plain" + suffix, "Name");

            (HttpStatusCode status, JsonElement body) = await Rename(m_writer, id, "Jose\u0301" + suffix, "Garci\u0301a");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Stored(id), Is.EqualTo(("Jos\u00E9" + suffix, "Garc\u00EDa")));
        }

        [TestCase(null, "Doe", TestName = "NoFirstName")]
        [TestCase("", "Doe", TestName = "AnEmptyFirstName")]
        [TestCase("Ja ne", "Doe", TestName = "ASpaceInTheFirstName")]
        [TestCase("Ja:ne", "Doe", TestName = "AColonInTheFirstName")]
        [TestCase("Ja.ne", "Doe", TestName = "ADotInTheFirstName")]
        [TestCase("ThirtyThreeLettersAAAAAAAAAAAAAAAAA", "Doe", TestName = "AFirstNameOf33Characters")]
        [TestCase("Jane", "ThirtyThreeLettersAAAAAAAAAAAAAAAAA", TestName = "ALastNameOf33Characters")]
        [TestCase("Jane", "Do:e", TestName = "AColonInTheLastName")]
        [TestCase("Jane", "resident", TestName = "ResidentInOtherLetters")]
        [TestCase("Jane", "RESIDENT", TestName = "ResidentInCapitals")]
        public async Task AMalformedNameIs400AndNothingChangesAndTheAnswerQuotesNoName(string first, string last)
        {
            string suffix = Letters();
            Guid id = await Account("Keep" + suffix, "Name");

            (HttpStatusCode status, JsonElement body) = await Rename(m_writer, id, new { firstName = first, lastName = last });

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("invalid_request"));
            Assert.That(body.GetRawText(), Does.Not.Contain("Keep" + suffix));
            if (first != null && first.Length > 0)
                Assert.That(body.GetRawText(), Does.Not.Contain(first));
            Assert.That(Stored(id), Is.EqualTo(("Keep" + suffix, "Name")));
        }

        [Test]
        public async Task AnIdThatIsNoIdAndABodyThatIsNoBodyAre400()
        {
            (HttpStatusCode badId, _) = await Call(HttpMethod.Put, "/v1/users/not-an-id/name", m_writer, new { firstName = "Jane" });
            Assert.That(badId, Is.EqualTo(HttpStatusCode.BadRequest));

            Guid id = await Account("Body" + Letters(), "Name");
            (HttpStatusCode noBody, _) = await Call(HttpMethod.Put, "/v1/users/" + id + "/name", m_writer);
            Assert.That(noBody, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task AnAccountThatIsNotThereIs404AfterTheInputIsChecked()
        {
            (HttpStatusCode missing, JsonElement body) = await Rename(m_writer, Guid.NewGuid(), "Nobody" + Letters(), "Here");
            Assert.That(missing, Is.EqualTo(HttpStatusCode.NotFound), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("user_not_found"));

            (HttpStatusCode malformedFirst, _) = await Rename(m_writer, Guid.NewGuid(), "No body", "Here");
            Assert.That(malformedFirst, Is.EqualTo(HttpStatusCode.BadRequest), "the input is judged before the account is looked for");
        }

        [Test]
        public async Task TheScopeIsUsersWriteAndAReadTokenIs403()
        {
            Guid id = await Account("Scope" + Letters(), "Name");
            string reader = await Token(AdminScopes.UsersRead);

            (HttpStatusCode status, _) = await Rename(reader, id, "Other" + Letters(), "Name");
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));

            (HttpStatusCode anonymous, _) = await Rename(null, id, "Other" + Letters(), "Name");
            Assert.That(anonymous, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        // ---- the same name, and a change of case ----

        [Test]
        public async Task TheSameNameIs200ChangedFalseAndTouchesNothing()
        {
            string suffix = Letters();
            Guid id = await Account("Same" + suffix, "Name");
            Dictionary<string, string> before = Rows("SELECT * FROM users WHERE UUID = @id", ("@id", id.ToString())).Single();

            (HttpStatusCode status, JsonElement body) = await Rename(m_writer, id, "Same" + suffix, "Name");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.False);
            Assert.That(body.GetProperty("name").GetString(), Is.EqualTo("Same" + suffix + " Name"));
            Assert.That(Rows("SELECT * FROM users WHERE UUID = @id", ("@id", id.ToString())).Single(), Is.EqualTo(before));
        }

        [Test]
        public async Task ACaseOnlyChangeIsStoredAsAskedWithNoLookAlikeOrReservedCheck()
        {
            string trusted = await Token(AdminScopes.UsersWrite, AdminScopes.NamesOverride);
            string suffix = Letters();
            // An account whose name matches a reserved pattern, made with the override.
            Guid id = await Account("Halcyon" + suffix, "Staff", trusted, allowReserved: true);
            string plain = m_writer;
            (HttpStatusCode refused, JsonElement real) = await Rename(plain, id, "Halcyonic" + suffix, "Staff");
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Conflict), "a real rename to another reserved name is refused: " + real.GetRawText());
            AssertNeutral(real);

            (HttpStatusCode status, JsonElement body) = await Rename(plain, id, "HALCYON" + suffix.ToUpperInvariant(), "STAFF");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "a change of case is not a new name: " + body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(Stored(id), Is.EqualTo(("HALCYON" + suffix.ToUpperInvariant(), "STAFF")));
            Assert.That(KeyHolders("Halcyon" + suffix, "Staff"), Is.EqualTo(new[] { id.ToString() }), "its keys are the account's as before");
        }

        // ---- a real rename is checked as a new name ----

        [Test]
        public async Task ANameAnotherAccountHasIs409NameTakenWhateverItsCaseOrAccentsAndChangesNothing()
        {
            string suffix = Letters();
            await Account("Taken" + suffix, "Josephine");
            Guid id = await Account("Mine" + suffix, "Name");

            foreach (string last in new[] { "Josephine", "JOSEPHINE", "Josephin\u00E9" })
            {
                (HttpStatusCode status, JsonElement body) = await Rename(m_writer, id, "Taken" + suffix, last);

                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), last + ": " + body.GetRawText());
                Assert.That(Error(body), Is.EqualTo("name_taken"), last);
                Assert.That(body.GetRawText(), Does.Not.Contain("Taken" + suffix));
            }

            Assert.That(Stored(id), Is.EqualTo(("Mine" + suffix, "Name")));
            Assert.That(KeyHolders("Taken" + suffix, "Josephine"), Has.Count.EqualTo(1), "no key was claimed for the account that was refused");
        }

        [Test]
        public async Task ALookAlikeOfAnotherAccountsNameAndAReservedPatternAreOneAnswerByteForByte()
        {
            string suffix = Letters();
            await Account("Bob" + suffix, "Smith");
            Guid id = await Account("Mine" + suffix, "Name");

            (HttpStatusCode lookalike, JsonElement byKey) = await Rename(m_writer, id, "B0b" + suffix, "Smith");
            (HttpStatusCode reserved, JsonElement byPattern) = await Rename(m_writer, id, "Halcyon" + suffix, "Staff");

            Assert.That(lookalike, Is.EqualTo(HttpStatusCode.Conflict), byKey.GetRawText());
            Assert.That(reserved, Is.EqualTo(HttpStatusCode.Conflict), byPattern.GetRawText());
            AssertNeutral(byKey);
            AssertNeutral(byPattern);
            Assert.That(byKey.GetRawText(), Is.EqualTo(byPattern.GetRawText()), "one body for both");
            Assert.That(byKey.GetRawText(), Does.Not.Contain("Bob").And.Not.Contain(suffix));
            Assert.That(Stored(id), Is.EqualTo(("Mine" + suffix, "Name")));
            Assert.That(KeyHolders("B0b" + suffix, "Smith"), Is.EqualTo(KeyHolders("Bob" + suffix, "Smith")), "the refused name claimed nothing");
        }

        [Test]
        public async Task TheOverrideNeedsItsScopeFirstWhateverTheNameAndWritesItsOwnAuditLineByIdOnly()
        {
            string plain = m_writer;
            string trusted = await Token(AdminScopes.UsersWrite, AdminScopes.NamesOverride);
            string suffix = Letters();
            Guid id = await Account("Mine" + suffix, "Name");

            (HttpStatusCode withoutScope, JsonElement refused) = await Rename(plain, id, "Halcyon" + suffix, "Staff", allowReserved: true);
            Assert.That(withoutScope, Is.EqualTo(HttpStatusCode.Forbidden), refused.GetRawText());
            (HttpStatusCode ordinary, _) = await Rename(plain, id, "Ordinary" + suffix, "Name", allowReserved: true);
            Assert.That(ordinary, Is.EqualTo(HttpStatusCode.Forbidden), "asking without the scope is refused whatever the name");
            (HttpStatusCode unknown, _) = await Rename(plain, Guid.NewGuid(), "Ordinary" + suffix, "Name", allowReserved: true);
            Assert.That(unknown, Is.EqualTo(HttpStatusCode.Forbidden), "and before the account is looked for");
            Assert.That(Stored(id), Is.EqualTo(("Mine" + suffix, "Name")));

            (HttpStatusCode done, JsonElement body) = await Rename(trusted, id, "Halcyon" + suffix, "Staff", allowReserved: true);
            Assert.That(done, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Stored(id), Is.EqualTo(("Halcyon" + suffix, "Staff")));

            string line = m_log.Text().Split('\n').Single(l => l.Contains("user.rename.override-reserved-name", StringComparison.Ordinal) && l.Contains(id.ToString("D"), StringComparison.Ordinal));
            Assert.That(line, Does.Not.Contain("Halcyon" + suffix).And.Not.Contain("Staff"));

            Guid other = await Account("Other" + suffix, "Name");
            (HttpStatusCode lookalike, JsonElement second) = await Rename(trusted, other, "Ha1cyon" + suffix, "Staff", allowReserved: true);
            Assert.That(lookalike, Is.EqualTo(HttpStatusCode.Conflict), "the override is for the pattern, never for a look-alike of an account that exists");
            AssertNeutral(second);
        }

        [Test]
        public async Task ARenameThatNeededNoOverrideWritesNoOverrideLine()
        {
            string trusted = await Token(AdminScopes.UsersWrite, AdminScopes.NamesOverride);
            string suffix = Letters();
            Guid id = await Account("Mine" + suffix, "Name");

            (HttpStatusCode status, _) = await Rename(trusted, id, "Fine" + suffix, "Name", allowReserved: true);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(m_log.Text().Split('\n').Where(l => l.Contains("override-reserved-name", StringComparison.Ordinal) && l.Contains(id.ToString("D"), StringComparison.Ordinal)), Is.Empty);
        }

        // ---- the skeleton keys ----

        [Test]
        public async Task TheNewNamesKeysAreClaimedAndTheOldNamesKeysStayWithTheAccount()
        {
            string suffix = Letters();
            Guid id = await Account("Before" + suffix, "Name");

            (HttpStatusCode status, _) = await Rename(m_writer, id, "After" + suffix, "Name");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(KeyHolders("After" + suffix, "Name"), Is.EqualTo(new[] { id.ToString() }));
            Assert.That(KeyHolders("Before" + suffix, "Name"), Is.EqualTo(new[] { id.ToString() }), "the old name's keys stay with the account");
        }

        [Test]
        public async Task NobodyElseCanTakeTheOldNameOrALookAlikeOfItAndTheAccountCanTakeItBack()
        {
            string suffix = Letters();
            Guid id = await Account("Bob" + suffix, "Smith");
            Assert.That((await Rename(m_writer, id, "Robert" + suffix, "Smith")).Status, Is.EqualTo(HttpStatusCode.OK));

            // The old name is free as far as the accounts table goes, yet it cannot be created, nor a look-alike of it, nor can another account be renamed to either.
            (HttpStatusCode created, JsonElement body) = await Call(HttpMethod.Post, "/v1/users", m_writer, new { firstName = "Bob" + suffix, lastName = "Smith", password = Password });
            Assert.That(created, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            AssertNeutral(body);
            (HttpStatusCode lookalike, JsonElement second) = await Call(HttpMethod.Post, "/v1/users", m_writer, new { firstName = "B0b" + suffix, lastName = "Smith", password = Password });
            Assert.That(lookalike, Is.EqualTo(HttpStatusCode.Conflict), second.GetRawText());
            AssertNeutral(second);
            Guid other = await Account("Other" + suffix, "Name");
            (HttpStatusCode renamed, JsonElement third) = await Rename(m_writer, other, "Bob" + suffix, "Smith");
            Assert.That(renamed, Is.EqualTo(HttpStatusCode.Conflict), third.GetRawText());
            AssertNeutral(third);

            (HttpStatusCode back, JsonElement fourth) = await Rename(m_writer, id, "Bob" + suffix, "Smith");
            Assert.That(back, Is.EqualTo(HttpStatusCode.OK), "the account may take its old name back: " + fourth.GetRawText());
            Assert.That(Stored(id), Is.EqualTo(("Bob" + suffix, "Smith")));
            Assert.That(KeyHolders("Robert" + suffix, "Smith"), Is.EqualTo(new[] { id.ToString() }), "and still holds the name it left");
        }

        [Test]
        public async Task ANameThatLooksLikeTheAccountsOwnOldNameIsAllowed()
        {
            string suffix = Letters();
            Guid id = await Account("Olga" + suffix, "Name");

            (HttpStatusCode status, JsonElement body) = await Rename(m_writer, id, "\u041Elga" + suffix, "Name");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "an account is no look-alike of itself: " + body.GetRawText());
        }

        /// <summary>A name store that does something once the keys of a rename have been claimed and before the write: the race the write's own unique key settles.</summary>
        private sealed class RacingStore : MySQLNameStore
        {
            private readonly Action m_afterClaim;

            public RacingStore(string connect, Action afterClaim) : base(connect)
            {
                m_afterClaim = afterClaim;
            }

            public override bool ClaimNew(NameSet set, IReadOnlyList<string> keys, string ownerId, out IReadOnlyList<string> claimed)
            {
                bool result = base.ClaimNew(set, keys, ownerId, out claimed);
                if (result)
                    m_afterClaim();
                return result;
            }
        }

        [Test]
        public async Task AWriteThatLosesToTheUniqueKeyAfterTheClaimReleasesOnlyTheKeysThisRequestClaimed()
        {
            string suffix = Letters();
            Guid id = await Account("Alpha" + suffix, "Name");
            string newFirst = "Beta" + suffix;
            // Somebody registers the new name straight in the table (the website does) between the check and the write.
            RacingStore store = new RacingStore(HalcyonDatabase.CoreConnectionString,
                () => WebsiteAccountTests.RegisterLikeTheWebsite(newFirst, "Name", Password, "race-" + suffix + "@example.org"));
            NameGuard guard = new NameGuard(store, new NamePolicySettings { Mode = ConfusablesMode.Refuse });
            MySQLAdminAccounts accounts = new MySQLAdminAccounts(HalcyonDatabase.CoreConnectionString);

            AccountChange change = accounts.Rename(id, Array.Empty<string>(), newFirst, "Name", guard, false);

            Assert.That(change.Outcome, Is.EqualTo(AccountOutcome.NameTaken), "the unique key `usernames` is the backstop");
            Assert.That(Stored(id), Is.EqualTo(("Alpha" + suffix, "Name")));
            Assert.That(KeyHolders(newFirst, "Name"), Is.Empty, "the keys this request claimed are released");
            Assert.That(KeyHolders("Alpha" + suffix, "Name"), Is.EqualTo(new[] { id.ToString() }), "the old name's keys are not");
        }

        [Test]
        public async Task AFailureAfterTheClaimOfANameThatLooksLikeTheOldOneReleasesNothingTheAccountHeldBefore()
        {
            string suffix = Letters();
            Guid id = await Account("Olga" + suffix, "Name");
            string newFirst = "\u041Elga" + suffix;
            RacingStore store = new RacingStore(HalcyonDatabase.CoreConnectionString,
                () => WebsiteAccountTests.RegisterLikeTheWebsite(newFirst, "Name", Password, "race-" + suffix + "@example.org"));
            NameGuard guard = new NameGuard(store, new NamePolicySettings { Mode = ConfusablesMode.Refuse });

            AccountChange change = new MySQLAdminAccounts(HalcyonDatabase.CoreConnectionString).Rename(id, Array.Empty<string>(), newFirst, "Name", guard, false);

            Assert.That(change.Outcome, Is.EqualTo(AccountOutcome.NameTaken));
            Assert.That(KeyHolders("Olga" + suffix, "Name"), Is.EqualTo(new[] { id.ToString() }), "every key of the new name was the account's already, so none was this request's to release");
        }

        // ---- an account that is logged in ----

        [Test]
        public async Task AnAccountThatIsOnlineIs409UserOnlineAndNothingIsClaimedOrChanged()
        {
            string suffix = Letters();
            Guid id = await Account("Online" + suffix, "Name");
            SetOnline(id, true);

            (HttpStatusCode status, JsonElement body) = await Rename(m_writer, id, "Offline" + suffix, "Name");

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("user_online"));
            Assert.That(Stored(id), Is.EqualTo(("Online" + suffix, "Name")));
            Assert.That(KeyHolders("Offline" + suffix, "Name"), Is.Empty);

            SetOnline(id, false);
            (HttpStatusCode after, JsonElement done) = await Rename(m_writer, id, "Offline" + suffix, "Name");
            Assert.That(after, Is.EqualTo(HttpStatusCode.OK), "the account is offline now: " + done.GetRawText());
        }

        // ---- two renames to one name ----

        [Test]
        public async Task OfTwoRenamesToOneNameAtOnceOneWinsAndTheOtherIs409NameTaken()
        {
            for (int round = 0; round < 6; round++)
            {
                string suffix = Letters();
                Guid a = await Account("RaceA" + suffix, "Name");
                Guid b = await Account("RaceB" + suffix, "Name");
                string wanted = "Wanted" + suffix;

                (HttpStatusCode Status, JsonElement Body)[] results = await Task.WhenAll(Rename(m_writer, a, wanted, "Name"), Rename(m_writer, b, wanted, "Name"));

                Assert.That(results.Select(r => r.Status).OrderBy(s => s), Is.EqualTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }), string.Join(" | ", results.Select(r => r.Body.GetRawText())));
                JsonElement loser = results.Single(r => r.Status == HttpStatusCode.Conflict).Body;
                Assert.That(Error(loser), Is.EqualTo("name_taken"), "round " + round + ": " + loser.GetRawText());
                Assert.That(Rows("SELECT UUID FROM users WHERE username = @f AND lastname = 'Name'", ("@f", wanted)), Has.Count.EqualTo(1));
            }
        }

        // ---- who may rename whom ----

        [Test]
        public async Task AServiceTokenCannotRenameAnAccountThatMayLogInToTheApiAndANonexistentOneIs404First()
        {
            string suffix = Letters();
            Guid admin = await Account("Admin" + suffix, "Name");
            m_access.Grant(admin, new[] { AdminScopes.AuthLogin }, MySQLAdminAccess.NobodyGranted, null);
            string service = await Service(AdminScopes.UsersWrite);

            (HttpStatusCode status, JsonElement body) = await Rename(service, admin, "Taken" + suffix, "Over");

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("forbidden"));
            Assert.That(body.GetRawText(), Does.Not.Contain(AdminScopes.AuthLogin), "no scope is named");
            Assert.That(Stored(admin), Is.EqualTo(("Admin" + suffix, "Name")));
            Assert.That(KeyHolders("Taken" + suffix, "Over"), Is.Empty, "nothing was claimed");

            (HttpStatusCode missing, _) = await Rename(service, Guid.NewGuid(), "Taken" + suffix, "Over");
            Assert.That(missing, Is.EqualTo(HttpStatusCode.NotFound), "existence is judged before the takeover rule");

            string login = await Token(AdminScopes.UsersWrite);
            (HttpStatusCode allowed, JsonElement done) = await Rename(login, admin, "Taken" + suffix, "Over");
            Assert.That(allowed, Is.EqualTo(HttpStatusCode.OK), "a login holds auth:login for the rule: " + done.GetRawText());
        }

        [Test]
        public async Task ABlockedAccountAndAnAccountWithAGodLevelMayBeRenamed()
        {
            string suffix = Letters();
            Guid blocked = await Account("Blocked" + suffix, "Name");
            Assert.That((await Call(HttpMethod.Post, "/v1/users/" + blocked + "/block", m_writer)).Status, Is.EqualTo(HttpStatusCode.OK));
            Guid god = WebsiteAccountTests.RegisterLikeTheWebsite("God" + suffix, "Name", Password, "god-" + suffix + "@example.org", godLevel: 250).Guid;

            (HttpStatusCode first, JsonElement a) = await Rename(m_writer, blocked, "Freed" + suffix, "Name");
            (HttpStatusCode second, JsonElement b) = await Rename(m_writer, god, "Divine" + suffix, "Name");

            Assert.That(first, Is.EqualTo(HttpStatusCode.OK), a.GetRawText());
            Assert.That(second, Is.EqualTo(HttpStatusCode.OK), b.GetRawText());
            Assert.That(Rows("SELECT passwordHash FROM users WHERE UUID = @id", ("@id", blocked.ToString())).Single()["passwordHash"], Is.EqualTo("NoPass"), "it is still blocked");
        }

        [Test]
        public async Task ASoftDeletedAccountIs409UserDeletedAndKeepsItsName()
        {
            string suffix = Letters();
            Guid id = await Account("Gone" + suffix, "Name");
            Assert.That((await Call(HttpMethod.Delete, "/v1/users/" + id, m_writer)).Status, Is.EqualTo(HttpStatusCode.OK));

            (HttpStatusCode status, JsonElement body) = await Rename(m_writer, id, "Back" + suffix, "Name");

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("user_deleted"));
            Assert.That(Stored(id), Is.EqualTo(("Gone" + suffix, "Name")));
            Assert.That(KeyHolders("Back" + suffix, "Name"), Is.Empty);
        }

        // ---- what a change does around the account ----

        [Test]
        public async Task TheProfileThisProcessHoldsIsDroppedSoTheNextReadHasTheNewName()
        {
            string suffix = Letters();
            Guid id = await Account("Cached" + suffix, "Name");
            UserProfileData cached = m_users.GetUserProfile(new UUID(id), true);
            Assert.That(cached.FirstName, Is.EqualTo("Cached" + suffix));
            Assert.That(m_users.GetUserProfile(new UUID(id), false).FirstName, Is.EqualTo("Cached" + suffix), "it is kept now");

            Assert.That((await Rename(m_writer, id, "Fresh" + suffix, "Name")).Status, Is.EqualTo(HttpStatusCode.OK));

            Assert.That(m_users.GetUserProfile(new UUID(id), false).FirstName, Is.EqualTo("Fresh" + suffix), "no read of the kept copy answers with the old name");
        }

        [Test]
        public async Task NoTokenIsEndedNotTheCallersNorTheRenamedAccountsOwn()
        {
            string suffix = Letters();
            Guid id = await Account("Tokened" + suffix, "Name");
            IssuedToken own = await Issue(id, PrincipalKind.User, AdminScopes.UsersRead);
            IssuedToken service = await Issue(m_reserve, PrincipalKind.Service, AdminScopes.UsersWrite);

            (HttpStatusCode status, _) = await Rename(service.Token, id, "Renamed" + suffix, "Name");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await m_store.ValidateAsync(own.Token)).IsValid, Is.True, "the account's own token still works");
            Assert.That((await m_store.ValidateAsync(service.Token)).IsValid, Is.True);
        }

        [Test]
        public async Task TheRegionsDisplayNameLookupHasTheNewNameAtOnce()
        {
            string suffix = Letters();
            Guid id = await Account("Shown" + suffix, "Name");
            DisplayNameStore regionStore = new DisplayNameStore(new Halcyon.Data.SimpleDB.ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString));
            Assert.That(regionStore.Get(new UUID(id)).First, Is.EqualTo("Shown" + suffix));

            Assert.That((await Rename(m_writer, id, "Newly" + suffix, "Seen")).Status, Is.EqualTo(HttpStatusCode.OK));

            AgentNames names = regionStore.Get(new UUID(id));
            Assert.That(names.First, Is.EqualTo("Newly" + suffix));
            Assert.That(names.Last, Is.EqualTo("Seen"));
            Assert.That(names.EffectiveDisplayName, Is.EqualTo(names.LegacyName), "an account with no display name shows the new name");
        }

        [Test]
        public async Task TheDisplayNamesTableIsNotTouchedAndADisplayNameStaysBesideTheNewLegacyName()
        {
            string suffix = Letters();
            Guid id = await Account("Display" + suffix, "Name");
            Sql("INSERT INTO display_names (agent_id, display_name, changed_at, next_change_at) VALUES (@a, @n, UNIX_TIMESTAMP(), 0)", ("@a", id.ToString()), ("@n", "Shiny " + suffix));
            Dictionary<string, string> before = Rows("SELECT * FROM display_names WHERE agent_id = @a", ("@a", id.ToString())).Single();

            Assert.That((await Rename(m_writer, id, "Plainer" + suffix, "Name")).Status, Is.EqualTo(HttpStatusCode.OK));

            Assert.That(Rows("SELECT * FROM display_names WHERE agent_id = @a", ("@a", id.ToString())).Single(), Is.EqualTo(before));
            AgentNames names = new DisplayNameStore(new Halcyon.Data.SimpleDB.ConnectionFactory("MySQL", HalcyonDatabase.CoreConnectionString)).Get(new UUID(id));
            Assert.That(names.EffectiveDisplayName, Is.EqualTo("Shiny " + suffix));
            Assert.That(names.First, Is.EqualTo("Plainer" + suffix));
        }

        // ---- the rate class ----

        [Test]
        public async Task ARenameIsCountedInTheWriteRateClassAndAMalformedOneCountsNothing()
        {
            string suffix = Letters();
            Guid id = await Account("Counted" + suffix, "Name");
            string token = await Token(AdminScopes.UsersWrite);

            for (int i = 0; i < AdminApiSettings.DefaultRateLimitWritePerMinute; i++)
                Assert.That((await Rename(token, id, "Bad name", "Name")).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await Rename(token, id, "Counted" + suffix, "Name")).Status, Is.EqualTo(HttpStatusCode.OK), "malformed requests used none of the budget");

            HttpStatusCode last = HttpStatusCode.OK;
            for (int i = 0; i < AdminApiSettings.DefaultRateLimitWritePerMinute; i++)
            {
                last = (await Rename(token, id, "Counted" + suffix, "Name")).Status;
                if (last == HttpStatusCode.TooManyRequests)
                    break;
            }

            Assert.That(last, Is.EqualTo(HttpStatusCode.TooManyRequests), "past the write budget the answer is 429");
        }

        // ---- the audit line ----

        [Test]
        public async Task TheAuditLineNamesTheAccountByIdAndHoldsNoName()
        {
            string suffix = Letters();
            Guid id = await Account("Audited" + suffix, "Before");

            (HttpStatusCode ok, _) = await Rename(m_writer, id, "Audited" + suffix, "After");
            (HttpStatusCode refused, _) = await Rename(m_writer, id, "Halcyon" + suffix, "Staff");

            Assert.That(ok, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Conflict));
            string[] lines = m_log.Text().Split('\n').Where(l => l.Contains("op user.rename", StringComparison.Ordinal) && l.Contains(id.ToString("D"), StringComparison.Ordinal)).ToArray();
            Assert.That(lines, Has.Length.EqualTo(2), "one line for the rename and one for the refusal");
            Assert.That(lines[0], Does.Contain("outcome ok"));
            Assert.That(lines[1], Does.Contain("outcome refused"));
            foreach (string line in lines)
                Assert.That(line, Does.Not.Contain(suffix).And.Not.Contain("Before").And.Not.Contain("After").And.Not.Contain("Staff").And.Not.Contain("Halcyon"));
        }

        // ---- a database that cannot be reached ----

        [Test]
        public async Task ADatabaseThatCannotBeReachedIs503AndChangesNothing()
        {
            string suffix = Letters();
            Guid id = await Account("Away" + suffix, "Name");
            string token = await Service(AdminScopes.UsersWrite);

            (HttpStatusCode status, JsonElement body) = await Send(m_brokenHttp, HttpMethod.Put, "/v1/users/" + id + "/name", token, new { firstName = "Elsewhere" + suffix, lastName = "Name" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body.GetRawText());
            Assert.That(Error(body), Is.EqualTo("unavailable"));
            Assert.That(Stored(id), Is.EqualTo(("Away" + suffix, "Name")));
            Assert.That(KeyHolders("Elsewhere" + suffix, "Name"), Is.Empty);
        }
    }
}

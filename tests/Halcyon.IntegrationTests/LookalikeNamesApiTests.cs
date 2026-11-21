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
using Halcyon.Data.Inventory.MySQL;
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Look-alike names (handoff brief 62, part B) end to end against the real core database and an in-process admin API: an account whose name is Unicode, the skeleton check and the reserved patterns on
    /// <c>POST /v1/users</c> (one neutral refusal for both, the override with its scope and its audit line, a single-name account, a mixed-script name with no look-alike), the login lookup (a decomposed spelling finds
    /// the composed account, a look-alike never reaches one), the names routes (the reserved list, the backfill, the conflict report and the display-name search) and the region definition routes' name policy.
    /// Every name here ends in a random suffix, so the tests share a database with others that make accounts and groups.
    /// </summary>
    [TestFixture]
    [Category("Integration")]
    public class LookalikeNamesApiTests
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

        private LogCapture m_log;
        private MemoryTokenStore m_store;
        private AdminApiServer m_server;
        private HttpClient m_http;
        private MySQLUserData m_data;
        private TestUsers m_users;
        private MySQLNameStore m_names;
        private readonly List<long> m_patterns = new List<long>();

        [OneTimeSetUp]
        public void StartTheApi()
        {
            m_log = new LogCapture();
            m_data = new MySQLUserData();
            m_data.Initialize(HalcyonDatabase.CoreConnectionString);
            m_users = new TestUsers(m_data);
            m_names = new MySQLNameStore(HalcyonDatabase.CoreConnectionString);
            m_users.Names = new NameGuard(m_names, new NamePolicySettings { Mode = ConfusablesMode.Refuse });
            ProviderRegistry.Instance.RegisterInterface<InventoryProviders>(new InventoryProviders(new MySqlInventoryStorage(HalcyonDatabase.CoreConnectionString)));
            m_store = new MemoryTokenStore();

            AdminAccounts accounts = AdminAccounts.From(m_users, null, AdminApiHosting.GrantsFrom(HalcyonDatabase.CoreConnectionString));
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            AdminLogin login = new AdminLogin(accounts, settings) { FailureFloor = TimeSpan.Zero };
            List<AdminApiRouteGroup> groups = new List<AdminApiRouteGroup> { AuthRoutes.Group(login), TokenRoutes.Group() };
            groups.AddRange(AdminApiHosting.AccessGroups(accounts, HalcyonDatabase.CoreConnectionString, m_users));
            m_server = new AdminApiServer(settings, groups, null, m_store);
            m_server.Start();
            m_http = new HttpClient { BaseAddress = new Uri(m_server.Addresses.First()), Timeout = TimeSpan.FromSeconds(60) };
        }

        [OneTimeTearDown]
        public void StopTheApi()
        {
            m_http?.Dispose();
            m_server?.Dispose();
            m_store?.Dispose();
            m_log?.Dispose();
        }

        [TearDown]
        public void RemoveThePatternsATestAdded()
        {
            foreach (long id in m_patterns)
                m_names.RemovePattern(id);
            m_patterns.Clear();
        }

        // ---- helpers ----

        /// <summary>A short lower-case letters suffix: no digit, so the skeleton of a name made with it is the name itself.</summary>
        private static string Letters()
        {
            return new string(Guid.NewGuid().ToByteArray().Take(8).Select(b => (char)('a' + b % 26)).ToArray());
        }

        private async Task<string> Token(params string[] scopes)
        {
            Guid caller = OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Acc", OperatorTooling.WebsiteAccountTests.UniqueSurname(), Password, "acc-" + Guid.NewGuid().ToString("N") + "@example.org").Guid;
            return (await m_store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.User,
                UserId = caller,
                UserName = "Test Caller",
                Scopes = scopes,
                Label = "login",
                Origin = "test",
                IdleTimeout = TimeSpan.FromHours(1),
                Lifetime = TimeSpan.FromHours(12),
            })).Token;
        }

        private async Task<(HttpStatusCode Status, JsonElement Body)> Call(HttpMethod method, string path, string token, object json = null)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (json != null)
                request.Content = JsonContent.Create(json);
            using HttpResponseMessage response = await m_http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            using JsonDocument body = JsonDocument.Parse(text.Length == 0 ? "{}" : text);
            return (response.StatusCode, body.RootElement.Clone());
        }

        private Task<(HttpStatusCode Status, JsonElement Body)> CreateAccount(string token, string first, string last, bool? allowReserved = null)
        {
            return Call(HttpMethod.Post, "/v1/users", token, allowReserved == null
                ? new { firstName = first, lastName = last, password = Password }
                : (object)new { firstName = first, lastName = last, password = Password, allowReservedName = allowReserved });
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

        private static void AssertNeutral(JsonElement body)
        {
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("name_unavailable"), body.GetRawText());
            Assert.That(body.GetProperty("message").GetString(), Is.EqualTo("That name cannot be used."));
        }

        // ---- accounts ----

        [Test]
        public async Task AnAccountWithAUnicodeNameIsCreatedStoredComposedAndFoundByTheLoginLookup()
        {
            string writer = await Token(AdminScopes.UsersWrite);
            string suffix = Letters();
            string first = "Иван" + suffix, last = "Петров";

            (HttpStatusCode status, JsonElement body) = await CreateAccount(writer, first, last);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
            Assert.That(body.GetProperty("firstName").GetString(), Is.EqualTo(first));
            Assert.That(Rows("SELECT username, lastname FROM users WHERE UUID = @id", ("@id", body.GetProperty("id").GetString())).Single()["username"], Is.EqualTo(first));
            Assert.That(m_users.GetUserProfile(first, last, true), Is.Not.Null, "the login lookup finds the account by its name");
            Assert.That(m_users.GetUserProfile(first.ToUpperInvariant(), last.ToLowerInvariant(), true), Is.Not.Null, "case does not matter");
        }

        [Test]
        public async Task ADecomposedSpellingFindsTheAccountStoredComposedAndALookalikeFindsNoAccount()
        {
            string writer = await Token(AdminScopes.UsersWrite);
            string suffix = "a" + Letters();
            string composed = "José" + suffix;
            (HttpStatusCode status, JsonElement body) = await CreateAccount(writer, composed, "García");
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());

            Assert.That(m_users.GetUserProfile("Jose\u0301" + suffix, "Garci\u0301a", true), Is.Not.Null, "the decomposed spelling is the same name");
            Assert.That(m_users.GetUserProfile("José" + ReplaceFirstA(suffix), "García", true), Is.Null, "a name with a Cyrillic look-alike letter reaches no account: the login is by collation, never by skeleton");
            Assert.That(m_users.GetUserProfile("J0sé" + suffix, "García", true), Is.Null, "nor does a digit that looks like a letter");
        }

        private static string ReplaceFirstA(string text)
        {
            int at = text.IndexOf('a', StringComparison.Ordinal);
            return text.Substring(0, at) + "\u0430" + text.Substring(at + 1);
        }

        [Test]
        public async Task AnAccountWhoseNameLooksLikeAnExistingOneIsRefusedWithTheNeutralMessageAndCreatesNothing()
        {
            string writer = await Token(AdminScopes.UsersWrite);
            string suffix = Letters();
            Assert.That((await CreateAccount(writer, "Bob" + suffix, "Smith")).Status, Is.EqualTo(HttpStatusCode.Created));

            foreach ((string first, string last, string why) in new[]
            {
                ("B0b" + suffix, "Smith", "a digit zero for the letter o"),
                ("Вob" + suffix, "Smith", "a Cyrillic capital Ve for B"),
                ("Bob" + suffix, "Smіth", "a Cyrillic byelorussian i for i"),
            })
            {
                (HttpStatusCode status, JsonElement body) = await CreateAccount(writer, first, last);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), why + ": " + body.GetRawText());
                AssertNeutral(body);
                Assert.That(body.GetRawText(), Does.Not.Contain("Bob").And.Not.Contain(suffix), "the refusal quotes no name");
            }

            Assert.That(Rows("SELECT COUNT(*) AS n FROM users WHERE username LIKE @f", ("@f", "%" + suffix)).Single()["n"], Is.EqualTo("1"), "only the first account exists");
        }

        [Test]
        public async Task TheExactNameIsStillNameTakenAndAHyphenLookalikeIsRefusedBesideAHyphen()
        {
            string writer = await Token(AdminScopes.UsersWrite);
            string suffix = Letters();
            Assert.That((await CreateAccount(writer, "Mary-Jane" + suffix, "O'Brien")).Status, Is.EqualTo(HttpStatusCode.Created), "a hyphen and an apostrophe are allowed");

            (HttpStatusCode exact, JsonElement same) = await CreateAccount(writer, "Mary-Jane" + suffix, "O'Brien");
            Assert.That(exact, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(same.GetProperty("error").GetString(), Is.EqualTo("name_taken"), "an exact duplicate keeps the code the API always had");

            (HttpStatusCode unicodeHyphen, JsonElement body) = await CreateAccount(writer, "Mary\u2010Jane" + suffix, "O\u2019Brien");
            Assert.That(unicodeHyphen, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            AssertNeutral(body);
        }

        [Test]
        public async Task ANameThatMatchesAReservedPatternIsRefusedWithTheSameNeutralMessage()
        {
            string writer = await Token(AdminScopes.UsersWrite);
            string suffix = Letters();

            foreach (string first in new[] { "Halcyon" + suffix, "HALCYØN" + suffix, "Hälcyon" + suffix, "Ηalcyon" + suffix, "Ha1cyon" + suffix, "My" + "Linden" + suffix })
            {
                (HttpStatusCode status, JsonElement body) = await CreateAccount(writer, first, "Staffer");
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), first + ": " + body.GetRawText());
                AssertNeutral(body);
            }

            (HttpStatusCode single, JsonElement admin) = await Call(HttpMethod.Post, "/v1/users", writer, new { firstName = "Admin", password = Password });
            Assert.That(single, Is.EqualTo(HttpStatusCode.Conflict), "the single-name account Admin is the exact pattern admin: " + admin.GetRawText());
            AssertNeutral(admin);
            Assert.That((await CreateAccount(writer, "Admiral" + suffix, "Ackbar")).Status, Is.EqualTo(HttpStatusCode.Created), "admin is exact: Admiral is not it");
        }

        [Test]
        public async Task TheOverrideNeedsItsOwnScopeAndWritesItsOwnAuditLineAndNeverLetsALookalikeThrough()
        {
            string plain = await Token(AdminScopes.UsersWrite);
            string trusted = await Token(AdminScopes.UsersWrite, AdminScopes.NamesOverride);
            string suffix = Letters();

            (HttpStatusCode withoutScope, JsonElement refused) = await CreateAccount(plain, "Halcyon" + suffix, "Staff", allowReserved: true);
            Assert.That(withoutScope, Is.EqualTo(HttpStatusCode.Forbidden), "asking for the override without the scope is refused whatever the name: " + refused.GetRawText());
            Assert.That(Rows("SELECT COUNT(*) AS n FROM users WHERE username = @f", ("@f", "Halcyon" + suffix)).Single()["n"], Is.EqualTo("0"));

            (HttpStatusCode noScopeEvenForAnOrdinaryName, _) = await CreateAccount(plain, "Plain" + suffix, "Name", allowReserved: true);
            Assert.That(noScopeEvenForAnOrdinaryName, Is.EqualTo(HttpStatusCode.Forbidden), "and the answer does not depend on whether the name matched");

            (HttpStatusCode made, JsonElement body) = await CreateAccount(trusted, "Halcyon" + suffix, "Staff", allowReserved: true);
            Assert.That(made, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
            Assert.That(m_log.Text(), Does.Contain("user.create.override-reserved-name").And.Contain(body.GetProperty("id").GetString()), "its own audit line, naming the account by id");

            (HttpStatusCode lookalike, JsonElement second) = await CreateAccount(trusted, "Ha1cyon" + suffix, "Staff", allowReserved: true);
            Assert.That(lookalike, Is.EqualTo(HttpStatusCode.Conflict), "the override is for the pattern, not for a look-alike of an account that exists");
            AssertNeutral(second);
        }

        [Test]
        public async Task ASingleNameAccountIsCreatedShownWithoutResidentAndItsLookalikesAreRefused()
        {
            string writer = await Token(AdminScopes.UsersWrite);
            string first = "bob" + Letters();

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users", writer, new { firstName = first, password = Password });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
            Assert.That(body.GetProperty("lastName").GetString(), Is.EqualTo("Resident"));
            Assert.That(DisplayNameShown(first, "Resident"), Is.EqualTo(first), "viewers and the LSL name functions show the single name without Resident");

            (HttpStatusCode lookalikeFirst, JsonElement a) = await Call(HttpMethod.Post, "/v1/users", writer, new { firstName = first.Replace('o', '0'), password = Password });
            Assert.That(lookalikeFirst, Is.EqualTo(HttpStatusCode.Conflict), a.GetRawText());
            AssertNeutral(a);

            (HttpStatusCode residentLookalike, JsonElement b) = await CreateAccount(writer, "other" + Letters(), "Rеsident");   // Cyrillic ie
            Assert.That(residentLookalike, Is.EqualTo(HttpStatusCode.BadRequest), "a Resident look-alike last name is refused: " + b.GetRawText());
            Assert.That(b.GetRawText(), Does.Not.Contain("Resident"));
        }

        private static string DisplayNameShown(string first, string last)
        {
            return string.Equals(last, AccountRules.SingleNameLastName, StringComparison.Ordinal) ? first : first + " " + last;
        }

        [Test]
        public async Task AMixedScriptNameWithNoLookalikeIsAcceptedAndTheLegitimateCorpusIsToo()
        {
            string writer = await Token(AdminScopes.UsersWrite);
            string suffix = Letters();

            (HttpStatusCode mixed, JsonElement body) = await CreateAccount(writer, "BobАlice" + suffix, "Smith");
            Assert.That(mixed, Is.EqualTo(HttpStatusCode.Created), "no rule against mixed scripts: " + body.GetRawText());

            foreach (string name in new[] { "Иван", "Ольга", "Ανδρέας", "田中", "ひろし", "김민수", "محمد", "דוד", "र\u093Eह\u0941ल", "สมชาย", "Zoë" })
            {
                (HttpStatusCode status, JsonElement result) = await CreateAccount(writer, name + suffix, name + suffix);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Created), name + ": " + result.GetRawText());
            }
        }

        [Test]
        public async Task AFullwidthOrMathematicalLetterIsNotACharacterOfAnAccountNameSoItIsInvalidNotALookalike()
        {
            string writer = await Token(AdminScopes.UsersWrite);

            (HttpStatusCode status, JsonElement body) = await CreateAccount(writer, "\uFF22ob" + Letters(), "Smith");

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), body.GetRawText());
        }

        [Test]
        public async Task ANameThatIsNotAValidAccountNameIsRefusedAsInvalidBeforeAnythingIsCreated()
        {
            string writer = await Token(AdminScopes.UsersWrite);

            foreach ((string first, string last) in new[] { ("Jane Doe", "X"), ("Jane", "Do e"), ("Ja.ne", "Doe"), ("Jane:", "Doe"), ("Jane\u200D", "Doe"), ("Jane", "\U0001F600"), ("", "Doe") })
            {
                (HttpStatusCode status, JsonElement body) = await CreateAccount(writer, first, last);
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), first + "/" + last + ": " + body.GetRawText());
            }
        }

        // ---- the names routes ----

        [Test]
        public async Task TheNamesRoutesNeedTheirScopesAndAReaderCannotWrite()
        {
            string none = await Token(AdminScopes.UsersRead);
            string reader = await Token(AdminScopes.NamesRead);
            string writer = await Token(AdminScopes.NamesWrite);

            Assert.That((await Call(HttpMethod.Get, "/v1/names/reserved", none)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Call(HttpMethod.Get, "/v1/names/reserved", reader)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Call(HttpMethod.Post, "/v1/names/reserved", reader, new { pattern = "*never*" })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Call(HttpMethod.Get, "/v1/names/reserved", writer)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "write does not include read");
            Assert.That((await Call(HttpMethod.Get, "/v1/names/reserved", null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task AReservedPatternIsAddedSeenByAProcessWithoutARestartAndRemoved()
        {
            string reader = await Token(AdminScopes.NamesRead);
            string writer = await Token(AdminScopes.NamesWrite, AdminScopes.UsersWrite);
            string word = "zz" + Letters();

            (HttpStatusCode list, JsonElement listed) = await Call(HttpMethod.Get, "/v1/names/reserved", reader);
            Assert.That(list, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(listed.GetProperty("patterns").EnumerateArray().Select(p => p.GetProperty("pattern").GetString()), Does.Contain("*halcyon*").And.Contain("staff"), "the seeded defaults");
            Assert.That(listed.GetProperty("limit").GetInt32(), Is.EqualTo(200));

            (HttpStatusCode added, JsonElement pattern) = await Call(HttpMethod.Post, "/v1/names/reserved", writer, new { pattern = "*" + word + "*" });
            Assert.That(added, Is.EqualTo(HttpStatusCode.OK), pattern.GetRawText());
            long id = pattern.GetProperty("id").GetInt64();
            m_patterns.Add(id);
            (HttpStatusCode duplicate, JsonElement dup) = await Call(HttpMethod.Post, "/v1/names/reserved", writer, new { pattern = "*" + word.ToUpperInvariant() + "*" });
            Assert.That(duplicate, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(dup.GetProperty("error").GetString(), Is.EqualTo("pattern_exists"));
            Assert.That((await Call(HttpMethod.Post, "/v1/names/reserved", writer, new { pattern = "*" })).Status, Is.EqualTo(HttpStatusCode.BadRequest), "a lone star would reserve every name");
            Assert.That((await Call(HttpMethod.Post, "/v1/names/reserved", writer, new { pattern = "  " })).Status, Is.EqualTo(HttpStatusCode.BadRequest));

            // A second process: its own guard over the same tables, with a fresh cache: it sees the new pattern without a restart.
            NameGuard secondProcess = new NameGuard(new MySQLNameStore(HalcyonDatabase.CoreConnectionString), new NamePolicySettings());
            Assert.That(secondProcess.IsReserved("A " + word + " Club"), Is.True);

            // This process's own copy of the list is up to five seconds old: within that time the new pattern is seen (the cache is the bound), and no restart is needed.
            HttpStatusCode refused = HttpStatusCode.Created;
            JsonElement body = default;
            for (int attempt = 0; attempt < 24 && refused != HttpStatusCode.Conflict; attempt++)
            {
                (refused, body) = await CreateAccount(writer, "A" + word + (attempt == 0 ? "" : attempt.ToString()), "Person");
                if (refused != HttpStatusCode.Conflict)
                    await Task.Delay(500);
            }

            Assert.That(refused, Is.EqualTo(HttpStatusCode.Conflict), "the account-name path reads the list too, within its cache's life: " + body.GetRawText());

            Assert.That((await Call(HttpMethod.Delete, "/v1/names/reserved/" + id, writer)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await Call(HttpMethod.Delete, "/v1/names/reserved/" + id, writer)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await Call(HttpMethod.Delete, "/v1/names/reserved/not-a-number", writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            m_patterns.Clear();
        }

        [Test]
        public async Task TheBackfillRecordsAnAccountTheToolkitMadeAndTheConflictReportShowsALookalikeOfItWithoutChangingAnything()
        {
            string both = await Token(AdminScopes.NamesRead, AdminScopes.NamesWrite);
            string suffix = Letters();
            // Two accounts made as the website toolkit makes them: no look-alike check.
            Guid first = OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Zorro" + suffix, "Smith", Password, "z1-" + suffix + "@example.org").Guid;
            Guid second = OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Z0rro" + suffix, "Smith", Password, "z2-" + suffix + "@example.org").Guid;

            // Run the backfill to the end of the accounts.
            string cursor = null;
            int pages = 0;
            do
            {
                (HttpStatusCode status, JsonElement page) = await Call(HttpMethod.Post, "/v1/names/backfill?set=accounts" + (cursor == null ? "" : "&cursor=" + cursor), both);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), page.GetRawText());
                Assert.That(page.GetProperty("scanned").GetInt32(), Is.LessThanOrEqualTo(200));
                cursor = page.GetProperty("next").ValueKind == JsonValueKind.Null ? null : page.GetProperty("next").GetString();
                pages++;
            }
            while (cursor != null && pages < 1000);

            Assert.That(m_names.OwnersOf(NameSet.Account, ConfusableSkeleton.Keys("Zorro" + suffix + ".Smith")), Is.EqualTo(new[] { first.ToString("D") }).Or.EqualTo(new[] { second.ToString("D") }), "one of the two holds the key");

            // The report, page by page, finds the second.
            List<JsonElement> conflicts = new List<JsonElement>();
            cursor = null;
            pages = 0;
            do
            {
                (HttpStatusCode status, JsonElement page) = await Call(HttpMethod.Get, "/v1/names/conflicts?set=accounts&limit=200" + (cursor == null ? "" : "&cursor=" + cursor), both);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), page.GetRawText());
                conflicts.AddRange(page.GetProperty("conflicts").EnumerateArray());
                cursor = page.GetProperty("next").ValueKind == JsonValueKind.Null ? null : page.GetProperty("next").GetString();
                pages++;
            }
            while (cursor != null && pages < 1000);

            JsonElement[] mine = conflicts.Where(c => c.GetProperty("name").GetString().EndsWith(suffix + ".Smith", StringComparison.Ordinal) && c.GetProperty("kind").GetString() == "lookalike").ToArray();
            Assert.That(mine, Has.Length.EqualTo(1), "the one that does not hold the key is reported");
            Assert.That(Rows("SELECT COUNT(*) AS n FROM users WHERE UUID IN (@a, @b)", ("@a", first.ToString("D")), ("@b", second.ToString("D"))).Single()["n"], Is.EqualTo("2"), "no account was changed");
        }

        [Test]
        public async Task ABadSetOrCursorOrLimitIsRefusedBeforeAnythingIsRead()
        {
            string both = await Token(AdminScopes.NamesRead, AdminScopes.NamesWrite);

            foreach (string path in new[]
            {
                "/v1/names/conflicts", "/v1/names/conflicts?set=users", "/v1/names/conflicts?set=accounts&cursor=%27%3B--", "/v1/names/conflicts?set=accounts&limit=201", "/v1/names/conflicts?set=accounts&limit=0",
                "/v1/names/lookalikes", "/v1/names/lookalikes?name=", "/v1/names/lookalikes?name=x&cursor=zzz", "/v1/names/lookalikes?name=" + new string('a', 300),
            })
            {
                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Get, path, both);
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), path + ": " + body.GetRawText());
            }

            Assert.That((await Call(HttpMethod.Post, "/v1/names/backfill?set=regions", both)).Status, Is.EqualTo(HttpStatusCode.BadRequest), "regions are compared in memory: there is nothing to back-fill");
        }

        [Test]
        public async Task TheDisplayNamesThatLookLikeANameAreFoundAndDecoratedOnesAreNot()
        {
            string reader = await Token(AdminScopes.NamesRead);
            string suffix = Letters();
            Guid a = OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Look" + suffix, "Alike", Password, "la-" + suffix + "@example.org").Guid;
            Guid b = OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Look" + suffix, "Other", Password, "lo-" + suffix + "@example.org").Guid;
            Sql("INSERT INTO display_names (agent_id, display_name, changed_at, next_change_at) VALUES (@a, @n, 1, 1), (@b, @m, 1, 1)", ("@a", a.ToString("D")), ("@n", "Stafl" + suffix.Replace('a', 'а')), ("@b", b.ToString("D")), ("@m", "ᴍɪᴋᴇ " + suffix));

            string cursor = null;
            List<string> found = new List<string>();
            int pages = 0;
            do
            {
                (HttpStatusCode status, JsonElement page) = await Call(HttpMethod.Get, "/v1/names/lookalikes?name=" + Uri.EscapeDataString("Stafl" + suffix) + (cursor == null ? "" : "&cursor=" + cursor), reader);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), page.GetRawText());
                found.AddRange(page.GetProperty("matches").EnumerateArray().Select(m => m.GetProperty("accountId").GetString()));
                cursor = page.GetProperty("next").ValueKind == JsonValueKind.Null ? null : page.GetProperty("next").GetString();
                pages++;
            }
            while (cursor != null && pages < 1000);

            Assert.That(found, Does.Contain(a.ToString("D")), "the display name made with a Cyrillic a is found");
            Assert.That(found, Does.Not.Contain(b.ToString("D")), "a decorated display name that is not a look-alike is not");
            Assert.That(m_log.Text(), Does.Contain("names.lookalikes").And.Not.Contain("Stafl" + suffix), "the search is audited by its operation and never by its text");
        }
    }
}

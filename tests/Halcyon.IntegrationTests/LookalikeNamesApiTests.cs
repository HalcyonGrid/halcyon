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

        // ---- region names: the look-alike policy, the override and its audit line ----

        private readonly List<Guid> m_regions = new List<Guid>();
        private static int s_regionCounter = new Random().Next(600000, 900000);

        [TearDown]
        public void RemoveTheRegionsATestMade()
        {
            foreach (Guid id in m_regions)
                Sql("DELETE FROM region_definitions WHERE id = @id", ("@id", id.ToString("D")));
            m_regions.Clear();
        }

        /// <summary>A region body that collides with nothing another test made: its own location, ports and host.</summary>
        private static Dictionary<string, object> RegionBody(string name, uint? x = null)
        {
            int n = System.Threading.Interlocked.Increment(ref s_regionCounter);
            return new Dictionary<string, object>
            {
                ["name"] = name,
                ["locationX"] = x ?? (uint)n,
                ["locationY"] = (uint)(n % 1000 + 5000),
                ["internalPort"] = 20000 + n % 40000,
                ["externalHost"] = "lk" + n + ".example.org",
                ["httpPort"] = 20000 + (n * 7) % 40000,
                ["ownerId"] = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            };
        }

        private async Task<(HttpStatusCode Status, JsonElement Body)> CreateRegion(string token, Dictionary<string, object> body, bool? allowReserved = null)
        {
            if (allowReserved != null)
                body["allowReservedName"] = allowReserved.Value;
            (HttpStatusCode status, JsonElement answer) = await Call(HttpMethod.Post, "/v1/regions", token, body);
            if (status == HttpStatusCode.Created)
                m_regions.Add(answer.GetProperty("id").GetGuid());
            return (status, answer);
        }

        private static int RegionsNamed(string name)
        {
            return int.Parse(Rows("SELECT COUNT(*) AS n FROM region_definitions WHERE name = @n", ("@n", name)).Single()["n"], System.Globalization.CultureInfo.InvariantCulture);
        }

        [Test]
        public async Task ARegionNameThatMatchesAReservedPatternIsRefusedNeutrallyAndTheOverrideNeedsItsOwnScope()
        {
            string plain = await Token(AdminScopes.RegionsWrite);
            string trusted = await Token(AdminScopes.RegionsWrite, AdminScopes.NamesOverride);
            string reserved = "Halcyon " + Letters() + " Bay";

            (HttpStatusCode refused, JsonElement body) = await CreateRegion(plain, RegionBody(reserved));
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            AssertNeutral(body);
            Assert.That(RegionsNamed(reserved), Is.EqualTo(0));

            (HttpStatusCode withoutScope, JsonElement forbidden) = await CreateRegion(plain, RegionBody(reserved), allowReserved: true);
            Assert.That(withoutScope, Is.EqualTo(HttpStatusCode.Forbidden), "asking for the override without names:override is refused: " + forbidden.GetRawText());
            (HttpStatusCode ordinary, _) = await CreateRegion(plain, RegionBody("Plain " + Letters() + " Bay"), allowReserved: true);
            Assert.That(ordinary, Is.EqualTo(HttpStatusCode.Forbidden), "whatever the name: the answer says nothing about whether it matched");
            Assert.That(RegionsNamed(reserved), Is.EqualTo(0), "nothing was written");

            (HttpStatusCode made, JsonElement created) = await CreateRegion(trusted, RegionBody(reserved), allowReserved: true);
            Assert.That(made, Is.EqualTo(HttpStatusCode.Created), created.GetRawText());
            Assert.That(m_log.Text(), Does.Contain("region.create.override-reserved-name").And.Contain(created.GetProperty("id").GetString()), "its own audit line, naming the region by id");
            Assert.That(m_log.Text(), Does.Not.Contain(reserved), "never the name");
        }

        [Test]
        public async Task TheOverrideAuditLineIsWrittenOnlyWhenTheRegionWasCreated()
        {
            string trusted = await Token(AdminScopes.RegionsWrite, AdminScopes.NamesOverride);
            string reserved = "Halcyon " + Letters() + " Bay";
            Dictionary<string, object> first = RegionBody("Plain " + Letters() + " Bay");
            (HttpStatusCode firstMade, JsonElement firstBody) = await CreateRegion(trusted, first);
            Assert.That(firstMade, Is.EqualTo(HttpStatusCode.Created), firstBody.GetRawText());

            // The override passes the name policy, and then the write fails: the location is taken. The line must not say a reserved name was let through.
            Dictionary<string, object> clash = RegionBody(reserved, x: (uint)first["locationX"]);
            clash["locationY"] = first["locationY"];
            Guid wanted = Guid.NewGuid();
            clash["id"] = wanted;
            (HttpStatusCode status, JsonElement body) = await CreateRegion(trusted, clash, allowReserved: true);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("location_taken"));
            Assert.That(m_log.Text().Split('\n').Where(l => l.Contains("override-reserved-name", StringComparison.Ordinal) && l.Contains(wanted.ToString("D"), StringComparison.Ordinal)), Is.Empty,
                "the override line is written when the region is created, not when the request was merely allowed through the name check");
            Assert.That(RegionsNamed(reserved), Is.EqualTo(0));
        }

        [Test]
        public async Task AReservedRegionNameThatIsTakenIsNameTakenEvenWithTheOverrideAndARenameWritesItsOverrideLineWhenItHappened()
        {
            string trusted = await Token(AdminScopes.RegionsWrite, AdminScopes.NamesOverride);
            string reserved = "Halcyon " + Letters() + " Bay";
            (HttpStatusCode firstStatus, JsonElement first) = await CreateRegion(trusted, RegionBody(reserved), allowReserved: true);
            Assert.That(firstStatus, Is.EqualTo(HttpStatusCode.Created), first.GetRawText());

            (HttpStatusCode again, JsonElement taken) = await CreateRegion(trusted, RegionBody(reserved), allowReserved: true);
            Assert.That(again, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(taken.GetProperty("error").GetString(), Is.EqualTo("name_taken"), "taken is taken, with the override or without: " + taken.GetRawText());

            (HttpStatusCode plainStatus, JsonElement plain) = await CreateRegion(trusted, RegionBody("Plain " + Letters() + " Bay"));
            Assert.That(plainStatus, Is.EqualTo(HttpStatusCode.Created), plain.GetRawText());
            string plainId = plain.GetProperty("id").GetString();
            string renamed = "Halcyon " + Letters() + " Cove";
            (HttpStatusCode rename, JsonElement renameBody) = await Call(HttpMethod.Put, "/v1/regions/" + plainId, trusted, new { name = renamed, allowReservedName = true });
            Assert.That(rename, Is.EqualTo(HttpStatusCode.OK), renameBody.GetRawText());
            Assert.That(m_log.Text().Split('\n').Count(l => l.Contains("region.update.override-reserved-name", StringComparison.Ordinal) && l.Contains(plainId, StringComparison.Ordinal)), Is.EqualTo(1), "written once, after the rename happened");
        }

        [Test]
        public async Task ARegionNameThatLooksLikeAnotherRegionsIsRefusedAndTheSameNameKeepsNameTaken()
        {
            string writer = await Token(AdminScopes.RegionsWrite);
            string suffix = Letters();
            (HttpStatusCode firstStatus, JsonElement first) = await CreateRegion(writer, RegionBody("Marlow" + suffix));
            Assert.That(firstStatus, Is.EqualTo(HttpStatusCode.Created), first.GetRawText());

            (HttpStatusCode lookalike, JsonElement refused) = await CreateRegion(writer, RegionBody("Mar1ow" + suffix));
            Assert.That(lookalike, Is.EqualTo(HttpStatusCode.Conflict), refused.GetRawText());
            AssertNeutral(refused);
            Assert.That(RegionsNamed("Mar1ow" + suffix), Is.EqualTo(0));

            // The same name, and the same name in other letters (the column's collation), keep the answer the API always gave: the policy is for what the key cannot see.
            (HttpStatusCode same, JsonElement taken) = await CreateRegion(writer, RegionBody("Marlow" + suffix));
            Assert.That(same, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(taken.GetProperty("error").GetString(), Is.EqualTo("name_taken"), "an exact duplicate is name_taken, not name_unavailable: " + taken.GetRawText());
            (HttpStatusCode upper, JsonElement takenUpper) = await CreateRegion(writer, RegionBody("MARLOW" + suffix.ToUpperInvariant()));
            Assert.That(upper, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(takenUpper.GetProperty("error").GetString(), Is.EqualTo("name_taken"), "other letters of the same name: " + takenUpper.GetRawText());

            // Renaming a region to a look-alike of another is refused; to its own name, or to a name of its own, is not.
            (HttpStatusCode otherStatus, JsonElement other) = await CreateRegion(writer, RegionBody("Quay" + suffix));
            Assert.That(otherStatus, Is.EqualTo(HttpStatusCode.Created), other.GetRawText());
            string otherId = other.GetProperty("id").GetString();
            (HttpStatusCode rename, JsonElement renameBody) = await Call(HttpMethod.Put, "/v1/regions/" + otherId, writer, new { name = "Mar1ow" + suffix });
            Assert.That(rename, Is.EqualTo(HttpStatusCode.Conflict), renameBody.GetRawText());
            AssertNeutral(renameBody);
            (HttpStatusCode keep, JsonElement keepBody) = await Call(HttpMethod.Put, "/v1/regions/" + otherId, writer, new { name = "Quay" + suffix });
            Assert.That(keep, Is.EqualTo(HttpStatusCode.OK), "a region renamed to its own name is no clash: " + keepBody.GetRawText());
            (HttpStatusCode forbidden, _) = await Call(HttpMethod.Put, "/v1/regions/" + otherId, writer, new { name = "Halcyon " + suffix, allowReservedName = true });
            Assert.That(forbidden, Is.EqualTo(HttpStatusCode.Forbidden), "the override on a rename needs the scope too");
        }

        /// <summary>Makes a region through the route and then gives it a name the policy would refuse today, as a definition that existed before the rule (or before a reserved pattern was added) has.</summary>
        private async Task<string> RegionThatAlreadyHasTheName(string writer, string name)
        {
            (HttpStatusCode status, JsonElement made) = await CreateRegion(writer, RegionBody("Plain" + Letters() + " Bay"));
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), made.GetRawText());
            string id = made.GetProperty("id").GetString();
            Sql("UPDATE region_definitions SET name = @n WHERE id = @id", ("@n", name), ("@id", id));
            return id;
        }

        [Test]
        public async Task AnUpdateThatSendsAnExistingLookalikeRegionsUnchangedNameBackIsNotCheckedAndARealRenameToALookalikeStillIs()
        {
            // ADR 0044, acceptance: a name that exists is never affected; only the choosing of a new name is.
            string writer = await Token(AdminScopes.RegionsWrite);
            string suffix = Letters();
            (HttpStatusCode firstStatus, JsonElement first) = await CreateRegion(writer, RegionBody("Marlow" + suffix));
            Assert.That(firstStatus, Is.EqualTo(HttpStatusCode.Created), first.GetRawText());
            string lookalike = "Mar1ow" + suffix;
            string id = await RegionThatAlreadyHasTheName(writer, lookalike);

            (HttpStatusCode same, JsonElement sameBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = lookalike, enabled = false });
            Assert.That(same, Is.EqualTo(HttpStatusCode.OK), "the unchanged name of a region that exists is not checked: " + sameBody.GetRawText());
            Assert.That(sameBody.GetProperty("name").GetString(), Is.EqualTo(lookalike));
            Assert.That(sameBody.GetProperty("enabled").GetBoolean(), Is.False, "the other field in the same request was written");

            // A rename is a choosing, so the rule applies: to another look-alike of the first region's name, and the stored name is untouched.
            (HttpStatusCode rename, JsonElement renameBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = "Marl0w" + suffix });
            Assert.That(rename, Is.EqualTo(HttpStatusCode.Conflict), renameBody.GetRawText());
            AssertNeutral(renameBody);
            Assert.That(RegionsNamed(lookalike), Is.EqualTo(1), "a refused rename changes nothing");
            Assert.That(RegionsNamed("Marl0w" + suffix), Is.EqualTo(0));
        }

        [Test]
        public async Task AnUpdateThatSendsTheUnchangedNameOfARegionThatNowMatchesAReservedPatternIsNotCheckedEither()
        {
            string writer = await Token(AdminScopes.RegionsWrite);
            string reserved = "Halcyon " + Letters() + " Bay";
            string id = await RegionThatAlreadyHasTheName(writer, reserved);

            (HttpStatusCode same, JsonElement sameBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = reserved, enabled = false });
            Assert.That(same, Is.EqualTo(HttpStatusCode.OK), "a name that exists is never refused, a reserved pattern added later included: " + sameBody.GetRawText());

            (HttpStatusCode rename, JsonElement renameBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = "Halcyon " + Letters() + " Cove" });
            Assert.That(rename, Is.EqualTo(HttpStatusCode.Conflict), "choosing another reserved name is refused as before: " + renameBody.GetRawText());
            AssertNeutral(renameBody);
            Assert.That(RegionsNamed(reserved), Is.EqualTo(1));
        }

        [Test]
        public async Task TheUnchangedNameSkipIsNotAWayToUseTheOverrideWithoutItsScope()
        {
            string writer = await Token(AdminScopes.RegionsWrite);
            string name = "Plain" + Letters() + " Cove";
            string id = await RegionThatAlreadyHasTheName(writer, name);

            (HttpStatusCode forbidden, _) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name, allowReservedName = true });
            Assert.That(forbidden, Is.EqualTo(HttpStatusCode.Forbidden), "asking for the override needs the scope whatever the name");
        }

        [Test]
        public async Task ACaseOnlyRenameOfAMemberOfAnExistingLookalikePairIsNotCheckedAndAnyOtherRenameStillIs()
        {
            // The owner's decision (2026-11-22): a name that differs from the stored one only by case is the same name, so an operator can re-case a region whose name already looks like another's.
            string writer = await Token(AdminScopes.RegionsWrite);
            string suffix = Letters();
            (HttpStatusCode firstStatus, JsonElement first) = await CreateRegion(writer, RegionBody("Marlow" + suffix));
            Assert.That(firstStatus, Is.EqualTo(HttpStatusCode.Created), first.GetRawText());
            string lookalike = "Mar1ow" + suffix;
            string id = await RegionThatAlreadyHasTheName(writer, lookalike);

            string recased = "MAR1OW" + suffix.ToUpperInvariant();
            (HttpStatusCode caseOnly, JsonElement caseOnlyBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = recased });
            Assert.That(caseOnly, Is.EqualTo(HttpStatusCode.OK), "a case-only change is the same name, so no look-alike check: " + caseOnlyBody.GetRawText());
            Assert.That(caseOnlyBody.GetProperty("name").GetString(), Is.EqualTo(recased), "the stored name is the casing that was asked for");
            Assert.That(Rows("SELECT name FROM region_definitions WHERE id = @id", ("@id", id)).Single()["name"], Is.EqualTo(recased), "and it is stored so");

            // Back again, and the same name with its casing changed while another field changes with it.
            (HttpStatusCode back, JsonElement backBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = "mar1ow" + suffix, enabled = false });
            Assert.That(back, Is.EqualTo(HttpStatusCode.OK), backBody.GetRawText());
            Assert.That(backBody.GetProperty("name").GetString(), Is.EqualTo("mar1ow" + suffix));
            Assert.That(backBody.GetProperty("enabled").GetBoolean(), Is.False);

            // A rename to a different name is a choosing, the look-alike rule applies as before, and its case does not matter: this is another look-alike of the first region's name.
            (HttpStatusCode rename, JsonElement renameBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = "MARL0W" + suffix.ToUpperInvariant() });
            Assert.That(rename, Is.EqualTo(HttpStatusCode.Conflict), renameBody.GetRawText());
            AssertNeutral(renameBody);
            Assert.That(Rows("SELECT name FROM region_definitions WHERE id = @id", ("@id", id)).Single()["name"], Is.EqualTo("mar1ow" + suffix), "a refused rename changes nothing");

            // The first region's own name in another case is not a case-only change of this region's name: it is another region's name, and it is refused as taken, as it always was.
            (HttpStatusCode taken, JsonElement takenBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = "MARLOW" + suffix.ToUpperInvariant() });
            Assert.That(taken, Is.EqualTo(HttpStatusCode.Conflict), takenBody.GetRawText());
        }

        [Test]
        public async Task ACaseOnlyRenameOfARegionThatNowMatchesAReservedPatternIsNotCheckedAndTheOverrideIsStillJudgedFirst()
        {
            string writer = await Token(AdminScopes.RegionsWrite);
            string suffix = Letters();
            string reserved = "Halcyon " + suffix + " Bay";
            string id = await RegionThatAlreadyHasTheName(writer, reserved);

            (HttpStatusCode caseOnly, JsonElement caseOnlyBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = "HALCYON " + suffix.ToUpperInvariant() + " BAY" });
            Assert.That(caseOnly, Is.EqualTo(HttpStatusCode.OK), "re-casing a name that exists is not a choosing, a reserved pattern added later included: " + caseOnlyBody.GetRawText());
            Assert.That(caseOnlyBody.GetProperty("name").GetString(), Is.EqualTo("HALCYON " + suffix.ToUpperInvariant() + " BAY"));

            (HttpStatusCode forbidden, _) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = "Halcyon " + suffix + " bay", allowReservedName = true });
            Assert.That(forbidden, Is.EqualTo(HttpStatusCode.Forbidden), "asking for the override needs the scope whatever the name, a case-only change included");

            (HttpStatusCode rename, JsonElement renameBody) = await Call(HttpMethod.Put, "/v1/regions/" + id, writer, new { name = "Halcyon " + suffix + " Cove" });
            Assert.That(rename, Is.EqualTo(HttpStatusCode.Conflict), "another reserved name is refused as before: " + renameBody.GetRawText());
            AssertNeutral(renameBody);
        }

        // ---- status, orphans and release ----

        [Test]
        public async Task TheStatusCountsTheWholeSetsAndTheConflictReportGivesTheTotalOnItsFirstPageOnly()
        {
            string reader = await Token(AdminScopes.NamesRead);
            Guid toolkit = OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Unrec" + Letters(), "Account", Password, "ur-" + Letters() + "@example.org").Guid;   // made with no key

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Get, "/v1/names/status", reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("policy").GetString(), Is.EqualTo("refuse"));
            JsonElement[] sets = body.GetProperty("sets").EnumerateArray().ToArray();
            Assert.That(sets.Select(s => s.GetProperty("set").GetString()), Is.EqualTo(new[] { "accounts", "groups" }));
            JsonElement accounts = sets[0];
            Assert.That(accounts.GetProperty("unrecorded").GetInt32(), Is.GreaterThanOrEqualTo(1), "the account the toolkit made holds no key");
            Assert.That(accounts.GetProperty("names").GetInt32(), Is.GreaterThanOrEqualTo(accounts.GetProperty("unrecorded").GetInt32()));
            Assert.That(accounts.TryGetProperty("orphanKeys", out _), Is.True);
            Assert.That(body.GetRawText(), Does.Not.Contain(toolkit.ToString("D")), "counts only: no name and no id");

            (HttpStatusCode first, JsonElement page) = await Call(HttpMethod.Get, "/v1/names/conflicts?set=accounts&limit=1", reader);
            Assert.That(first, Is.EqualTo(HttpStatusCode.OK), page.GetRawText());
            Assert.That(page.GetProperty("unrecordedTotal").GetInt32(), Is.GreaterThanOrEqualTo(1), "one count over the whole set");
            string next = page.GetProperty("next").GetString();
            (_, JsonElement second) = await Call(HttpMethod.Get, "/v1/names/conflicts?set=accounts&limit=1&cursor=" + next, reader);
            Assert.That(second.GetProperty("unrecordedTotal").ValueKind, Is.EqualTo(JsonValueKind.Null), "a later page does not ask for it again");
            (_, JsonElement regions) = await Call(HttpMethod.Get, "/v1/names/conflicts?set=regions&limit=1", reader);
            Assert.That(regions.GetProperty("unrecordedTotal").ValueKind, Is.EqualTo(JsonValueKind.Null), "regions have no table of keys");
        }

        [Test]
        public async Task AnOrphanKeyIsListedAndFreedAndOnlyAnOrphanCanBe()
        {
            string reader = await Token(AdminScopes.NamesRead);
            string writer = await Token(AdminScopes.NamesRead, AdminScopes.NamesWrite);
            string gone = Guid.NewGuid().ToString("D");
            string hash = MySQLNameStore.HashOf("orphan-api-" + gone);
            string key = hash.Substring(0, 32);
            Sql("INSERT INTO name_skeletons (name_set, skeleton_hash, owner_id, recorded) VALUES (1, @h, @o, UNIX_TIMESTAMP() - 3600)", ("@h", hash), ("@o", gone));
            Guid liveAccount = OperatorTooling.WebsiteAccountTests.RegisterLikeTheWebsite("Live" + Letters(), "Owner", Password, "lv-" + Letters() + "@example.org").Guid;
            string liveHash = MySQLNameStore.HashOf("live-api-" + gone);
            string liveKey = liveHash.Substring(0, 32);
            Sql("INSERT INTO name_skeletons (name_set, skeleton_hash, owner_id, recorded) VALUES (1, @h, @o, UNIX_TIMESTAMP() - 3600)", ("@h", liveHash), ("@o", liveAccount.ToString("D")));

            try
            {
                string cursor = null;
                bool listed = false;
                bool liveListed = false;
                for (int pages = 0; pages < 1000; pages++)
                {
                    (HttpStatusCode status, JsonElement page) = await Call(HttpMethod.Get, "/v1/names/orphans?set=accounts&limit=200" + (cursor == null ? "" : "&cursor=" + cursor), reader);
                    Assert.That(status, Is.EqualTo(HttpStatusCode.OK), page.GetRawText());
                    listed |= page.GetProperty("orphans").EnumerateArray().Any(o => o.GetProperty("key").GetString() == key && o.GetProperty("ownerId").GetString() == gone);
                    liveListed |= page.GetProperty("orphans").EnumerateArray().Any(o => o.GetProperty("key").GetString() == liveKey);
                    if (page.GetProperty("next").ValueKind == JsonValueKind.Null)
                        break;
                    cursor = page.GetProperty("next").GetString();
                }

                Assert.That(listed, Is.True, "the key whose account is gone");
                Assert.That(liveListed, Is.False, "the key of an account that exists is not an orphan");

                (HttpStatusCode readerDelete, JsonElement readerBody) = await Call(HttpMethod.Delete, "/v1/names/orphans/accounts/" + key, reader);
                Assert.That(readerDelete, Is.EqualTo(HttpStatusCode.Forbidden), "names:read cannot free a key: " + readerBody.GetRawText());
                (HttpStatusCode live, JsonElement refused) = await Call(HttpMethod.Delete, "/v1/names/orphans/accounts/" + liveKey, writer);
                Assert.That(live, Is.EqualTo(HttpStatusCode.NotFound), refused.GetRawText());
                Assert.That(refused.GetProperty("error").GetString(), Is.EqualTo("key_not_found"));
                Assert.That(Rows("SELECT COUNT(*) AS n FROM name_skeletons WHERE skeleton_hash = @h", ("@h", liveHash)).Single()["n"], Is.EqualTo("1"), "the key of an account that exists was not freed");

                (HttpStatusCode freed, JsonElement released) = await Call(HttpMethod.Delete, "/v1/names/orphans/accounts/" + key.ToUpperInvariant(), writer);
                Assert.That(freed, Is.EqualTo(HttpStatusCode.OK), released.GetRawText());
                Assert.That(released.GetProperty("released").GetBoolean(), Is.True);
                Assert.That(Rows("SELECT COUNT(*) AS n FROM name_skeletons WHERE skeleton_hash = @h", ("@h", hash)).Single()["n"], Is.EqualTo("0"));
                Assert.That((await Call(HttpMethod.Delete, "/v1/names/orphans/accounts/" + key, writer)).Status, Is.EqualTo(HttpStatusCode.NotFound), "a second time there is none");
                Assert.That(m_log.Text(), Does.Contain("names.orphans.release").And.Not.Contain(key), "audited by the operation, never the key");
                (HttpStatusCode whole, JsonElement wholeBody) = await Call(HttpMethod.Delete, "/v1/names/orphans/accounts/" + hash, writer);
                Assert.That(whole, Is.EqualTo(HttpStatusCode.BadRequest), "the whole 64-character hash is token-shaped, and a URL may not carry one: " + wholeBody.GetRawText());
            }
            finally
            {
                Sql("DELETE FROM name_skeletons WHERE skeleton_hash IN (@a, @b)", ("@a", hash), ("@b", liveHash));
            }
        }

        [Test]
        public async Task ABadSetOrHashOfTheOrphanRoutesIsRefusedBeforeAnythingIsReadAndTheyNeedTheirScopes()
        {
            string writer = await Token(AdminScopes.NamesRead, AdminScopes.NamesWrite);
            string none = await Token(AdminScopes.UsersRead);
            string key = new string('a', 32);

            foreach (string path in new[] { "/v1/names/orphans", "/v1/names/orphans?set=regions", "/v1/names/orphans?set=accounts&cursor=zz", "/v1/names/orphans?set=accounts&limit=0", "/v1/names/orphans?set=accounts&limit=201" })
                Assert.That((await Call(HttpMethod.Get, path, writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest), path);
            foreach (string path in new[] { "/v1/names/orphans/regions/" + key, "/v1/names/orphans/accounts/short", "/v1/names/orphans/accounts/" + new string('z', 32), "/v1/names/orphans/accounts/" + key + "0" })
                Assert.That((await Call(HttpMethod.Delete, path, writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest), path);

            Assert.That((await Call(HttpMethod.Get, "/v1/names/status", none)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Call(HttpMethod.Get, "/v1/names/orphans?set=accounts", none)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Call(HttpMethod.Delete, "/v1/names/orphans/accounts/" + key, none)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await Call(HttpMethod.Get, "/v1/names/status", null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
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

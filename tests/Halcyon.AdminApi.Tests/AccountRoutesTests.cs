using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.Security;
using LibreMetaverse;
using NUnit.Framework;
using Halcyon.Data.MySQL;
using Halcyon.Framework;
using Halcyon.Framework.Communications;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The account routes of <c>/v1/users</c> (handoff brief 11 stage 1) that need no database: what each route needs to be reached, what is refused before anything is
    /// read (a body or id that is not valid, a caller without the scope), the OpenAPI document and the docs, and the rules and the takeover check as plain functions.
    /// The routes against MySQL, with the takeover table, the last-holder races and the revocation outcomes, are <c>AdminApiAccountRoutesTests</c> in the integration tests.
    /// </summary>
    [TestFixture]
    public sealed class AccountRoutesTests
    {
        private sealed class NoStorageUsers : UserProfileManager
        {
            public NoStorageUsers() : base(null)
            {
            }

            public override UserProfileData SetupMasterUser(string firstName, string lastName) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(string firstName, string lastName, string password) { throw new NotSupportedException(); }
            public override UserProfileData SetupMasterUser(UUID uuid) { throw new NotSupportedException(); }
        }

        // Nothing here reaches the database: a request refused before the handler's work never opens a connection.
        private static IEnumerable<AdminApiRouteGroup> Groups(Func<PasswordStats> stats = null, TimeProvider clock = null)
        {
            string connection = "Server=127.0.0.1;Port=1;Database=none;Uid=none;Pwd=none;ConnectionTimeout=1";
            return AccessRoutes.Groups(new TestAccounts().Accounts(), new MySQLAdminAccess(connection),
                group => AccountRoutes.Map(group, new NoStorageUsers(), new MySQLAdminAccounts(connection), stats, clock));
        }

        private static readonly Guid Someone = Guid.NewGuid();

        /// <summary>Every account route: the method, the path as a client writes it, the scope it needs.</summary>
        public static readonly (string Method, string Path, string Scope)[] Routes =
        {
            ("POST", "/v1/users", Scopes.UsersWrite),
            ("GET", "/v1/users", Scopes.UsersRead),
            ("GET", "/v1/users/{id}", Scopes.UsersRead),
            ("GET", "/v1/users/password-stats", Scopes.UsersRead),
            ("PUT", "/v1/users/{id}/password", Scopes.UsersWrite),
            ("POST", "/v1/users/{id}/block", Scopes.UsersWrite),
            ("POST", "/v1/users/{id}/unblock", Scopes.UsersWrite),
            ("DELETE", "/v1/users/{id}", Scopes.UsersWrite),
        };

        private static string Concrete(string path)
        {
            return path.Replace("{id}", Someone.ToString());
        }

        private static object BodyFor(string method)
        {
            return method == "GET" || method == "DELETE" ? null : new { };
        }

        [Test]
        public async Task EveryRouteIsRefusedWithoutItsScopeAndAReaderCannotWriteNorAWriterRead()
        {
            using AuthFixture auth = new AuthFixture(moreGroups: Groups());
            auth.Accounts.Grant(auth.Accounts.Add("Rdr", "Only", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersRead, Scopes.TokensAdmin);
            auth.Accounts.Grant(auth.Accounts.Add("Wtr", "Only", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersWrite, Scopes.TokensAdmin);
            auth.Accounts.Grant(auth.Accounts.Add("Non", "Only", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.RegionsRead, Scopes.AccessWrite);
            string reader = await auth.TokenFor("Rdr Only");
            string writer = await auth.TokenFor("Wtr Only");
            string neither = await auth.TokenFor("Non Only");

            foreach ((string method, string path, string scope) in Routes)
            {
                string concrete = Concrete(path);
                using (HttpResponseMessage none = await auth.Send(new HttpMethod(method), concrete, null))
                    Assert.That(none.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), method + " " + path + " with no token");
                using (HttpResponseMessage wrong = await auth.Send(new HttpMethod(method), concrete, neither, BodyFor(method)))
                    Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), method + " " + path + " without " + scope);
                using (HttpResponseMessage other = await auth.Send(new HttpMethod(method), concrete, scope == Scopes.UsersRead ? writer : reader, BodyFor(method)))
                    Assert.That(other.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), method + " " + path + " with the other users scope");
            }
        }

        [Test]
        public async Task PasswordStatsAreFiveCountsAndNothingAboutAnyAccount()
        {
            using AuthFixture auth = new AuthFixture(moreGroups: Groups(() => new PasswordStats { Argon2id = 5, LegacyOnly = 3, UnsaltedLegacy = 2, Blocked = 1 }));
            auth.Accounts.Grant(auth.Accounts.Add("Rdr", "Stats", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersRead);
            string reader = await auth.TokenFor("Rdr Stats");

            using HttpResponseMessage response = await auth.Send(HttpMethod.Get, "/v1/users/password-stats", reader);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[] { "argon2id", "blocked", "legacyOnly", "total", "unsaltedLegacy" }));
            Assert.That(body.RootElement.GetProperty("argon2id").GetInt64(), Is.EqualTo(5));
            Assert.That(body.RootElement.GetProperty("legacyOnly").GetInt64(), Is.EqualTo(3));
            Assert.That(body.RootElement.GetProperty("unsaltedLegacy").GetInt64(), Is.EqualTo(2));
            Assert.That(body.RootElement.GetProperty("blocked").GetInt64(), Is.EqualTo(1));
            Assert.That(body.RootElement.GetProperty("total").GetInt64(), Is.EqualTo(9), "Argon2id, legacy-only and blocked: the three disjoint states");
        }

        [Test]
        public async Task PasswordStatsAreARateLimitedRead()
        {
            using AuthFixture auth = new AuthFixture(s => s.RateLimitReadPerMinute = 2, moreGroups: Groups(() => new PasswordStats { Argon2id = 1 }));
            auth.Accounts.Grant(auth.Accounts.Add("Rdr", "Stats", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersRead);
            string reader = await auth.TokenFor("Rdr Stats");

            List<HttpStatusCode> statuses = new List<HttpStatusCode>();
            for (int i = 0; i < 4; i++)
            {
                using HttpResponseMessage response = await auth.Send(HttpMethod.Get, "/v1/users/password-stats", reader);
                statuses.Add(response.StatusCode);
                if (i == 2)
                    Assert.That(response.Headers.Contains("Retry-After"), Is.True);
            }

            Assert.That(statuses, Is.EqualTo(new[] { HttpStatusCode.OK, HttpStatusCode.OK, (HttpStatusCode)429, (HttpStatusCode)429 }));
        }

        [Test]
        public async Task PasswordStatsRunTheAggregateOnceInTheCacheWindowNoMatterHowManyAsk()
        {
            int runs = 0;
            using AuthFixture auth = new AuthFixture(moreGroups: Groups(() =>
            {
                Interlocked.Increment(ref runs);
                return new PasswordStats { Argon2id = 7 };
            }));
            auth.Accounts.Grant(auth.Accounts.Add("Rdr", "Stats", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersRead);
            string reader = await auth.TokenFor("Rdr Stats");

            for (int i = 0; i < 10; i++)
            {
                using HttpResponseMessage response = await auth.Send(HttpMethod.Get, "/v1/users/password-stats", reader);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            }

            Assert.That(runs, Is.EqualTo(1), "a full-table aggregate per call is the cost the cache removes");
        }

        [Test]
        public async Task APasswordStatsAnswerIsKeptFiveSecondsAndThenRead()
        {
            int runs = 0;
            ManualClock clock = new ManualClock(DateTimeOffset.UtcNow);
            using AuthFixture auth = new AuthFixture(moreGroups: Groups(() => new PasswordStats { Argon2id = Interlocked.Increment(ref runs) }, clock));
            auth.Accounts.Grant(auth.Accounts.Add("Rdr", "Stats", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersRead);
            string reader = await auth.TokenFor("Rdr Stats");

            async Task<long> Argon2id()
            {
                using HttpResponseMessage response = await auth.Send(HttpMethod.Get, "/v1/users/password-stats", reader);
                using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return body.RootElement.GetProperty("argon2id").GetInt64();
            }

            Assert.That(await Argon2id(), Is.EqualTo(1));
            clock.Advance(TimeSpan.FromSeconds(4));
            Assert.That(await Argon2id(), Is.EqualTo(1), "still the first answer after 4 seconds");
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.That(await Argon2id(), Is.EqualTo(2), "read again after 6");
        }

        [Test]
        public async Task APasswordStatsFailureIsNotCached()
        {
            int runs = 0;
            using AuthFixture auth = new AuthFixture(moreGroups: Groups(() => Interlocked.Increment(ref runs) == 1 ? null : new PasswordStats { Argon2id = 7 }));
            auth.Accounts.Grant(auth.Accounts.Add("Rdr", "Stats", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersRead);
            string reader = await auth.TokenFor("Rdr Stats");

            using HttpResponseMessage first = await auth.Send(HttpMethod.Get, "/v1/users/password-stats", reader);
            using HttpResponseMessage second = await auth.Send(HttpMethod.Get, "/v1/users/password-stats", reader);

            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the next call tries again");
        }

        [Test]
        public async Task PasswordStatsThatCannotBeReadAre503NotAnEmptyAnswer()
        {
            using AuthFixture auth = new AuthFixture(moreGroups: Groups(() => null));
            auth.Accounts.Grant(auth.Accounts.Add("Rdr", "Stats", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersRead);

            using HttpResponseMessage response = await auth.Send(HttpMethod.Get, "/v1/users/password-stats", await auth.TokenFor("Rdr Stats"));

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        }

        [Test]
        public async Task ABodyOrAnIdThatIsNotValidIsRefusedBeforeAnythingIsReadAndNoValueIsEchoed()
        {
            using AuthFixture auth = new AuthFixture(moreGroups: Groups());
            auth.Accounts.Grant(auth.Accounts.Add("Wtr", "Both", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.UsersWrite, Scopes.UsersRead, Scopes.TokensAdmin);
            string token = await auth.TokenFor("Wtr Both");
            const string secret = "hunter2-hunter2";

            (string Method, string Path, object Body, string Reason)[] refused =
            {
                ("POST", "/v1/users", new { firstName = "Jane:Doe", lastName = "Valid", password = secret }, "a colon in a name"),
                ("POST", "/v1/users", new { firstName = "Jane\u200Dx", lastName = "Valid", password = secret }, "an invisible joiner in a name"),
                ("POST", "/v1/users", new { firstName = "Jane", lastName = "Doe", password = secret, allowReservedName = "yes" }, "a switch that is not a boolean"),
                ("POST", "/v1/users", new { firstName = "Has Space", lastName = "Valid", password = secret }, "a space in a name"),
                ("POST", "/v1/users", new { firstName = "Ja.ne", lastName = "Doe", password = secret }, "a dot in a first name"),
                ("POST", "/v1/users", new { firstName = "Jane", lastName = "Doe", password = "short" }, "a short password"),
                ("POST", "/v1/users", new { firstName = "Jane", lastName = "Doe", password = secret, email = "not-an-address" }, "an email with no at sign"),
                ("POST", "/v1/users", new { firstName = "Jane", lastName = "Doe", password = secret, startRegionX = 2000000u }, "a start region out of range"),
                ("POST", "/v1/users", new { firstName = "Jane", lastName = "Doe", password = secret, godLevel = 250 }, "a god level, which the API does not take"),
                ("POST", "/v1/users", new { firstName = "Jane", lastName = "Doe", password = secret, scopes = new[] { "users:write" } }, "a scope, which an account is not made with"),
                ("PUT", "/v1/users/" + Someone + "/password", new { password = "short" }, "a short password"),
                ("PUT", "/v1/users/not-a-guid/password", new { password = secret }, "an id that is not one"),
                ("PUT", "/v1/users/" + Guid.Empty + "/password", new { password = secret }, "the nil id"),
                ("POST", "/v1/users/not-a-guid/block", new { }, "an id that is not one"),
                ("POST", "/v1/users/not-a-guid/unblock", new { }, "an id that is not one"),
                ("DELETE", "/v1/users/not-a-guid", null, "an id that is not one"),
                ("GET", "/v1/users/not-a-guid", null, "an id that is not one"),
                ("GET", "/v1/users?limit=0", null, "a page of none"),
                ("GET", "/v1/users?limit=201", null, "a page past the largest"),
                ("GET", "/v1/users?offset=-1", null, "a negative offset"),
                ("GET", "/v1/users?offset=100001", null, "an offset past the cap"),
                ("GET", "/v1/users?name=", null, "an empty name"),
                ("GET", "/v1/users?email=", null, "an empty email"),
            };

            foreach ((string method, string path, object body, string reason) in refused)
            {
                using HttpResponseMessage response = await auth.Send(new HttpMethod(method), path, token, body);
                string text = await response.Content.ReadAsStringAsync();
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), method + " " + path + ": " + reason + ": " + text);
                Assert.That(text, Does.Not.Contain(secret).And.Not.Contain("Has Space"), "an answer repeats no value of the request");
            }
        }

        [Test]
        public async Task TheAccountRoutesShareTheUsersGroupWithTheAccessRoutesAndOpenApiDescribesEachWithItsErrors()
        {
            using AuthFixture auth = new AuthFixture(moreGroups: Groups());

            Assert.That(Groups().Select(g => g.Name), Is.EqualTo(new[] { "role-templates", "users", "scopes" }), "one users group, not two: a server refuses a group given twice");

            using JsonDocument document = await OpenApiTests.FetchDocument(auth.Api);
            JsonElement paths = document.RootElement.GetProperty("paths");
            foreach ((string method, string route, _) in Routes)
            {
                Assert.That(paths.TryGetProperty(route, out JsonElement path), Is.True, route);
                Assert.That(path.TryGetProperty(method.ToLowerInvariant(), out JsonElement operation), Is.True, method + " " + route);
                Assert.That(operation.GetProperty("responses").TryGetProperty("500", out _), Is.True, method + " " + route + " declares its error answers");
                Assert.That(operation.GetProperty("responses").TryGetProperty("403", out _), Is.True, method + " " + route + " says it can be refused");
            }

            // The access routes under the same prefix are still there.
            Assert.That(paths.TryGetProperty("/v1/users/{id}/scopes", out _), Is.True);
            Assert.That(paths.TryGetProperty("/v1/users/{id}", out JsonElement one) && one.TryGetProperty("get", out _), Is.True);
        }

        [Test]
        public void ThereIsNoGodLevelAnywhereInTheAccountApi()
        {
            // God level is an in-world power (ADR 0036): no account route takes it, changes it or shows it.
            string root = Path.Combine(RepositoryRoot().FullName, "src", "Halcyon.AdminApi", "Auth");
            foreach (string name in new[] { "AccountRoutes.cs", "AccountModels.cs" })
            {
                foreach ((string line, int number) in File.ReadAllLines(Path.Combine(root, name)).Select((l, i) => (l, i + 1)))
                {
                    string code = line.TrimStart();
                    if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("*", StringComparison.Ordinal) || code.StartsWith("/*", StringComparison.Ordinal))
                        continue;
                    if (code.Contains("is not set through the API"))
                        continue;   // the one refusal that says why a god avatar's password is not set here
                    Assert.That(code, Does.Not.Contain("GodLevel").IgnoreCase.And.Not.Contain("god level").IgnoreCase, name + ":" + number);
                }
            }

            string models = File.ReadAllText(Path.Combine(root, "AccountModels.cs"));
            foreach (string secret in new[] { "PasswordHash", "PasswordSalt", "PasswordMarker", "PasswordHash2", "godLevel" })
                Assert.That(models, Does.Not.Contain("string " + secret), secret + " is not a field of any model");
        }

        [Test]
        public void ARequestThatHoldsAPasswordNeverShowsItWhenLogged()
        {
            Assert.That(new CreateAccountRequest("Jane", "Doe", "correct horse battery", "j@example.org", null, null).ToString(), Does.Not.Contain("correct horse"));
            Assert.That(new SetPasswordRequest("correct horse battery").ToString(), Does.Not.Contain("correct horse"));
        }

        [Test]
        public void TheDocsListEveryRouteItsScopeAndTheNewErrorCodes()
        {
            string docs = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "admin-api.md"));

            foreach ((string method, string path, string scope) in Routes)
            {
                string prefix = "| `" + method + " " + path;
                string row = docs.Split('\n').FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal) && l.Length > prefix.Length && "`[? ".Contains(l[prefix.Length]));
                Assert.That(row, Is.Not.Null, "docs/admin-api.md has no row for " + method + " " + path);
                Assert.That(row, Does.Contain("`" + scope + "`"), "the row of " + method + " " + path + " names its scope");
            }

            foreach (string code in new[] { "name_taken", "password_required", "last_holder" })
                Assert.That(docs, Does.Contain("`" + code + "`"), code);
        }

        private static DirectoryInfo RepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            return directory;
        }

        // ---- the rules, as functions ----

        // The account name rule is tested whole in AccountNameRulesTests (Halcyon.Framework.Tests); this pins that the route's rule is that one, not the old ASCII one.
        [TestCase("Jane", true)]
        [TestCase("J4ne", true)]
        [TestCase("42", true)]
        [TestCase("J", true)]
        [TestCase("\u738B", true)]
        [TestCase("J\u00E1ne", true)]
        [TestCase("Jane_Doe", true)]
        [TestCase("", false)]
        [TestCase(null, false)]
        [TestCase("Jane Doe", false)]
        [TestCase("Jane:Doe", false)]
        [TestCase("Jane\n", false)]
        [TestCase("\U0001F600\U0001F600", false)]
        public void ANameIsOneToThirtyTwoLettersMarksOrDigitsOfAnyScript(string name, bool valid)
        {
            Assert.That(AccountRules.IsValidName(name), Is.EqualTo(valid));
        }

        // ---- single-name accounts (brief 62 part A item 3a): a first name alone is stored with the last name "Resident", which viewers and LSL hide ----

        [TestCase(null, "Resident")]
        [TestCase("", "Resident")]
        [TestCase("Resident", "Resident")]
        [TestCase("Doe", "Doe")]
        [TestCase("Residents", "Residents")]
        public void ANewAccountWithNoLastNameIsStoredWithTheLastNameResident(string given, string stored)
        {
            Assert.That(AccountRules.StoredLastName(given), Is.EqualTo(stored));
        }

        [TestCase("Resident", false)]
        [TestCase("resident", true)]
        [TestCase("RESIDENT", true)]
        [TestCase("rESIDENT", true)]
        [TestCase("Residents", false)]
        [TestCase("Doe", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void ALastNameThatIsResidentInOtherLettersIsALookalikeOfTheSingleNameAndRefused(string last, bool lookalike)
        {
            // "bob resident" would be shown as "bob resident" while "bob Resident", the single-name account, is shown as "bob": the two must not both exist (part B decides by skeleton as well).
            Assert.That(AccountRules.IsResidentLookalike(last), Is.EqualTo(lookalike));
        }

        [Test]
        public void ANameOfThirtyTwoIsValidAndOfThirtyThreeIsNot()
        {
            Assert.That(AccountRules.IsValidName(new string('a', 32)), Is.True);
            Assert.That(AccountRules.IsValidName(new string('a', 33)), Is.False);
        }

        [TestCase(null, true)]
        [TestCase("", true)]
        [TestCase("jane@example.org", true)]
        [TestCase("jane+tag@mail.example.org", true)]
        [TestCase("jane@example", false)]
        [TestCase("jane@@example.org", false)]
        [TestCase("jane@exa@mple.org", false)]
        [TestCase("@example.org", false)]
        [TestCase("jane@.example.org", false)]
        [TestCase("jane@example.org.", false)]
        [TestCase("jane@exa..mple.org", false)]
        [TestCase("jane doe@example.org", false)]
        [TestCase("jané@example.org", false)]
        [TestCase("jane@example.org\n", false)]
        public void AnEmailIsOptionalAndOtherwisePrintableAsciiWithOneAtAndADottedDomain(string email, bool valid)
        {
            Assert.That(AccountRules.IsValidEmail(email), Is.EqualTo(valid));
        }

        [Test]
        public void AnEmailOfTwoHundredFiftyCharactersIsValidAndOfTwoHundredFiftyOneIsNot()
        {
            string domain = "@" + new string('d', 63) + "." + new string('d', 63) + "." + new string('d', 63) + "." + new string('d', 20);
            string local = new string('l', 250 - domain.Length);
            Assert.That((local + domain).Length, Is.EqualTo(250));
            Assert.That(AccountRules.IsValidEmail(local + domain), Is.True);
            Assert.That(AccountRules.IsValidEmail("l" + local + domain), Is.False);
        }

        [TestCase("12345678", true)]
        [TestCase("p4ss-wörd 密码", true)]
        [TestCase("1234567", false)]
        [TestCase("tab\tinside-it", false)]
        [TestCase("newline\ninside", false)]
        [TestCase(null, false)]
        public void APasswordIsEightToOneHundredTwentyEightCharactersWithNoControlCharacter(string password, bool valid)
        {
            Assert.That(AccountRules.IsValidPassword(password), Is.EqualTo(valid));
        }

        [Test]
        public void APasswordOfOneHundredTwentyEightIsValidAndOfOneHundredTwentyNineIsNot()
        {
            Assert.That(AccountRules.IsValidPassword(new string('p', 128)), Is.True);
            Assert.That(AccountRules.IsValidPassword(new string('p', 129)), Is.False);
        }

        [Test]
        public void TheEmailOfADeletedAccountCannotReceiveMailAndIsRecognised()
        {
            Guid id = Guid.NewGuid();
            string email = AccountRules.DeletedEmail(id);

            Assert.That(email, Does.EndWith("@deleted.invalid"));
            Assert.That(AccountRules.IsValidEmail(email), Is.True);
            Assert.That(AccountRules.IsDeletedEmail(id, email), Is.True);
            Assert.That(AccountRules.IsDeletedEmail(Guid.NewGuid(), email), Is.False);
        }

        // ---- the takeover rule ----

        [Test]
        public void TakingOverNeedsEveryScopeTheAccountHoldsThatAnAccountMayHold()
        {
            string[] target = { Scopes.AuthLogin, Scopes.RegionsRead, Scopes.UsersWrite };

            Assert.That(AdminScopes.EscalationByTakingOver(target, target), Is.Empty);
            Assert.That(AdminScopes.EscalationByTakingOver(new[] { Scopes.AuthLogin, Scopes.RegionsRead }, target), Is.EqualTo(new[] { Scopes.UsersWrite }));
            Assert.That(AdminScopes.EscalationByTakingOver(new[] { Scopes.UsersWrite, Scopes.RegionsRead }, target), Is.EqualTo(new[] { Scopes.AuthLogin }), "a service token cannot hold auth:login");
            Assert.That(AdminScopes.EscalationByTakingOver(Array.Empty<string>(), Array.Empty<string>()), Is.Empty, "an account that holds nothing is anyone's to manage");
            Assert.That(AdminScopes.EscalationByTakingOver(Array.Empty<string>(), null), Is.Empty);
            Assert.That(AdminScopes.EscalationByTakingOver(new[] { "REGIONS:READ" }, new[] { Scopes.RegionsRead }), Is.EqualTo(new[] { Scopes.RegionsRead }), "exact, ordinal comparison");
            Assert.That(AdminScopes.EscalationByTakingOver(Array.Empty<string>(), new[] { "legacy:thing", Scopes.RegionSelf }), Is.Empty, "a stray stored name is nobody's to hold");
            Assert.That(AdminScopes.EscalationByTakingOver(new[] { Scopes.UsersWrite }, new[] { Scopes.ProcessControl }), Is.EqualTo(new[] { Scopes.ProcessControl }), "a scope the caller lacks");
        }
    }
}

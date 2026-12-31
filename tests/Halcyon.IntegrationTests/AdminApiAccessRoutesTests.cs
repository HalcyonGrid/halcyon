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
using Halcyon.IntegrationTests.OperatorTooling;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using LibreMetaverse;
using MySqlConnector;
using NUnit.Framework;
using Halcyon.Data.MySQL;
using Halcyon.Framework;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// The access routes of the admin API (ADR 0036 point 9): the role templates, an account's scopes and the holders of a
    /// scope, over the real core database and an in-process listener. The centrepiece is <see cref="NoRequestGrantsOrRemovesAScopeTheCallerLacks"/>:
    /// for every write route, a caller holding every scope but one that the request would grant or remove is refused with 403 and nothing changes.
    /// The host that serves these routes (the user server; a region serves no accounts, ADR 0040) is in <c>AdminApiUserServerAccessTests</c>.
    /// </summary>
    [TestFixture]
    public class AdminApiAccessRoutesTests
    {
        private static readonly string[] AllScopes = AdminScopes.AccountGrantable.OrderBy(s => s, StringComparer.Ordinal).ToArray();

        private LogCapture m_log;
        private MemoryTokenStore m_store;
        private AdminApiServer m_server;
        private HttpClient m_http;
        private TokenStorePrincipalInvalidator m_invalidator;
        private MySQLAdminAccess m_access;
        private MySQLUserData m_users;
        private Guid m_reserve;

        [OneTimeSetUp]
        public void StartTheApi()
        {
            m_log = new LogCapture();
            m_users = new MySQLUserData();
            m_users.Initialize(HalcyonDatabase.CoreConnectionString);
            m_access = AdminAccessSupport.Open();
            m_store = new MemoryTokenStore();

            AdminAccounts accounts = new AdminAccounts(
                (first, last) => m_users.GetUserByName(first, last),
                id => m_users.GetUserByUUID(id),
                (profile, password) => PasswordOutcome.Rejected,
                () => { },
                null);

            List<AdminApiRouteGroup> groups = new List<AdminApiRouteGroup> { TokenRoutes.Group() };
            groups.AddRange(AccessRoutes.Groups(accounts, m_access));
            m_server = new AdminApiServer(new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" }, groups, null, m_store);
            m_server.Start();

            m_invalidator = new TokenStorePrincipalInvalidator(m_store);
            PrincipalInvalidation.Current = m_invalidator;

            m_http = new HttpClient { BaseAddress = new Uri(m_server.Addresses.First()), Timeout = TimeSpan.FromSeconds(30) };

            // Someone who always holds every scope, so a removal in a test is not the last holder's unless the test says so.
            m_reserve = NewAccount();
        }

        [OneTimeTearDown]
        public void StopTheApi()
        {
            PrincipalInvalidation.Current = null;
            m_invalidator?.Dispose();
            m_http?.Dispose();
            m_server?.Dispose();
            m_store?.Dispose();
            m_log?.Dispose();
        }

        [SetUp]
        public void ARealHolderOfEveryScopeExists()
        {
            m_access.Grant(m_reserve, AllScopes, MySQLAdminAccess.NobodyGranted, null);
        }

        /// <summary>
        /// Each case of <see cref="NoRequestGrantsOrRemovesAScopeTheCallerLacks"/> makes a template of every scope, and the grantable list is longer with every scope that is added (five routes times
        /// each scope: 120 cases now): the database holds at most 100 custom templates, so the ones a test made are removed when it ends.
        /// </summary>
        [TearDown]
        public void RemoveTheTemplatesThisTestMade()
        {
            foreach (StoredRoleTemplate template in m_access.Templates().Where(t => System.Text.RegularExpressions.Regex.IsMatch(t.Name, "^t-[0-9a-f]{10}$")).ToList())
                m_access.DeleteTemplate(template.Name);
        }

        // ---- helpers ----

        private static Guid NewAccount()
        {
            string last = WebsiteAccountTests.UniqueSurname();
            return WebsiteAccountTests.RegisterLikeTheWebsite("Acc", last, "pw-" + last, "acc-" + last + "@example.org").Guid;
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

        private static void Block(Guid account)
        {
            Sql("UPDATE users SET passwordSalt = email WHERE UUID = @id", ("@id", account.ToString()));
        }

        private string[] Held(Guid account)
        {
            return m_access.GrantsOf(account).Select(g => g.Scope).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        }

        /// <summary>A token of a login (kind User: its account held auth:login, which no token carries) or of a service, holding exactly these scopes.</summary>
        private async Task<IssuedToken> Issue(Guid user, PrincipalKind kind, IEnumerable<string> scopes)
        {
            return await m_store.CreateAsync(new NewPrincipal
            {
                Kind = kind,
                UserId = user,
                UserName = "Test Caller",
                Scopes = scopes.Distinct(StringComparer.Ordinal).ToArray(),
                Label = kind == PrincipalKind.User ? "login" : "service",
                Origin = "test",
                IdleTimeout = kind == PrincipalKind.User ? TimeSpan.FromHours(1) : null,
                Lifetime = kind == PrincipalKind.User ? TimeSpan.FromHours(12) : null,
            });
        }

        private async Task<string> Login(IEnumerable<string> scopes)
        {
            return (await Issue(NewAccount(), PrincipalKind.User, scopes)).Token;
        }

        private async Task<bool> IsValid(string token)
        {
            return (await m_store.ValidateAsync(token)).IsValid;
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

        private static string ScopePath(Guid user, string scope)
        {
            return "/v1/users/" + user + "/scopes/" + Uri.EscapeDataString(scope);
        }

        private static string Error(JsonElement body)
        {
            return body.TryGetProperty("error", out JsonElement error) ? error.GetString() : null;
        }

        private static string[] Strings(JsonElement array)
        {
            return array.EnumerateArray().Select(e => e.GetString()).ToArray();
        }

        private static string NewTemplateName()
        {
            return "t-" + Guid.NewGuid().ToString("N").Substring(0, 10);
        }

        // ---- reads, and who may use them ----

        [Test]
        public async Task TheTemplatesListHoldsTheBuiltInsAsTheCodeHasThemThenTheCustomOnes()
        {
            string name = NewTemplateName();
            m_access.PutTemplate(name, "ops team", new[] { AdminScopes.RegionsRead, AdminScopes.UsersRead });
            string token = await Login(new[] { AdminScopes.AccessRead });

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Get, "/v1/role-templates?limit=200", token);   // earlier tests leave templates: the page must hold them all

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            JsonElement[] templates = body.GetProperty("templates").EnumerateArray().ToArray();
            Assert.That(templates.Take(2).Select(t => t.GetProperty("name").GetString()), Is.EqualTo(new[] { "administrator", "observer" }));
            JsonElement administrator = templates[0];
            Assert.That(administrator.GetProperty("builtIn").GetBoolean(), Is.True);
            Assert.That(Strings(administrator.GetProperty("scopes")), Is.EquivalentTo(AdminScopes.Administrator));
            Assert.That(Strings(administrator.GetProperty("scopes")).Intersect(AdminScopes.Removed), Is.Empty, "no console scope: the console is gone");
            JsonElement custom = templates.Single(t => t.GetProperty("name").GetString() == name);
            Assert.That(custom.GetProperty("builtIn").GetBoolean(), Is.False);
            Assert.That(custom.GetProperty("description").GetString(), Is.EqualTo("ops team"));
            Assert.That(Strings(custom.GetProperty("scopes")), Is.EqualTo(new[] { "regions:read", "users:read" }));
        }

        [Test]
        public async Task OneTemplateIsReadByNameAndAnUnknownOrMalformedNameIsSaidSo()
        {
            string token = await Login(new[] { AdminScopes.AccessRead });

            (HttpStatusCode status, JsonElement observer) = await Call(HttpMethod.Get, "/v1/role-templates/observer", token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Strings(observer.GetProperty("scopes")), Is.EquivalentTo(AdminScopes.Observer));

            (status, JsonElement missing) = await Call(HttpMethod.Get, "/v1/role-templates/" + NewTemplateName(), token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(Error(missing), Is.EqualTo("template_not_found"));

            foreach (string bad in new[] { "Observer", "x", "has_underscore", new string('a', 33) })
            {
                (status, JsonElement refused) = await Call(HttpMethod.Get, "/v1/role-templates/" + bad, token);
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), bad);
                Assert.That(Error(refused), Is.EqualTo("invalid_template_name"), bad);
            }
        }

        [Test]
        public async Task AnAccountsScopesAreShownWithWhenByWhomAndThroughWhichTemplate()
        {
            Guid account = NewAccount();
            Guid by = Guid.NewGuid();
            m_access.Grant(account, new[] { AdminScopes.RegionsRead, AdminScopes.UsersRead }, by, "observer");
            m_access.Grant(account, new[] { AdminScopes.TokensAdmin }, by, null);
            string token = await Login(new[] { AdminScopes.AccessRead });

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Get, "/v1/users/" + account + "/scopes", token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("userId").GetGuid(), Is.EqualTo(account));
            Assert.That(body.GetProperty("userName").GetString(), Does.StartWith("Acc "));
            JsonElement[] scopes = body.GetProperty("scopes").EnumerateArray().ToArray();
            Assert.That(scopes.Select(s => s.GetProperty("scope").GetString()), Is.EqualTo(new[] { "regions:read", "tokens:admin", "users:read" }));
            JsonElement first = scopes.Single(s => s.GetProperty("scope").GetString() == "regions:read");
            Assert.That(first.GetProperty("grantedBy").GetGuid(), Is.EqualTo(by));
            Assert.That(first.GetProperty("via").GetString(), Is.EqualTo("observer"));
            Assert.That(first.GetProperty("granted").GetDateTimeOffset(), Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(5)));
            Assert.That(scopes.Single(s => s.GetProperty("scope").GetString() == "tokens:admin").GetProperty("via").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task AStoredScopeTheCodeDoesNotKnowIsShownAndIsLeftAloneByRemoveAll()
        {
            Guid account = NewAccount();
            m_access.Grant(account, new[] { AdminScopes.RegionsRead }, Guid.Empty, null);
            Sql("INSERT INTO adminapi_account_scopes (userId, scope, granted, grantedBy, via) VALUES (@u, 'legacy:thing', UTC_TIMESTAMP(), @g, NULL)",
                ("@u", account.ToString()), ("@g", Guid.Empty.ToString()));
            string token = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));

            (_, JsonElement shown) = await Call(HttpMethod.Get, "/v1/users/" + account + "/scopes", token);
            Assert.That(shown.GetProperty("scopes").EnumerateArray().Select(s => s.GetProperty("scope").GetString()), Does.Contain("legacy:thing"));

            // The caller cannot hold a name an account may not hold, and such a row grants nothing: it neither blocks the removal nor goes with it.
            (HttpStatusCode status, JsonElement removed) = await Call(HttpMethod.Delete, "/v1/users/" + account + "/scopes", token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), removed.GetRawText());
            Assert.That(Strings(removed.GetProperty("removed")), Is.EqualTo(new[] { "regions:read" }));
            Assert.That(Held(account), Is.EqualTo(new[] { "legacy:thing" }));
        }

        [Test]
        public async Task AStrayRowOfARemovedConsoleScopeIsRemovedByNameOrByRemoveAllAndIsStillNeverGranted()
        {
            // A copy of the old code still running during a rolling upgrade can write a console grant after core upgrade 15 deleted them. It grants nothing, and the
            // routes can clear it: no scope beyond access:write is needed (removing a name no one can hold escalates nothing), the name is matched exactly, and granting it stays unknown_scope.
            Guid account = NewAccount();
            m_access.Grant(account, new[] { AdminScopes.AuthLogin, AdminScopes.RegionsRead }, Guid.Empty, null);
            foreach (string removed in AdminScopes.Removed)
                Sql("INSERT INTO adminapi_account_scopes (userId, scope, granted, grantedBy) VALUES (@u, @s, UTC_TIMESTAMP(), @g)", ("@u", account.ToString()), ("@s", removed), ("@g", Guid.Empty.ToString()));
            string caller = await Login(new[] { AdminScopes.AccessWrite });

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Delete, ScopePath(account, "console:execute"), caller);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(body.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(Held(account), Is.EqualTo(new[] { "auth:login", "console:read", "regions:read" }), "that row only");

            (status, body) = await Call(HttpMethod.Put, ScopePath(account, "console:read"), caller);
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "granting a removed scope is still refused");
            Assert.That(Error(body), Is.EqualTo("unknown_scope"));
            (status, body) = await Call(HttpMethod.Delete, ScopePath(account, "Console:Read"), caller);
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "a loose spelling is not the name");
            Assert.That(Error(body), Is.EqualTo("unknown_scope"));

            // Remove-all takes the stray row with the real scopes it is allowed to remove (a caller holding those): the stray row is not a power, so it needs nothing.
            string everything = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));
            (status, body) = await Call(HttpMethod.Delete, "/v1/users/" + account + "/scopes", everything);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Strings(body.GetProperty("removed")), Is.EquivalentTo(new[] { "auth:login", "console:read", "regions:read" }));
            Assert.That(Held(account), Is.Empty);
        }

        [Test]
        public async Task EveryRouteNeedsItsScopeAndATokenAndAWriterIsNotAReader()
        {
            Guid account = NewAccount();
            string reader = await Login(new[] { AdminScopes.AccessRead });
            string writer = await Login(new[] { AdminScopes.AccessWrite });
            string neither = await Login(new[] { AdminScopes.RegionsRead, AdminScopes.UsersWrite, AdminScopes.TokensAdmin });

            (HttpMethod Method, string Path, bool Write, object Body)[] routes =
            {
                (HttpMethod.Get, "/v1/role-templates", false, null),
                (HttpMethod.Get, "/v1/role-templates/observer", false, null),
                (HttpMethod.Put, "/v1/role-templates/" + NewTemplateName(), true, new { description = "", scopes = new string[0] }),
                (HttpMethod.Delete, "/v1/role-templates/" + NewTemplateName(), true, null),
                (HttpMethod.Get, "/v1/users/" + account + "/scopes", false, null),
                (HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", true, new { template = "observer" }),
                (HttpMethod.Put, ScopePath(account, "regions:read"), true, null),
                (HttpMethod.Delete, ScopePath(account, "regions:read"), true, null),
                (HttpMethod.Delete, "/v1/users/" + account + "/scopes", true, null),
                (HttpMethod.Get, "/v1/scopes/regions:read/holders", false, null),
            };

            foreach ((HttpMethod method, string path, bool write, object body) in routes)
            {
                string label = method + " " + path;
                Assert.That((await Call(method, path, null, body)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), label + " without a token");
                Assert.That((await Call(method, path, neither, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), label + " with other scopes");
                Assert.That((await Call(method, path, write ? reader : writer, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), label + (write ? ": a reader is not a writer" : ": a writer is not a reader"));
            }

            Assert.That(Held(account), Is.Empty, "nothing changed");
        }

        // ---- role templates: created, replaced, deleted, and never touching an account ----

        [Test]
        public async Task ACustomTemplateIsCreatedReplacedAndDeletedAndNoAccountOrTokenChanges()
        {
            string name = NewTemplateName();
            Guid account = NewAccount();
            string writer = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));   // editing needs every scope of the old and the new list
            string caller = writer;
            string accountToken = (await Issue(account, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;

            (HttpStatusCode status, JsonElement created) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, writer,
                new { description = "regions and users", scopes = new[] { "users:read", "regions:read", "regions:read" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), created.GetRawText());
            Assert.That(Strings(created.GetProperty("scopes")), Is.EqualTo(new[] { "regions:read", "users:read" }), "each once, by name");

            (status, JsonElement applied) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", caller, new { template = name });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), applied.GetRawText());
            string[] afterApply = Held(account);
            Assert.That(afterApply, Is.EqualTo(new[] { "regions:read", "users:read" }));

            // Replaced with other scopes, then deleted: the account holds what it held, no token was revoked, and the account's rows still say where they came from.
            (status, JsonElement replaced) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, writer, new { description = "now tokens", scopes = new[] { "tokens:admin" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), replaced.GetRawText());
            Assert.That(Held(account), Is.EqualTo(afterApply), "editing a template changes no account");
            Assert.That(await IsValid(accountToken), Is.True, "and revokes no token");

            (_, JsonElement read) = await Call(HttpMethod.Get, "/v1/role-templates/" + name, writer);
            Assert.That(Strings(read.GetProperty("scopes")), Is.EqualTo(new[] { "tokens:admin" }));

            (status, JsonElement deleted) = await Call(HttpMethod.Delete, "/v1/role-templates/" + name, writer);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), deleted.GetRawText());
            Assert.That(Held(account), Is.EqualTo(afterApply), "deleting a template changes no account");
            Assert.That(await IsValid(accountToken), Is.True);
            Assert.That(m_access.GrantsOf(account).Select(g => g.Via), Has.All.EqualTo(name), "via is a label and stays");

            (status, JsonElement gone) = await Call(HttpMethod.Delete, "/v1/role-templates/" + name, writer);
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(Error(gone), Is.EqualTo("template_not_found"));
        }

        [Test]
        public async Task ATemplateListingScopesTheCallerLacksIsRefusedAndOneItHoldsIsStored()
        {
            // Reversed by the second amendment: a template steers what its next applier grants, so the writer must hold every scope it lists.
            // Every scope a template may list: the one granted one by one is in none (refused before the caller's scopes are looked at).
            string[] Listable = AllScopes.Where(sc => sc != AuthenticateScope).ToArray();
            string name = NewTemplateName();
            string writer = await Login(new[] { AdminScopes.AccessWrite });
            string full = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, writer, new { description = "", scopes = Listable });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), body.GetRawText());
            Assert.That(m_access.Template(name), Is.Null);

            (status, body) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, full, new { description = "", scopes = Listable });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), body.GetRawText());
            Assert.That(m_access.Template(name).Scopes, Is.EquivalentTo(Listable));
        }

        [Test]
        public async Task ATemplateThatIsNotValidIsRefusedAndNothingIsStored()
        {
            string writer = await Login(new[] { AdminScopes.AccessWrite });
            string name = NewTemplateName();

            foreach (string badName in new[] { "administrator", "observer", "Ops", "x", "ops_team", new string('a', 33) })
            {
                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, "/v1/role-templates/" + badName, writer, new { description = "", scopes = new[] { "regions:read" } });
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), badName);
                Assert.That(Error(body), Is.EqualTo("invalid_template_name"), badName);
            }

            foreach (string badScope in new[] { "REGIONS:READ", "regions:read ", "region:self", "bogus", "" })
            {
                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, writer, new { description = "", scopes = new[] { "users:read", badScope } });
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "[" + badScope + "]");
                Assert.That(Error(body), Is.EqualTo("unknown_scope"), "[" + badScope + "]");
            }

            foreach (object bad in new object[]
            {
                new { description = new string('d', 201), scopes = new[] { "regions:read" } },
                new { description = "tab\there", scopes = new[] { "regions:read" } },
                new { description = "no scopes" },
            })
            {
                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, writer, bad);
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), JsonSerializer.Serialize(bad));
            }

            Assert.That(m_access.Template(name), Is.Null);
            Assert.That(m_access.Templates().Select(t => t.Name), Has.None.EqualTo("administrator").And.None.EqualTo("observer"));
        }

        [Test]
        public async Task TheBuiltInTemplatesCannotBeDeleted()
        {
            string writer = await Login(new[] { AdminScopes.AccessWrite });

            foreach (string builtIn in new[] { "administrator", "observer" })
            {
                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Delete, "/v1/role-templates/" + builtIn, writer);
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), builtIn);
                Assert.That(Error(body), Is.EqualTo("invalid_template_name"), builtIn);
            }
        }

        // ---- applying and granting ----

        [Test]
        public async Task ApplyingGrantsWhatIsMissingAndSaysWhatWasHeldAndGrantsNothingTwice()
        {
            Guid account = NewAccount();
            m_access.Grant(account, new[] { AdminScopes.RegionsRead }, Guid.Empty, null);
            string token = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", token, new { template = "observer" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            // observer: it also holds diagnostics:read and jobs:read.
            Assert.That(Strings(body.GetProperty("granted")), Is.EqualTo(new[] { "access:read", "auth:login", "content:read", "diagnostics:read", "estates:read", "jobs:read", "signup:read", "users:read" }));
            Assert.That(Strings(body.GetProperty("alreadyHeld")), Is.EqualTo(new[] { "regions:read" }));
            Assert.That(Strings(body.GetProperty("skipped")), Is.Empty);
            Assert.That(body.GetProperty("note").GetString(), Does.Contain("revokes nothing"));
            Assert.That(Held(account), Is.EqualTo(new[] { "access:read", "auth:login", "content:read", "diagnostics:read", "estates:read", "jobs:read", "regions:read", "signup:read", "users:read" }));
            Assert.That(m_access.GrantsOf(account).Single(g => g.Scope == "users:read").Via, Is.EqualTo("observer"));
            Assert.That(m_access.GrantsOf(account).Single(g => g.Scope == "regions:read").Via, Is.Null, "what it already held is left as it was");

            (status, JsonElement again) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", token, new { template = "observer" });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Strings(again.GetProperty("granted")), Is.Empty, "safe to repeat");
        }

        [Test]
        public async Task AdministratorAppliedByALoginGivesEverythingAnAccountMayHold()
        {
            Guid account = NewAccount();
            string token = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", token, new { template = "administrator" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Held(account), Is.EquivalentTo(AdminScopes.Administrator));
            Assert.That(Held(account).Intersect(AdminScopes.Removed), Is.Empty, "no console scope: the console is gone");
        }

        [Test]
        public async Task AGrantIsIdempotentAndRevokesNothingAndARemovalRevokesTheAccountsTokens()
        {
            Guid account = NewAccount();
            string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));
            string accountToken = (await Issue(account, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;
            string madeByAccount = (await Issue(account, PrincipalKind.Service, new[] { AdminScopes.RegionsRead })).Token;

            (HttpStatusCode status, JsonElement granted) = await Call(HttpMethod.Put, ScopePath(account, "regions:read"), caller);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), granted.GetRawText());
            Assert.That(granted.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(granted.GetProperty("revoked").GetBoolean(), Is.False);
            (_, JsonElement again) = await Call(HttpMethod.Put, ScopePath(account, "regions:read"), caller);
            Assert.That(again.GetProperty("changed").GetBoolean(), Is.False, "already held");
            Assert.That(await IsValid(accountToken), Is.True, "a grant revokes nothing");
            Assert.That(await IsValid(madeByAccount), Is.True);

            (status, JsonElement notHeld) = await Call(HttpMethod.Delete, ScopePath(account, "users:read"), caller);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(notHeld.GetProperty("changed").GetBoolean(), Is.False);
            Assert.That(await IsValid(accountToken), Is.True, "removing what was not held takes nothing away");

            (status, JsonElement removed) = await Call(HttpMethod.Delete, ScopePath(account, "regions:read"), caller);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), removed.GetRawText());
            Assert.That(removed.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(removed.GetProperty("revoked").GetBoolean(), Is.True);
            Assert.That(Held(account), Is.Empty);
            Assert.That(await IsValid(accountToken), Is.False, "its login is revoked");
            Assert.That(await IsValid(madeByAccount), Is.False, "and the service token it made");
            Assert.That(await IsValid(caller), Is.True, "the caller's is not");
        }

        [Test]
        public async Task RemoveAllTakesEveryScopeAndRevokesAndANewScopeGrantedAfterwardsRevokesNothing()
        {
            Guid account = NewAccount();
            m_access.Grant(account, AllScopes, Guid.Empty, null);
            string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));
            string accountToken = (await Issue(account, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Delete, "/v1/users/" + account + "/scopes", caller);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Strings(body.GetProperty("removed")), Is.EqualTo(AllScopes));
            Assert.That(body.GetProperty("revoked").GetBoolean(), Is.True);
            Assert.That(Held(account), Is.Empty);
            Assert.That(await IsValid(accountToken), Is.False);

            (_, JsonElement nothing) = await Call(HttpMethod.Delete, "/v1/users/" + account + "/scopes", caller);
            Assert.That(Strings(nothing.GetProperty("removed")), Is.Empty);
            Assert.That(nothing.GetProperty("revoked").GetBoolean(), Is.False, "nothing held, nothing revoked");
        }

        [Test]
        public async Task AnAccountThatDoesNotExistIsNotFoundByEveryRouteAndNothingIsStoredForIt()
        {
            Guid ghost = Guid.NewGuid();
            string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));

            (HttpMethod Method, string Path, object Body)[] routes =
            {
                (HttpMethod.Get, "/v1/users/" + ghost + "/scopes", null),
                (HttpMethod.Post, "/v1/users/" + ghost + "/scopes:apply", new { template = "observer" }),
                (HttpMethod.Put, ScopePath(ghost, "regions:read"), null),
                (HttpMethod.Delete, ScopePath(ghost, "regions:read"), null),
                (HttpMethod.Delete, "/v1/users/" + ghost + "/scopes", null),
            };
            foreach ((HttpMethod method, string path, object body) in routes)
            {
                (HttpStatusCode status, JsonElement answer) = await Call(method, path, caller, body);
                Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), method + " " + path);
                Assert.That(Error(answer), Is.EqualTo("user_not_found"), method + " " + path);
            }

            Assert.That(m_access.GrantsOf(ghost), Is.Empty);

            (HttpStatusCode bad, JsonElement notAnId) = await Call(HttpMethod.Get, "/v1/users/not-an-id/scopes", caller);
            Assert.That(bad, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Error(notAnId), Is.EqualTo("invalid_request"));
            (bad, _) = await Call(HttpMethod.Get, "/v1/users/" + Guid.Empty + "/scopes", caller);
            Assert.That(bad, Is.EqualTo(HttpStatusCode.BadRequest), "the nil id is nobody's");
        }

        [Test]
        public async Task ATemplateThatDoesNotExistIsNotFoundAndAScopeSpelledLooselyIsUnknownAndNothingChanges()
        {
            Guid account = NewAccount();
            string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));

            (HttpStatusCode status, JsonElement missing) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", caller, new { template = NewTemplateName() });
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(Error(missing), Is.EqualTo("template_not_found"));

            (status, JsonElement badName) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", caller, new { template = "Observer" });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Error(badName), Is.EqualTo("invalid_template_name"));
            (status, _) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", caller, new { });
            Assert.That(status, Is.AnyOf(HttpStatusCode.BadRequest));

            foreach (string loose in new[] { "Regions:Read", "REGIONS:READ", "regions:read ", " regions:read", "region:self", "bogus", "regions:read\n" })
            {
                foreach (HttpMethod method in new[] { HttpMethod.Put, HttpMethod.Delete })
                {
                    (status, JsonElement body) = await Call(method, ScopePath(account, loose), caller);
                    Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), method + " [" + loose + "]");
                    Assert.That(Error(body), Is.EqualTo("unknown_scope"), method + " [" + loose + "]");
                }

                (status, JsonElement holders) = await Call(HttpMethod.Get, "/v1/scopes/" + Uri.EscapeDataString(loose) + "/holders", caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "holders of [" + loose + "]");
                Assert.That(Error(holders), Is.EqualTo("unknown_scope"));
            }

            Assert.That(Held(account), Is.Empty);
        }

        [Test]
        public async Task ATemplateNamingAScopeNoAccountMayHoldIsAppliedWithoutItAndTheNameIsSkippedAndReported()
        {
            // Second amendment: a name no account may hold (a scope a later release dropped) is never granted, so it is not asked of the caller and does not stop the rest.
            string name = NewTemplateName();
            Guid account = NewAccount();
            m_access.PutTemplate(name, "", new[] { AdminScopes.RegionsRead });
            Sql("INSERT INTO adminapi_role_template_scopes (template, scope) VALUES (@t, 'legacy:thing')", ("@t", name));
            string caller = await Login(new[] { AdminScopes.AccessWrite, AdminScopes.RegionsRead });

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", caller, new { template = name });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            Assert.That(Strings(body.GetProperty("granted")), Is.EqualTo(new[] { "regions:read" }));
            Assert.That(Strings(body.GetProperty("skipped")), Is.EqualTo(new[] { "legacy:thing" }));
            Assert.That(Held(account), Is.EqualTo(new[] { "regions:read" }));

            // The caller still has to hold what is granted.
            Guid other = NewAccount();
            m_access.PutTemplate(name, "", new[] { AdminScopes.RegionsRead, AdminScopes.UsersWrite });
            Sql("INSERT INTO adminapi_role_template_scopes (template, scope) VALUES (@t, 'legacy:thing')", ("@t", name));
            (status, _) = await Call(HttpMethod.Post, "/v1/users/" + other + "/scopes:apply", caller, new { template = name });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(Held(other), Is.Empty);
        }

        [Test]
        public async Task AStoredScopeNameWithANewlineCannotForgeAnAuditLine()
        {
            string name = NewTemplateName();
            Guid account = NewAccount();
            m_access.PutTemplate(name, "", new[] { AdminScopes.RegionsRead });
            Sql("INSERT INTO adminapi_role_template_scopes (template, scope) VALUES (@t, @scope)", ("@t", name), ("@scope", "x\n[ADMIN API]: forged"));
            string caller = await Login(new[] { AdminScopes.AccessWrite, AdminScopes.RegionsRead });

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", caller, new { template = name });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            string[] lines = m_log.Events.Select(e => e.RenderedMessage).Where(m => m.Contains(" op access.") && m.Contains(account.ToString("D"))).ToArray();
            Assert.That(lines.Any(l => l.Contains("scope (not a scope name)") && l.Contains("outcome skipped")), Is.True, "the skipped name is audited, as a placeholder");
            Assert.That(m_log.Text(), Does.Not.Contain("\n[ADMIN API]: forged").And.Not.Contain("x\n"), "the stored name never reached the log");
        }

        [Test]
        public async Task NoTemplateCanHoldTheScopeGrantedOneByOneNotWhenItIsMadeNorWhenItIsChangedAndNothingIsStored()
        {
            string name = NewTemplateName();
            string created = NewTemplateName();
            m_access.PutTemplate(name, "ops", new[] { AdminScopes.RegionsRead });
            string[] before = m_access.Template(name).Scopes.ToArray();
            // The caller holds the scope too, so the takeover and escalation rules would let the template through: the refusal is the template rule's.
            string writer = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));

            (HttpStatusCode status, JsonElement make) = await Call(HttpMethod.Put, "/v1/role-templates/" + created, writer, new { description = "", scopes = new[] { AdminScopes.RegionsRead, AuthenticateScope } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), make.GetRawText());
            Assert.That(Error(make), Is.EqualTo("scope_granted_one_by_one"));
            Assert.That(m_access.Template(created), Is.Null, "no template was made");

            (status, JsonElement change) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, writer, new { description = "ops", scopes = new[] { AuthenticateScope } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), change.GetRawText());
            Assert.That(Error(change), Is.EqualTo("scope_granted_one_by_one"));
            Assert.That(m_access.Template(name).Scopes, Is.EqualTo(before), "the template is as it was");

            (status, _) = await Call(HttpMethod.Put, "/v1/role-templates/" + created, writer, new { description = "", scopes = new[] { AdminScopes.RegionsRead } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Created), "a template without it is made as ever");
        }

        [Test]
        public async Task ATemplateIsEditedOrDeletedOnlyByACallerHoldingEveryScopeOfTheOldAndTheNewList()
        {
            string name = NewTemplateName();
            m_access.PutTemplate(name, "ops", new[] { AdminScopes.RegionsRead, AdminScopes.GridWrite });
            string editor = await Login(new[] { AdminScopes.AccessWrite });
            string partial = await Login(new[] { AdminScopes.AccessWrite, AdminScopes.RegionsRead });
            string full = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));
            string[] before = m_access.Template(name).Scopes.ToArray();

            // Replacing a template that lists scopes the caller lacks, with a harmless list.
            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, editor, new { description = "", scopes = new string[0] });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "stripping a template it could not use: " + body.GetRawText());
            // Replacing a harmless-to-the-caller old list with a new list that has a scope it lacks, and the other way round.
            (status, _) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, partial, new { description = "", scopes = new[] { "regions:read" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "the old list has grid:write, which the caller lacks");
            string other = NewTemplateName();
            m_access.PutTemplate(other, "", new[] { AdminScopes.RegionsRead });
            (status, _) = await Call(HttpMethod.Put, "/v1/role-templates/" + other, partial, new { description = "", scopes = new[] { "regions:read", "tokens:admin" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "steering what a better-placed applier will grant");
            (status, _) = await Call(HttpMethod.Put, "/v1/role-templates/" + NewTemplateName(), editor, new { description = "", scopes = new[] { "regions:read" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "creating one with a scope the caller lacks");
            (status, _) = await Call(HttpMethod.Delete, "/v1/role-templates/" + name, editor);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "deleting needs the old list");
            (status, _) = await Call(HttpMethod.Delete, "/v1/role-templates/" + name, partial);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));

            Assert.That(m_access.Template(name).Scopes, Is.EqualTo(before), "nothing changed");
            Assert.That(m_access.Template(other).Scopes, Is.EqualTo(new[] { "regions:read" }));

            // A caller that holds both lists can, and one that holds the lists but only a harmless-looking new list too.
            (status, body) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, full, new { description = "", scopes = new[] { "tokens:admin" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());
            (status, _) = await Call(HttpMethod.Delete, "/v1/role-templates/" + name, full);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            (status, _) = await Call(HttpMethod.Delete, "/v1/role-templates/" + name, editor);
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound), "nothing to check against: not found comes first");

            // The built-ins stay as they are, whoever asks.
            (status, _) = await Call(HttpMethod.Put, "/v1/role-templates/administrator", full, new { description = "", scopes = new[] { "regions:read" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            (status, _) = await Call(HttpMethod.Delete, "/v1/role-templates/observer", full);
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task ATemplateReplacedWhileItIsBeingAppliedNeverGrantsWhatTheApplierDoesNotHold()
        {
            // Apply reads the template once and checks and grants that one list: a concurrent replacement with a scope the applier lacks is either not seen or refused.
            string name = NewTemplateName();
            m_access.PutTemplate(name, "", new[] { AdminScopes.RegionsRead });
            string weak = await Login(new[] { AdminScopes.AccessWrite, AdminScopes.RegionsRead });
            string full = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));

            for (int round = 0; round < 12; round++)
            {
                Guid target = NewAccount();
                m_access.PutTemplate(name, "", new[] { AdminScopes.RegionsRead });
                Task<(HttpStatusCode Status, JsonElement Body)> apply = Call(HttpMethod.Post, "/v1/users/" + target + "/scopes:apply", weak, new { template = name });
                Task<(HttpStatusCode Status, JsonElement Body)> replace = Call(HttpMethod.Put, "/v1/role-templates/" + name, full,
                    new { description = "", scopes = new[] { "regions:read", "grid:write" } });
                await Task.WhenAll(apply, replace);

                Assert.That(Held(target), Is.SubsetOf(new[] { "regions:read" }), "round " + round + ": never grid:write");
                Assert.That(apply.Result.Status, Is.AnyOf(HttpStatusCode.OK, HttpStatusCode.Forbidden), "round " + round);
            }
        }

        [TestCase("ops%20")]
        [TestCase("%20ops")]
        [TestCase("ops%0a")]
        [TestCase("ops%0d%0a")]
        [TestCase("OPS")]
        [TestCase("%C3%B6ps")]
        [TestCase("ops%00")]
        public async Task ATemplateNameThatIsNotExactlyLowerCaseLettersDigitsAndDashesIsRefusedEverywhere(string name)
        {
            string full = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));
            Guid account = NewAccount();

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Get, "/v1/role-templates/" + name, full);
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "GET " + name);
            if (!name.Contains("%00"))
                Assert.That(Error(body), Is.EqualTo("invalid_template_name"));
            (status, body) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, full, new { description = "", scopes = new[] { "regions:read" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "PUT " + name);
            if (!name.Contains("%00"))
                Assert.That(Error(body), Is.EqualTo("invalid_template_name"));
            (status, body) = await Call(HttpMethod.Delete, "/v1/role-templates/" + name, full);
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "DELETE " + name);
            (status, body) = await Call(HttpMethod.Post, "/v1/users/" + account + "/scopes:apply", full, new { template = Uri.UnescapeDataString(name) });
            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), "apply " + name);
            if (!name.Contains("%00"))
                Assert.That(Error(body), Is.EqualTo("invalid_template_name"));
            Assert.That(Held(account), Is.Empty);
        }

        // ---- the honest answer about revocation ----

        private sealed class StubInvalidator : IPrincipalInvalidator
        {
            private readonly Func<RevocationOutcome> m_outcome;

            public StubInvalidator(Func<RevocationOutcome> outcome)
            {
                m_outcome = outcome;
            }

            public RevocationOutcome InvalidateUser(UUID userId, string reason)
            {
                return m_outcome();
            }
        }

        [TestCase("applied", true)]
        [TestCase("recorded", false)]
        [TestCase("failed", false)]
        [TestCase("no_store", false)]
        public async Task ARemovalClaimsOnlyTheRevocationThatReallyHappened(string revocation, bool revoked)
        {
            IPrincipalInvalidator before = PrincipalInvalidation.Current;
            try
            {
                PrincipalInvalidation.Current = revocation switch
                {
                    "recorded" => new StubInvalidator(() => RevocationOutcome.Recorded),
                    "failed" => new StubInvalidator(() => throw new InvalidOperationException("the store blew up")),
                    "no_store" => null,
                    _ => before,
                };
                Guid account = NewAccount();
                m_access.Grant(account, new[] { AdminScopes.RegionsRead, AdminScopes.UsersRead }, Guid.Empty, null);
                string caller = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));
                string accountToken = (await Issue(account, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;

                (HttpStatusCode status, JsonElement one) = await Call(HttpMethod.Delete, ScopePath(account, "regions:read"), caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), one.GetRawText());
                Assert.That(one.GetProperty("revoked").GetBoolean(), Is.EqualTo(revoked), one.GetRawText());
                Assert.That(one.GetProperty("revocation").GetString(), Is.EqualTo(revocation));
                (status, JsonElement all) = await Call(HttpMethod.Delete, "/v1/users/" + account + "/scopes", caller);
                Assert.That(all.GetProperty("revoked").GetBoolean(), Is.EqualTo(revoked));
                Assert.That(all.GetProperty("revocation").GetString(), Is.EqualTo(revocation));
                Assert.That(await IsValid(accountToken), Is.Not.EqualTo(revoked), revoked ? "really revoked" : "the answer says it was not, and it was not");
                if (!revoked)
                    Assert.That(one.GetProperty("note").GetString(), Does.Contain(revocation == "failed" ? "FAILED" : revocation == "recorded" ? "recorded" : "no token store"));
                if (revocation == "failed")
                {
                    Assert.That(m_log.Events.Count(e => e.RenderedMessage.Contains("Could not revoke the admin API tokens of " + account)), Is.EqualTo(2), "logged once per attempt");
                    Assert.That(m_log.Text(), Does.Not.Contain("the store blew up"), "the exception's text is not logged");
                }
            }
            finally
            {
                PrincipalInvalidation.Current = before;
            }
        }

        // ---- the last holder is an account that can log in ----

        [Test]
        public async Task AnAccountThatCannotLogInDoesNotCountAsTheOtherHolderAndRemovingAuthLoginIsRefusedWhenItLeavesAScopeUnusable()
        {
            string scope = AdminScopes.UsersWrite;
            Guid usable = NewAccount();
            Guid cannotLogIn = NewAccount();
            string caller = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));
            try
            {
                Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
                m_access.Grant(usable, new[] { scope, AdminScopes.AuthLogin }, Guid.Empty, null);
                m_access.Grant(cannotLogIn, new[] { scope }, Guid.Empty, null);

                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Delete, ScopePath(usable, scope), caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), "the other holder cannot log in, so it does not count: " + body.GetRawText());
                Assert.That(Error(body), Is.EqualTo("last_holder"));

                // The reserve and others can log in, so auth:login itself is not the last; but taking it from the only usable holder of users:write leaves that scope unusable.
                (status, body) = await Call(HttpMethod.Delete, ScopePath(usable, AdminScopes.AuthLogin), caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
                Assert.That(body.GetProperty("message").GetString(), Does.Contain(scope));
                Assert.That(Held(usable), Is.EqualTo(new[] { AdminScopes.AuthLogin, scope }));

                (status, _) = await Call(HttpMethod.Get, "/v1/scopes/" + scope + "/holders", caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, Guid.Empty, null);
            }
        }

        [Test]
        public async Task ARemoveAllWhereOnlyALaterScopeIsLastHeldRemovesNothing()
        {
            Guid target = NewAccount();
            string caller = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));
            try
            {
                Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", AdminScopes.TokensAdmin));
                m_access.Grant(target, new[] { AdminScopes.AuthLogin, AdminScopes.RegionsRead, AdminScopes.TokensAdmin, AdminScopes.UsersRead }, Guid.Empty, null);
                string token = (await Issue(target, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;

                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Delete, "/v1/users/" + target + "/scopes", caller);

                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
                Assert.That(body.GetProperty("message").GetString(), Does.Contain(AdminScopes.TokensAdmin));
                Assert.That(Held(target), Is.EqualTo(new[] { "auth:login", "regions:read", "tokens:admin", "users:read" }), "the earlier scopes were not removed either");
                Assert.That(await IsValid(token), Is.True);
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, Guid.Empty, null);
            }
        }

        // ---- the template list is paged and the custom templates are capped ----

        [Test]
        public async Task TheTemplateListIsPagedBuiltInsFirstThenCustomByNameAndNextSaysWhereToContinue()
        {
            string[] names = Enumerable.Range(0, 3).Select(_ => NewTemplateName()).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            foreach (string name in names)
                m_access.PutTemplate(name, "", new[] { AdminScopes.RegionsRead });
            string reader = await Login(new[] { AdminScopes.AccessRead });
            string[] expected = new[] { "administrator", "observer" }.Concat(m_access.Templates().Select(t => t.Name)).ToArray();

            List<string> seen = new List<string>();
            int? offset = 0;
            int pages = 0;
            while (offset != null)
            {
                (HttpStatusCode status, JsonElement page) = await Call(HttpMethod.Get, "/v1/role-templates?limit=3&offset=" + offset, reader);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), page.GetRawText());
                Assert.That(page.GetProperty("templates").GetArrayLength(), Is.LessThanOrEqualTo(3));
                seen.AddRange(page.GetProperty("templates").EnumerateArray().Select(t => t.GetProperty("name").GetString()));
                JsonElement next = page.GetProperty("next");
                offset = next.ValueKind == JsonValueKind.Null ? null : next.GetInt32();
                pages++;
            }

            Assert.That(seen, Is.EqualTo(expected), "every template once, built-ins first");
            Assert.That(pages, Is.EqualTo((expected.Length + 2) / 3));

            (HttpStatusCode bad, JsonElement refused) = await Call(HttpMethod.Get, "/v1/role-templates?limit=201", reader);
            Assert.That(bad, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Error(refused), Is.EqualTo("invalid_request"));
        }

        [Test]
        public async Task ThereAreAtMostOneHundredCustomTemplatesAndAReplacementIsStillAllowedAtTheCap()
        {
            string full = await Login(AllScopes.Where(sc => sc != AdminScopes.AuthLogin));
            List<string> added = new List<string>();
            try
            {
                while (m_access.CountTemplates() < MySQLAdminAccess.MaxCustomTemplates)
                {
                    string filler = NewTemplateName();
                    m_access.PutTemplate(filler, "", new[] { AdminScopes.RegionsRead });
                    added.Add(filler);
                }

                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, "/v1/role-templates/" + NewTemplateName(), full, new { description = "", scopes = new[] { "regions:read" } });
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), body.GetRawText());
                Assert.That(Error(body), Is.EqualTo("too_many_templates"));

                string existing = m_access.Templates().First().Name;
                (status, _) = await Call(HttpMethod.Put, "/v1/role-templates/" + existing, full, new { description = "still fine", scopes = new[] { "regions:read" } });
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "replacing one that exists adds none");
                Assert.That(m_access.CountTemplates(), Is.EqualTo(MySQLAdminAccess.MaxCustomTemplates));
            }
            finally
            {
                foreach (string filler in added)
                    m_access.DeleteTemplate(filler);
            }
        }

        // ---- no escalation ----

        public static IEnumerable<TestCaseData> EscalationCases()
        {
            // Each route with the scopes the request would grant or remove; one case per scope the caller lacks.
            string[] administrator = AdminScopes.Administrator.ToArray();
            (string Route, string[] Needs)[] routes =
            {
                ("apply administrator", administrator),
                ("apply a template of every scope", AllScopes),
                ("grant one scope", AllScopes),
                ("remove one scope", AllScopes),
                ("remove every scope", AllScopes),
            };
            foreach ((string route, string[] needs) in routes)
            {
                foreach (string lacking in needs)
                    yield return new TestCaseData(route, lacking).SetName("NoRequestGrantsOrRemovesAScopeTheCallerLacks(" + route + ", lacking " + lacking + ")");
            }
        }

        private (HttpMethod Method, string Path, object Body) EscalationRequest(string route, Guid target, string scopeForOneScopeRoutes, string customTemplate)
        {
            switch (route)
            {
                case "apply administrator": return (HttpMethod.Post, "/v1/users/" + target + "/scopes:apply", new { template = "administrator" });
                case "apply a template of every scope": return (HttpMethod.Post, "/v1/users/" + target + "/scopes:apply", new { template = customTemplate });
                case "grant one scope": return (HttpMethod.Put, ScopePath(target, scopeForOneScopeRoutes), null);
                case "remove one scope": return (HttpMethod.Delete, ScopePath(target, scopeForOneScopeRoutes), null);
                case "remove every scope": return (HttpMethod.Delete, "/v1/users/" + target + "/scopes", null);
                default: throw new ArgumentException(route);
            }
        }

        /// <summary>
        /// The central check: for each write route and each scope its request would grant or remove, a caller holding every
        /// scope the request needs but that one (and <c>access:write</c>, to be let in at all) is refused with 403 and <b>nothing changed</b>: the
        /// account's grants are as they were, and its token still works. A login holds <c>auth:login</c> without carrying it, so the case "lacking
        /// auth:login" is a service token (which cannot hold it). Lacking <c>access:write</c> is refused by the route's own scope check before the
        /// escalation rule is asked; it is in the table so the whole set is covered.
        /// </summary>
        [TestCaseSource(nameof(EscalationCases))]
        public async Task NoRequestGrantsOrRemovesAScopeTheCallerLacks(string route, string lacking)
        {
            Guid target = NewAccount();
            string customTemplate = NewTemplateName();
            m_access.PutTemplate(customTemplate, "", AllScopes);
            bool removing = route.StartsWith("remove", StringComparison.Ordinal);
            if (removing)
                m_access.Grant(target, AllScopes, Guid.Empty, null);
            string targetToken = (await Issue(target, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;

            // What the request would grant or remove, and the caller: everything of it but the one scope, and access:write.
            string[] needs = route == "apply administrator" ? AdminScopes.Administrator.ToArray() : route.StartsWith("grant", StringComparison.Ordinal) || route == "remove one scope" ? new[] { lacking } : AllScopes;
            IEnumerable<string> held = needs.Concat(new[] { AdminScopes.AccessWrite }).Where(s => s != lacking);
            PrincipalKind kind = lacking == AdminScopes.AuthLogin ? PrincipalKind.Service : PrincipalKind.User;
            string caller = (await Issue(NewAccount(), kind, held.Where(s => s != AdminScopes.AuthLogin))).Token;

            string[] grantsBefore = Held(target);
            string[] templateBefore = m_access.Template(customTemplate).Scopes.ToArray();
            (HttpMethod method, string path, object body) = EscalationRequest(route, target, lacking, customTemplate);

            (HttpStatusCode status, JsonElement answer) = await Call(method, path, caller, body);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), answer.GetRawText());
            if (lacking != AdminScopes.AccessWrite)
                Assert.That(answer.GetProperty("message").GetString(), Does.Contain("does not hold every scope this would grant or remove"), "refused by the no-escalation rule");
            Assert.That(answer.GetRawText(), Does.Not.Contain(lacking), "the answer does not say which scope");
            Assert.That(Held(target), Is.EqualTo(grantsBefore), "nothing was granted or removed");
            Assert.That(m_access.Template(customTemplate).Scopes, Is.EqualTo(templateBefore));
            Assert.That(await IsValid(targetToken), Is.True, "no token was revoked");
        }

        [TestCase("apply administrator")]
        [TestCase("apply a template of every scope")]
        [TestCase("grant one scope")]
        [TestCase("remove one scope")]
        [TestCase("remove every scope")]
        public async Task TheSameRequestsSucceedForACallerHoldingEverythingTheyNeed(string route)
        {
            Guid target = NewAccount();
            string customTemplate = NewTemplateName();
            m_access.PutTemplate(customTemplate, "", AllScopes);
            if (route.StartsWith("remove", StringComparison.Ordinal))
                m_access.Grant(target, AllScopes, Guid.Empty, null);
            string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));
            (HttpMethod method, string path, object body) = EscalationRequest(route, target, AdminScopes.TokensAdmin, customTemplate);

            (HttpStatusCode status, JsonElement answer) = await Call(method, path, caller, body);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), answer.GetRawText());
            switch (route)
            {
                case "apply administrator": Assert.That(Held(target), Is.EquivalentTo(AdminScopes.Administrator)); break;
                case "apply a template of every scope":
                    // A scope granted one by one on a stored template (only a direct write can put it there) is skipped, and the answer says so.
                    Assert.That(Held(target), Is.EqualTo(AllScopes.Where(s => !AdminScopes.GrantedOneByOne.Contains(s))));
                    Assert.That(Strings(answer.GetProperty("skipped")), Is.EqualTo(AdminScopes.GrantedOneByOne.ToArray()));
                    break;
                case "grant one scope": Assert.That(Held(target), Is.EqualTo(new[] { AdminScopes.TokensAdmin })); break;
                case "remove one scope": Assert.That(Held(target), Is.EqualTo(AllScopes.Where(s => s != AdminScopes.TokensAdmin))); break;
                default: Assert.That(Held(target), Is.Empty); break;
            }
        }

        [Test]
        public async Task ACallerCannotApplyAdministratorOrAnyTemplateToItselfToGainWhatItLacks()
        {
            Guid self = NewAccount();
            m_access.Grant(self, new[] { AdminScopes.AccessWrite, AdminScopes.RegionsRead }, Guid.Empty, null);
            string token = (await Issue(self, PrincipalKind.User, new[] { AdminScopes.AccessWrite, AdminScopes.RegionsRead })).Token;
            string name = NewTemplateName();

            // Writing a template with a scope the caller lacks is refused too (second amendment); one made by someone else is still not appliable to itself.
            (HttpStatusCode status, _) = await Call(HttpMethod.Put, "/v1/role-templates/" + name, token, new { description = "", scopes = new[] { "regions:read", "grid:write" } });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            m_access.PutTemplate(name, "", new[] { "regions:read", "grid:write" });

            foreach (string template in new[] { "administrator", "observer", name })
            {
                (status, _) = await Call(HttpMethod.Post, "/v1/users/" + self + "/scopes:apply", token, new { template });
                Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), template);
            }
            (status, _) = await Call(HttpMethod.Put, ScopePath(self, AdminScopes.GridWrite), token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "grid:write is a scope the caller lacks");
            (status, _) = await Call(HttpMethod.Put, ScopePath(self, AdminScopes.AuthLogin), token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "a login holds auth:login");

            Assert.That(Held(self), Is.EqualTo(new[] { "access:write", "auth:login", "regions:read" }));
        }

        [Test]
        public async Task AServiceTokenCannotHoldAccessScopesUnlessItsCreatorDoesAndNeverAuthLogin()
        {
            Guid creator = NewAccount();
            string withoutAccess = (await Issue(creator, PrincipalKind.User, new[] { AdminScopes.TokensAdmin, AdminScopes.RegionsRead })).Token;
            string withAccess = (await Issue(creator, PrincipalKind.User, new[] { AdminScopes.TokensAdmin, AdminScopes.AccessRead, AdminScopes.AccessWrite })).Token;

            foreach (string scope in new[] { AdminScopes.AccessRead, AdminScopes.AccessWrite })
            {
                (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Post, "/v1/tokens", withoutAccess, new { label = "w", scopes = new[] { scope } });
                Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), scope + ": " + body.GetRawText());
                Assert.That(Error(body), Is.EqualTo("scope_not_held"));
            }

            (HttpStatusCode made, JsonElement created) = await Call(HttpMethod.Post, "/v1/tokens", withAccess, new { label = "site", scopes = new[] { "access:read", "access:write" } });
            Assert.That(made, Is.EqualTo(HttpStatusCode.Created), created.GetRawText());
            (made, _) = await Call(HttpMethod.Post, "/v1/tokens", withAccess, new { label = "login", scopes = new[] { "auth:login" } });
            Assert.That(made, Is.EqualTo(HttpStatusCode.BadRequest), "no service token can hold auth:login");
        }

        [Test]
        public async Task AServiceTokenGrantsWhatItHoldsButNotWhatOnlyALoginHoldsAndGrantsAsItsCreator()
        {
            Guid creator = NewAccount();
            Guid target = NewAccount();
            string service = (await Issue(creator, PrincipalKind.Service, AdminScopes.Grantable)).Token;

            (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Put, ScopePath(target, AdminScopes.RegionsRead), service);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), body.GetRawText());

            // It cannot give the way in (auth:login), so it cannot apply a template that lists it either.
            (status, _) = await Call(HttpMethod.Put, ScopePath(target, AdminScopes.AuthLogin), service);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            (status, _) = await Call(HttpMethod.Post, "/v1/users/" + target + "/scopes:apply", service, new { template = "administrator" });
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(Held(target), Is.EqualTo(new[] { "regions:read" }));
            Assert.That(m_access.GrantsOf(target).Single().GrantedBy, Is.EqualTo(creator), "the grantor is the account the service token acts for; the audit line names the token");
        }

        // ---- last holder ----

        /// <summary>Makes <paramref name="only"/> the one account that holds the scope (and the reserve and every other holder lose it); the test puts the reserve back.</summary>
        private void MakeTheOnlyHolder(string scope, Guid only)
        {
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            m_access.Grant(only, new[] { scope, AdminScopes.AuthLogin }, Guid.Empty, null);   // a holder is an account that can log in
        }

        [TestCaseSource(nameof(EveryScope))]
        public async Task TheLastHolderOfAScopeCannotLoseItByAnyRouteAndABlockedHolderDoesNotCount(string scope)
        {
            Guid only = NewAccount();
            Guid blocked = NewAccount();
            try
            {
                MakeTheOnlyHolder(scope, only);
                m_access.Grant(blocked, new[] { scope, AdminScopes.AuthLogin }, Guid.Empty, null);
                Block(blocked);
                string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));
                string token = (await Issue(only, PrincipalKind.User, new[] { AdminScopes.RegionsRead })).Token;

                (HttpStatusCode status, JsonElement one) = await Call(HttpMethod.Delete, ScopePath(only, scope), caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), one.GetRawText());
                Assert.That(Error(one), Is.EqualTo("last_holder"));
                Assert.That(one.GetProperty("message").GetString(), Does.Contain(scope));

                (status, JsonElement all) = await Call(HttpMethod.Delete, "/v1/users/" + only + "/scopes", caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), all.GetRawText());
                Assert.That(Error(all), Is.EqualTo("last_holder"));

                Assert.That(Held(only), Is.EquivalentTo(new[] { scope, AdminScopes.AuthLogin }.Distinct()), "nothing was removed");
                Assert.That(await IsValid(token), Is.True, "and nothing was revoked");

                // Someone who counts now holds it too: the same removal goes through.
                m_access.Grant(m_reserve, new[] { scope }, Guid.Empty, null);
                (status, JsonElement allowed) = await Call(HttpMethod.Delete, ScopePath(only, scope), caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), allowed.GetRawText());
                Assert.That(Held(only), Is.EqualTo(scope == AdminScopes.AuthLogin ? new string[0] : new[] { AdminScopes.AuthLogin }));
                Assert.That(await IsValid(token), Is.False);
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, Guid.Empty, null);
            }
        }

        /// <summary>The scopes <c>last_holder</c> guards: every scope an account may hold but the ones granted one by one (ADR 0052 point 3).</summary>
        public static IEnumerable<string> EveryScope()
        {
            return AllScopes.Where(s => s != AuthenticateScope);
        }

        private const string AuthenticateScope = "users:authenticate";

        [Test]
        public async Task ApplyingAdministratorGrantsEveryScopeButTheOneGrantedOneByOne()
        {
            Guid target = NewAccount();
            string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));

            (HttpStatusCode status, JsonElement answer) = await Call(HttpMethod.Post, "/v1/users/" + target + "/scopes:apply", caller, new { template = "administrator" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), answer.GetRawText());
            Assert.That(Held(target), Is.EquivalentTo(AllScopes.Where(s => s != AuthenticateScope)));
            Assert.That(Held(target), Does.Not.Contain(AuthenticateScope));
            Assert.That(Held(target), Does.Contain("grid:read"));
            (status, JsonElement template) = await Call(HttpMethod.Get, "/v1/role-templates/administrator", caller);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), template.GetRawText());
            Assert.That(Strings(template.GetProperty("scopes")), Is.EquivalentTo(AllScopes.Where(s => s != AuthenticateScope)));
        }

        [Test]
        public async Task AnAdministratorGrantsAndRemovesTheScopeGrantedOneByOneOnlyWhenItHoldsIt()
        {
            Guid website = NewAccount();
            string without = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin && s != AuthenticateScope));
            string with = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));

            (HttpStatusCode status, JsonElement refused) = await Call(HttpMethod.Put, ScopePath(website, AuthenticateScope), without);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), refused.GetRawText());
            Assert.That(Held(website), Does.Not.Contain(AuthenticateScope));

            (status, JsonElement granted) = await Call(HttpMethod.Put, ScopePath(website, AuthenticateScope), with);
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), granted.GetRawText());
            Assert.That(Held(website), Is.EqualTo(new[] { AuthenticateScope }));

            (status, JsonElement taken) = await Call(HttpMethod.Delete, ScopePath(website, AuthenticateScope), without);
            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), "nobody takes away what they could not give");
            Assert.That(Held(website), Is.EqualTo(new[] { AuthenticateScope }));
        }

        [Test]
        public async Task TheLastHolderOfTheScopeGrantedOneByOneLosesItByEveryRouteAndItsTokensAreRevoked()
        {
            Guid only = NewAccount();
            try
            {
                MakeTheOnlyHolder(AuthenticateScope, only);
                string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));
                string token = (await Issue(only, PrincipalKind.User, new[] { AdminScopes.RegionsRead, AuthenticateScope })).Token;

                (HttpStatusCode status, JsonElement one) = await Call(HttpMethod.Delete, ScopePath(only, AuthenticateScope), caller);

                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "no last_holder: an operator can take the scope away in an incident without first giving it to someone else; " + one.GetRawText());
                Assert.That(Held(only), Is.EqualTo(new[] { AdminScopes.AuthLogin }));
                Assert.That(await IsValid(token), Is.False, "as any removal does, it revokes the account's tokens");
                Assert.That(m_access.CountHolders(AuthenticateScope), Is.EqualTo(0));

                // Removing every scope of the last holder is allowed too, and so is giving it again.
                m_access.Grant(only, new[] { AuthenticateScope }, Guid.Empty, null);
                (status, JsonElement all) = await Call(HttpMethod.Delete, "/v1/users/" + only + "/scopes", caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), all.GetRawText());
                Assert.That(Held(only), Is.Empty);

                (status, JsonElement again) = await Call(HttpMethod.Put, ScopePath(only, AuthenticateScope), caller);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), again.GetRawText());
                Assert.That(Held(only), Is.EqualTo(new[] { AuthenticateScope }));
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, Guid.Empty, null);
            }
        }

        [Test]
        public async Task TheLastHolderOfAnotherScopeStillCannotLoseItAndTheScopeGrantedOneByOneDoesNotChangeThat()
        {
            // An account that holds the scope granted one by one and another scope nobody else holds: removing both at once is refused for the other scope, by name.
            Guid only = NewAccount();
            try
            {
                MakeTheOnlyHolder(AdminScopes.RegionsWrite, only);
                m_access.Grant(only, new[] { AuthenticateScope }, Guid.Empty, null);
                string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));

                (HttpStatusCode status, JsonElement all) = await Call(HttpMethod.Delete, "/v1/users/" + only + "/scopes", caller);

                Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict), all.GetRawText());
                Assert.That(Error(all), Is.EqualTo("last_holder"));
                Assert.That(all.GetProperty("message").GetString(), Does.Contain(AdminScopes.RegionsWrite).And.Not.Contain(AuthenticateScope));
                Assert.That(Held(only), Is.EquivalentTo(new[] { AdminScopes.AuthLogin, AdminScopes.RegionsWrite, AuthenticateScope }), "nothing was removed");
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, Guid.Empty, null);
            }
        }

        [Test]
        public async Task AnAccountThatHoldsTheScopeCannotBeManagedByACallerWithoutIt()
        {
            // The takeover rule counts it: an administrator (template, without it) cannot set the password of the website's account.
            Guid website = NewAccount();
            m_access.Grant(website, new[] { AdminScopes.AuthLogin, AuthenticateScope }, Guid.Empty, null);
            string administrator = await Login(AdminScopes.Administrator.Where(s => s != AdminScopes.AuthLogin));

            (HttpStatusCode status, JsonElement answer) = await Call(HttpMethod.Delete, "/v1/users/" + website + "/scopes", administrator);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), answer.GetRawText());
            Assert.That(Held(website), Is.EquivalentTo(new[] { AdminScopes.AuthLogin, AuthenticateScope }));
        }

        [Test]
        public async Task TwoRemovalsAtOnceCannotBothLeaveTheScopeWithNoHolder()
        {
            string scope = AdminScopes.RegionsWrite;
            string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));
            try
            {
                for (int round = 0; round < 5; round++)
                {
                    Guid a = NewAccount();
                    Guid b = NewAccount();
                    Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
                    m_access.Grant(a, new[] { scope, AdminScopes.AuthLogin }, Guid.Empty, null);
                    m_access.Grant(b, new[] { scope, AdminScopes.AuthLogin }, Guid.Empty, null);

                    Task<(HttpStatusCode Status, JsonElement Body)> removeA = Call(HttpMethod.Delete, ScopePath(a, scope), caller);
                    Task<(HttpStatusCode Status, JsonElement Body)> removeB = Call(HttpMethod.Delete, ScopePath(b, scope), caller);
                    HttpStatusCode[] statuses = (await Task.WhenAll(removeA, removeB)).Select(r => r.Status).ToArray();

                    Assert.That(statuses.Count(s => s == HttpStatusCode.OK), Is.EqualTo(1), "round " + round + ": " + String.Join(", ", statuses));
                    Assert.That(statuses.Count(s => s == HttpStatusCode.Conflict), Is.EqualTo(1), "round " + round);
                    Assert.That(m_access.CountHolders(scope), Is.EqualTo(1), "round " + round + ": exactly one holder is left");
                }
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, Guid.Empty, null);
            }
        }

        // ---- who holds a scope ----

        [Test]
        public async Task TheHoldersOfAScopeArePagedByAccountIdAndABlockedOneIsMarkedAsNotCounting()
        {
            string scope = AdminScopes.UsersWrite;
            Sql("DELETE FROM adminapi_account_scopes WHERE scope = @scope", ("@scope", scope));
            Guid[] holders = Enumerable.Range(0, 5).Select(_ => NewAccount()).OrderBy(g => g.ToString("D"), StringComparer.Ordinal).ToArray();
            foreach (Guid holder in holders)
                m_access.Grant(holder, new[] { scope, AdminScopes.AuthLogin }, Guid.Empty, null);
            Block(holders[3]);
            string reader = await Login(new[] { AdminScopes.AccessRead });
            try
            {
                List<Guid> seen = new List<Guid>();
                int? offset = 0;
                int pages = 0;
                while (offset != null)
                {
                    (HttpStatusCode status, JsonElement page) = await Call(HttpMethod.Get, "/v1/scopes/" + scope + "/holders?limit=2&offset=" + offset, reader);
                    Assert.That(status, Is.EqualTo(HttpStatusCode.OK), page.GetRawText());
                    Assert.That(page.GetProperty("scope").GetString(), Is.EqualTo(scope));
                    foreach (JsonElement holder in page.GetProperty("holders").EnumerateArray())
                    {
                        Guid id = holder.GetProperty("userId").GetGuid();
                        seen.Add(id);
                        Assert.That(holder.GetProperty("counts").GetBoolean(), Is.EqualTo(id != holders[3]), "only the blocked account does not count");
                    }
                    JsonElement next = page.GetProperty("next");
                    offset = next.ValueKind == JsonValueKind.Null ? null : next.GetInt32();
                    pages++;
                }

                Assert.That(seen, Is.EqualTo(holders), "every holder once, by id");
                Assert.That(pages, Is.EqualTo(3));

                foreach (string bad in new[] { "limit=0", "limit=201", "offset=-1" })
                {
                    (HttpStatusCode status, JsonElement body) = await Call(HttpMethod.Get, "/v1/scopes/" + scope + "/holders?" + bad, reader);
                    Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest), bad);
                    Assert.That(Error(body), Is.EqualTo("invalid_request"), bad);
                }
            }
            finally
            {
                m_access.Grant(m_reserve, AllScopes, Guid.Empty, null);
            }
        }

        // ---- the audit and the secrets ----

        [Test]
        public async Task EveryChangeIsOneAuditLineThatNamesTheTokenAndNoSecretOrDescription()
        {
            Guid target = NewAccount();
            Guid callerAccount = NewAccount();
            IssuedToken issued = await Issue(callerAccount, PrincipalKind.User, AllScopes.Where(s => s != AdminScopes.AuthLogin));
            string name = NewTemplateName();
            string tokenId = issued.Principal.TokenId;
            string who = "user " + callerAccount.ToString("D") + " token " + tokenId + " kind user";

            await Call(HttpMethod.Put, "/v1/role-templates/" + name, issued.Token, new { description = "SECRET-DESCRIPTION-TEXT", scopes = new[] { "regions:read" } });
            await Call(HttpMethod.Post, "/v1/users/" + target + "/scopes:apply", issued.Token, new { template = name });
            await Call(HttpMethod.Put, ScopePath(target, "users:read"), issued.Token);
            await Call(HttpMethod.Delete, ScopePath(target, "users:read"), issued.Token);
            await Call(HttpMethod.Delete, "/v1/users/" + target + "/scopes", issued.Token);
            await Call(HttpMethod.Delete, "/v1/role-templates/" + name, issued.Token);
            await Call(HttpMethod.Put, ScopePath(target, AdminScopes.GridWrite), await Login(new[] { AdminScopes.AccessWrite }));

            string[] lines = m_log.Events.Select(e => e.RenderedMessage).Where(m => m.Contains(" op access.")).ToArray();
            string[] mine = lines.Where(l => l.Contains(who)).ToArray();
            Assert.That(mine, Does.Contain("[ADMIN API]: " + who + " op access.template.create target - scope regions:read via " + name + " outcome stored"));
            Assert.That(mine, Does.Contain("[ADMIN API]: " + who + " op access.grant target " + target.ToString("D") + " scope regions:read via " + name + " outcome granted"));
            Assert.That(mine, Does.Contain("[ADMIN API]: " + who + " op access.grant target " + target.ToString("D") + " scope users:read via - outcome granted"));
            Assert.That(mine, Does.Contain("[ADMIN API]: " + who + " op access.remove target " + target.ToString("D") + " scope users:read via - outcome removed"));
            Assert.That(mine, Does.Contain("[ADMIN API]: " + who + " op access.remove target " + target.ToString("D") + " scope regions:read via - outcome removed"), "remove-all: one line per scope");
            Assert.That(mine, Does.Contain("[ADMIN API]: " + who + " op access.template.delete target - scope - via " + name + " outcome deleted"));
            Assert.That(lines.Any(l => l.Contains("scope grid:write") && l.Contains("outcome refused: the caller does not hold the scope")), Is.True, "a refusal is audited too");

            string everything = m_log.Text();
            Assert.That(everything, Does.Not.Contain("SECRET-DESCRIPTION-TEXT"), "a template's description is not logged");
            Assert.That(everything, Does.Not.Contain(issued.Token), "no token is logged");
        }

        [Test]
        public async Task AnAnswerNeverCarriesATokenOrAHash()
        {
            Guid target = NewAccount();
            string caller = await Login(AllScopes.Where(s => s != AdminScopes.AuthLogin));
            m_access.Grant(target, new[] { AdminScopes.RegionsRead }, Guid.Empty, null);

            foreach ((HttpMethod method, string path, object body) in new (HttpMethod, string, object)[]
            {
                (HttpMethod.Get, "/v1/users/" + target + "/scopes", null),
                (HttpMethod.Get, "/v1/scopes/regions:read/holders", null),
                (HttpMethod.Get, "/v1/role-templates", null),
                (HttpMethod.Post, "/v1/users/" + target + "/scopes:apply", new { template = "observer" }),
            })
            {
                (HttpStatusCode status, JsonElement answer) = await Call(method, path, caller, body);
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK), path);
                string text = answer.GetRawText();
                Assert.That(text, Does.Not.Contain(caller), path);
                Assert.That(text.ToLowerInvariant(), Does.Not.Contain("password").And.Not.Contain("hash").And.Not.Contain("salt").And.Not.Contain("email"), path);
            }
        }
    }
}

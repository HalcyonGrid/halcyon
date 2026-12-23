using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using NUnit.Framework;
using Halcyon.Data.MySQL;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The access routes (ADR 0036) that need no database: what each route needs to be reached, the OpenAPI document and the
    /// docs. The routes against MySQL, with the no-escalation table, are <c>AdminApiAccessRoutesTests</c> in the integration tests.
    /// </summary>
    [TestFixture]
    public sealed class AccessRoutesTests
    {
        // Nothing here reaches the database: a request that is refused before the handler runs never opens a connection.
        private static IEnumerable<AdminApiRouteGroup> Groups()
        {
            return AccessRoutes.Groups(new TestAccounts().Accounts(), new MySQLAdminAccess("Server=127.0.0.1;Port=1;Database=none;Uid=none;Pwd=none;ConnectionTimeout=1"));
        }

        private static readonly Guid Someone = Guid.NewGuid();

        /// <summary>Every route: the method, the path as a client writes it, the scope it needs, and the path as OpenAPI writes it.</summary>
        public static readonly (string Method, string Path, string Scope, string OpenApiPath)[] Routes =
        {
            ("GET", "/v1/role-templates", Scopes.AccessRead, "/v1/role-templates"),
            ("GET", "/v1/role-templates/{name}", Scopes.AccessRead, "/v1/role-templates/{name}"),
            ("PUT", "/v1/role-templates/{name}", Scopes.AccessWrite, "/v1/role-templates/{name}"),
            ("DELETE", "/v1/role-templates/{name}", Scopes.AccessWrite, "/v1/role-templates/{name}"),
            ("GET", "/v1/users/{id}/scopes", Scopes.AccessRead, "/v1/users/{id}/scopes"),
            ("POST", "/v1/users/{id}/scopes:apply", Scopes.AccessWrite, "/v1/users/{id}/scopes:apply"),
            ("PUT", "/v1/users/{id}/scopes/{scope}", Scopes.AccessWrite, "/v1/users/{id}/scopes/{scope}"),
            ("DELETE", "/v1/users/{id}/scopes/{scope}", Scopes.AccessWrite, "/v1/users/{id}/scopes/{scope}"),
            ("DELETE", "/v1/users/{id}/scopes", Scopes.AccessWrite, "/v1/users/{id}/scopes"),
            ("GET", "/v1/scopes/{scope}/holders", Scopes.AccessRead, "/v1/scopes/{scope}/holders"),
        };

        private static string Concrete(string path)
        {
            return path.Replace("{name}", "observer").Replace("{id}", Someone.ToString()).Replace("{scope}", "regions:read");
        }

        [Test]
        public async Task EveryRouteIsRefusedWithoutItsScopeBeforeAnythingIsRead()
        {
            using AuthFixture auth = new AuthFixture(moreGroups: Groups());
            auth.Accounts.Grant(auth.Accounts.Add("Reg", "Only", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.RegionsRead, Scopes.TokensAdmin, Scopes.UsersWrite);
            string token = await auth.TokenFor("Reg Only");

            foreach ((string method, string path, string scope, _) in Routes)
            {
                string concrete = Concrete(path);
                using (HttpResponseMessage none = await auth.Send(new HttpMethod(method), concrete, null))
                    Assert.That(none.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), method + " " + path + " with no token");
                using (HttpResponseMessage wrong = await auth.Send(new HttpMethod(method), concrete, token, method == "GET" || method == "DELETE" ? null : (object)new { }))
                    Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), method + " " + path + " without " + scope);
            }
        }

        [Test]
        public void ARouteGroupIsOnePathSegmentAndTheThreeGroupsAreTheOnesTheRoutesNeed()
        {
            Assert.That(Groups().Select(g => g.Name), Is.EqualTo(new[] { "role-templates", "users", "scopes" }));
            Assert.That(AdminApiRouteGroup.Names, Is.SupersetOf(new[] { "role-templates", "users", "scopes" }));
        }

        [Test]
        public async Task CapabilitiesListTheGroupsAndTheOpenApiDocumentDescribesEveryRouteWithItsErrors()
        {
            using AuthFixture auth = new AuthFixture(moreGroups: Groups());

            using (HttpResponseMessage capabilities = await auth.Http.GetAsync("/v1/capabilities"))
                Assert.That(await capabilities.Content.ReadAsStringAsync(), Does.Contain("role-templates").And.Contain("\"users\"").And.Contain("\"scopes\""));

            using JsonDocument document = await OpenApiTests.FetchDocument(auth.Api);
            JsonElement paths = document.RootElement.GetProperty("paths");
            foreach ((string method, _, _, string openApiPath) in Routes)
            {
                Assert.That(paths.TryGetProperty(openApiPath, out JsonElement path), Is.True, openApiPath);
                Assert.That(path.TryGetProperty(method.ToLowerInvariant(), out JsonElement operation), Is.True, method + " " + openApiPath);
                Assert.That(operation.GetProperty("responses").TryGetProperty("500", out _), Is.True, method + " " + openApiPath + " declares its error answers");
                Assert.That(operation.GetProperty("responses").TryGetProperty("403", out _), Is.True, method + " " + openApiPath + " says it can be refused");
            }
        }

        [Test]
        public void AccessRoutesNeverGrantByAnAccountsGodLevelOrDecideByWhereAScopeCameFrom()
        {
            // "via" is a label for people (ADR 0036 point 3): the routes show it and nothing reads it to decide; god level is not in the library at all.
            string root = Path.Combine(RepositoryRoot().FullName, "src", "Halcyon.AdminApi");
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || Path.GetFileName(file) == "AccessModels.cs")
                    continue;
                foreach ((string line, int number) in File.ReadAllLines(file).Select((l, i) => (l, i + 1)))
                {
                    string code = line.TrimStart();
                    if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("*", StringComparison.Ordinal) || code.StartsWith("/*", StringComparison.Ordinal))
                        continue;
                    Assert.That(code, Does.Not.Contain(".Via"), Path.GetFileName(file) + ":" + number + " reads where a grant came from");
                }
            }
        }

        private static DirectoryInfo RepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            return directory;
        }

        [Test]
        public void TheDocsListEveryRouteItsScopeAndTheNewErrorCodes()
        {
            string docs = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, "docs", "admin-api.md"));

            foreach ((string method, string path, string scope, _) in Routes)
            {
                string row = docs.Split('\n').FirstOrDefault(l => l.StartsWith("| `" + method + " " + path, StringComparison.Ordinal));
                Assert.That(row, Is.Not.Null, "docs/admin-api.md has no row for " + method + " " + path);
                Assert.That(row, Does.Contain("`" + scope + "`"), "the row of " + method + " " + path + " names its scope");
            }

            foreach (string code in new[] { "template_not_found", "invalid_template_name", "unknown_scope", "scope_granted_one_by_one", "last_holder", "user_not_found", "too_many_templates" })
                Assert.That(docs, Does.Contain("`" + code + "`"), code);
        }

        [Test]
        public async Task ATemplateThatListsAScopeGrantedOneByOneIsRefusedBeforeAnythingIsReadOrWritten()
        {
            // The refusal is of the request alone: the database behind these groups does not answer, and the answer is still 400 (no template can hold the scope).
            using AuthFixture auth = new AuthFixture(moreGroups: Groups());
            auth.Accounts.Grant(auth.Accounts.Add("Tpl", "Writer", AuthFixture.Password, 0), Scopes.AuthLogin, Scopes.AccessWrite);
            string token = await auth.TokenFor("Tpl Writer");

            foreach (string[] scopes in new[] { new[] { Scopes.UsersAuthenticate }, new[] { Scopes.RegionsRead, Scopes.UsersAuthenticate } })
            {
                using HttpResponseMessage refused = await auth.Send(HttpMethod.Put, "/v1/role-templates/website-checks", token, new { description = "", scopes });
                string body = await refused.Content.ReadAsStringAsync();
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), body);
                Assert.That(body, Does.Contain("scope_granted_one_by_one"));
                Assert.That(body, Does.Contain(Scopes.UsersAuthenticate), "the message names the scope: it is no secret and says what to remove");
            }
        }

        [Test]
        public void AnAuditLineWritesAScopeOrTemplateNameOnlyIfItHasTheShapeOfOne()
        {
            // A scope or template name read from a stored row can hold anything, a newline included: it must not forge a log line (as the login's log does).
            PrincipalDocument caller = Principal(PrincipalKind.User, Scopes.AccessWrite);
            string forged = "legacy\n[ADMIN API]: user 00000000-0000-0000-0000-000000000000 token x kind user op access.grant outcome granted";

            string line = AccessRoutes.AuditLine(caller, "access.grant", Someone, "regions:read," + forged + ",users:read", "bad name\nsecond line", "skipped");

            Assert.That(line, Does.Not.Contain("\n").And.Not.Contain("\r"));
            Assert.That(line, Does.Contain("scope regions:read,(not a scope name),users:read via (not a template name) outcome skipped"));
            Assert.That(AccessRoutes.AuditLine(caller, "access.template.delete", null, null, "ops-team", "deleted"), Does.EndWith("target - scope - via ops-team outcome deleted"));
        }

        [Test]
        public void ALoginHoldsAuthLoginForTheNoEscalationRuleAndAServiceTokenDoesNot()
        {
            PrincipalDocument login = Principal(PrincipalKind.User, Scopes.AccessWrite);
            PrincipalDocument service = Principal(PrincipalKind.Service, Scopes.AccessWrite);

            Assert.That(AccessRoutes.Held(login), Is.EquivalentTo(new[] { Scopes.AccessWrite, Scopes.AuthLogin }));
            Assert.That(AccessRoutes.Held(service), Is.EquivalentTo(new[] { Scopes.AccessWrite }));
            Assert.That(AdminScopes.EscalationByApplying(AccessRoutes.Held(login), AdminScopes.BuiltIn("administrator")), Has.Count.EqualTo(AdminScopes.Administrator.Count - 2), "a login lacks every scope of the template but access:write and auth:login");
            Assert.That(AdminScopes.EscalationByApplying(AccessRoutes.Held(service), AdminScopes.BuiltIn("administrator")), Does.Contain(Scopes.AuthLogin));
        }

        private static PrincipalDocument Principal(PrincipalKind kind, params string[] scopes)
        {
            using MemoryTokenStore store = new MemoryTokenStore();
            return store.CreateAsync(new NewPrincipal { Kind = kind, UserId = Guid.NewGuid(), UserName = "T", Scopes = scopes, Label = "t", Origin = "t" }).GetAwaiter().GetResult().Principal;
        }
    }
}

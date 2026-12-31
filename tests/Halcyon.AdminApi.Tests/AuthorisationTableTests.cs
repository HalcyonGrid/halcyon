using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using Microsoft.AspNetCore.Routing;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The authorisation model of the typed operations ("The review"): a table built from the route metadata of every typed group, so a route added
    /// later cannot be left out, that tries each route as an attacker with the wrong scope. Each route must require <b>exactly</b> its scope: no token gets the
    /// one 401, every scope but its own gets 403 and nothing ran, its own scope alone passes authorisation, and a <c>region:self</c> token gets nothing.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class AuthorisationTableTests
    {
        /// <summary>The route that decides a second time inside its handler (cancelling needs the scope that started the job): its own-scope-alone answer may be a 403 from the handler.</summary>
        private const string HandlerDecides = "/v1/jobs/{id}";

        private sealed record Route(string Method, string Pattern, string Scope)
        {
            public string Path
            {
                get { return Pattern.Replace("{id}", "0a0a0a0a-1").Replace("{agentId}", Guid.Empty.ToString("D")); }
            }

            public override string ToString()
            {
                return Method + " " + Pattern + " (" + Scope + ")";
            }
        }

        private static IReadOnlyList<Route> RoutesOf(ProcessFixture fixture)
        {
            List<Route> routes = new List<Route>();
            foreach (RouteEndpoint endpoint in fixture.Auth.Api.Server.RouteEndpoints)
            {
                AccessRule rule = endpoint.Metadata.GetMetadata<AccessRule>();
                Assert.That(rule, Is.Not.Null, endpoint.RoutePattern.RawText + " declares an access rule (the server checks this at start-up too)");
                if (rule.Anonymous || rule.Scope == null)
                    continue; // login, whoami and the like: the authentication routes: one valid token of any scope

                foreach (string method in endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods)
                    routes.Add(new Route(method, endpoint.RoutePattern.RawText.TrimEnd('/'), rule.Scope));
            }

            return routes;
        }

        private static IEnumerable<string> TypedGroupPatterns()
        {
            return new[] { "/v1/process", "/v1/jobs", "/v1/events", "/v1/diagnostics" };
        }

        private static async Task<(HttpStatusCode Status, string Body)> Send(ProcessFixture f, Route route, string token)
        {
            using HttpRequestMessage request = AuthFixture.With(new HttpMethod(route.Method), route.Path, token);
            if (route.Method == "POST" || route.Method == "PUT")
                request.Content = JsonContent.Create(new { });

            // A stream never ends: the headers are the answer.
            using HttpResponseMessage response = await f.Auth.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            string body = response.Content.Headers.ContentType?.MediaType == "text/event-stream" ? String.Empty : await response.Content.ReadAsStringAsync();
            return (response.StatusCode, body);
        }

        private static void NothingRan(ProcessFixture f)
        {
            Assert.That(f.StopCount, Is.EqualTo(0), "no process was stopped");
            Assert.That(f.Alerts, Is.Empty, "no agent was alerted");
            Assert.That(f.Log.Appender.Threshold.Name, Is.EqualTo("ALL"), "the log level was not touched");
        }

        [Test]
        public async Task EveryTypedRouteIsInTheTableAndRequiresExactlyItsScope()
        {
            using ProcessFixture f = new ProcessFixture(s => { s.RateLimitReadPerMinute = 0; s.RateLimitWritePerMinute = 0; s.RateLimitDestructivePerMinute = 0; });
            IReadOnlyList<Route> routes = RoutesOf(f).Where(r => TypedGroupPatterns().Any(p => r.Pattern == p || r.Pattern.StartsWith(p + "/"))).ToList();
            Assert.That(routes.Count, Is.EqualTo(11), "process (get, shutdown, restart, two cancels), jobs (list, get, cancel), events, and diagnostics (the log, its level)");
            Assert.That(routes.Select(r => r.Scope).Distinct(), Is.EquivalentTo(new[] { "diagnostics:read", "diagnostics:write", "process:control", "jobs:read" }));

            string admin = await f.AdminToken();
            foreach (Route route in routes)
            {
                // No token: the one 401, and nothing ran.
                Assert.That((await Send(f, route, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), route + ", no token");
                Assert.That((await Send(f, route, "not-a-token")).Status, Is.EqualTo(HttpStatusCode.Unauthorized), route + ", a malformed token");

                // Every scope but its own: 403 forbidden, and nothing ran.
                string[] others = AdminScopes.Grantable.Where(s => s != route.Scope).ToArray();
                string allButOne = await f.ServiceToken(others);
                (HttpStatusCode denied, string deniedBody) = await Send(f, route, allButOne);
                Assert.That(denied, Is.EqualTo(HttpStatusCode.Forbidden), route + ", every scope but its own");
                Assert.That(JsonDocument.Parse(deniedBody).RootElement.GetProperty("error").GetString(), Is.EqualTo("forbidden"));
                NothingRan(f);

                // Its own scope alone: authorisation passes (the body or the target may then be refused, and the cancel route decides a second time).
                string only = await f.ServiceToken(route.Scope);
                (HttpStatusCode allowed, _) = await Send(f, route, only);
                Assert.That(allowed, Is.Not.EqualTo(HttpStatusCode.Unauthorized), route + ", its own scope alone");
                if (route.Pattern != HandlerDecides)
                    Assert.That(allowed, Is.Not.EqualTo(HttpStatusCode.Forbidden), route + ", its own scope alone");
                NothingRan(f);
            }
        }

        [Test]
        public async Task AScopeOfTheSameFamilyDoesNotOpenAnotherRoute()
        {
            using ProcessFixture f = new ProcessFixture();
            string reader = await f.ServiceToken("diagnostics:read", "jobs:read");

            foreach (string write in new[] { "/v1/process/shutdown", "/v1/process/restart" })
            {
                (HttpStatusCode status, _, _) = await f.Call(HttpMethod.Post, write, reader, new { confirm = ProcessFixture.ProcessName });
                Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden), write);
            }
            Assert.That((await f.Call(HttpMethod.Delete, "/v1/process/restart", reader)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            NothingRan(f);

            string announcer = await f.ServiceToken("announce:write");
            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/restart", announcer, new { confirm = ProcessFixture.ProcessName })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "announce:write is not process:control");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/process", announcer)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/diagnostics/log-level", reader, new { level = "ERROR" })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "diagnostics:read does not set the level");
            string levelSetter = await f.ServiceToken("diagnostics:write");
            Assert.That((await f.Call(HttpMethod.Get, "/v1/process", levelSetter)).Status, Is.EqualTo(HttpStatusCode.Forbidden), "diagnostics:write does not read");
            using (HttpResponseMessage log = await f.Auth.Http.SendAsync(AuthFixture.With(HttpMethod.Get, "/v1/diagnostics/log", levelSetter), HttpCompletionOption.ResponseHeadersRead))
                Assert.That(log.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "and does not read the log");
            NothingRan(f);
        }

        [Test]
        public async Task ARegionSelfTokenIsRefusedByEveryTypedRoute()
        {
            using ProcessFixture f = new ProcessFixture();
            IssuedToken region = await f.Auth.Store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.Region,
                UserId = Guid.NewGuid(),
                UserName = "region",
                Scopes = new[] { AdminScopes.RegionSelf },
                RegionPort = 9000,
                RegionHost = "127.0.0.1",
                Label = "test",
                Origin = "test",
            });

            foreach (Route route in RoutesOf(f).Where(r => TypedGroupPatterns().Any(p => r.Pattern == p || r.Pattern.StartsWith(p + "/"))))
                Assert.That((await Send(f, route, region.Token)).Status, Is.EqualTo(HttpStatusCode.Forbidden), route.ToString());
            NothingRan(f);
        }

        [Test]
        public async Task AnObserverCanLookAndNotChangeAnything()
        {
            using ProcessFixture f = new ProcessFixture();
            // What applying the observer template grants an account, kept as a service token's scopes (an account's login holds the same).
            string observer = await f.ServiceToken(AdminScopes.Observer.Where(s => s != AdminScopes.AuthLogin).ToArray());

            Assert.That((await f.Call(HttpMethod.Get, "/v1/process", observer)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/jobs", observer)).Status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/restart", observer, new { confirm = ProcessFixture.ProcessName })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/shutdown", observer, new { confirm = ProcessFixture.ProcessName })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That((await f.Call(HttpMethod.Put, "/v1/diagnostics/log-level", observer, new { level = "DEBUG" })).Status, Is.EqualTo(HttpStatusCode.Forbidden), "the log level is a write");
            NothingRan(f);
        }

        [Test]
        public async Task AServiceTokenCannotBeMadeWithAScopeItsCreatorLacks()
        {
            using ProcessFixture f = new ProcessFixture();
            // An administrator holding the access to make tokens but not the four new scopes: the existing no-escalation rule, again for each new scope.
            UserProfileHelper.GrantLimited(f.Auth, "Limited Admin", AdminScopes.AuthLogin, AdminScopes.TokensAdmin, AdminScopes.RegionsRead);
            string limited = await f.Auth.TokenFor("Limited Admin");

            foreach (string scope in new[] { "announce:write", "process:control", "diagnostics:read", "jobs:read", "regions:control", "sessions:write", "moderation:write", "grid:write", "content:read", "content:write", "estates:read", "estates:write", "diagnostics:write" })
            {
                using HttpResponseMessage made = await f.Auth.Send(HttpMethod.Post, "/v1/tokens", limited, new { label = "x", scopes = new[] { scope } });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), scope);
                Assert.That((await ApiServerFixture.ReadError(made)).Error, Is.EqualTo("scope_not_held"), scope);
            }
        }

        [Test]
        public async Task ARevokedTokenIsRefusedAtEachFamilysFirstRoute()
        {
            using ProcessFixture f = new ProcessFixture();
            foreach ((HttpMethod method, string path, string scope) in new[] { (HttpMethod.Get, "/v1/process", "diagnostics:read"), (HttpMethod.Get, "/v1/jobs", "jobs:read"), (HttpMethod.Post, "/v1/process/restart", "process:control") })
            {
                string token = await f.ServiceToken(scope);
                f.Auth.Store.Refuse[token] = TokenRefusal.Revoked;
                (HttpStatusCode status, _, _) = await f.Call(method, path, token, method == HttpMethod.Post ? new { confirm = ProcessFixture.ProcessName } : null);
                Assert.That(status, Is.EqualTo(HttpStatusCode.Unauthorized), path);
                f.Auth.Store.Refuse[token] = TokenRefusal.Expired;
                Assert.That((await f.Call(method, path, token, method == HttpMethod.Post ? new { confirm = ProcessFixture.ProcessName } : null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), path + " expired");
            }
            NothingRan(f);
        }

        [Test]
        public async Task EveryRoutesScopeIsTheSameInTheOpenApiDocumentAndTheDocs()
        {
            using ProcessFixture f = new ProcessFixture();
            IReadOnlyList<Route> routes = RoutesOf(f).Where(r => TypedGroupPatterns().Any(p => r.Pattern == p || r.Pattern.StartsWith(p + "/"))).ToList();

            using HttpResponseMessage response = await f.Auth.Http.GetAsync("/v1/openapi.json");
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            JsonElement paths = document.RootElement.GetProperty("paths");

            string docs = System.IO.File.ReadAllText(System.IO.Path.Combine(RepositoryRoot(), "docs", "admin-api.md"));

            // The scope table of the docs and the code's scopes say the same: every scope the code knows is in "## Scopes" (and none the code does not).
            string table = docs.Substring(docs.IndexOf("\n## Scopes", StringComparison.Ordinal));
            table = table.Substring(0, table.IndexOf("\n### What a login gets", StringComparison.Ordinal));
            string[] documented = table.Split('\n').Where(l => l.StartsWith("| `", StringComparison.Ordinal))
                .SelectMany(l => System.Text.RegularExpressions.Regex.Matches(l.Substring(0, l.IndexOf("|", 2, StringComparison.Ordinal)), "`([a-z]+:[a-z]+)`").Select(m => m.Groups[1].Value)).ToArray();
            Assert.That(documented, Is.EquivalentTo(AdminScopes.All), "docs/admin-api.md \"Scopes\" and the code's scopes must say the same");

            foreach (Route route in routes)
            {
                JsonElement operation = paths.GetProperty(route.Pattern).GetProperty(route.Method.ToLowerInvariant());
                JsonElement security = operation.GetProperty("security");
                Assert.That(security.GetArrayLength(), Is.EqualTo(1), route + " names one security requirement");
                Assert.That(security[0].GetProperty("bearer").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { route.Scope }), route + " in the OpenAPI document");
                string row = docs.Split('\n').FirstOrDefault(l => l.StartsWith("| `" + route.Method + " " + route.Pattern, StringComparison.Ordinal));
                Assert.That(row, Is.Not.Null, "docs/admin-api.md has no row for " + route.Method + " " + route.Pattern);
                Assert.That(row, Does.Contain("`" + route.Scope + "`"), "the row of " + route + " names its scope");
            }
        }

        private static string RepositoryRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "Halcyon.slnx")))
                dir = System.IO.Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("The repository root was not found.");
        }

        private static class UserProfileHelper
        {
            public static void GrantLimited(AuthFixture auth, string fullName, params string[] scopes)
            {
                string[] names = fullName.Split(' ');
                auth.Accounts.Grant(auth.Accounts.Add(names[0], names[1], AuthFixture.Password, 0), scopes);
            }
        }
    }
}

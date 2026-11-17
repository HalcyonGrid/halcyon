using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.ImBridge.Admin;
using Halcyon.ImBridge.Data;
using Halcyon.Security;
using Halcyon.ServiceHost.Tests.Contract;
using NUnit.Framework;

namespace Halcyon.ImBridge.Tests
{
    /// <summary>
    /// The <c>im</c> route group (brief 41 stage 1 item 9, ADR 0019): <c>GET /v1/im/links</c>, <c>GET /v1/im/links/{avatarId}</c> and <c>DELETE /v1/im/links/{avatarId}</c>, behind
    /// <c>im:read</c> and <c>im:write</c>, on a real admin API listener with tokens in memory and the link table in a fake. No token is 401, the wrong scope 403, a malformed id 400 and an
    /// unknown one 404 (brief 11's pattern), a revoke says what it did and did not do, and the audit line holds the avatar id and the token id and never a name, a handle or a body.
    /// No route creates a link.
    /// </summary>
    [TestFixture]
    public class ImAdminRoutesTests
    {
        private static readonly Guid Avatar = Guid.Parse("11111111-2222-3333-4444-555555555555");

        private FakeImStore m_store;
        private MemoryTokenStore m_tokens;
        private AdminApiServer m_server;
        private HttpClient m_http;
        private string m_reader, m_writer, m_other;
        private PrincipalDocument m_writerPrincipal;

        [SetUp]
        public async Task SetUp()
        {
            m_store = new FakeImStore(new ManualTimeProvider());
            m_tokens = new MemoryTokenStore();
            m_server = new AdminApiServer(new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" }, new[] { ImRoutes.Group(m_store) }, tokenStore: m_tokens);
            m_server.Start();
            m_http = new HttpClient { BaseAddress = new Uri(m_server.Addresses.First()), Timeout = TimeSpan.FromSeconds(10) };
            m_reader = (await Token(Scopes.ImRead)).Token;
            IssuedToken writer = await Token(Scopes.ImWrite, Scopes.ImRead);
            m_writer = writer.Token;
            m_writerPrincipal = writer.Principal;
            m_other = (await Token(Scopes.RegionsRead, Scopes.UsersRead)).Token;
        }

        [TearDown]
        public void TearDown()
        {
            m_http.Dispose();
            m_server.Dispose();
        }

        private Task<IssuedToken> Token(params string[] scopes)
        {
            return m_tokens.CreateAsync(new NewPrincipal { Kind = PrincipalKind.Service, UserId = Guid.NewGuid(), UserName = "an operator", Scopes = scopes, Label = "test" });
        }

        private async Task<HttpResponseMessage> Send(HttpMethod method, string path, string token)
        {
            using HttpRequestMessage request = new HttpRequestMessage(method, path);
            if (token != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await m_http.SendAsync(request);
        }

        private static JsonDocument Json(HttpResponseMessage response)
        {
            return JsonDocument.Parse(response.Content.ReadAsStringAsync().Result);
        }

        private static readonly (string Method, string Path, string Scope)[] Routes =
        {
            ("GET", "/v1/im/links", Scopes.ImRead),
            ("GET", "/v1/im/links/{avatarId}", Scopes.ImRead),
            ("DELETE", "/v1/im/links/{avatarId}", Scopes.ImWrite),
        };

        private static string Concrete(string path)
        {
            return path.Replace("{avatarId}", Avatar.ToString());
        }

        [Test]
        public async Task EveryRouteIsRefusedWithNoTokenAndWithAnotherScopeAndAReaderCannotRevoke()
        {
            foreach ((string method, string path, string scope) in Routes)
            {
                using (HttpResponseMessage none = await Send(new HttpMethod(method), Concrete(path), null))
                    Assert.That(none.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), method + " " + path + " with no token");
                using (HttpResponseMessage wrong = await Send(new HttpMethod(method), Concrete(path), m_other))
                    Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), method + " " + path + " without " + scope);
            }

            m_store.AddActiveLink(Avatar, "a-abc12345");
            using (HttpResponseMessage response = await Send(HttpMethod.Delete, "/v1/im/links/" + Avatar, m_reader))
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "im:read does not revoke");
            Assert.That(m_store.LinkOf(Avatar).State, Is.EqualTo(LinkState.Active), "and nothing changed");

            using HttpResponseMessage list = await Send(HttpMethod.Get, "/v1/im/links", m_reader);
            Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task NoRouteCreatesALinkAndEveryRouteIsInTheOpenApiDocumentAndTheCapabilities()
        {
            foreach (string method in new[] { "POST", "PUT", "PATCH" })
            {
                using HttpResponseMessage response = await Send(new HttpMethod(method), "/v1/im/links", m_writer);
                Assert.That((int)response.StatusCode, Is.AnyOf(404, 405), method + " creates nothing");
            }

            using (HttpResponseMessage capabilities = await Send(HttpMethod.Get, "/v1/capabilities", null))
                Assert.That(await capabilities.Content.ReadAsStringAsync(), Does.Contain("\"im\""));
            using (HttpResponseMessage openapi = await Send(HttpMethod.Get, "/v1/openapi.json", null))
            {
                string document = await openapi.Content.ReadAsStringAsync();
                Assert.That(document, Does.Contain("/v1/im/links").And.Contain("/v1/im/links/{avatarId}"));
            }
        }

        [Test]
        public async Task TheListIsAPageAtATimeInIdOrderWithANextOffsetAndAStateFilter()
        {
            Guid[] ids = Enumerable.Range(1, 5).Select(i => Guid.Parse("00000000-0000-0000-0000-00000000000" + i)).ToArray();
            for (int i = 0; i < ids.Length; i++)
                m_store.AddActiveLink(ids[i], "a-acct000" + i, i == 4 ? LinkState.Revoked : LinkState.Active);

            using (HttpResponseMessage page = await Send(HttpMethod.Get, "/v1/im/links?limit=2", m_reader))
            using (JsonDocument body = Json(page))
            {
                Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(body.RootElement.GetProperty("links").EnumerateArray().Select(e => e.GetProperty("avatarId").GetGuid()), Is.EqualTo(ids.Take(2)));
                Assert.That(body.RootElement.GetProperty("next").GetInt32(), Is.EqualTo(2));
                Assert.That(body.RootElement.GetProperty("limit").GetInt32(), Is.EqualTo(2));
            }

            using (HttpResponseMessage last = await Send(HttpMethod.Get, "/v1/im/links?limit=2&offset=4", m_reader))
            using (JsonDocument body = Json(last))
            {
                Assert.That(body.RootElement.GetProperty("links").GetArrayLength(), Is.EqualTo(1));
                Assert.That(body.RootElement.GetProperty("next").ValueKind, Is.EqualTo(JsonValueKind.Null));
            }

            using (HttpResponseMessage revoked = await Send(HttpMethod.Get, "/v1/im/links?state=revoked", m_reader))
            using (JsonDocument body = Json(revoked))
                Assert.That(body.RootElement.GetProperty("links").EnumerateArray().Select(e => e.GetProperty("state").GetString()), Is.EqualTo(new[] { "revoked" }));
        }

        [TestCase("limit=0")]
        [TestCase("limit=201")]
        [TestCase("limit=x")]
        [TestCase("offset=-1")]
        [TestCase("offset=100001")]
        [TestCase("state=banana")]
        public async Task AnInvalidPageOrStateIs400WithTheErrorShape(string query)
        {
            using HttpResponseMessage response = await Send(HttpMethod.Get, "/v1/im/links?" + query, m_reader);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            using JsonDocument body = Json(response);
            Assert.That(body.RootElement.EnumerateObject().Select(p => p.Name), Is.EqualTo(new[] { "error", "message" }));
            Assert.That(body.RootElement.GetProperty("error").GetString(), Is.EqualTo("invalid_request"));
        }

        [Test]
        public async Task OneLinkIsReadByAvatarIdWithItsStateAndTimesAndAnUnknownOneIs404AndAMalformedIdIs400()
        {
            m_store.LinksByAccount["a-abc12345"] = new ImLink(Avatar, "a-abc12345", LinkState.Active, 1700000000, 1700000100, 1700000200, 0);

            using (HttpResponseMessage found = await Send(HttpMethod.Get, "/v1/im/links/" + Avatar, m_reader))
            using (JsonDocument body = Json(found))
            {
                Assert.That(found.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(body.RootElement.GetProperty("avatarId").GetGuid(), Is.EqualTo(Avatar));
                Assert.That(body.RootElement.GetProperty("account").GetString(), Is.EqualTo("a-abc12345"), "the operator needs it to remove the account on the server");
                Assert.That(body.RootElement.GetProperty("state").GetString(), Is.EqualTo("active"));
                Assert.That(body.RootElement.GetProperty("createdAt").GetDateTimeOffset(), Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1700000000)));
                Assert.That(body.RootElement.GetProperty("activatedAt").GetDateTimeOffset(), Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1700000100)));
                Assert.That(body.RootElement.GetProperty("lastUsedAt").GetDateTimeOffset(), Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(1700000200)));
                Assert.That(body.RootElement.GetProperty("inviteExpiresAt").ValueKind, Is.EqualTo(JsonValueKind.Null), "not pending");
            }

            using (HttpResponseMessage unknown = await Send(HttpMethod.Get, "/v1/im/links/" + Guid.NewGuid(), m_reader))
            using (JsonDocument body = Json(unknown))
            {
                Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
                Assert.That(body.RootElement.GetProperty("error").GetString(), Is.EqualTo("link_not_found"));
            }

            foreach (string bad in new[] { "not-a-guid", "00000000-0000-0000-0000-000000000000", "{" + Avatar + "}", Avatar.ToString("N") })
            {
                using HttpResponseMessage response = await Send(HttpMethod.Get, "/v1/im/links/" + Uri.EscapeDataString(bad), m_reader);
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), bad);
            }
        }

        [Test]
        public async Task RevokingAnActiveLinkMakesItRevokedKeepsTheRowAndSaysWhatItDidNotDo()
        {
            m_store.AddActiveLink(Avatar, "a-abc12345");

            using HttpResponseMessage response = await Send(HttpMethod.Delete, "/v1/im/links/" + Avatar, m_writer);
            using JsonDocument body = Json(response);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.RootElement.GetProperty("avatarId").GetGuid(), Is.EqualTo(Avatar));
            Assert.That(body.RootElement.GetProperty("state").GetString(), Is.EqualTo("revoked"));
            Assert.That(body.RootElement.GetProperty("changed").GetBoolean(), Is.True);
            Assert.That(body.RootElement.GetProperty("note").GetString(), Does.Contain("phone account").And.Contain("XMPP server"), "honest about what was left to the operator");
            Assert.That(m_store.LinkOf(Avatar).State, Is.EqualTo(LinkState.Revoked), "the row stays, so the account's name is not reused");
        }

        [Test]
        public async Task RevokingARevokedLinkIsOkAndChangedFalseAndAPendingOneIsRevokedAndAnUnknownOneIs404()
        {
            m_store.AddActiveLink(Avatar, "a-abc12345", LinkState.Revoked);
            using (HttpResponseMessage again = await Send(HttpMethod.Delete, "/v1/im/links/" + Avatar, m_writer))
            using (JsonDocument body = Json(again))
            {
                Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.OK));
                Assert.That(body.RootElement.GetProperty("changed").GetBoolean(), Is.False);
                Assert.That(body.RootElement.GetProperty("state").GetString(), Is.EqualTo("revoked"));
            }

            Guid pending = Guid.NewGuid();
            m_store.AddPending(pending, "a-pending00", 4102444800);
            using (HttpResponseMessage response = await Send(HttpMethod.Delete, "/v1/im/links/" + pending, m_writer))
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(m_store.LinkOf(pending).State, Is.EqualTo(LinkState.Revoked));

            using (HttpResponseMessage unknown = await Send(HttpMethod.Delete, "/v1/im/links/" + Guid.NewGuid(), m_writer))
                Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            using (HttpResponseMessage bad = await Send(HttpMethod.Delete, "/v1/im/links/not-a-guid", m_writer))
                Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task TheAuditLineHoldsTheAvatarIdAndTheTokenIdAndNeverANameOrAHandleOrABody()
        {
            m_store.AddActiveLink(Avatar, "a-abc12345");
            using (LogCapture log = new LogCapture())
            {
                using (await Send(HttpMethod.Delete, "/v1/im/links/" + Avatar, m_writer))
                {
                }

                using (await Send(HttpMethod.Delete, "/v1/im/links/" + Guid.NewGuid(), m_writer))
                {
                }

                string[] lines = log.Text().Split('\n').Where(l => l.StartsWith("[ADMIN API]:") && l.Contains(" op im.")).ToArray();
                Assert.That(lines, Has.Length.EqualTo(2));
                Assert.That(lines[0], Does.Contain("token " + m_writerPrincipal.TokenId).And.Contain("op im.revoke").And.Contain("target " + Avatar).And.Contain("outcome revoked"));
                Assert.That(lines[1], Does.Contain("outcome refused: not found"));
                Assert.That(log.Text(), Does.Not.Contain("a-abc12345").And.Not.Contain("an operator"), "no handle, no name");
                Assert.That(log.Text(), Does.Not.Contain(m_writer), "never the token");
            }
        }

        [Test]
        public async Task ADatabaseFailureIs503WithTheErrorShapeAndNeverTheDriversText()
        {
            m_store.Down = true;

            using HttpResponseMessage response = await Send(HttpMethod.Get, "/v1/im/links", m_reader);
            string text = await response.Content.ReadAsStringAsync();

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(text, Does.Not.Contain("database is down"));
            Assert.That(JsonDocument.Parse(text).RootElement.GetProperty("error").GetString(), Is.EqualTo("unavailable"));
        }

        [Test]
        public async Task TheListIsAGoldenShape()
        {
            m_store.LinksByAccount["a-abc12345"] = new ImLink(Avatar, "a-abc12345", LinkState.Active, 1700000000, 1700000100, 1700000200, 0);
            using HttpResponseMessage list = await Send(HttpMethod.Get, "/v1/im/links", m_reader);
            GoldenJson.Assert(await list.Content.ReadAsStringAsync(), "im-links-list");
        }

        [Test]
        public async Task OneLinkIsAGoldenShape()
        {
            m_store.LinksByAccount["a-abc12345"] = new ImLink(Avatar, "a-abc12345", LinkState.Active, 1700000000, 1700000100, 1700000200, 0);
            using HttpResponseMessage one = await Send(HttpMethod.Get, "/v1/im/links/" + Avatar, m_reader);
            GoldenJson.Assert(await one.Content.ReadAsStringAsync(), "im-link");
        }

        [Test]
        public async Task ARevokeAnswerIsAGoldenShape()
        {
            m_store.AddActiveLink(Avatar, "a-abc12345");
            using HttpResponseMessage revoked = await Send(HttpMethod.Delete, "/v1/im/links/" + Avatar, m_writer);
            GoldenJson.Assert(await revoked.Content.ReadAsStringAsync(), "im-link-revoked");
        }

        // ---- the scopes and the docs hold together ------------------------------------------------------------------------------------------

        private static string RepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            return directory.FullName;
        }

        [Test]
        public void TheGroupAndTheTwoScopesAreKnownToTheApiAndTheNoEscalationRulesAndTheAdministratorTemplate()
        {
            Assert.That(AdminApiRouteGroup.Names, Does.Contain("im"));
            Assert.That(AdminScopes.All, Does.Contain("im:read").And.Contain("im:write"));
            Assert.That(AdminScopes.Grantable, Does.Contain("im:read").And.Contain("im:write"), "a service token may hold them (by someone who holds each)");
            Assert.That(AdminScopes.AccountGrantable, Does.Contain("im:read").And.Contain("im:write"));
            Assert.That(AdminScopes.Administrator, Does.Contain("im:read").And.Contain("im:write"));
            Assert.That(AdminScopes.Observer, Does.Not.Contain("im:write"), "an observer changes nothing");
            Assert.That(AdminScopes.Escalates(new[] { "im:read" }, new[] { "im:write" }), Is.EqualTo(new[] { "im:write" }), "a reader cannot hand out a writer's scope");
            Assert.That(AdminScopes.Escalates(new[] { "im:read", "im:write" }, new[] { "im:write", "im:read" }), Is.Empty);
        }

        [Test]
        public void TheDocsHaveARowForEveryRouteAndBothScopesAndTheAdministratorTemplateAndAdr0019ListsTheScopes()
        {
            string docs = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "admin-api.md"));
            foreach ((string method, string path, string scope) in Routes)
            {
                string expected = "| `" + method + " " + path.Replace("{avatarId}", "{avatarId}") + "`";
                string row = docs.Split('\n').FirstOrDefault(l => l.StartsWith(expected) || l.StartsWith("| `" + method + " " + path + "["));
                Assert.That(row, Is.Not.Null, "docs/admin-api.md has no row for " + method + " " + path);
                Assert.That(row, Does.Contain("`" + scope + "`"), "the row of " + method + " " + path + " names its scope");
            }

            Assert.That(docs, Does.Contain("| `im:read`, `im:write` |"), "the scopes table");
            string administrator = docs.Split('\n').First(l => l.StartsWith("| `administrator` |"));
            Assert.That(administrator, Does.Contain("`im:read`").And.Contain("`im:write`"));
            string adr = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "adr", "0019-one-admin-api-opaque-tokens.md"));
            Assert.That(adr, Does.Contain("im:read").And.Contain("im:write"));
        }
    }
}

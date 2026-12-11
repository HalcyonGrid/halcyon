using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Grid;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// <c>DELETE /v1/users/{id}/web-sessions</c> (ADR 0051 decisions 10.5 and 14, brief 123 item C4 stage 1; <c>sessions:write</c>): ends every browser session of an account, as an operator does when a resident says a browser is
    /// not theirs. The answer says how many ended; the audit line names the account's id and nothing else; a store that fails is a <c>503</c> with nothing of the failure.
    /// </summary>
    [TestFixture]
    public sealed class WebSessionRouteTests
    {
        private sealed class Fixture : IDisposable
        {
            public readonly AuthFixture Auth;
            public Exception Fails;
            public int Ended = 3;
            public readonly List<Guid> Asked = new List<Guid>();

            public Fixture()
            {
                AdminApiRouteGroup group = new AdminApiRouteGroup("users", g => WebSessionRoutes.Map(g, user =>
                {
                    Asked.Add(user);
                    if (Fails != null)
                        throw Fails;
                    return Ended;
                }));
                Auth = new AuthFixture(null, moreGroups: new[] { group });
            }

            public async Task<string> Token(params string[] scopes)
            {
                string admin = await Auth.TokenFor("Grid Owner");
                using HttpResponseMessage made = await Auth.Send(HttpMethod.Post, "/v1/tokens", admin, new { label = "test", scopes });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
                return JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString();
            }

            public async Task<(HttpStatusCode Status, JsonElement Body)> Delete(string path, string token)
            {
                using HttpRequestMessage request = AuthFixture.With(HttpMethod.Delete, path, token, null);
                using HttpResponseMessage response = await Auth.Http.SendAsync(request);
                string text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
            }

            public void Dispose()
            {
                Auth.Dispose();
            }
        }

        [Test]
        public async Task TheRouteEndsTheAccountsBrowsersAndSaysHowManyEnded()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("sessions:write");
            Guid user = Guid.NewGuid();

            (HttpStatusCode status, JsonElement body) = await f.Delete("/v1/users/" + user + "/web-sessions", writer);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("ended").GetInt32(), Is.EqualTo(3));
            Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "ended" }));
            Assert.That(f.Asked, Is.EqualTo(new[] { user }));
        }

        [Test]
        public async Task AnAccountWithNoBrowserSessionIsAnswerZeroNotAnError()
        {
            using Fixture f = new Fixture();
            f.Ended = 0;

            (HttpStatusCode status, JsonElement body) = await f.Delete("/v1/users/" + Guid.NewGuid() + "/web-sessions", await f.Token("sessions:write"));

            Assert.That((status, body.GetProperty("ended").GetInt32()), Is.EqualTo((HttpStatusCode.OK, 0)));
        }

        [TestCase("not-a-guid")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        public async Task AnIdThatIsNotAnAccountIdIs400AndNothingIsAsked(string id)
        {
            using Fixture f = new Fixture();

            (HttpStatusCode status, _) = await f.Delete("/v1/users/" + id + "/web-sessions", await f.Token("sessions:write"));

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.Asked, Is.Empty);
        }

        [Test]
        public async Task OnlySessionsWriteOpensItAndNoScopeButThatOneDoes()
        {
            using Fixture f = new Fixture();
            string path = "/v1/users/" + Guid.NewGuid() + "/web-sessions";
            string allButOne = await f.Token(Halcyon.Security.AdminScopes.Grantable.Where(s => s != "sessions:write").ToArray());

            Assert.That((await f.Delete(path, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Delete(path, allButOne)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(f.Asked, Is.Empty);
            Assert.That((await f.Delete(path, await f.Token("sessions:write"))).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task AStoreThatFailsIs503AndTheAnswerHasNothingOfTheFailure()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("sessions:write");
            f.Fails = new InvalidOperationException("Server=cache;Password=hunter2");

            (HttpStatusCode status, JsonElement body) = await f.Delete("/v1/users/" + Guid.NewGuid() + "/web-sessions", writer);

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body.GetRawText(), Does.Not.Contain("hunter2"));
        }

        [Test]
        public async Task TheAuditLineNamesTheRouteAndTheAccountsIdAndNoTokenAndNoSession()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("sessions:write");
            Guid user = Guid.NewGuid();

            using LogCapture log = new LogCapture();
            await f.Delete("/v1/users/" + user + "/web-sessions", writer);

            string audit = String.Join("\n", log.Lines.Where(l => l.Contains("sessions.web-end")));
            Assert.That(audit, Does.Contain("sessions.web-end").And.Contain("userserver").And.Contain(user.ToString()));
            Assert.That(audit, Does.Not.Contain(writer));
        }
    }
}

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
    /// <c>GET /v1/users/{id}/terms</c> (ADR 0051 decisions 8 and 14, brief 123 item C2; <c>users:read</c>): the version the grid asks for now, whether the account accepted it, and every version it accepted with the time and how
    /// (sign-up, login or the account page), newest first. Nothing else of the account: an operator reads this to answer "did this resident agree, and to what".
    /// </summary>
    [TestFixture]
    public sealed class UserTermsRouteTests
    {
        private static readonly Guid Alice = Guid.Parse("6f1c2b0a-3d4e-4f5a-8b6c-7d8e9f0a1b2c");

        private sealed class Fixture : IDisposable
        {
            public readonly AuthFixture Auth;
            public Exception Fails;
            public int Reads;
            public readonly List<Guid> Asked = new List<Guid>();

            public Fixture()
            {
                AdminApiRouteGroup group = new AdminApiRouteGroup("users", g => UserTermsRoutes.Map(g, user =>
                {
                    Reads++;
                    Asked.Add(user);
                    if (Fails != null)
                        throw Fails;
                    if (user != Alice)
                        return null;
                    return new UserTermsModel("2027-01-01", false, new[]
                    {
                        new TermsAcceptanceModel("2026-12-09", new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero), "sign-up"),
                    });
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

            public async Task<(HttpStatusCode Status, JsonElement Body)> Get(string path, string token)
            {
                using HttpRequestMessage request = AuthFixture.With(HttpMethod.Get, path, token, null);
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
        public async Task AnAccountsTermsAreItsCurrentVersionWhetherItAcceptedAndItsHistory()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("users:read");

            (HttpStatusCode status, JsonElement body) = await f.Get("/v1/users/" + Alice + "/terms", reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("version").GetString(), Is.EqualTo("2027-01-01"));
            Assert.That(body.GetProperty("acceptedCurrent").GetBoolean(), Is.False);
            JsonElement first = body.GetProperty("accepted")[0];
            Assert.That((first.GetProperty("version").GetString(), first.GetProperty("via").GetString()), Is.EqualTo(("2026-12-09", "sign-up")));
            Assert.That(first.GetProperty("accepted").GetDateTimeOffset(), Is.EqualTo(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero)));
            Assert.That(body.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "version", "acceptedCurrent", "accepted" }), "nothing else of the account");
        }

        [Test]
        public async Task AnAccountThatIsNotThereIs404UserNotFound()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("users:read");

            (HttpStatusCode status, JsonElement body) = await f.Get("/v1/users/" + Guid.NewGuid() + "/terms", reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("user_not_found"));
        }

        [TestCase("not-a-guid")]
        [TestCase("00000000-0000-0000-0000-000000000000")]
        public async Task AnIdThatIsNotAnAccountIdIs400AndNothingIsRead(string id)
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("users:read");

            (HttpStatusCode status, _) = await f.Get("/v1/users/" + id + "/terms", reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.Reads, Is.EqualTo(0));
        }

        [Test]
        public async Task OnlyUsersReadOpensItAndNoScopeButThatOneDoes()
        {
            using Fixture f = new Fixture();
            string path = "/v1/users/" + Alice + "/terms";
            string allButOne = await f.Token(Halcyon.Security.AdminScopes.Grantable.Where(s => s != "users:read").ToArray());

            Assert.That((await f.Get(path, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That((await f.Get(path, allButOne)).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(f.Reads, Is.EqualTo(0));
            Assert.That((await f.Get(path, await f.Token("users:read"))).Status, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task AStoreThatFailsIs503AndTheAnswerHasNothingOfTheFailure()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("users:read");
            f.Fails = new InvalidOperationException("Server=db;Password=hunter2");

            (HttpStatusCode status, JsonElement body) = await f.Get("/v1/users/" + Alice + "/terms", reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body.GetRawText(), Does.Not.Contain("hunter2"));
        }
    }
}

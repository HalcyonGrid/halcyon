using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.SignUp;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using Halcyon.Testing;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The <c>sign-up</c> routes of the invitation codes (ADR 0051 decisions 5 and 14, brief 123 item C1 stage 3, owner 2026-12-08): make (the code is in the answer once and never in a list, a log or an audit line), list (labels
    /// and counts), revoke one code, clear one ended code, and the two bulk actions by a filter (<c>retire</c> and <c>clear</c>, each answering what it did). The scopes <c>signup:read</c> and <c>signup:write</c> are one each per
    /// route; <c>administrator</c> holds both and <c>observer</c> the first. The store is in memory here (its SQL is tested against MySQL).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class SignUpInviteRouteTests
    {
        private sealed class Fixture : IDisposable
        {
            public readonly AuthFixture Auth;
            public readonly MemoryInviteStore Store = new MemoryInviteStore { Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };

            public Fixture()
            {
                Auth = new AuthFixture(null, moreGroups: new[] { SignUpRoutes.Group(Store) });
            }

            public async Task<string> Token(params string[] scopes)
            {
                string admin = await Auth.TokenFor("Grid Owner");
                using HttpResponseMessage made = await Auth.Send(HttpMethod.Post, "/v1/tokens", admin, new { label = "test", scopes });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
                return JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString();
            }

            public async Task<(HttpStatusCode Status, JsonElement Body, string Text)> Call(HttpMethod method, string path, string token, object json = null, string idempotencyKey = null)
            {
                using HttpRequestMessage request = AuthFixture.With(method, path, token, json);
                if (idempotencyKey != null)
                    request.Headers.Add("Idempotency-Key", idempotencyKey);
                using HttpResponseMessage response = await Auth.Http.SendAsync(request);
                string text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), text);
            }

            public async Task<string> MakeOne(string writer, object body = null)
            {
                (HttpStatusCode status, JsonElement made, _) = await Call(HttpMethod.Post, "/v1/sign-up/invites", writer, body ?? new { });
                Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
                return made.GetProperty("id").GetString();
            }

            public void Dispose()
            {
                Auth.Dispose();
            }
        }

        // The scopes

        [Test]
        public void TheTwoScopesExistAndAdministratorHoldsBothAndObserverTheReadOnly()
        {
            Assert.That(AdminScopes.All, Does.Contain("signup:read").And.Contain("signup:write"));
            Assert.That(AdminScopes.Grantable, Does.Contain("signup:read").And.Contain("signup:write"));
            Assert.That(AdminScopes.Administrator, Does.Contain("signup:read").And.Contain("signup:write"));
            Assert.That(AdminScopes.Observer, Does.Contain("signup:read").And.Not.Contain("signup:write"));
        }

        // Making

        [Test]
        public async Task ACodeIsMadeWithOneUseAndOneWeekAndIsInTheAnswerOnce()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");

            (HttpStatusCode status, JsonElement body, string text) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { label = "launch" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            string code = body.GetProperty("code").GetString();
            Assert.That(code, Does.Match("^[0-9A-Z]{5}(-[0-9A-Z]{5}){3}$"));
            Assert.That((body.GetProperty("label").GetString(), body.GetProperty("maxUses").GetInt32()), Is.EqualTo(("launch", 1)));
            Assert.That(body.GetProperty("expires").GetDateTimeOffset() - body.GetProperty("created").GetDateTimeOffset(), Is.EqualTo(TimeSpan.FromDays(7)).Within(TimeSpan.FromSeconds(2)));
            InviteRow row = f.Store.List(new InviteFilter(InviteStateFilter.All), 10, null).Items.Single();
            Assert.That((row.MaxUses, row.Label, row.State), Is.EqualTo(((int?)1, "launch", InviteState.Live)));
            Assert.That(f.Store.Everything(), Does.Not.Contain(code.Replace("-", String.Empty)));
        }

        [Test]
        public async Task TheOwnersChoicesAreHonouredAnyNumberOfUsesOrUnlimitedAnyLifetimeOrNone()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");

            (_, JsonElement five, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { maxUses = 5, lifetimeHours = 1 });
            (_, JsonElement group, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { unlimited = true, noExpiry = true });
            (_, JsonElement longLived, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { lifetimeHours = 24 * 365 * 10 });

            Assert.That(five.GetProperty("maxUses").GetInt32(), Is.EqualTo(5));
            Assert.That(five.GetProperty("expires").GetDateTimeOffset() - five.GetProperty("created").GetDateTimeOffset(), Is.EqualTo(TimeSpan.FromHours(1)).Within(TimeSpan.FromSeconds(2)));
            Assert.That(group.GetProperty("maxUses").ValueKind, Is.EqualTo(JsonValueKind.Null), "unlimited");
            Assert.That(group.GetProperty("expires").ValueKind, Is.EqualTo(JsonValueKind.Null), "no end");
            Assert.That(longLived.GetProperty("expires").GetDateTimeOffset() - longLived.GetProperty("created").GetDateTimeOffset(), Is.EqualTo(TimeSpan.FromDays(3650)).Within(TimeSpan.FromSeconds(2)));
        }

        [Test]
        public async Task ACodeForANameIsMadeWithTheNameAsAnAccountWouldHaveIt()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");

            (_, JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { forFirst = "Alice", forLast = "Jones" });

            Assert.That((body.GetProperty("forFirst").GetString(), body.GetProperty("forLast").GetString()), Is.EqualTo(("Alice", "Jones")));
        }

        [TestCase("{\"maxUses\":0}")]
        [TestCase("{\"maxUses\":-2}")]
        [TestCase("{\"maxUses\":3,\"unlimited\":true}")]
        [TestCase("{\"lifetimeHours\":0}")]
        [TestCase("{\"lifetimeHours\":2,\"noExpiry\":true}")]
        [TestCase("{\"label\":\"a\\nb\"}")]
        [TestCase("{\"forFirst\":\"A B\"}")]
        [TestCase("{\"forLast\":\"Jones\"}")]
        [TestCase("{\"maxUses\":\"many\"}")]
        public async Task ABadRequestIsRefusedAndStoresNothing(string raw)
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            using HttpRequestMessage request = AuthFixture.With(HttpMethod.Post, "/v1/sign-up/invites", writer, null);
            request.Content = new StringContent(raw, System.Text.Encoding.UTF8, "application/json");

            using HttpResponseMessage response = await f.Auth.Http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), raw);
            Assert.That(f.Store.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task MakingIsNeverReplayedSoACodeIsNeverKeptInTheIdempotencyRecord()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");

            (_, JsonElement first, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { }, idempotencyKey: "same-key-0001");
            (_, JsonElement second, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { }, idempotencyKey: "same-key-0001");

            Assert.That(f.Store.Count, Is.EqualTo(2), "the key is not honoured: a replay would keep the code in the store of answers");
            Assert.That(first.GetProperty("code").GetString(), Is.Not.EqualTo(second.GetProperty("code").GetString()));
        }

        [Test]
        public async Task TheAuditLineNamesTheOperationAndNeverTheCodeTheLabelOrTheToken()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");

            using LogCapture log = new LogCapture();
            (_, JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { label = "secret-label-marker", forFirst = "Marker", forLast = "Person" });
            string code = body.GetProperty("code").GetString();
            await f.Call(HttpMethod.Delete, "/v1/sign-up/invites/" + body.GetProperty("id").GetString(), writer);

            string all = String.Join("\n", log.Lines);
            string audit = String.Join("\n", log.Lines.Where(l => l.Contains("sign-up.invite")));
            Assert.That(audit, Does.Contain("sign-up.invite.make").And.Contain("sign-up.invite.revoke"));
            Assert.That(audit, Does.Contain(body.GetProperty("id").GetString()), "the id of the code");
            Assert.That(all, Does.Not.Contain(code).And.Not.Contain(code.Replace("-", String.Empty)));
            Assert.That(all, Does.Not.Contain("secret-label-marker").And.Not.Contain("Marker").And.Not.Contain(writer));
        }

        // The list: labels and counts

        [Test]
        public async Task TheListShowsLabelsAndCountsAndNeverACodeOrAHash()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            string reader = await f.Token("signup:read");
            (_, JsonElement made, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { label = "friends", maxUses = 5 });
            string code = made.GetProperty("code").GetString();

            (HttpStatusCode status, JsonElement body, string text) = await f.Call(HttpMethod.Get, "/v1/sign-up/invites", reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            JsonElement only = body.GetProperty("invites").EnumerateArray().Single();
            Assert.That((only.GetProperty("label").GetString(), only.GetProperty("maxUses").GetInt32(), only.GetProperty("uses").GetInt32(), only.GetProperty("state").GetString()), Is.EqualTo(("friends", 5, 0, "live")));
            Assert.That(only.GetProperty("id").GetString(), Is.EqualTo(made.GetProperty("id").GetString()));
            Assert.That(only.TryGetProperty("code", out _), Is.False);
            Assert.That(text, Does.Not.Contain(code).And.Not.Contain(code.Replace("-", String.Empty)).And.Not.Contain(InviteCodes.Hash(code.Replace("-", String.Empty))));
            Assert.That(text.ToLowerInvariant(), Does.Not.Contain("hash"));
        }

        [Test]
        public async Task TheListIsFilteredByStateAndMakerAndTimeAndPages()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            string reader = await f.Token("signup:read");
            string one = await f.MakeOne(writer);
            string two = await f.MakeOne(writer);
            await f.MakeOne(writer);
            await f.Call(HttpMethod.Delete, "/v1/sign-up/invites/" + one, writer);

            (_, JsonElement revoked, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/invites?state=revoked", reader);
            (_, JsonElement live, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/invites?state=live", reader);
            (_, JsonElement none, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/invites?createdBy=" + Guid.NewGuid(), reader);
            (_, JsonElement before, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/invites?createdBefore=2001-01-01T00:00:00Z", reader);
            (_, JsonElement page, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/invites?limit=2", reader);

            Assert.That(revoked.GetProperty("invites").GetArrayLength(), Is.EqualTo(1));
            Assert.That(live.GetProperty("invites").GetArrayLength(), Is.EqualTo(2));
            Assert.That(none.GetProperty("invites").GetArrayLength(), Is.EqualTo(0));
            Assert.That(before.GetProperty("invites").GetArrayLength(), Is.EqualTo(0));
            Assert.That(page.GetProperty("invites").GetArrayLength(), Is.EqualTo(2));
            string next = page.GetProperty("next").GetString();
            Assert.That(next, Is.Not.Null.And.Not.Empty);
            (_, JsonElement rest, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/invites?limit=2&cursor=" + Uri.EscapeDataString(next), reader);
            Assert.That(rest.GetProperty("invites").GetArrayLength(), Is.EqualTo(1));
            Assert.That(rest.GetProperty("next").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(two, Is.Not.Null);
        }

        [TestCase("?state=nonsense")]
        [TestCase("?limit=0")]
        [TestCase("?limit=1000")]
        [TestCase("?createdBy=not-a-guid")]
        [TestCase("?createdBefore=yesterday")]
        public async Task ABadFilterOnTheListIsRefused(string query)
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("signup:read");

            Assert.That((await f.Call(HttpMethod.Get, "/v1/sign-up/invites" + query, reader)).Status, Is.EqualTo(HttpStatusCode.BadRequest), query);
        }

        // One code

        [Test]
        public async Task OneCodeIsRevokedByItsIdOnceAndAnUnknownOrEndedOneIsSaidSo()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            string id = await f.MakeOne(writer);

            (HttpStatusCode status, JsonElement body, _) = await f.Call(HttpMethod.Delete, "/v1/sign-up/invites/" + id, writer);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((body.GetProperty("id").GetString(), body.GetProperty("state").GetString()), Is.EqualTo((id, "revoked")));
            Assert.That(f.Store.Find(Guid.Parse(id)).State, Is.EqualTo(InviteState.Revoked));
            (HttpStatusCode again, JsonElement ended, _) = await f.Call(HttpMethod.Delete, "/v1/sign-up/invites/" + id, writer);
            Assert.That((again, ended.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "invite_ended")));
            (HttpStatusCode missing, JsonElement notFound, _) = await f.Call(HttpMethod.Delete, "/v1/sign-up/invites/" + Guid.NewGuid(), writer);
            Assert.That((missing, notFound.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.NotFound, "invite_not_found")));
            Assert.That((await f.Call(HttpMethod.Delete, "/v1/sign-up/invites/not-an-id", writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task OneEndedCodeIsClearedByItsIdWithItsUsesAndAUsableOneIsNot()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            string live = await f.MakeOne(writer);
            string ended = await f.MakeOne(writer);
            await f.Call(HttpMethod.Delete, "/v1/sign-up/invites/" + ended, writer);
            f.Store.RecordUse(Guid.Parse(ended), Guid.NewGuid());

            (HttpStatusCode refused, JsonElement usable, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites/" + live + "/clear", writer);
            (HttpStatusCode status, JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites/" + ended + "/clear", writer);

            Assert.That((refused, usable.GetProperty("error").GetString()), Is.EqualTo((HttpStatusCode.Conflict, "invite_usable")));
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That((body.GetProperty("id").GetString(), body.GetProperty("cleared").GetBoolean()), Is.EqualTo((ended, true)));
            Assert.That(f.Store.Find(Guid.Parse(ended)), Is.Null);
            Assert.That(f.Store.Uses, Is.Empty);
            Assert.That(f.Store.Find(Guid.Parse(live)), Is.Not.Null);
            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/invites/" + ended + "/clear", writer)).Status, Is.EqualTo(HttpStatusCode.NotFound));
        }

        // In bulk

        private static async Task<(string Live, string Partly, string UsedUp, string Expired, string Revoked)> OneOfEach(Fixture f, string writer)
        {
            string live = await f.MakeOne(writer, new { maxUses = 5 });
            string partly = await f.MakeOne(writer, new { maxUses = 5 });
            string usedUp = await f.MakeOne(writer);
            string expired = await f.MakeOne(writer);
            string revoked = await f.MakeOne(writer);
            f.Store.TakeUse(Guid.Parse(partly), Guid.NewGuid());
            f.Store.TakeUse(Guid.Parse(usedUp), Guid.NewGuid());
            await f.Call(HttpMethod.Delete, "/v1/sign-up/invites/" + revoked, writer);
            f.Store.Expire(Guid.Parse(expired));
            return (live, partly, usedUp, expired, revoked);
        }

        [Test]
        public async Task RetireStopsEveryChosenCodeThatCanStillBeUsedAndAnswersWhatItDid()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (string live, string partly, string usedUp, string expired, string revoked) = await OneOfEach(f, writer);

            (HttpStatusCode status, JsonElement body, string text) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites/retire", writer, new { state = "all" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            Assert.That(body.GetProperty("retired").GetInt32(), Is.EqualTo(2), "the live one and the partly used one");
            Assert.That(f.Store.Find(Guid.Parse(live)).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(f.Store.Find(Guid.Parse(partly)).State, Is.EqualTo(InviteState.Revoked));
            Assert.That(f.Store.Find(Guid.Parse(usedUp)).State, Is.EqualTo(InviteState.UsedUp));
            Assert.That(f.Store.Find(Guid.Parse(expired)).State, Is.EqualTo(InviteState.Expired));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/invites/retire", writer, new { state = "all" })).Body.GetProperty("retired").GetInt32(), Is.EqualTo(0));
            Assert.That(revoked, Is.Not.Null);
        }

        [Test]
        public async Task RetireByStateByMakerAndByTimeChoosesOnlyWhatTheFilterNames()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (string live, string partly, _, _, _) = await OneOfEach(f, writer);

            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/invites/retire", writer, new { state = "partly_used" })).Body.GetProperty("retired").GetInt32(), Is.EqualTo(1));
            Assert.That(f.Store.Find(Guid.Parse(live)).State, Is.EqualTo(InviteState.Live));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/invites/retire", writer, new { state = "all", createdBy = Guid.NewGuid() })).Body.GetProperty("retired").GetInt32(), Is.EqualTo(0));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/invites/retire", writer, new { state = "all", createdBefore = "2001-01-01T00:00:00Z" })).Body.GetProperty("retired").GetInt32(), Is.EqualTo(0));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/invites/retire", writer, new { state = "live", createdBefore = DateTimeOffset.UtcNow.AddHours(1) })).Body.GetProperty("retired").GetInt32(), Is.EqualTo(1));
            Assert.That(f.Store.Find(Guid.Parse(partly)).State, Is.EqualTo(InviteState.Revoked));
        }

        [Test]
        public async Task ClearDeletesTheChosenCodesThatCanNoLongerBeUsedWithTheirUsesAndCountsBoth()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (string live, string partly, string usedUp, string expired, string revoked) = await OneOfEach(f, writer);

            (HttpStatusCode status, JsonElement body, string text) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites/clear", writer, new { state = "all" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            Assert.That((body.GetProperty("cleared").GetInt32(), body.GetProperty("usesRemoved").GetInt32()), Is.EqualTo((3, 1)), "the used-up, the expired and the revoked, and the use record of the used-up one");
            Assert.That(f.Store.Find(Guid.Parse(usedUp)), Is.Null);
            Assert.That(f.Store.Find(Guid.Parse(expired)), Is.Null);
            Assert.That(f.Store.Find(Guid.Parse(revoked)), Is.Null);
            Assert.That(f.Store.Find(Guid.Parse(live)), Is.Not.Null);
            Assert.That(f.Store.Find(Guid.Parse(partly)), Is.Not.Null, "a partly used code can be used: never cleared");
        }

        [TestCase("live")]
        [TestCase("partly_used")]
        public async Task ClearingAStateThatCanBeUsedClearsNothing(string state)
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            await OneOfEach(f, writer);

            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/invites/clear", writer, new { state })).Body.GetProperty("cleared").GetInt32(), Is.EqualTo(0));
            Assert.That(f.Store.Count, Is.EqualTo(5));
        }

        [TestCase("{}")]
        [TestCase("{\"state\":\"nonsense\"}")]
        [TestCase("{\"state\":\"\"}")]
        [TestCase("{\"state\":\"all\",\"createdBy\":\"not-a-guid\"}")]
        public async Task ABulkActionNeedsAStateToBeNamedSoNoOneClearsEverythingByForgettingTheFilter(string raw)
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            await OneOfEach(f, writer);
            foreach (string path in new[] { "/v1/sign-up/invites/retire", "/v1/sign-up/invites/clear" })
            {
                using HttpRequestMessage request = AuthFixture.With(HttpMethod.Post, path, writer, null);
                request.Content = new StringContent(raw, System.Text.Encoding.UTF8, "application/json");
                using HttpResponseMessage response = await f.Auth.Http.SendAsync(request);

                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), path + " " + raw);
            }

            Assert.That(f.Store.Count, Is.EqualTo(5));
            Assert.That(f.Store.List(new InviteFilter(InviteStateFilter.Live), 10, null).Items.Count, Is.EqualTo(1), "nothing was retired");
        }

        [Test]
        public async Task AStoreThatCannotAnswerIs503AndQuotesNothing()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            f.Store.Fails = new InvalidOperationException("secret-connection-detail");

            (HttpStatusCode status, JsonElement body, string text) = await f.Call(HttpMethod.Post, "/v1/sign-up/invites", writer, new { });

            Assert.That(status, Is.AnyOf(HttpStatusCode.ServiceUnavailable, HttpStatusCode.InternalServerError));
            Assert.That(text, Does.Not.Contain("secret-connection-detail"));
            Assert.That(body.ValueKind, Is.Not.EqualTo(JsonValueKind.Undefined));
        }

        // The scope of every route

        private static List<(string Method, string Pattern, string Scope)> RoutesOf(Fixture f)
        {
            List<(string, string, string)> routes = new List<(string, string, string)>();
            foreach (Microsoft.AspNetCore.Routing.RouteEndpoint endpoint in f.Auth.Api.Server.RouteEndpoints)
            {
                Halcyon.AdminApi.Auth.AccessRule rule = endpoint.Metadata.GetMetadata<Halcyon.AdminApi.Auth.AccessRule>();
                string pattern = endpoint.RoutePattern.RawText.TrimEnd('/');
                if (rule == null || rule.Anonymous || rule.Scope == null || !pattern.StartsWith("/v1/sign-up"))
                    continue;
                foreach (string method in endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods)
                    routes.Add((method, pattern, rule.Scope));
            }
            return routes;
        }

        [Test]
        public async Task EveryRouteRequiresExactlyItsScopeAndNothingChangesWithAnyOther()
        {
            using Fixture f = new Fixture();
            List<(string Method, string Pattern, string Scope)> routes = RoutesOf(f);
            Assert.That(routes.Select(r => r.Method + " " + r.Pattern + " " + r.Scope), Is.EquivalentTo(new[]
            {
                "POST /v1/sign-up/invites signup:write",
                "GET /v1/sign-up/invites signup:read",
                "DELETE /v1/sign-up/invites/{id} signup:write",
                "POST /v1/sign-up/invites/{id}/clear signup:write",
                "POST /v1/sign-up/invites/retire signup:write",
                "POST /v1/sign-up/invites/clear signup:write",
            }));
            string writer = await f.Token("signup:write");
            await OneOfEach(f, writer);
            string before = f.Store.Everything();

            foreach ((string method, string pattern, string scope) in routes)
            {
                string path = pattern.Replace("{id}", Guid.NewGuid().ToString());
                HttpMethod http = new HttpMethod(method);
                object body = method == "GET" ? null : new { state = "all" };
                string where = method + " " + pattern + " (" + scope + ")";

                Assert.That((await f.Call(http, path, null, body)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), where + ", no token");
                string allButOne = await f.Token(AdminScopes.Grantable.Where(s => s != scope).ToArray());
                Assert.That((await f.Call(http, path, allButOne, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), where + ", every scope but its own");
                Assert.That(f.Store.Everything(), Is.EqualTo(before), where + ": a refused request changed nothing");
                string observer = await f.Token(AdminScopes.Observer.Where(s => s != AdminScopes.AuthLogin).ToArray());
                if (scope == "signup:write")
                    Assert.That((await f.Call(http, path, observer, body)).Status, Is.EqualTo(HttpStatusCode.Forbidden), where + ", an observer");
                else
                    Assert.That((await f.Call(http, path, observer, body)).Status, Is.EqualTo(HttpStatusCode.OK), where + ", an observer may read");
            }
        }
    }
}

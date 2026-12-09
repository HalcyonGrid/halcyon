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
    /// The <c>sign-up</c> routes of the approval queue (ADR 0051 decisions 6 and 14, brief 123 item C1 stage 4): list the applications by state and read one (<c>signup:read</c>; the name, the note, the time and the state, never a
    /// code or a hash), approve and reject (<c>signup:write</c>; approving turns the application's code into an invitation for that one name through the one way a code is made, and is safe to do twice). The audit line names the
    /// operation and the application's id, never the name or the note. The stores are in memory here (the SQL is tested against MySQL).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class SignUpApplicationRouteTests
    {
        private sealed class Fixture : IDisposable
        {
            public readonly AuthFixture Auth;
            public readonly MemoryInviteStore Invites = new MemoryInviteStore { Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            public readonly MemoryApplicationStore Applications = new MemoryApplicationStore { Now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };

            public Fixture(int days = 14)
            {
                Auth = new AuthFixture(null, moreGroups: new[] { SignUpRoutes.Group(Invites, Applications, days) });
            }

            public async Task<string> Token(params string[] scopes)
            {
                string admin = await Auth.TokenFor("Grid Owner");
                using HttpResponseMessage made = await Auth.Send(HttpMethod.Post, "/v1/tokens", admin, new { label = "test", scopes });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
                return JsonDocument.Parse(await made.Content.ReadAsStringAsync()).RootElement.GetProperty("token").GetString();
            }

            public async Task<(HttpStatusCode Status, JsonElement Body, string Text)> Call(HttpMethod method, string path, string token, object json = null)
            {
                using HttpRequestMessage request = AuthFixture.With(method, path, token, json);
                using HttpResponseMessage response = await Auth.Http.SendAsync(request);
                string text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), text);
            }

            /// <summary>An application made as the account service makes one; returns its id and its code.</summary>
            public (Guid Id, string Code) Apply(string first = "Alice", string last = "Jones", string note = "Please.", long? applied = null)
            {
                Guid id = Guid.NewGuid();
                string code = InviteCodes.Generate();
                InviteCodes.TryNormalise(code, out string normalised);
                long was = Applications.Now;
                if (applied != null)
                    Applications.Now = applied.Value;
                Assert.That(Applications.Apply(new NewApplication(id, InviteCodes.Hash(normalised), first, last, "a-" + first, "b-" + first, note, 14 * 86400), 500), Is.EqualTo(ApplicationApplyResult.Stored));
                Applications.Now = was;
                return (id, code);
            }

            public void Dispose()
            {
                Auth.Dispose();
            }
        }

        private static string Hash(string code)
        {
            InviteCodes.TryNormalise(code, out string normalised);
            return InviteCodes.Hash(normalised);
        }

        // The list

        [Test]
        public async Task TheListShowsTheNameTheNoteTheTimeAndTheStateAndNeverACodeOrAHash()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("signup:read");
            (Guid id, string code) = f.Apply("Alice", "Jones", "Please let me in.");

            (HttpStatusCode status, JsonElement body, string text) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications", reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            JsonElement only = body.GetProperty("applications").EnumerateArray().Single();
            Assert.That(only.GetProperty("id").GetString(), Is.EqualTo(id.ToString("D")));
            Assert.That((only.GetProperty("firstName").GetString(), only.GetProperty("lastName").GetString(), only.GetProperty("note").GetString(), only.GetProperty("state").GetString()),
                Is.EqualTo(("Alice", "Jones", "Please let me in.", "waiting")));
            Assert.That(only.GetProperty("applied").GetDateTimeOffset(), Is.Not.Null);
            Assert.That(only.GetProperty("expires").GetDateTimeOffset() - only.GetProperty("applied").GetDateTimeOffset(), Is.EqualTo(TimeSpan.FromDays(14)));
            Assert.That(text, Does.Not.Contain(code).And.Not.Contain(code.Replace("-", "")).And.Not.Contain(Hash(code)));
            Assert.That(text.ToLowerInvariant(), Does.Not.Contain("hash").And.Not.Contain("\"code\""));
        }

        [Test]
        public async Task ASingleNameIsShownWithAnEmptyLastName()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("signup:read");
            f.Apply("Zoe", "Resident");

            (_, JsonElement body, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications", reader);

            Assert.That(body.GetProperty("applications").EnumerateArray().Single().GetProperty("lastName").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [Test]
        public async Task TheListIsOldestFirstFilteredByStateAndPaged()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("signup:read");
            long now = f.Applications.Now;
            (Guid a, _) = f.Apply("Alice", applied: now - 300);
            (Guid b, _) = f.Apply("Bob", applied: now - 200);
            (Guid c, _) = f.Apply("Carol", applied: now - 100);
            ApplicationDecisions.Reject(f.Applications, f.Invites, b, Guid.NewGuid());

            (_, JsonElement waiting, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications?state=waiting", reader);
            (_, JsonElement rejected, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications?state=rejected", reader);
            (_, JsonElement everything, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications", reader);
            (_, JsonElement page1, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications?limit=2", reader);
            string next = page1.GetProperty("next").GetString();
            (_, JsonElement page2, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications?limit=2&cursor=" + next, reader);

            Assert.That(waiting.GetProperty("applications").EnumerateArray().Select(x => x.GetProperty("id").GetString()), Is.EqualTo(new[] { a.ToString("D"), c.ToString("D") }));
            Assert.That(rejected.GetProperty("applications").EnumerateArray().Select(x => x.GetProperty("id").GetString()), Is.EqualTo(new[] { b.ToString("D") }));
            Assert.That(everything.GetProperty("applications").GetArrayLength(), Is.EqualTo(3));
            Assert.That(page1.GetProperty("applications").GetArrayLength(), Is.EqualTo(2));
            Assert.That(page2.GetProperty("applications").EnumerateArray().Single().GetProperty("id").GetString(), Is.EqualTo(c.ToString("D")));
            Assert.That(page2.GetProperty("next").ValueKind, Is.EqualTo(JsonValueKind.Null));
        }

        [TestCase("?state=maybe")]
        [TestCase("?limit=0")]
        [TestCase("?limit=100000")]
        [TestCase("?cursor=not-an-id")]
        public async Task ABadQueryIsRefused(string query)
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("signup:read");

            Assert.That((await f.Call(HttpMethod.Get, "/v1/sign-up/applications" + query, reader)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task ALapsedApplicationIsNotListed()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("signup:read");
            (Guid id, _) = f.Apply();
            f.Applications.Lapse(id);

            (_, JsonElement body, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications", reader);

            Assert.That(body.GetProperty("applications").GetArrayLength(), Is.EqualTo(0));
        }

        // Reading one

        [Test]
        public async Task OneApplicationIsReadById()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("signup:read");
            (Guid id, string code) = f.Apply("Alice", "Jones", "A note.");

            (HttpStatusCode status, JsonElement body, string text) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications/" + id.ToString("D"), reader);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            Assert.That((body.GetProperty("id").GetString(), body.GetProperty("firstName").GetString(), body.GetProperty("note").GetString()), Is.EqualTo((id.ToString("D"), "Alice", "A note.")));
            Assert.That(text, Does.Not.Contain(code).And.Not.Contain(Hash(code)));
        }

        [Test]
        public async Task AnUnknownOrLapsedApplicationIsNotFoundAndABadIdIsABadRequest()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("signup:read");
            (Guid lapsed, _) = f.Apply();
            f.Applications.Lapse(lapsed);

            (HttpStatusCode unknown, JsonElement body, _) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications/" + Guid.NewGuid().ToString("D"), reader);

            Assert.That(unknown, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("application_not_found"));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/sign-up/applications/" + lapsed.ToString("D"), reader)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await f.Call(HttpMethod.Get, "/v1/sign-up/applications/not-an-id", reader)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        // Approving

        [Test]
        public async Task ApprovingTurnsTheCodeIntoAnInvitationForThatOneName()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (Guid id, string code) = f.Apply("Alice", "Jones");

            (HttpStatusCode status, JsonElement body, string text) = await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + id.ToString("D") + ":approve", writer);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            Assert.That((body.GetProperty("id").GetString(), body.GetProperty("state").GetString()), Is.EqualTo((id.ToString("D"), "approved")));
            Assert.That(text, Does.Not.Contain(code), "the code is the applicant's, and nobody else is told it");
            Assert.That(f.Invites.TryUse(Hash(code), "Alice", "Jones"), Is.EqualTo(id), "the applicant's code is now an invitation for that name");
            Assert.That(f.Invites.TryUse(Hash(code), "Mallory", "Jones"), Is.Null);
            ApplicationRow row = f.Applications.Find(id);
            Assert.That(row.State, Is.EqualTo(ApplicationState.Approved));
            Assert.That(row.DecidedBy, Is.Not.Null.And.Not.EqualTo(Guid.Empty), "who decided is recorded");
        }

        [Test]
        public async Task TheInvitationLastsAsLongAsTheApplicationMayBeFinished()
        {
            using Fixture f = new Fixture(days: 30);
            string writer = await f.Token("signup:write");
            (Guid id, _) = f.Apply();

            await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + id.ToString("D") + ":approve", writer);

            Assert.That(f.Invites.Find(id).Expires - f.Applications.Find(id).Decided, Is.EqualTo(30 * 86400L).Within(5));
            Assert.That(f.Applications.Find(id).Expires - f.Applications.Find(id).Decided, Is.EqualTo(30 * 86400L).Within(5));
        }

        [Test]
        public async Task ApprovingTwiceIsSafeAndMakesOneInvitation()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (Guid id, _) = f.Apply();
            string path = "/v1/sign-up/applications/" + id.ToString("D") + ":approve";

            (HttpStatusCode first, _, _) = await f.Call(HttpMethod.Post, path, writer);
            (HttpStatusCode second, JsonElement body, _) = await f.Call(HttpMethod.Post, path, writer);

            Assert.That((first, second), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)));
            Assert.That(body.GetProperty("state").GetString(), Is.EqualTo("approved"));
            Assert.That(f.Invites.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task ApprovingARejectedApplicationIsAConflictAndRejectingAnApprovedOneToo()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (Guid approved, _) = f.Apply("Alice");
            (Guid rejected, _) = f.Apply("Bob");
            await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + approved.ToString("D") + ":approve", writer);
            await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + rejected.ToString("D") + ":reject", writer);

            (HttpStatusCode a, JsonElement aBody, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + rejected.ToString("D") + ":approve", writer);
            (HttpStatusCode b, JsonElement bBody, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + approved.ToString("D") + ":reject", writer);

            Assert.That((a, b), Is.EqualTo((HttpStatusCode.Conflict, HttpStatusCode.Conflict)));
            Assert.That((aBody.GetProperty("error").GetString(), bBody.GetProperty("error").GetString()), Is.EqualTo(("application_decided", "application_decided")));
            Assert.That(f.Invites.Count, Is.EqualTo(1), "a rejected application never gets an invitation");
        }

        [Test]
        public async Task ApprovingAnUnknownOrLapsedApplicationIsNotFoundAndMakesNothing()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (Guid lapsed, _) = f.Apply();
            f.Applications.Lapse(lapsed);

            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + Guid.NewGuid().ToString("D") + ":approve", writer)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + lapsed.ToString("D") + ":approve", writer)).Status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/applications/not-an-id:approve", writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.Invites.Count, Is.EqualTo(0));
        }

        // Rejecting

        [Test]
        public async Task RejectingMarksItAndMakesNoInvitationAndIsSafeTwice()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (Guid id, string code) = f.Apply();
            string path = "/v1/sign-up/applications/" + id.ToString("D") + ":reject";

            (HttpStatusCode first, JsonElement body, _) = await f.Call(HttpMethod.Post, path, writer);
            (HttpStatusCode second, _, _) = await f.Call(HttpMethod.Post, path, writer);

            Assert.That((first, second), Is.EqualTo((HttpStatusCode.OK, HttpStatusCode.OK)));
            Assert.That((body.GetProperty("id").GetString(), body.GetProperty("state").GetString()), Is.EqualTo((id.ToString("D"), "rejected")));
            Assert.That(f.Applications.Find(id).State, Is.EqualTo(ApplicationState.Rejected));
            Assert.That(f.Invites.Count, Is.EqualTo(0));
            Assert.That(f.Invites.TryUse(Hash(code), "Alice", "Jones"), Is.Null);
        }

        [Test]
        public async Task RejectingAnApplicationAlsoRevokesAnInvitationAHalfDoneApprovalLeft()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (Guid id, string code) = f.Apply();
            InviteIssuing.IssueForApplication(f.Invites, Guid.NewGuid(), id, Hash(code), "Alice", "Jones", f.Invites.Now, 14 * 86400L);

            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + id.ToString("D") + ":reject", writer)).Status, Is.EqualTo(HttpStatusCode.OK));

            Assert.That(f.Invites.TryUse(Hash(code), "Alice", "Jones"), Is.Null, "review L2: a rejected application leaves no usable invitation");
        }

        // Rejecting in bulk (review M1)

        [Test]
        public async Task ABulkRejectionRejectsTheWaitingOnesTheFilterNamesAndAnswersTheCounts()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            long now = f.Applications.Now;
            (Guid a, _) = f.Apply("Alice", applied: now - 300);
            (Guid b, _) = f.Apply("Bob", applied: now - 200);
            (Guid c, _) = f.Apply("Carol", applied: now - 100);
            (Guid approved, _) = f.Apply("Dora", applied: now - 250);
            await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + approved.ToString("D") + ":approve", writer);
            string before = DateTimeOffset.FromUnixTimeSeconds(now - 150).ToString("O");

            (HttpStatusCode status, JsonElement body, string text) = await f.Call(HttpMethod.Post, "/v1/sign-up/applications/reject", writer, new { state = "waiting", appliedBefore = before });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), text);
            Assert.That((body.GetProperty("rejected").GetInt32(), body.GetProperty("invitationsRevoked").GetInt32()), Is.EqualTo((2, 0)));
            Assert.That((f.Applications.Find(a).State, f.Applications.Find(b).State, f.Applications.Find(c).State, f.Applications.Find(approved).State),
                Is.EqualTo((ApplicationState.Rejected, ApplicationState.Rejected, ApplicationState.Waiting, ApplicationState.Approved)));
            Assert.That(f.Invites.Find(approved).State, Is.EqualTo(InviteState.Live));
            (_, JsonElement again, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/applications/reject", writer, new { state = "waiting", appliedBefore = before });
            Assert.That(again.GetProperty("rejected").GetInt32(), Is.EqualTo(0), "safe to repeat");
        }

        [Test]
        public async Task ABulkRejectionByAnAfterTimeAndTheStateWaitingAloneRejectsEveryWaitingOne()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            long now = f.Applications.Now;
            f.Apply("Alice", applied: now - 300);
            f.Apply("Bob", applied: now - 200);
            f.Apply("Carol", applied: now - 100);

            (_, JsonElement after, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/applications/reject", writer, new { state = "waiting", appliedAfter = DateTimeOffset.FromUnixTimeSeconds(now - 250).ToString("O") });
            (_, JsonElement rest, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/applications/reject", writer, new { state = "waiting" });

            Assert.That((after.GetProperty("rejected").GetInt32(), rest.GetProperty("rejected").GetInt32()), Is.EqualTo((2, 1)));
        }

        [Test]
        public async Task ABulkRejectionRevokesTheInvitationsOfWaitingApplicationsAnApprovalLeftHalfDone()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (Guid id, string code) = f.Apply("Alice");
            InviteIssuing.IssueForApplication(f.Invites, Guid.NewGuid(), id, Hash(code), "Alice", "Jones", f.Invites.Now, 14 * 86400L);

            (_, JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/sign-up/applications/reject", writer, new { state = "waiting" });

            Assert.That((body.GetProperty("rejected").GetInt32(), body.GetProperty("invitationsRevoked").GetInt32()), Is.EqualTo((1, 1)));
            Assert.That(f.Invites.TryUse(Hash(code), "Alice", "Jones"), Is.Null);
        }

        [TestCase("{}")]
        [TestCase("{\"state\":null}")]
        [TestCase("{\"state\":\"all\"}")]
        [TestCase("{\"state\":\"approved\"}")]
        [TestCase("{\"state\":\"rejected\"}")]
        [TestCase("{\"state\":\"maybe\"}")]
        [TestCase("{\"state\":\"waiting\",\"appliedBefore\":\"not a time\"}")]
        [TestCase("{\"state\":\"waiting\",\"appliedAfter\":\"yesterday-ish\"}")]
        public async Task ABulkRejectionWithNoStateOrAStateThatIsNotWaitingOrABadTimeIsRefusedAndRejectsNothing(string json)
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            f.Apply("Alice");
            string before = f.Applications.Everything();

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, "/v1/sign-up/applications/reject") { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", writer);
            using HttpResponseMessage response = await f.Auth.Http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), json);
            Assert.That(f.Applications.Everything(), Is.EqualTo(before), "forgetting the filter must never mean every application");
        }

        [Test]
        public async Task ABulkRejectionWithNoBodyAtAllIsRefused()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            f.Apply("Alice");

            Assert.That((await f.Call(HttpMethod.Post, "/v1/sign-up/applications/reject", writer)).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.Applications.PendingCount(), Is.EqualTo(1));
        }

        [Test]
        public async Task TheBulkAuditLineNamesTheCountsAndTheFilterAndNeverANameANoteOrACode()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            long now = f.Applications.Now;
            (_, string codeA) = f.Apply("Markerfirst", "Markerlast", "secret-note-marker", applied: now - 300);
            f.Apply("Other", "Person", "another-note-marker", applied: now - 200);
            string before = DateTimeOffset.FromUnixTimeSeconds(now - 100).ToString("O");

            using LogCapture log = new LogCapture();
            await f.Call(HttpMethod.Post, "/v1/sign-up/applications/reject", writer, new { state = "waiting", appliedBefore = before });

            string all = String.Join("\n", log.Lines);
            string audit = String.Join("\n", log.Lines.Where(l => l.Contains("sign-up.applications.reject")));
            Assert.That(audit, Does.Contain("outcome ok"));
            Assert.That(audit, Does.Contain("state=waiting").And.Contain("rejected=2").And.Contain("revoked=0"), "the filter and the counts");
            Assert.That(audit, Does.Contain("before=" + (now - 100)), "the time bound, as a number");
            foreach (string never in new[] { "Markerfirst", "Markerlast", "secret-note-marker", "another-note-marker", codeA, codeA.Replace("-", ""), Hash(codeA), writer })
                Assert.That(all, Does.Not.Contain(never));
        }

        // The audit line

        [Test]
        public async Task TheAuditLineNamesTheOperationAndTheApplicationIdAndNeverTheNameTheNoteOrACode()
        {
            using Fixture f = new Fixture();
            string writer = await f.Token("signup:write");
            (Guid a, string codeA) = f.Apply("Markerfirst", "Markerlast", "secret-note-marker");
            (Guid b, string codeB) = f.Apply("Other", "Person", "another-note-marker");

            using LogCapture log = new LogCapture();
            await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + a.ToString("D") + ":approve", writer);
            await f.Call(HttpMethod.Post, "/v1/sign-up/applications/" + b.ToString("D") + ":reject", writer);

            string all = String.Join("\n", log.Lines);
            string audit = String.Join("\n", log.Lines.Where(l => l.Contains("sign-up.application")));
            Assert.That(audit, Does.Contain("sign-up.application.approve").And.Contain("sign-up.application.reject"));
            Assert.That(audit, Does.Contain(a.ToString("D")).And.Contain(b.ToString("D")), "the application's id");
            foreach (string never in new[] { "Markerfirst", "Markerlast", "secret-note-marker", "another-note-marker", codeA, codeB, codeA.Replace("-", ""), Hash(codeA), writer })
                Assert.That(all, Does.Not.Contain(never));
        }

        // The scope of every route

        private static List<(string Method, string Pattern, string Scope)> RoutesOf(Fixture f)
        {
            List<(string, string, string)> routes = new List<(string, string, string)>();
            foreach (Microsoft.AspNetCore.Routing.RouteEndpoint endpoint in f.Auth.Api.Server.RouteEndpoints)
            {
                Halcyon.AdminApi.Auth.AccessRule rule = endpoint.Metadata.GetMetadata<Halcyon.AdminApi.Auth.AccessRule>();
                string pattern = endpoint.RoutePattern.RawText.TrimEnd('/');
                if (rule == null || rule.Anonymous || rule.Scope == null || !pattern.StartsWith("/v1/sign-up/applications"))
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
                "GET /v1/sign-up/applications signup:read",
                "GET /v1/sign-up/applications/{id} signup:read",
                "POST /v1/sign-up/applications/{id}:approve signup:write",
                "POST /v1/sign-up/applications/{id}:reject signup:write",
                "POST /v1/sign-up/applications/reject signup:write",
            }));
            (Guid id, _) = f.Apply();
            string before = f.Applications.Everything() + f.Invites.Everything();

            foreach ((string method, string pattern, string scope) in routes)
            {
                string path = pattern.Replace("{id}", id.ToString("D"));
                HttpMethod http = new HttpMethod(method);
                string where = method + " " + pattern + " (" + scope + ")";

                Assert.That((await f.Call(http, path, null)).Status, Is.EqualTo(HttpStatusCode.Unauthorized), where + ", no token");
                string allButOne = await f.Token(AdminScopes.Grantable.Where(s => s != scope).ToArray());
                Assert.That((await f.Call(http, path, allButOne)).Status, Is.EqualTo(HttpStatusCode.Forbidden), where + ", every scope but its own");
                Assert.That(f.Applications.Everything() + f.Invites.Everything(), Is.EqualTo(before), where + ": a refused request changed nothing");
                string observer = await f.Token(AdminScopes.Observer.Where(s => s != AdminScopes.AuthLogin).ToArray());
                if (scope == "signup:write")
                    Assert.That((await f.Call(http, path, observer)).Status, Is.EqualTo(HttpStatusCode.Forbidden), where + ", an observer");
                else
                    Assert.That((await f.Call(http, path, observer)).Status, Is.EqualTo(HttpStatusCode.OK), where + ", an observer may read");
            }
        }

        [Test]
        public async Task ABrokenStoreIsAnErrorThatQuotesNothing()
        {
            using Fixture f = new Fixture();
            string reader = await f.Token("signup:read");
            f.Applications.Fails = new InvalidOperationException("secret-connection-detail");

            (HttpStatusCode status, _, string text) = await f.Call(HttpMethod.Get, "/v1/sign-up/applications", reader);

            Assert.That((int)status, Is.GreaterThanOrEqualTo(500));
            Assert.That(text, Does.Not.Contain("secret-connection-detail"));
        }
    }
}

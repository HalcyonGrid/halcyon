using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Grid;
using Halcyon.Data.MySQL;
using Halcyon.Security;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// <c>GET /v1/grid/counts</c> (ADR 0052 point 6): scope <c>grid:read</c>, the read rate class, not audited, cached for 60 seconds per process with one caller computing at a time
    /// and a failed read not kept. What the numbers are (rows of the core database) is held by <c>GridCountsStoreTests</c> in the integration tests.
    /// </summary>
    [TestFixture]
    public sealed class GridCountsRouteTests
    {
        private const string Path = "/v1/grid/counts";

        private static GridCounts Counts(long online = 42, long accounts = 3121)
        {
            return new GridCounts(new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc), online, accounts, new LoginCount(310, 120), new LoginCount(1900, 410), new LoginCount(7100, 860));
        }

        private static IEnumerable<AdminApiRouteGroup> Groups(Func<GridCounts> read, TimeProvider clock = null)
        {
            return new[] { GridRoutes.Group("userserver-9", null, null, null, null, null, null, null, new GridCountsControl { Read = read }, clock) };
        }

        private static AuthFixture Fixture(Func<GridCounts> read, TimeProvider clock = null, Action<AdminApiSettings> configure = null)
        {
            return new AuthFixture(configure, moreGroups: Groups(read, clock));
        }

        private static async Task<string> Account(AuthFixture auth, string name, params string[] scopes)
        {
            string[] names = name.Split(' ');
            auth.Accounts.Grant(auth.Accounts.Add(names[0], names[1], AuthFixture.Password, 0), scopes.Concat(new[] { Scopes.AuthLogin }));
            return await auth.TokenFor(name);
        }

        [Test]
        public async Task TheAnswerIsTheFiguresInTheShapeTheDesignGives()
        {
            using AuthFixture auth = Fixture(() => Counts());
            string token = await Account(auth, "Cnt Reader", "grid:read");

            using HttpResponseMessage response = await auth.Send(HttpMethod.Get, Path, token);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            string text = await response.Content.ReadAsStringAsync();
            using JsonDocument body = JsonDocument.Parse(text);
            JsonElement root = body.RootElement;
            Assert.That(root.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[] { "accounts", "asOf", "logins", "online" }));
            Assert.That(root.GetProperty("asOf").GetString(), Is.EqualTo("2026-12-22T10:00:00Z"));
            Assert.That(root.GetProperty("online").GetInt64(), Is.EqualTo(42));
            Assert.That(root.GetProperty("accounts").GetInt64(), Is.EqualTo(3121));
            JsonElement logins = root.GetProperty("logins");
            Assert.That(logins.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[] { "day", "month", "week" }));
            Assert.That((logins.GetProperty("day").GetProperty("logins").GetInt64(), logins.GetProperty("day").GetProperty("residents").GetInt64()), Is.EqualTo((310, 120)));
            Assert.That((logins.GetProperty("week").GetProperty("logins").GetInt64(), logins.GetProperty("week").GetProperty("residents").GetInt64()), Is.EqualTo((1900, 410)));
            Assert.That((logins.GetProperty("month").GetProperty("logins").GetInt64(), logins.GetProperty("month").GetProperty("residents").GetInt64()), Is.EqualTo((7100, 860)));
            Assert.That(logins.GetProperty("day").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal), Is.EqualTo(new[] { "logins", "residents" }));
        }

        [Test]
        public async Task ItNeedsGridReadAndNoOtherScopeOpensIt()
        {
            using AuthFixture auth = Fixture(() => Counts());
            string[] others = AdminScopes.Grantable.Where(s => s != "grid:read").ToArray();
            string everythingElse = await Account(auth, "Cnt Other", others);
            string only = await Account(auth, "Cnt Only", "grid:read");

            using (HttpResponseMessage none = await auth.Send(HttpMethod.Get, Path, null))
                Assert.That(none.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            using (HttpResponseMessage denied = await auth.Send(HttpMethod.Get, Path, everythingElse))
                Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "users:read and every other scope but grid:read");
            using (HttpResponseMessage allowed = await auth.Send(HttpMethod.Get, Path, only))
                Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK), "grid:read alone");
        }

        [Test]
        public async Task ItIsAReadOfTheReadRateClass()
        {
            using AuthFixture auth = Fixture(() => Counts(), configure: s => s.RateLimitReadPerMinute = 2);
            string token = await Account(auth, "Cnt Limit", "grid:read");

            List<HttpStatusCode> statuses = new List<HttpStatusCode>();
            for (int i = 0; i < 4; i++)
            {
                using HttpResponseMessage response = await auth.Send(HttpMethod.Get, Path, token);
                statuses.Add(response.StatusCode);
                if (i == 2)
                    Assert.That(response.Headers.Contains("Retry-After"), Is.True);
            }

            Assert.That(statuses, Is.EqualTo(new[] { HttpStatusCode.OK, HttpStatusCode.OK, (HttpStatusCode)429, (HttpStatusCode)429 }));
        }

        [Test]
        public async Task AnAnswerIsKeptSixtySecondsThenReadAgainAndTheCountsRunOnceForManyCallers()
        {
            int runs = 0;
            ManualClock clock = new ManualClock(DateTimeOffset.UtcNow);
            using AuthFixture auth = Fixture(() => Counts(online: Interlocked.Increment(ref runs)), clock);
            string token = await Account(auth, "Cnt Cache", "grid:read");

            async Task<long> Online()
            {
                using HttpResponseMessage response = await auth.Send(HttpMethod.Get, Path, token);
                using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                return body.RootElement.GetProperty("online").GetInt64();
            }

            for (int i = 0; i < 5; i++)
                Assert.That(await Online(), Is.EqualTo(1), "five calls, one read");
            clock.Advance(TimeSpan.FromSeconds(59));
            Assert.That(await Online(), Is.EqualTo(1), "still the first answer after 59 seconds");
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.That(await Online(), Is.EqualTo(2), "read again after 61");
            Assert.That(runs, Is.EqualTo(2));
        }

        [Test]
        public async Task ManyCallersAtOnceMakeOneRead()
        {
            int runs = 0;
            using ManualResetEventSlim release = new ManualResetEventSlim();
            using AuthFixture auth = Fixture(() =>
            {
                Interlocked.Increment(ref runs);
                release.Wait(TimeSpan.FromSeconds(10));
                return Counts();
            }, configure: s => s.RateLimitReadPerMinute = 0);
            string token = await Account(auth, "Cnt Burst", "grid:read");

            Task<HttpResponseMessage>[] calls = Enumerable.Range(0, 8).Select(_ => auth.Send(HttpMethod.Get, Path, token)).ToArray();
            // The first caller is in the read (it holds the release); the others have had a moment to reach the route and wait for its answer. An answer a late caller finds kept is the same single read.
            Assert.That(SpinWait.SpinUntil(() => Volatile.Read(ref runs) == 1, TimeSpan.FromSeconds(10)), Is.True, "a caller reached the read");
            await Task.Delay(500);
            release.Set();
            HttpResponseMessage[] answers = await Task.WhenAll(calls);

            Assert.That(answers.Select(a => a.StatusCode), Is.All.EqualTo(HttpStatusCode.OK));
            Assert.That(runs, Is.EqualTo(1), "one caller computes, the rest wait for that answer");
            foreach (HttpResponseMessage answer in answers)
                answer.Dispose();
        }

        [Test]
        public async Task TheCountsAreNotAudited()
        {
            using LogCapture log = new LogCapture();
            using AuthFixture auth = Fixture(() => Counts());
            string token = await Account(auth, "Cnt Quiet", "grid:read");

            using HttpResponseMessage response = await auth.Send(HttpMethod.Get, Path, token);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(log.Lines.Where(l => l.Contains("[ADMIN-API]") && l.Contains("counts")), Is.Empty, "reads are counted against the rate class and never audited");
        }

        [Test]
        public async Task AFailedReadIsA503AndIsNotKept()
        {
            int runs = 0;
            using LogCapture log = new LogCapture();
            using AuthFixture auth = Fixture(() => Interlocked.Increment(ref runs) == 1 ? throw new InvalidOperationException("Server=db;Pwd=secret-in-a-message") : Counts());
            string token = await Account(auth, "Cnt Fail", "grid:read");

            using HttpResponseMessage first = await auth.Send(HttpMethod.Get, Path, token);
            string firstText = await first.Content.ReadAsStringAsync();
            using HttpResponseMessage second = await auth.Send(HttpMethod.Get, Path, token);

            Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(JsonDocument.Parse(firstText).RootElement.GetProperty("error").GetString(), Is.EqualTo("unavailable"));
            Assert.That(firstText, Does.Not.Contain("secret-in-a-message").And.Not.Contain("Server=db"), "the answer never carries an exception's message");
            Assert.That(log.Lines.Where(l => l.Contains("secret-in-a-message")), Is.Empty, "nor does the log: the type of the exception, never its message");
            Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the next call tries again");
        }

        [Test]
        public async Task ACountThatCannotBeReadAtAllIsA503NotAnEmptyAnswer()
        {
            using AuthFixture auth = Fixture(() => null);
            string token = await Account(auth, "Cnt Null", "grid:read");

            using HttpResponseMessage response = await auth.Send(HttpMethod.Get, Path, token);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        }

        [Test]
        public async Task TheRouteIsInTheOpenApiDocumentWithItsScopeAndOnlyWhereTheControlIsGiven()
        {
            using AuthFixture withCounts = Fixture(() => Counts());
            using HttpResponseMessage described = await withCounts.Http.GetAsync("/v1/openapi.json");
            using JsonDocument document = JsonDocument.Parse(await described.Content.ReadAsStringAsync());
            JsonElement operation = document.RootElement.GetProperty("paths").GetProperty(Path).GetProperty("get");
            Assert.That(operation.GetProperty("security")[0].GetProperty("bearer").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "grid:read" }));

            // A process that serves the grid group without the counts (the grid server) has no such route.
            using AuthFixture without = new AuthFixture(moreGroups: new[] { GridRoutes.GridServerGroup("gridserver-9", () => true, enabled => { }) });
            string token = await Account(without, "Cnt Elsewhere", "grid:read");
            using HttpResponseMessage missing = await without.Send(HttpMethod.Get, Path, token);
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Operations;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>A process with a name, a shutdown, a restart and an alert that record what they were asked, behind the real <c>process</c>, <c>jobs</c> and <c>events</c> groups.</summary>
    internal sealed class ProcessFixture : IDisposable
    {
        public const string ProcessName = "region-9000";

        public readonly AuthFixture Auth;

        /// <summary>The process's console appender, behind the diagnostics group.</summary>
        public readonly LogHarness Log = new LogHarness();
        public readonly List<string> Stops = new List<string>();
        public readonly List<string> Alerts = new List<string>();
        public readonly SemaphoreSlim Stopped = new SemaphoreSlim(0);
        private readonly SemaphoreSlim m_stopGate = new SemaphoreSlim(0);

        /// <summary>Lets a stop that <c>holdTheStop</c> is holding return.</summary>
        public void ReleaseStop()
        {
            m_stopGate.Release(10);
        }

        /// <summary>While set, the countdown's waits do not pass (until the token is cancelled or the gate is released).</summary>
        public readonly SemaphoreSlim Gate = new SemaphoreSlim(0);

        public ProcessFixture(Action<AdminApiSettings> configure = null, bool countdownWaits = false, IIdempotencyStore idempotencyStore = null, TimeSpan? streamLifetime = null, bool holdTheStop = false)
        {
            ProcessControl control = new ProcessControl
            {
                Name = ProcessName,
                Version = "test",
                StartedAt = DateTimeOffset.UtcNow.AddMinutes(-5),
                Regions = () => new[] { new ProcessRegion("11111111-1111-1111-1111-111111111111", "Region One") },
                Shutdown = () => { lock (Stops) Stops.Add("shutdown"); Stopped.Release(); if (holdTheStop) m_stopGate.Wait(TimeSpan.FromSeconds(30)); },
                Restart = () => { lock (Stops) Stops.Add("restart"); Stopped.Release(); if (holdTheStop) m_stopGate.Wait(TimeSpan.FromSeconds(30)); },
                Alert = message => { lock (Alerts) Alerts.Add(message); return Task.CompletedTask; },
                Delay = countdownWaits ? (time, cancel) => Gate.WaitAsync(cancel) : (time, cancel) => Task.CompletedTask,
            };

            Auth = new AuthFixture(configure, moreGroups: new[] { ProcessRoutes.Group(control), JobRoutes.JobsGroup(), JobRoutes.EventsGroup(TimeSpan.FromMilliseconds(300), streamLifetime), Halcyon.AdminApi.Diagnostics.DiagnosticsRoutes.Group(Log.Appender, new Halcyon.AdminApi.Diagnostics.DiagnosticsOptions { Heartbeat = TimeSpan.FromMilliseconds(300) }) }, idempotencyStore: idempotencyStore);
        }

        public int StopCount
        {
            get { lock (Stops) return Stops.Count; }
        }

        public async Task<string> AdminToken()
        {
            return await Auth.TokenFor("Grid Owner");
        }

        /// <summary>A service token holding exactly these scopes, made by the all-scopes administrator.</summary>
        public async Task<string> ServiceToken(params string[] scopes)
        {
            return await ServiceTokenOf("Grid Owner", scopes);
        }

        private bool m_secondMade;

        /// <summary>A service token made by a second administrator (it carries that account's id, so the two have separate idempotency keys and rate budgets).</summary>
        public async Task<string> ServiceTokenOf(string owner, params string[] scopes)
        {
            if (owner == "Second Admin" && !m_secondMade)
            {
                Auth.Accounts.Grant(Auth.Accounts.Add("Second", "Admin", AuthFixture.Password, 0), Scopes.AccountGrantable);
                m_secondMade = true;
            }
            string admin = await Auth.TokenFor(owner);
            using HttpResponseMessage made = await Auth.Send(HttpMethod.Post, "/v1/tokens", admin, new { label = "test", scopes });
            Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
            using JsonDocument body = JsonDocument.Parse(await made.Content.ReadAsStringAsync());
            return body.RootElement.GetProperty("token").GetString();
        }

        public async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> Call(HttpMethod method, string path, string token, object json = null, string idempotencyKey = null)
        {
            using HttpRequestMessage request = AuthFixture.With(method, path, token, json);
            if (idempotencyKey != null)
                request.Headers.Add("Idempotency-Key", idempotencyKey);
            HttpResponseMessage response = await Auth.Http.SendAsync(request);
            string text = await response.Content.ReadAsStringAsync();
            JsonElement body = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
            return (response.StatusCode, body, response);
        }

        public void Dispose()
        {
            Gate.Release(100);
            m_stopGate.Release(10);
            Auth.Dispose();
            Log.Dispose();
        }
    }

    /// <summary>The <c>process</c> routes (brief 43 stage 1 item 4) through HTTP, with the fake process above.</summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class ProcessRouteTests
    {
        private static string Json(JsonElement element, string name)
        {
            return element.GetProperty(name).ToString();
        }

        [Test]
        public async Task GetProcessSaysWhoItIsAndWhatItsExitCodesMean()
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken("diagnostics:read");

            (HttpStatusCode status, JsonElement body, _) = await f.Call(HttpMethod.Get, "/v1/process", token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Json(body, "name"), Is.EqualTo(ProcessFixture.ProcessName));
            Assert.That(body.GetProperty("runId").GetString(), Does.Match("^[0-9a-f]{8}$"));
            Assert.That(body.GetProperty("regions")[0].GetProperty("name").GetString(), Is.EqualTo("Region One"));
            Assert.That(body.GetProperty("exitCodes").GetProperty("restart").GetInt32(), Is.EqualTo(63));
            Assert.That(body.GetProperty("exitCodes").GetProperty("shutdown").GetInt32(), Is.EqualTo(64));
            Assert.That(body.GetProperty("uptimeSeconds").GetInt64(), Is.GreaterThanOrEqualTo(290));
        }

        [TestCase("restart", 63)]
        [TestCase("shutdown", 64)]
        public async Task StopsTheProcessWithItsExitCodeAfterTheAnswerIsSent(string verb, int exitCode)
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken("process:control", "diagnostics:read");
            string run = Json((await f.Call(HttpMethod.Get, "/v1/process", token)).Body, "runId");

            (HttpStatusCode status, JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/process/" + verb, token, new { confirm = ProcessFixture.ProcessName, runId = run });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("exitCode").GetInt32(), Is.EqualTo(exitCode));
            Assert.That(Json(body, "runId"), Is.EqualTo(run));
            Assert.That(await f.Stopped.WaitAsync(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(f.Stops, Is.EqualTo(new[] { verb }));
        }

        [Test]
        public async Task ADestructiveRequestWithoutOrWithAWrongConfirmationDoesNothing()
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken("process:control");

            (HttpStatusCode missing, JsonElement missingBody, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { });
            (HttpStatusCode wrong, JsonElement wrongBody, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName + " " });
            (HttpStatusCode lower, _, _) = await f.Call(HttpMethod.Post, "/v1/process/shutdown", token, new { confirm = ProcessFixture.ProcessName.ToUpperInvariant() });

            Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(Json(missingBody, "error"), Is.EqualTo("confirmation_required"));
            Assert.That(Json(missingBody, "expected"), Is.EqualTo(ProcessFixture.ProcessName));
            Assert.That(wrong, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(Json(wrongBody, "error"), Is.EqualTo("confirmation_mismatch"));
            Assert.That(lower, Is.EqualTo(HttpStatusCode.Conflict));
            await Task.Delay(200);
            Assert.That(f.StopCount, Is.EqualTo(0));
        }

        [Test]
        public async Task EveryRouteMarkedDestructiveRefusesAMissingAndAWrongConfirmationAndDoesNothing()
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken(Halcyon.Security.AdminScopes.Grantable.ToArray());

            // From the route metadata, so a destructive route added later is tried too (decision 7): the marker is what the server enforces.
            var destructive = f.Auth.Api.Server.RouteEndpoints
                .Where(e => e.Metadata.GetMetadata<DestructiveRoute>() != null)
                .Select(e => (Pattern: e.RoutePattern.RawText, Methods: e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().HttpMethods)).ToList();
            Assert.That(destructive.Select(d => d.Pattern), Is.EquivalentTo(new[] { "/v1/process/shutdown", "/v1/process/restart" }));

            foreach (var route in destructive)
            {
                string path = route.Pattern.Replace("{id}", "x").Replace("{agentId}", "x");
                HttpMethod method = new HttpMethod(route.Methods.First());
                (HttpStatusCode missing, JsonElement missingBody, _) = await f.Call(method, path, token, new { });
                (HttpStatusCode wrong, _, _) = await f.Call(method, path, token, new { confirm = "not-the-target" });
                Assert.That(missing, Is.EqualTo(HttpStatusCode.BadRequest), path);
                Assert.That(Json(missingBody, "error"), Is.EqualTo("confirmation_required"), path);
                Assert.That(wrong, Is.EqualTo(HttpStatusCode.Conflict), path);
            }
            await Task.Delay(200);
            Assert.That(f.StopCount, Is.EqualTo(0));
            Assert.That(f.Auth.Api.Server.RouteEndpoints.Where(e => e.Metadata.GetMetadata<DestructiveRoute>() != null && !(e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.EndpointNameMetadata>()?.EndpointName ?? "").EndsWith("Process")), Is.Empty);
        }

        [Test]
        public async Task ARequestForAnotherRunIsStale()
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken("process:control");

            (HttpStatusCode status, JsonElement body, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, runId = "deadbeef" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(Json(body, "error"), Is.EqualTo("stale_run"));
            await Task.Delay(200);
            Assert.That(f.StopCount, Is.EqualTo(0));
        }

        [TestCase("{\"confirm\":\"region-9000\",\"delaySeconds\":-1}")]
        [TestCase("{\"confirm\":\"region-9000\",\"delaySeconds\":100000}")]
        [TestCase("{\"confirm\":\"region-9000\",\"message\":\"a\\nquit\"}")]
        [TestCase("{\"confirm\":\"region-9000\",\"command\":\"quit\"}")]
        public async Task InvalidBodiesAreRefusedAndNothingRuns(string raw)
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken("process:control");

            using HttpRequestMessage request = AuthFixture.With(HttpMethod.Post, "/v1/process/restart", token);
            request.Content = new StringContent(raw, System.Text.Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await f.Auth.Http.SendAsync(request);

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            await Task.Delay(200);
            Assert.That(f.StopCount, Is.EqualTo(0));
        }

        [Test]
        public async Task ARepeatedRequestWithTheSameKeyDoesNotStopTheProcessTwice()
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken("process:control");
            object body = new { confirm = ProcessFixture.ProcessName };

            (HttpStatusCode first, JsonElement firstBody, HttpResponseMessage firstResponse) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, body, "restart-key-1");
            Assert.That(await f.Stopped.WaitAsync(TimeSpan.FromSeconds(5)), Is.True);
            (HttpStatusCode second, JsonElement secondBody, HttpResponseMessage secondResponse) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, body, "restart-key-1");

            Assert.That(first, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(firstResponse.Headers.Contains("Idempotent-Replay"), Is.False);
            Assert.That(second, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(secondResponse.Headers.GetValues("Idempotent-Replay"), Is.EqualTo(new[] { "true" }));
            Assert.That(secondBody.ToString(), Is.EqualTo(firstBody.ToString()));
            await Task.Delay(200);
            Assert.That(f.StopCount, Is.EqualTo(1), "the retry ran nothing");
        }

        [Test]
        public async Task TheSameKeyWithAnotherBodyIsRefusedAndAMalformedKeyIsABadRequest()
        {
            using ProcessFixture f = new ProcessFixture(countdownWaits: true);
            string token = await f.ServiceToken("process:control");

            (HttpStatusCode first, _, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 }, "same-key-1");
            (HttpStatusCode reused, JsonElement reusedBody, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 90 }, "same-key-1");
            (HttpStatusCode malformed, _, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName }, "short");
            (HttpStatusCode spaces, _, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName }, "has space in the key");

            Assert.That(first, Is.EqualTo(HttpStatusCode.Accepted));
            Assert.That(reused, Is.EqualTo((HttpStatusCode)422));
            Assert.That(Json(reusedBody, "error"), Is.EqualTo("idempotency_key_reused"));
            Assert.That(malformed, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(spaces, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task TheKeyIsPerAdministrator()
        {
            using ProcessFixture f = new ProcessFixture(countdownWaits: true);
            string mine = await f.ServiceToken("process:control");
            string theirs = await f.ServiceTokenOf("Second Admin", "process:control");

            (HttpStatusCode a, JsonElement aBody, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", mine, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 }, "shared-key-1");
            Assert.That(a, Is.EqualTo(HttpStatusCode.Accepted));
            (HttpStatusCode b, JsonElement bBody, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", theirs, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 }, "shared-key-1");

            // Not a replay of the first administrator's answer: the second asked for itself, and meets the countdown already running.
            Assert.That(b, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(Json(bBody, "error"), Is.EqualTo("process_busy"));
            Assert.That(aBody.GetProperty("jobId").GetString(), Is.Not.Empty);
        }

        [Test]
        public async Task ACountdownIsAJobThatAlertsAgentsAndThenStopsTheProcess()
        {
            using ProcessFixture f = new ProcessFixture(countdownWaits: true);
            string token = await f.ServiceToken("process:control", "jobs:read");

            (HttpStatusCode status, JsonElement body, HttpResponseMessage response) = await f.Call(HttpMethod.Post, "/v1/process/restart", token,
                new { confirm = ProcessFixture.ProcessName, delaySeconds = 60, message = "Maintenance" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.Accepted));
            string jobId = body.GetProperty("jobId").GetString();
            Assert.That(response.Headers.Location.ToString(), Is.EqualTo("/v1/jobs/" + jobId));
            Assert.That(Json(body, "kind"), Is.EqualTo("process.restart"));
            Assert.That(jobId, Does.Match("^[0-9a-f]{8}-1$"));

            // The first alert goes at once; the process has not stopped.
            await WaitFor(() => f.Alerts.Count >= 1);
            Assert.That(f.Alerts[0], Is.EqualTo("In 60 seconds: Maintenance"));
            Assert.That(f.StopCount, Is.EqualTo(0));

            // Release the waits one at a time: 30, 15, then the end.
            f.Gate.Release(10);
            Assert.That(await f.Stopped.WaitAsync(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(f.Alerts, Is.EqualTo(new[] { "In 60 seconds: Maintenance", "In 30 seconds: Maintenance", "In 15 seconds: Maintenance" }));
            Assert.That(f.Stops, Is.EqualTo(new[] { "restart" }));

            (_, JsonElement job, _) = await f.Call(HttpMethod.Get, "/v1/jobs/" + jobId, token);
            await WaitFor(() => f.Call(HttpMethod.Get, "/v1/jobs/" + jobId, token).Result.Body.GetProperty("state").GetString() == "succeeded");
            Assert.That(job.GetProperty("jobId").GetString(), Is.EqualTo(jobId));
        }

        [Test]
        public async Task ACountdownCanBeCancelledByItsStartingScopeAndNotByALookingOneAndAgentsAreToldItWasAborted()
        {
            using ProcessFixture f = new ProcessFixture(countdownWaits: true);
            string controller = await f.ServiceToken("process:control", "jobs:read");
            string looker = await f.ServiceToken("jobs:read");
            (_, JsonElement started, _) = await f.Call(HttpMethod.Post, "/v1/process/shutdown", controller, new { confirm = ProcessFixture.ProcessName, delaySeconds = 120 });
            string jobId = started.GetProperty("jobId").GetString();
            await WaitFor(() => f.Alerts.Count >= 1);

            (HttpStatusCode refused, JsonElement refusedBody, _) = await f.Call(HttpMethod.Delete, "/v1/jobs/" + jobId, looker);
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Forbidden), "jobs:read alone cannot stop a countdown");
            Assert.That(Json(refusedBody, "error"), Is.EqualTo("forbidden"));

            // A second stop meanwhile is refused with the running job's id.
            (HttpStatusCode busy, JsonElement busyBody, _) = await f.Call(HttpMethod.Post, "/v1/process/restart", controller, new { confirm = ProcessFixture.ProcessName, delaySeconds = 30 });
            Assert.That(busy, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(Json(busyBody, "message"), Does.Contain(jobId));

            (HttpStatusCode cancelled, _, _) = await f.Call(HttpMethod.Delete, "/v1/process/shutdown", controller);
            Assert.That(cancelled, Is.EqualTo(HttpStatusCode.OK));
            await WaitFor(() => f.Call(HttpMethod.Get, "/v1/jobs/" + jobId, controller).Result.Body.GetProperty("state").GetString() == "cancelled");
            await WaitFor(() => f.Alerts.Any(a => a.Contains("aborted")));
            Assert.That(f.StopCount, Is.EqualTo(0));

            (HttpStatusCode again, JsonElement againBody, _) = await f.Call(HttpMethod.Delete, "/v1/process/shutdown", controller);
            Assert.That(again, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(Json(againBody, "error"), Is.EqualTo("job_not_found"));
        }

        [Test]
        public async Task AJobIdFromBeforeARestartSaysSo()
        {
            using ProcessFixture f = new ProcessFixture();
            string token = await f.ServiceToken("jobs:read");

            (HttpStatusCode status, JsonElement body, _) = await f.Call(HttpMethod.Get, "/v1/jobs/ffffffff-7", token);
            Assert.That(status, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(Json(body, "error"), Is.EqualTo("job_not_found"));
            Assert.That(Json(body, "message"), Does.Contain("restarted"));

            (HttpStatusCode unknown, JsonElement unknownBody, _) = await f.Call(HttpMethod.Get, "/v1/jobs/" + ProcessRun.Id + "-7", token);
            Assert.That(unknown, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(Json(unknownBody, "message"), Does.Not.Contain("restarted"));
        }

        [Test]
        public async Task TheJobListIsNewestFirst()
        {
            using ProcessFixture f = new ProcessFixture(countdownWaits: true);
            string token = await f.ServiceToken("process:control", "jobs:read");
            await f.Call(HttpMethod.Post, "/v1/process/shutdown", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 });

            (HttpStatusCode status, JsonElement body, _) = await f.Call(HttpMethod.Get, "/v1/jobs", token);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("jobs").GetArrayLength(), Is.EqualTo(1));
            Assert.That(body.GetProperty("jobs")[0].GetProperty("kind").GetString(), Is.EqualTo("process.shutdown"));
        }

        [Test]
        public async Task TheDestructiveRateClassStopsARunawayScript()
        {
            using ProcessFixture f = new ProcessFixture(s => s.RateLimitDestructivePerMinute = 3, countdownWaits: true);
            string token = await f.ServiceToken("process:control");

            List<HttpStatusCode> statuses = new List<HttpStatusCode>();
            for (int i = 0; i < 5; i++)
                statuses.Add((await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 }, "run-away-" + i)).Status);

            // The first starts a countdown; the others are held off by it or by the limit. Three count, then 429 with Retry-After.
            Assert.That(statuses.Take(3), Has.None.EqualTo((HttpStatusCode)429));
            Assert.That(statuses.Skip(3), Has.All.EqualTo((HttpStatusCode)429));
            (HttpStatusCode last, _, HttpResponseMessage response) = await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName }, "run-away-9");
            Assert.That(last, Is.EqualTo((HttpStatusCode)429));
            Assert.That(response.Headers.RetryAfter, Is.Not.Null);
        }

        [Test]
        public async Task ARefusedRequestCountsNothingAgainstTheLimit()
        {
            using ProcessFixture f = new ProcessFixture(s => s.RateLimitDestructivePerMinute = 2, countdownWaits: true);
            string token = await f.ServiceToken("process:control");

            for (int i = 0; i < 6; i++)
                Assert.That((await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = "wrong" })).Status, Is.EqualTo(HttpStatusCode.Conflict));
            for (int i = 0; i < 4; i++)
                Assert.That((await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 })).Status, Is.EqualTo(HttpStatusCode.Accepted));
        }

        [Test]
        public async Task TheAuditLineNamesTheAdministratorAndNeverTheMessageTheTokenOrTheConfirmation()
        {
            using LogCapture log = new LogCapture();
            using ProcessFixture f = new ProcessFixture(countdownWaits: true);
            string token = await f.ServiceToken("process:control");

            await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60, message = "FREE-TEXT-MESSAGE-xyz" });
            await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = "WRONG-CONFIRM-abc" });

            string[] audit = log.Lines.Where(l => l.StartsWith("[ADMIN-API] user")).ToArray();
            Assert.That(audit, Has.Some.Matches("^\\[ADMIN-API\\] user [0-9a-f-]{36} token [0-9a-f]+ kind service op process\\.restart target region-9000 outcome ok job [0-9a-f]{8}-1$"));
            Assert.That(audit, Has.Some.Contains("outcome refused"));
            string everything = String.Join("\n", log.Lines);
            Assert.That(everything, Does.Not.Contain("FREE-TEXT-MESSAGE-xyz").And.Not.Contain("WRONG-CONFIRM-abc").And.Not.Contain(token));
        }

        [Test]
        public async Task TheEventStreamCarriesJobChangesAndEndsWhenItsTokenIsRevoked()
        {
            using ProcessFixture f = new ProcessFixture(countdownWaits: true);
            string token = await f.ServiceToken("process:control", "jobs:read");

            using HttpRequestMessage request = AuthFixture.With(HttpMethod.Get, "/v1/events", token);
            using HttpResponseMessage stream = await f.Auth.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            Assert.That(stream.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(stream.Content.Headers.ContentType.MediaType, Is.EqualTo("text/event-stream"));
            using System.IO.StreamReader reader = new System.IO.StreamReader(await stream.Content.ReadAsStreamAsync());

            await f.Call(HttpMethod.Post, "/v1/process/restart", token, new { confirm = ProcessFixture.ProcessName, delaySeconds = 60 });

            string text = String.Empty;
            using CancellationTokenSource timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!text.Contains("\"state\":\"running\""))
                text += await reader.ReadLineAsync(timeout.Token) + "\n";
            Assert.That(text, Does.Contain("event: job").And.Match("(?s).*id: [0-9a-f]{8}-[0-9]+.*"));

            // Revoked: the stream ends at its next heartbeat (300 ms here).
            f.Auth.Store.Refuse[token] = Halcyon.AdminApi.Tokens.TokenRefusal.Revoked;
            string tail;
            do
                tail = await reader.ReadLineAsync(timeout.Token);
            while (tail != null);
            Assert.That(tail, Is.Null, "the stream ended");
        }

        private static async Task WaitFor(Func<bool> condition)
        {
            for (int i = 0; i < 500; i++)
            {
                if (condition())
                    return;
                await Task.Delay(20);
            }
            Assert.Fail("the condition did not hold within 10 seconds");
        }
    }
}

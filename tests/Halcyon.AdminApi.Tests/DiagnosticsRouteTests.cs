using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Diagnostics;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// <c>GET /v1/diagnostics/log</c> and <c>PUT /v1/diagnostics/log-level</c> (ADR 0037, brief 43 stage 4) through HTTP: the log as server-sent events with resume, a heartbeat that checks the
    /// token again and the cap on readers, never what a command wrote to the console, every line cleaned before it is sent; and the level, bounded to four values, audited and rate-limited as a write.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class DiagnosticsRouteTests
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        private sealed class DiagnosticsFixture : IDisposable
        {
            public readonly LogHarness Log = new LogHarness();
            public readonly AuthFixture Auth;

            public DiagnosticsFixture(Action<AdminApiSettings> configure = null, bool noAppender = false, int maxStreams = LogFeed.DefaultMaxStreams)
            {
                Auth = new AuthFixture(configure, moreGroups: new[]
                {
                    DiagnosticsRoutes.Group(noAppender ? null : Log.Appender, new DiagnosticsOptions { Heartbeat = TimeSpan.FromMilliseconds(300), MaxStreams = maxStreams }),
                });
            }

            public async Task<string> ServiceToken(params string[] scopes)
            {
                string owner = await Auth.TokenFor("Grid Owner");
                using HttpResponseMessage made = await Auth.Send(HttpMethod.Post, "/v1/tokens", owner, new { label = "test", scopes });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
                using JsonDocument body = JsonDocument.Parse(await made.Content.ReadAsStringAsync());
                return body.RootElement.GetProperty("token").GetString();
            }

            /// <summary>A diagnostics:read service token of an administrator of its own (a token carries its creator's id, and the per-administrator cap counts by it).</summary>
            public async Task<string> ServiceTokenOf(string first)
            {
                Auth.Accounts.Grant(Auth.Accounts.Add(first, "Tester", AuthFixture.Password, 0), Scopes.AccountGrantable);
                string owner = await Auth.TokenFor(first + " Tester");
                using HttpResponseMessage made = await Auth.Send(HttpMethod.Post, "/v1/tokens", owner, new { label = "test", scopes = new[] { "diagnostics:read" } });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
                using JsonDocument body = JsonDocument.Parse(await made.Content.ReadAsStringAsync());
                return body.RootElement.GetProperty("token").GetString();
            }

            public async Task<(HttpStatusCode Status, JsonElement Body)> SetLevel(string token, object body)
            {
                using HttpResponseMessage response = await Auth.Send(HttpMethod.Put, "/v1/diagnostics/log-level", token, body);
                string text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
            }

            public void Dispose()
            {
                Auth.Dispose();
                Log.Dispose();
            }
        }

        /// <summary>Reads server-sent events off the log stream, one at a time, with a timeout.</summary>
        private sealed class EventReader : IDisposable
        {
            private readonly HttpResponseMessage m_response;
            private readonly StreamReader m_reader;

            private EventReader(HttpResponseMessage response, Stream body)
            {
                m_response = response;
                m_reader = new StreamReader(body, Encoding.UTF8);
            }

            public static async Task<EventReader> Open(HttpClient http, string token, string lastEventId = null)
            {
                HttpRequestMessage request = AuthFixture.With(HttpMethod.Get, "/v1/diagnostics/log", token);
                if (lastEventId != null)
                    request.Headers.Add("Last-Event-ID", lastEventId);
                HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                return new EventReader(response, await response.Content.ReadAsStreamAsync());
            }

            public HttpResponseMessage Response => m_response;

            public async Task<List<string>> Next(TimeSpan timeout)
            {
                using CancellationTokenSource cancel = new CancellationTokenSource(timeout);
                List<string> block = new List<string>();
                while (true)
                {
                    string line = await m_reader.ReadLineAsync(cancel.Token);
                    if (line == null)
                        return block.Count == 0 ? null : block;
                    if (line.Length == 0)
                    {
                        if (block.Count > 0)
                            return block;
                        continue;
                    }
                    block.Add(line);
                }
            }

            /// <summary>The next log line event (skipping comments and gaps): its id and JSON.</summary>
            public async Task<(string Id, JsonElement Data)> NextLine(TimeSpan timeout)
            {
                DateTime until = DateTime.UtcNow + timeout;
                while (true)
                {
                    List<string> block = await Next(until - DateTime.UtcNow);
                    if (block == null)
                        throw new EndOfStreamException("the stream ended");
                    if (block.All(l => l.StartsWith(":", StringComparison.Ordinal)) || block.Any(l => l.StartsWith("event:", StringComparison.Ordinal)))
                        continue;
                    string id = block.Single(l => l.StartsWith("id: ", StringComparison.Ordinal)).Substring(4);
                    string data = block.Single(l => l.StartsWith("data: ", StringComparison.Ordinal)).Substring(6);
                    return (id, JsonDocument.Parse(data).RootElement.Clone());
                }
            }

            public async Task<bool> Ends(TimeSpan timeout)
            {
                DateTime until = DateTime.UtcNow + timeout;
                try
                {
                    while (DateTime.UtcNow < until)
                    {
                        if (await Next(until - DateTime.UtcNow) == null)
                            return true;
                    }
                }
                catch (OperationCanceledException)
                {
                    return false;
                }
                catch (IOException)
                {
                    return true;
                }
                catch (HttpRequestException)
                {
                    return true;
                }
                return false;
            }

            public void Dispose()
            {
                m_reader.Dispose();
                m_response.Dispose();
            }
        }

        [Test]
        public async Task TheStreamSendsTheScrollbackThenNewLogLinesAsJson()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:read");
            f.Log.Info("before the stream opened");

            using EventReader stream = await EventReader.Open(f.Auth.Http, token);
            Assert.That(stream.Response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(stream.Response.Content.Headers.ContentType.MediaType, Is.EqualTo("text/event-stream"));
            (string firstId, JsonElement first) = await stream.NextLine(Wait);
            f.Log.Log(Level.Warn, "while it was open");
            (string secondId, JsonElement second) = await stream.NextLine(Wait);

            Assert.That(first.GetProperty("text").GetString(), Does.Contain("before the stream opened"));
            Assert.That(first.GetProperty("level").GetString(), Is.EqualTo("INFO"));
            Assert.That(first.GetProperty("line").GetInt64(), Is.EqualTo(1));
            Assert.That(first.GetProperty("time").GetDateTimeOffset(), Is.EqualTo(DateTimeOffset.UtcNow).Within(TimeSpan.FromMinutes(1)));
            Assert.That(second.GetProperty("text").GetString(), Does.Contain("while it was open"));
            Assert.That(second.GetProperty("level").GetString(), Is.EqualTo("WARN"));
            Assert.That(firstId, Does.EndWith("-1"));
            Assert.That(secondId, Does.EndWith("-2"));
        }

        [Test]
        public async Task ACommandsOutputIsNeverInTheLogStream()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:read");
            using EventReader stream = await EventReader.Open(f.Auth.Http, token);

            f.Log.Console.Output("SOMEBODYS COMMAND OUTPUT");
            f.Log.Console.Notice("SOMEBODYS NOTICE");
            f.Log.Info("the log line");

            (_, JsonElement line) = await stream.NextLine(Wait);
            Assert.That(line.GetProperty("text").GetString(), Does.Contain("the log line"), "the first thing in the stream is the log line");
        }

        [Test]
        public async Task ResumingFromAnEventIdSendsOnlyWhatCameAfterIt()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:read");
            f.Log.Info("one");
            f.Log.Info("two");
            f.Log.Info("three");

            string id;
            using (EventReader first = await EventReader.Open(f.Auth.Http, token))
            {
                await first.NextLine(Wait);
                (id, _) = await first.NextLine(Wait);
            }
            using EventReader resumed = await EventReader.Open(f.Auth.Http, token, id);
            (_, JsonElement line) = await resumed.NextLine(Wait);

            Assert.That(line.GetProperty("text").GetString(), Does.Contain("three"));
        }

        [Test]
        public async Task TheStreamSendsHeartbeats()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:read");

            using EventReader stream = await EventReader.Open(f.Auth.Http, token);
            List<string> greeting = await stream.Next(Wait);
            List<string> heartbeat = await stream.Next(Wait);

            Assert.That(greeting, Is.EqualTo(new[] { ": log stream" }));
            Assert.That(heartbeat, Is.EqualTo(new[] { ": heartbeat" }));
        }

        [Test]
        public async Task ARevokedTokenEndsTheStreamAtTheNextHeartbeat()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string admin = await f.Auth.TokenFor("Grid Owner");
            string reader = await f.ServiceToken("diagnostics:read");

            using EventReader stream = await EventReader.Open(f.Auth.Http, reader);
            Assert.That(await stream.Next(Wait), Is.EqualTo(new[] { ": log stream" }));
            using (HttpResponseMessage revoked = await f.Auth.Send(HttpMethod.Post, "/v1/tokens/revoke-all?user=" + f.Auth.Admin.ID, admin))
                Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            Assert.That(await stream.Ends(TimeSpan.FromSeconds(5)), Is.True, "the stream ended");
            using HttpResponseMessage again = await f.Auth.Send(HttpMethod.Get, "/v1/diagnostics/log", reader);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }

        [Test]
        public async Task OnlySixteenStreamsAreOpenAtOnceOnAProcess()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture(maxStreams: 4);
            List<EventReader> open = new List<EventReader>();
            try
            {
                // Four administrators each open one: the per-administrator cap (3) is not what stops the fifth.
                for (int i = 0; i < 4; i++)
                {
                    string token = await f.ServiceTokenOf("Reader" + i);
                    EventReader stream = await EventReader.Open(f.Auth.Http, token);
                    open.Add(stream);
                    Assert.That(stream.Response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "reader " + i);
                    await stream.Next(Wait);
                }

                string last = await f.ServiceTokenOf("Reader4");
                using HttpResponseMessage fifth = await f.Auth.Send(HttpMethod.Get, "/v1/diagnostics/log", last);
                Assert.That(fifth.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                Assert.That(JsonDocument.Parse(await fifth.Content.ReadAsStringAsync()).RootElement.GetProperty("error").GetString(), Is.EqualTo("unavailable"));
            }
            finally
            {
                foreach (EventReader stream in open)
                    stream.Dispose();
            }
        }

        [Test]
        public async Task OneAdministratorHoldsAtMostThreeStreams()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:read");
            List<EventReader> open = new List<EventReader>();
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    EventReader stream = await EventReader.Open(f.Auth.Http, token);
                    open.Add(stream);
                    await stream.Next(Wait);
                }

                using HttpResponseMessage fourth = await f.Auth.Send(HttpMethod.Get, "/v1/diagnostics/log", token);
                Assert.That(fourth.StatusCode, Is.EqualTo((HttpStatusCode)429));
            }
            finally
            {
                foreach (EventReader stream in open)
                    stream.Dispose();
            }
        }

        [Test]
        public async Task EveryLineIsCleanedBeforeItIsSent()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:read");
            f.Log.Info("scrollback: http://sim.example.org:9000/CAPS/aaaaaaaa-1111-2222-3333-444444444444/ and Pwd=scrollbackPw");
            using EventReader stream = await EventReader.Open(f.Auth.Http, token);
            f.Log.Info("live: Authorization: Bearer " + new string('Q', 20) + "7" + new string('z', 43) + " from bob@example.org");
            f.Log.Log(Level.Error, "boom", new InvalidOperationException("Server=db;Uid=a;Pwd=exceptionPw;Database=x"));

            StringBuilder seen = new StringBuilder();
            for (int i = 0; i < 3; i++)
                seen.AppendLine((await stream.NextLine(Wait)).Data.GetProperty("text").GetString());

            string text = seen.ToString();
            Assert.That(text, Does.Not.Contain("aaaaaaaa-1111").And.Not.Contain("scrollbackPw").And.Not.Contain("QQQQQQQQQQ").And.Not.Contain("bob@example.org").And.Not.Contain("exceptionPw"));
            Assert.That(text, Does.Contain("[redacted"));
        }

        [Test]
        public async Task TheLogNeedsDiagnosticsReadAndNothingElseOpensIt()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            using HttpResponseMessage none = await f.Auth.Send(HttpMethod.Get, "/v1/diagnostics/log", null);
            Assert.That(none.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

            string writer = await f.ServiceToken("diagnostics:write", "jobs:read", "console:read");
            using HttpResponseMessage denied = await f.Auth.Send(HttpMethod.Get, "/v1/diagnostics/log", writer);
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden), "diagnostics:write is not diagnostics:read, and console:read is not either");
        }

        [Test]
        public async Task AProcessWithNoConsoleAppenderAnswers503ForTheLogAndTheLevel()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture(noAppender: true);
            string token = await f.ServiceToken("diagnostics:read", "diagnostics:write");

            using HttpResponseMessage log = await f.Auth.Send(HttpMethod.Get, "/v1/diagnostics/log", token);
            Assert.That(log.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            (HttpStatusCode level, _) = await f.SetLevel(token, new { level = "INFO" });
            Assert.That(level, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        }

        [Test]
        public async Task TheLevelIsSetAndTheLogFollowsIt()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:read", "diagnostics:write");
            using EventReader stream = await EventReader.Open(f.Auth.Http, token);
            await stream.Next(Wait);

            (HttpStatusCode status, JsonElement body) = await f.SetLevel(token, new { level = "warn" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("level").GetString(), Is.EqualTo("WARN"), "the canonical name");
            Assert.That(body.GetProperty("previous").GetString(), Is.EqualTo("ALL"));
            Assert.That(f.Log.Appender.Threshold, Is.EqualTo(Level.Warn));
            f.Log.Info("dropped now");
            f.Log.Log(Level.Error, "still here");
            (_, JsonElement line) = await stream.NextLine(Wait);
            Assert.That(line.GetProperty("text").GetString(), Does.Contain("still here"));
        }

        [TestCase("DEBUG", "DEBUG")]
        [TestCase("Info", "INFO")]
        [TestCase("WARN", "WARN")]
        [TestCase("error", "ERROR")]
        public async Task TheFourLevelsAreAccepted(string given, string canonical)
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:write");

            (HttpStatusCode status, JsonElement body) = await f.SetLevel(token, new { level = given });

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("level").GetString(), Is.EqualTo(canonical));
        }

        [TestCase("OFF")]
        [TestCase("ALL")]
        [TestCase("FATAL")]
        [TestCase("TRACE")]
        [TestCase("")]
        [TestCase("DEBUG\nINFO")]
        [TestCase("de bug")]
        public async Task ALevelOutsideTheFourIsRefusedAndNothingChanges(string given)
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:write");

            (HttpStatusCode status, JsonElement body) = await f.SetLevel(token, new { level = given });

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("invalid_request"));
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("DEBUG, INFO, WARN or ERROR"));
            Assert.That(f.Log.Appender.Threshold, Is.EqualTo(Level.All), "the console was not silenced or changed");
        }

        [Test]
        public async Task ABodyWithNoLevelIsRefused()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:write");

            Assert.That((await f.SetLevel(token, new { })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That((await f.SetLevel(token, new { lvl = "INFO" })).Status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(f.Log.Appender.Threshold, Is.EqualTo(Level.All));
        }

        [Test]
        public async Task TheLevelNeedsDiagnosticsWriteAndAReaderCannotSetIt()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            Assert.That((await f.SetLevel(null, new { level = "INFO" })).Status, Is.EqualTo(HttpStatusCode.Unauthorized));

            string reader = await f.ServiceToken("diagnostics:read", "jobs:read", "process:control", "console:execute");
            (HttpStatusCode status, JsonElement body) = await f.SetLevel(reader, new { level = "ERROR" });

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("forbidden"));
            Assert.That(f.Log.Appender.Threshold, Is.EqualTo(Level.All), "nothing changed");
        }

        [Test]
        public async Task AnObserverCannotSetTheLevel()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string observer = await f.ServiceToken(Halcyon.Security.AdminScopes.Observer.Where(s => s != Halcyon.Security.AdminScopes.AuthLogin).ToArray());

            Assert.That((await f.SetLevel(observer, new { level = "DEBUG" })).Status, Is.EqualTo(HttpStatusCode.Forbidden));
            using EventReader stream = await EventReader.Open(f.Auth.Http, observer);
            Assert.That(stream.Response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "an observer may read the (cleaned) log");
        }

        [Test]
        public async Task ALevelChangeIsAuditedByIdAndNothingTheCallerTypedIsLogged()
        {
            using LogCapture capture = new LogCapture();
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:write");

            await f.SetLevel(token, new { level = "debug" });
            await f.SetLevel(token, new { level = "SILENCE-EVERYTHING-xyz" });

            string[] audit = capture.Lines.Where(l => l.StartsWith("[ADMIN-API] user")).ToArray();
            Assert.That(audit, Has.Some.Matches("^\\[ADMIN-API\\] user [0-9a-f-]{36} token [0-9a-f]+ kind service op diagnostics\\.log-level\\.debug target log outcome ok job -$"));
            Assert.That(string.Join("\n", capture.Lines), Does.Not.Contain("SILENCE-EVERYTHING-xyz").And.Not.Contain(token));
        }

        [Test]
        public async Task AuditLinesReachTheConsoleAndTheStreamAtEveryPermittedLevel()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            f.Log.AttachToRepository();
            List<string> tap = new List<string>();
            f.Log.Appender.LogLine += (utc, level, text) => { lock (tap) tap.Add(text); };
            string token = await f.ServiceToken("diagnostics:read", "diagnostics:write");
            using EventReader stream = await EventReader.Open(f.Auth.Http, token);

            int changes = 0;
            foreach (string level in new[] { "ERROR", "WARN", "INFO", "DEBUG" })
            {
                lock (tap)
                    tap.Clear();
                Assert.That((await f.SetLevel(token, new { level })).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await f.SetLevel(token, new { level = "ERROR" })).Status, Is.EqualTo(HttpStatusCode.OK));
                Assert.That((await f.SetLevel(token, new { level })).Status, Is.EqualTo(HttpStatusCode.OK));
                changes += 3;

                string[] audit;
                lock (tap)
                    audit = tap.Where(t => t.Contains("[ADMIN-API] user")).ToArray();
                // Three changes, each with the line written before it is applied and the line that records its end, all of them, whatever the level became.
                string all = "at the console, after setting " + level + ":\n" + string.Join("\n", audit);
                Assert.That(audit.Count(a => a.Contains("outcome started")), Is.EqualTo(3), all);
                Assert.That(audit.Count(a => a.Contains("outcome ok")), Is.EqualTo(3), all);
                Assert.That(audit[0], Does.Contain("outcome started"), "the change is written before it is applied");
            }

            // The stream saw the same, including what was logged while the level was ERROR.
            List<string> seen = new List<string>();
            DateTime until = DateTime.UtcNow + Wait;
            while (DateTime.UtcNow < until && seen.Count(t => t.Contains("outcome ok")) < changes)
            {
                (_, JsonElement line) = await stream.NextLine(Wait);
                string text = line.GetProperty("text").GetString();
                if (text.Contains("[ADMIN-API] user"))
                    seen.Add(text);
            }
            Assert.That(seen.Count(t => t.Contains("outcome ok")), Is.EqualTo(changes), "every audit line, at every level, reached the stream");
            Assert.That(seen.Count(t => t.Contains("outcome started")), Is.EqualTo(changes));
        }

        [Test]
        public async Task OnlyTheAuditLoggerIsExemptFromTheLevel()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            f.Log.AttachToRepository();
            string token = await f.ServiceToken("diagnostics:write");
            await f.SetLevel(token, new { level = "ERROR" });
            List<string> tap = new List<string>();
            f.Log.Appender.LogLine += (utc, level, text) => { lock (tap) tap.Add(text); };

            log4net.LogManager.GetLogger(typeof(DiagnosticsRouteTests)).Info("[ADMIN-API] user - an ordinary logger that looks like the audit");
            log4net.LogManager.GetLogger(typeof(DiagnosticsRouteTests)).Error("an error still shows");

            lock (tap)
            {
                Assert.That(tap, Has.Count.EqualTo(1));
                Assert.That(tap[0], Does.Contain("an error still shows"));
            }
        }

        [Test]
        public async Task ALevelChangeIsRateLimitedAsAWrite()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture(s => s.RateLimitWritePerMinute = 3);
            string token = await f.ServiceToken("diagnostics:write");

            List<HttpStatusCode> statuses = new List<HttpStatusCode>();
            for (int i = 0; i < 5; i++)
                statuses.Add((await f.SetLevel(token, new { level = i % 2 == 0 ? "INFO" : "WARN" })).Status);

            Assert.That(statuses.Take(3), Has.All.EqualTo(HttpStatusCode.OK));
            Assert.That(statuses.Skip(3), Has.All.EqualTo((HttpStatusCode)429));
        }

        [Test]
        public async Task TheGroupIsInTheCapabilitiesAndTheOpenApiDocument()
        {
            using DiagnosticsFixture f = new DiagnosticsFixture();
            string token = await f.ServiceToken("diagnostics:read");

            using HttpResponseMessage capabilities = await f.Auth.Send(HttpMethod.Get, "/v1/capabilities", token);
            using JsonDocument caps = JsonDocument.Parse(await capabilities.Content.ReadAsStringAsync());
            Assert.That(caps.RootElement.GetProperty("groups").EnumerateArray().Select(e => e.GetString()), Does.Contain("diagnostics"));

            using HttpResponseMessage openapi = await f.Auth.Http.GetAsync("/v1/openapi.json");
            using JsonDocument document = JsonDocument.Parse(await openapi.Content.ReadAsStringAsync());
            JsonElement paths = document.RootElement.GetProperty("paths");
            Assert.That(paths.GetProperty("/v1/diagnostics/log").GetProperty("get").GetProperty("responses").GetProperty("200").GetProperty("content").EnumerateObject().Select(p => p.Name), Does.Contain("text/event-stream"));
            Assert.That(paths.GetProperty("/v1/diagnostics/log-level").TryGetProperty("put", out _), Is.True);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>
    /// The commands of handoff brief 43 stage 4 (diagnostics): <c>log tail</c>, <c>log set-level</c>, <c>running-region owners|object</c>, <c>agent caps</c> and <c>user password-stats</c>, and the region
    /// column of <c>running-region agents</c>. <c>CommandTableTests</c> holds each to the API's OpenAPI document and the docs' route table; here, what the tool sends and prints: the log is text a
    /// server sent, so it is cleaned before it reaches a terminal, and a stream that is not the one asked for is a bad answer.
    /// </summary>
    [TestFixture]
    public sealed class Stage4CommandTests
    {
        private const string Token = "hl-0123456789abcdef0123456789abcdef0123456789abcdef";
        private const string Region = "123e4567-e89b-12d3-a456-426614174000";
        private const string Agent = "223e4567-e89b-12d3-a456-426614174000";

        private static Dictionary<string, string> Shell()
        {
            return new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:9701", ["HALCYON_ADMIN_TOKEN"] = Token };
        }

        /// <summary>A server that answers a stream with the bytes a test chooses and then ends it.</summary>
        private sealed class StreamHandler : HttpMessageHandler
        {
            private readonly string m_text;
            public readonly List<HttpRequestMessage> Requests = new List<HttpRequestMessage>();

            public StreamHandler(string text)
            {
                m_text = text;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                Requests.Add(request);
                HttpResponseMessage response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(m_text)) };
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
                return Task.FromResult(response);
            }
        }

        private static Task<CliResult> Tail(string stream, StreamHandler handler = null, params string[] extra)
        {
            return Cli.Run(Shell(), new[] { "log", "tail" }.Concat(extra).ToArray(), handler: handler ?? new StreamHandler(stream));
        }

        [Test]
        public async Task LogTailPrintsTimeLevelAndTextOneLinePerEntryAndCleansWhatTheServerSent()
        {
            StreamHandler handler = new StreamHandler(": log stream\n\n"
                + "id: 0a1b2c3d-1\ndata: {\"line\":1,\"time\":\"2026-11-18T12:00:01+00:00\",\"level\":\"INFO\",\"text\":\"Region up\"}\n\n"
                + ": heartbeat\n\n"
                + "id: 0a1b2c3d-2\ndata: {\"line\":2,\"time\":\"2026-11-18T12:00:02+00:00\",\"level\":\"WARN\",\"text\":\"red \\u001b[31mtext\\u202Eevil\\u0007 \\nsecond line\"}\n\n"
                + "event: gap\ndata: {\"missed\":4}\n\n");

            CliResult result = await Tail(null, handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out.Any(c => c == (char)27 || c == (char)0x202E || c == (char)7), Is.False, "control and bidirectional characters were cleaned");
            // The tool ends a line with the platform's newline, so a Windows run has a CR before each LF: trim it.
            string[] lines = result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            Assert.That(lines[0], Is.EqualTo("2026-11-18T12:00:01+00:00  INFO  Region up"));
            Assert.That(lines[1], Does.StartWith("2026-11-18T12:00:02+00:00  WARN  red ").And.Contain("text").And.Contain("evil"));
            Assert.That(lines.Last(), Is.EqualTo("(gap) 4 lines were missed"));
            Assert.That(lines.Length, Is.EqualTo(3), "a line break inside a log line did not make a line that looks like a log line of its own");
            Assert.That(handler.Requests.Single().RequestUri.AbsolutePath, Is.EqualTo("/v1/diagnostics/log"));
            Assert.That(handler.Requests.Single().Headers.Accept.ToString(), Does.Contain("text/event-stream"));
        }

        [Test]
        public async Task LogTailSendsLastEventIdAndStopsAtMaxEvents()
        {
            StreamHandler handler = new StreamHandler(string.Concat(Enumerable.Range(1, 5).Select(i => "id: 0a1b2c3d-" + i + "\ndata: {\"line\":" + i + ",\"time\":\"2026-11-18T12:00:00+00:00\",\"level\":\"INFO\",\"text\":\"n" + i + "\"}\n\n")));

            CliResult result = await Tail(null, handler, "--max-events", "2", "--last-event-id", "0a1b2c3d-9");

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries), Has.Length.EqualTo(2));
            Assert.That(result.Error, Does.Contain("stopped after 2 events"));
            Assert.That(handler.Requests.Single().Headers.GetValues("Last-Event-ID").Single(), Is.EqualTo("0a1b2c3d-9"));
        }

        [Test]
        public async Task LogTailInJsonPrintsOneCleanedObjectPerLine()
        {
            CliResult result = await Tail("data: {\"line\":1,\"time\":\"2026-11-18T12:00:00+00:00\",\"level\":\"ERROR\",\"text\":\"a\\u001bb\"}\n\n", null, "--json");

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            JsonElement line = JsonDocument.Parse(result.Out.Trim()).RootElement;
            Assert.That(line.GetProperty("level").GetString(), Is.EqualTo("ERROR"));
            Assert.That(line.GetProperty("text").GetString().Any(c => c == (char)27), Is.False);
        }

        [Test]
        public async Task LogTailRefusesAnEntryThatIsNotJsonAndAnAnswerThatIsNotAStream()
        {
            CliResult notJson = await Tail("data: <html>\n\n");
            Assert.That(notJson.Exit, Is.EqualTo(1));
            Assert.That(notJson.Error, Does.Contain("bad_answer"));

            CliResult notAStream = await Cli.Run(Shell(), new[] { "log", "tail" }, handler: new RecordingHandler(200, "{}"));
            Assert.That(notAStream.Exit, Is.EqualTo(1));
            Assert.That(notAStream.Error, Does.Contain("not an event stream"));
        }

        [Test]
        public async Task LogSetLevelSendsTheLevelAndShowsWhatItReplaced()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"level\":\"DEBUG\",\"previous\":\"ALL\"}");

            CliResult result = await Cli.Run(Shell(), new[] { "log", "set-level", "--level", "debug" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            (string method, string uri, _, string body) = handler.Sent.Single();
            Assert.That((method, uri, body), Is.EqualTo(("PUT", "http://127.0.0.1:9701/v1/diagnostics/log-level", "{\"level\":\"debug\"}")));
            Assert.That(result.Out, Does.Contain("DEBUG").And.Contain("ALL"));

            Assert.That((await Cli.Run(Shell(), new[] { "log", "set-level" }, handler: handler)).Exit, Is.EqualTo(2), "the level is required");
            Assert.That(handler.Sent, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task OwnersObjectCapabilitiesAndPasswordStatsAreReadsOfTheirRoutes()
        {
            RecordingHandler owners = new RecordingHandler(200, "{\"owners\":[{\"ownerId\":\"" + Agent + "\",\"name\":\"Big Builder\",\"objects\":2,\"prims\":9}],\"truncated\":false}");
            CliResult ownersResult = await Cli.Run(Shell(), new[] { "running-region", "owners", Region, "--min-prims", "3" }, handler: owners);
            Assert.That(ownersResult.Exit, Is.EqualTo(0), ownersResult.Error);
            Assert.That(owners.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/running-regions/" + Region + "/owners?minPrims=3"));
            Assert.That(ownersResult.Out, Does.Contain("Big Builder").And.Contain("9"));
            Assert.That((await Cli.Run(Shell(), new[] { "running-region", "owners", Region, "--min-prims", "-1" }, handler: owners)).Exit, Is.EqualTo(2), "a threshold that is not in range is refused before a request");

            RecordingHandler obj = new RecordingHandler(200, "{\"id\":\"" + Agent + "\",\"localId\":7,\"name\":\"Lamp\",\"isRoot\":true,\"position\":{\"x\":1,\"y\":2,\"z\":3},\"root\":{\"id\":\"" + Agent + "\",\"localId\":7,\"name\":\"Lamp\",\"position\":{\"x\":1,\"y\":2,\"z\":3}}}");
            CliResult objectResult = await Cli.Run(Shell(), new[] { "running-region", "object", Region, Agent }, handler: obj);
            Assert.That(objectResult.Exit, Is.EqualTo(0), objectResult.Error);
            Assert.That(obj.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/running-regions/" + Region + "/objects/" + Agent));
            Assert.That(objectResult.Out, Does.Contain("Lamp"));

            RecordingHandler caps = new RecordingHandler(200, "{\"agentId\":\"" + Agent + "\",\"capabilities\":[\"GetTexture\",\"SEED\"]}");
            CliResult capsResult = await Cli.Run(Shell(), new[] { "agent", "caps", Region, Agent }, handler: caps);
            Assert.That(capsResult.Exit, Is.EqualTo(0), capsResult.Error);
            Assert.That(caps.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/running-regions/" + Region + "/agents/" + Agent + "/capabilities"));
            Assert.That(capsResult.Out, Does.Contain("GetTexture").And.Contain("SEED"));

            RecordingHandler stats = new RecordingHandler(200, "{\"argon2id\":5,\"legacyOnly\":3,\"unsaltedLegacy\":2,\"blocked\":1,\"total\":9}");
            CliResult statsResult = await Cli.Run(Shell(), new[] { "user", "password-stats" }, handler: stats);
            Assert.That(statsResult.Exit, Is.EqualTo(0), statsResult.Error);
            Assert.That(stats.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/users/password-stats"));
            Assert.That(statsResult.Out, Does.Contain("legacyOnly").And.Contain("9"));
        }

        [Test]
        public async Task AgentsShowTheRegionTheyAreIn()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"agents\":[{\"id\":\"" + Agent + "\",\"name\":\"Root Resident\",\"kind\":\"root\",\"regionId\":\"" + Region + "\"}]}");

            CliResult result = await Cli.Run(Shell(), new[] { "running-region", "agents", Region }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Does.Contain("regionId").And.Contain(Region).And.Contain("Root Resident"));
        }

        [Test]
        public async Task ProcessInfoIsStillTheOneCommandForTheProcess()
        {
            RecordingHandler handler = new RecordingHandler(200, "{\"name\":\"simulator-9000\",\"version\":\"1\",\"startedAt\":\"2026-11-18T12:00:00+00:00\",\"uptimeSeconds\":5,\"runId\":\"0a1b2c3d\",\"regions\":[],\"exitCodes\":{\"restart\":63,\"shutdown\":64,\"signal\":0}}");

            CliResult result = await Cli.Run(Shell(), new[] { "process", "info" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Uri, Is.EqualTo("http://127.0.0.1:9701/v1/process"));
            Assert.That(result.Out, Does.Contain("simulator-9000"));
        }
    }
}

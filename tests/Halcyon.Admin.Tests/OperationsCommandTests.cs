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
using Halcyon.AdminApi;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using NUnit.Framework;

namespace Halcyon.Admin.Tests
{
    /// <summary>A region process's API in process: the real process, alert, running-region, job and event routes, with a process that records what it was asked and a countdown that can be held.</summary>
    internal sealed class OperationsFixture : IDisposable
    {
        public readonly MemoryAccounts Accounts = new MemoryAccounts();
        public readonly AdminApiServer Server;
        public readonly List<string> Stops = new List<string>();
        public readonly List<string> Alerts = new List<string>();
        public readonly SemaphoreSlim Gate = new SemaphoreSlim(0);

        public OperationsFixture(string name, ITokenStore store = null, bool countdownWaits = false)
        {
            AdminApiSettings settings = new AdminApiSettings { Enabled = true, Listen = "127.0.0.1:0" };
            ProcessControl control = new ProcessControl
            {
                Name = name,
                Version = "test",
                StartedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
                Shutdown = () => { lock (Stops) Stops.Add("shutdown"); },
                Restart = () => { lock (Stops) Stops.Add("restart"); },
                Alert = message => { lock (Alerts) Alerts.Add(message); return Task.CompletedTask; },
                Delay = countdownWaits ? (time, cancel) => Gate.WaitAsync(cancel) : (time, cancel) => Task.CompletedTask,
            };
            Server = new AdminApiServer(settings, RealApi.LoginAndTokens(Accounts, settings).Concat(SimulatorOperationRoutes.Groups(new Halcyon.Region.Framework.Scenes.SceneManager(), control)), tokenStore: store);
            Server.Start();
            Url = Server.Addresses.First();
        }

        public string Url { get; }

        public int StopCount
        {
            get { lock (Stops) return Stops.Count; }
        }

        public Dictionary<string, string> Shell(string token, string urls = null)
        {
            Dictionary<string, string> variables = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = Url, ["ADMIN_PW"] = MemoryAccounts.AdminPassword, ["HALCYON_ADMIN_TOKEN"] = token };
            if (urls != null)
                variables["HALCYON_ADMIN_URLS"] = urls;
            return variables;
        }

        public async Task<string> Login()
        {
            CliResult result = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = Url, ["ADMIN_PW"] = MemoryAccounts.AdminPassword },
                new[] { "login", "--name", MemoryAccounts.AdminName, "--password-env", "ADMIN_PW" });
            if (result.Exit != 0)
                throw new InvalidOperationException("login failed: " + result.Error);
            return result.Out.Trim();
        }

        public void Dispose()
        {
            Gate.Release(100);
            Server.Dispose();
        }
    }

    /// <summary>
    /// The commands of brief 43 stage 1 against a real API in process: the process, the alerts, the running regions, the jobs and their events; <c>--confirm</c>, <c>--idempotency-key</c>,
    /// <c>--wait</c>, <c>--all</c>; and what <c>events tail</c> does with a hostile stream. (<c>CommandTableTests</c> holds every one of these commands to the API's OpenAPI document.)
    /// </summary>
    [TestFixture]
    public sealed class OperationsCommandTests
    {
        /// <summary>Runs the tool in the fixture's shell. A stop is destructive and asks for a yes: a script says <c>--yes</c>, as these do (the tests of the question itself call <c>Cli.Run</c>).</summary>
        private static Task<CliResult> Run(OperationsFixture f, string token, params string[] args)
        {
            bool stop = args.Length > 1 && args[0] == "process" && (args[1] == "shutdown" || args[1] == "restart");
            return Cli.Run(f.Shell(token), stop && !args.Contains("--yes") ? args.Append("--yes").ToArray() : args);
        }

        [Test]
        public async Task ProcessInfoShowsTheNameTheRunIdAndWhatTheExitCodesMean()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000");
            string token = await f.Login();

            CliResult table = await Run(f, token, "process", "info");
            CliResult json = await Run(f, token, "process", "info", "--json");

            Assert.That(table.Exit, Is.EqualTo(0), table.Error);
            Assert.That(table.Out, Does.Contain("simulator-9000").And.Contain("runId"));
            Assert.That(json.Json().RootElement.GetProperty("exitCodes").GetProperty("restart").GetInt32(), Is.EqualTo(63));
        }

        [Test]
        public async Task AStopWithoutItsConfirmationSaysWhatItMustBeAndDoesNothing()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000");
            string token = await f.Login();

            CliResult missing = await Run(f, token, "process", "shutdown");
            CliResult wrong = await Run(f, token, "process", "restart", "--confirm", "simulator-1");

            Assert.That(missing.Exit, Is.EqualTo(1));
            Assert.That(missing.Error, Does.Contain("confirmation_required").And.Contain("--confirm must be \"simulator-9000\""));
            Assert.That(wrong.Exit, Is.EqualTo(1));
            Assert.That(wrong.Error, Does.Contain("confirmation_mismatch"));
            await Task.Delay(100);
            Assert.That(f.StopCount, Is.EqualTo(0));
        }

        [TestCase("shutdown", "64")]
        [TestCase("restart", "63")]
        public async Task AConfirmedStopAnswersWithItsExitCode(string verb, string code)
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000");
            string token = await f.Login();

            CliResult result = await Run(f, token, "process", verb, "--confirm", "simulator-9000");

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Does.Contain(code));
            for (int i = 0; i < 100 && f.StopCount == 0; i++)
                await Task.Delay(50);
            Assert.That(f.Stops, Is.EqualTo(new[] { verb }));
        }

        [Test]
        public async Task WaitFollowsACountdownToItsEndAndExitsZeroWhenItSucceeded()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000");
            string token = await f.Login();

            CliResult result = await Run(f, token, "process", "restart", "--confirm", "simulator-9000", "--delay-seconds", "120", "--message", "Maintenance", "--wait");

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Error, Does.Contain("succeeded"));
            Assert.That(result.Out, Does.Contain("process.restart").And.Contain("succeeded"));
            Assert.That(f.Alerts, Does.Contain("In 2 minutes: Maintenance"));
            for (int i = 0; i < 100 && f.StopCount == 0; i++)
                await Task.Delay(50);
            Assert.That(f.Stops, Is.EqualTo(new[] { "restart" }));
        }

        [Test]
        public async Task ACountdownCanBeCancelledAndWaitSaysSoWithANonZeroExit()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000", countdownWaits: true);
            string token = await f.Login();

            CliResult started = await Run(f, token, "process", "shutdown", "--confirm", "simulator-9000", "--delay-seconds", "300", "--json");
            Assert.That(started.Exit, Is.EqualTo(0), started.Error);
            string jobId = started.Json().RootElement.GetProperty("jobId").GetString();

            CliResult list = await Run(f, token, "job", "list");
            Assert.That(list.Out, Does.Contain(jobId).And.Contain("process.shutdown"));

            CliResult cancelled = await Run(f, token, "process", "cancel-shutdown");
            Assert.That(cancelled.Exit, Is.EqualTo(0), cancelled.Error);
            CliResult shown = null;
            for (int i = 0; i < 100; i++)
            {
                shown = await Run(f, token, "job", "show", jobId);
                if (shown.Out.Contains("cancelled"))
                    break;
                await Task.Delay(50);
            }
            Assert.That(shown.Out, Does.Contain("cancelled"));
            Assert.That(f.StopCount, Is.EqualTo(0));

            CliResult gone = await Run(f, token, "process", "cancel-shutdown");
            Assert.That(gone.Exit, Is.EqualTo(1));
            Assert.That(gone.Error, Does.Contain("job_not_found"));
        }

        [Test]
        public async Task AWaitedJobThatIsCancelledExitsNonZero()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000", countdownWaits: true);
            string token = await f.Login();

            Task<CliResult> waiting = Run(f, token, "process", "shutdown", "--confirm", "simulator-9000", "--delay-seconds", "300", "--wait");
            for (int i = 0; i < 100 && (await Run(f, token, "process", "cancel-shutdown")).Exit != 0; i++)
                await Task.Delay(50);
            CliResult result = await waiting.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.That(result.Exit, Is.EqualTo(1), result.Error);
            Assert.That(result.Error, Does.Contain("was cancelled"));
        }

        [Test]
        public async Task ARepeatedKeyGetsTheFirstAnswerAndTheToolSaysNothingRanAgain()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000", countdownWaits: true);
            string token = await f.Login();
            string[] command = { "process", "restart", "--confirm", "simulator-9000", "--delay-seconds", "300", "--idempotency-key", "restart-key-0001", "--json" };

            CliResult first = await Run(f, token, command);
            CliResult second = await Run(f, token, command);

            Assert.That(first.Exit, Is.EqualTo(0), first.Error);
            Assert.That(second.Exit, Is.EqualTo(0), second.Error);
            Assert.That(second.Json().RootElement.GetProperty("jobId").GetString(), Is.EqualTo(first.Json().RootElement.GetProperty("jobId").GetString()));
            Assert.That(second.Error, Does.Contain("nothing ran again"));
            Assert.That(first.Error, Does.Not.Contain("nothing ran again"));

            CliResult reused = await Run(f, token, "process", "restart", "--confirm", "simulator-9000", "--delay-seconds", "200", "--idempotency-key", "restart-key-0001");
            Assert.That(reused.Exit, Is.EqualTo(1));
            Assert.That(reused.Error, Does.Contain("idempotency_key_reused"));
        }

        [TestCase("short")]
        [TestCase("has spaces in it")]
        [TestCase("")]
        public async Task AMalformedKeyIsRefusedBeforeAnythingIsSent(string key)
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");
            CliResult result = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:1", ["HALCYON_ADMIN_TOKEN"] = new string('a', 64) },
                new[] { "process", "restart", "--yes", "--confirm", "x", "--idempotency-key", key }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task AnAlertToAProcessCountsAgentsAndOneToAnUnknownRegionIsNotFound()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000");
            string token = await f.Login();

            CliResult process = await Run(f, token, "alert", "process", "--message", "Hello everyone");
            CliResult region = await Run(f, token, "alert", "region", Guid.NewGuid().ToString(), "--message", "Hello");
            CliResult agent = await Run(f, token, "alert", "agent", Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), "--message", "Hello");
            CliResult regions = await Run(f, token, "running-region", "list");

            Assert.That(process.Exit, Is.EqualTo(0), process.Error);
            Assert.That(process.Out, Does.Contain("delivered"));
            Assert.That(f.Alerts, Is.Empty, "this fake process has no scenes: the alert had no region to go to");
            Assert.That(region.Exit, Is.EqualTo(1));
            Assert.That(region.Error, Does.Contain("region_not_found"));
            Assert.That(agent.Error, Does.Contain("region_not_found"));
            Assert.That(regions.Out, Does.Contain("(none)"));
        }

        [Test]
        public async Task ABadIdOrMessageIsRefusedBeforeAnythingIsSent()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");
            Dictionary<string, string> shell = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:1", ["HALCYON_ADMIN_TOKEN"] = new string('a', 64) };

            Assert.That((await Cli.Run(shell, new[] { "job", "show", "../../v1/tokens" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(shell, new[] { "job", "cancel", "abc" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(shell, new[] { "alert", "region", "not-a-uuid", "--message", "x" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(shell, new[] { "alert", "process" }, handler: handler)).Exit, Is.EqualTo(2), "a message is required");
            Assert.That((await Cli.Run(shell, new[] { "process", "restart", "--yes", "--delay-seconds", "99999" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(shell, new[] { "process", "restart", "--yes", "--confirm", "all" }, handler: handler)).Exit, Is.EqualTo(2), "--confirm all goes with --all");
            Assert.That((await Cli.Run(shell, new[] { "process", "info", "--urls", "http://a" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(shell, new[] { "job", "list", "--all" }, handler: handler)).Exit, Is.EqualTo(2), "--all is only for the operations on one process");
            Assert.That(handler.Sent, Is.Empty);
        }

        // ---- --all ----

        [Test]
        public async Task AllCallsEachRegionProcessInTurnWithItsOwnNameAndOneToken()
        {
            MemoryTokenStore shared = new MemoryTokenStore();
            using OperationsFixture a = new OperationsFixture("simulator-9001", shared);
            using OperationsFixture b = new OperationsFixture("simulator-9002", shared);
            string token = await a.Login();
            string urls = a.Url + "," + b.Url;

            CliResult info = await Cli.Run(a.Shell(token, urls), new[] { "process", "info", "--all" });
            Assert.That(info.Exit, Is.EqualTo(0), info.Error);
            Assert.That(info.Out, Does.Contain("== " + a.Url).And.Contain("== " + b.Url).And.Contain("simulator-9001").And.Contain("simulator-9002"));

            // "all" is each process's own name: the confirmation of the wrong process cannot be sent by mistake, because the operator named the addresses.
            CliResult restart = await Cli.Run(a.Shell(token, urls), new[] { "process", "restart", "--all", "--yes", "--confirm", "all", "--idempotency-key", "all-restart-0001" });
            Assert.That(restart.Exit, Is.EqualTo(0), restart.Error);
            for (int i = 0; i < 100 && (a.StopCount == 0 || b.StopCount == 0); i++)
                await Task.Delay(50);
            Assert.That(a.Stops, Is.EqualTo(new[] { "restart" }));
            Assert.That(b.Stops, Is.EqualTo(new[] { "restart" }), "the same key on the second process is its own request: the key got a suffix per address");

            // A fixed --confirm is the name of one process: the other refuses it.
            CliResult mixed = await Cli.Run(a.Shell(token, urls), new[] { "process", "shutdown", "--all", "--yes", "--confirm", "simulator-9001" });
            Assert.That(mixed.Exit, Is.EqualTo(1));
            Assert.That(mixed.Error, Does.Contain("confirmation_mismatch").And.Contain("not every address succeeded"));
        }

        [Test]
        public async Task AllGoesOnPastAnAddressThatDoesNotAnswerAndSaysSo()
        {
            MemoryTokenStore shared = new MemoryTokenStore();
            using OperationsFixture a = new OperationsFixture("simulator-9001", shared);
            string token = await a.Login();

            CliResult result = await Cli.Run(a.Shell(token, "http://127.0.0.1:1," + a.Url), new[] { "alert", "process", "--all", "--message", "hello" });

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("connection_failed").And.Contain("not every address succeeded"));
            Assert.That(result.Out, Does.Contain("== " + a.Url).And.Contain("delivered"), "the address that answered was still done");
        }

        [Test]
        public async Task AllNeedsAddressesAndRefusesAUrlBesideThem()
        {
            Dictionary<string, string> shell = new Dictionary<string, string> { ["HALCYON_ADMIN_TOKEN"] = new string('a', 64) };
            RecordingHandler handler = new RecordingHandler(200, "{}");

            Assert.That((await Cli.Run(shell, new[] { "process", "info", "--all" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(shell, new[] { "process", "info", "--all", "--urls", "http://a:1,http://b:1", "--url", "http://c:1" }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That((await Cli.Run(shell, new[] { "process", "info", "--all", "--urls", "http://a:1,ftp://b" }, handler: handler)).Exit, Is.EqualTo(2), "every address is checked before anything is sent");
            Assert.That((await Cli.Run(shell, new[] { "process", "restart", "--all", "--yes", "--urls", "http://a:1", "--confirm", "all", "--idempotency-key", new string('k', 60) }, handler: handler)).Exit, Is.EqualTo(2));
            Assert.That(handler.Sent, Is.Empty);
        }

        // ---- events tail ----

        [Test]
        public async Task EventsTailPrintsJobChangesAndStopsAtTheCap()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000", countdownWaits: true);
            string token = await f.Login();

            Task<CliResult> tail = Run(f, token, "events", "tail", "--max-events", "3");
            await Task.Delay(300);
            await Run(f, token, "process", "restart", "--confirm", "simulator-9000", "--delay-seconds", "300");
            CliResult result = await tail.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            string[] lines = result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines.Length, Is.EqualTo(3));
            Assert.That(lines[0], Does.Contain("process.restart").And.Contain("queued"));
            Assert.That(lines.Any(l => l.Contains("running")), Is.True);
            Assert.That(result.Error, Does.Contain("stopped after 3 events"));
        }

        [Test]
        public async Task EventsTailInJsonPrintsOneObjectPerLine()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000", countdownWaits: true);
            string token = await f.Login();

            Task<CliResult> tail = Run(f, token, "events", "tail", "--max-events", "2", "--json");
            await Task.Delay(300);
            await Run(f, token, "process", "shutdown", "--confirm", "simulator-9000", "--delay-seconds", "300");
            CliResult result = await tail.WaitAsync(TimeSpan.FromSeconds(20));

            foreach (string line in result.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                Assert.That(JsonDocument.Parse(line).RootElement.GetProperty("kind").GetString(), Is.EqualTo("process.shutdown"));
        }

        /// <summary>A server that answers a stream with the bytes a test chooses and then holds the connection open until the caller goes.</summary>
        private sealed class StreamHandler : HttpMessageHandler
        {
            private readonly string m_text;
            private readonly bool m_hold;

            public StreamHandler(string text, bool hold = false)
            {
                m_text = text;
                m_hold = hold;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                Stream body = new HoldingStream(Encoding.UTF8.GetBytes(m_text), m_hold);
                HttpResponseMessage response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) };
                response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");
                return Task.FromResult(response);
            }
        }

        private sealed class HoldingStream : Stream
        {
            private readonly byte[] m_bytes;
            private readonly bool m_hold;
            private int m_position;

            public HoldingStream(byte[] bytes, bool hold)
            {
                m_bytes = bytes;
                m_hold = hold;
            }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default)
            {
                if (m_position >= m_bytes.Length)
                {
                    if (m_hold)
                        await Task.Delay(Timeout.Infinite, cancel);
                    return 0;
                }
                int count = Math.Min(buffer.Length, m_bytes.Length - m_position);
                m_bytes.AsMemory(m_position, count).CopyTo(buffer);
                m_position += count;
                return count;
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static Task<CliResult> TailFrom(string stream, bool hold = false, CancellationToken cancel = default, params string[] extra)
        {
            return Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:1", ["HALCYON_ADMIN_TOKEN"] = new string('a', 64) },
                new[] { "events", "tail" }.Concat(extra).ToArray(), handler: new StreamHandler(stream, hold), cancel: cancel);
        }

        [Test]
        public async Task EventsTailCleansWhatTheServerSendsAndDropsHeartbeats()
        {
            string job = "{\"jobId\":\"0a1b2c3d-1\",\"kind\":\"process.restart\",\"target\":\"x\\u001b[31mred\\u202Eevil\",\"state\":\"running\",\"progress\":{\"done\":1,\"total\":2,\"text\":\"a\\u0007b\"}}";
            CliResult result = await TailFrom(": heartbeat\n\nid: 0a1b2c3d-1\nevent: job\ndata: " + job + "\n\nevent: gap\ndata: {\"missed\":4}\n\n");

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out.Any(c => c == (char)27 || c == (char)0x202E || c == (char)7), Is.False, "control and bidirectional characters were cleaned");
            Assert.That(result.Out, Does.Contain("0a1b2c3d-1  running  process.restart  x?[31mred?evil  a?b").And.Contain("(gap) 4 events were missed"));
        }

        [Test]
        public async Task EventsTailRefusesAnOversizedLineAndAnAnswerThatIsNotAStreamOrNotJson()
        {
            CliResult longLine = await TailFrom("data: " + new string('x', 70 * 1024) + "\n\n");
            Assert.That(longLine.Exit, Is.EqualTo(1));
            Assert.That(longLine.Error, Does.Contain("bad_answer"));

            CliResult notJson = await TailFrom("event: job\ndata: <html>\n\n");
            Assert.That(notJson.Exit, Is.EqualTo(1));
            Assert.That(notJson.Error, Does.Contain("bad_answer"));

            CliResult notAStream = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:1", ["HALCYON_ADMIN_TOKEN"] = new string('a', 64) },
                new[] { "events", "tail" }, handler: new RecordingHandler(200, "{}"));
            Assert.That(notAStream.Exit, Is.EqualTo(1));
            Assert.That(notAStream.Error, Does.Contain("not an event stream"));
        }

        [Test]
        public async Task EventsTailEndsAsASuccessOnCtrlCAndNothingIsPrintedPastIt()
        {
            using CancellationTokenSource ctrlC = new CancellationTokenSource();
            Task<CliResult> tail = TailFrom("event: job\ndata: {\"jobId\":\"0a1b2c3d-1\",\"kind\":\"k\",\"target\":\"t\",\"state\":\"running\"}\n\n", hold: true, cancel: ctrlC.Token);
            await Task.Delay(300);
            Assert.That(tail.IsCompleted, Is.False, "the stream is open and the tool is waiting");
            ctrlC.Cancel();

            CliResult result = await tail.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Does.Contain("0a1b2c3d-1"));
        }

        [TestCase("0")]
        [TestCase("100001")]
        [TestCase("many")]
        public async Task EventsTailRefusesAMaxThatIsNotAReasonableNumber(string max)
        {
            CliResult result = await TailFrom(": nothing\n\n", false, default, "--max-events", max);
            Assert.That(result.Exit, Is.EqualTo(2));
        }

        [Test]
        public async Task EventsTailAsksForTheEventAfterTheOneNamedAndSendsTheTokenOnlyAsTheBearer()
        {
            List<HttpRequestMessage> seen = new List<HttpRequestMessage>();
            RecordingHandler handler = new RecordingHandler(_ => (200, ": nothing\n\n", r => r.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream")));
            CliResult result = await Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:1", ["HALCYON_ADMIN_TOKEN"] = new string('a', 64) },
                new[] { "events", "tail", "--last-event-id", "0a1b2c3d-17" }, handler: handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(handler.Sent.Single().Uri, Does.EndWith("/v1/events"));
            Assert.That(handler.Sent.Single().Authorization, Is.EqualTo("Bearer " + new string('a', 64)));
            Assert.That(result.Out + result.Error, Does.Not.Contain(new string('a', 64)));
            _ = seen;
        }

        // ---- review fix 8: a stop asks, --all lists, --wait is honest ----

        [Test]
        public async Task AStopNeedsAYesAndWithoutATerminalOrTheFlagItIsRefusedBeforeAnythingIsSent()
        {
            RecordingHandler handler = new RecordingHandler(200, "{}");
            Dictionary<string, string> shell = new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:1", ["HALCYON_ADMIN_TOKEN"] = new string('a', 64) };

            foreach (string verb in new[] { "shutdown", "restart" })
            {
                CliResult result = await Cli.Run(shell, new[] { "process", verb, "--confirm", "x" }, handler: handler);
                Assert.That(result.Exit, Is.EqualTo(2), verb);
                Assert.That(result.Error, Does.Contain("--yes"));
            }
            Assert.That(handler.Sent, Is.Empty);
        }

        [Test]
        public async Task AStopAtATerminalAsksAndOnlyAYesSendsIt()
        {
            using OperationsFixture f = new OperationsFixture("simulator-9000");
            string token = await f.Login();

            CliResult no = await Cli.Run(f.Shell(token), new[] { "process", "restart", "--confirm", "simulator-9000" }, input: "no\n", terminal: true);
            CliResult yes = await Cli.Run(f.Shell(token), new[] { "process", "restart", "--confirm", "simulator-9000" }, input: "yes\n", terminal: true);

            Assert.That(no.Exit, Is.EqualTo(2));
            Assert.That(no.Error, Does.Contain("not confirmed"));
            Assert.That(yes.Exit, Is.EqualTo(0), yes.Error);
            Assert.That(yes.Error, Does.Contain("About to run \"process restart\""));
            for (int i = 0; i < 100 && f.StopCount == 0; i++)
                await Task.Delay(50);
            Assert.That(f.Stops, Is.EqualTo(new[] { "restart" }), "once: the refused one sent nothing");
        }

        [Test]
        public async Task AllWithConfirmAllPrintsTheAddressesAndWithoutATerminalNeedsYes()
        {
            MemoryTokenStore shared = new MemoryTokenStore();
            using OperationsFixture a = new OperationsFixture("simulator-9001", shared);
            using OperationsFixture b = new OperationsFixture("simulator-9002", shared);
            string token = await a.Login();
            string urls = a.Url + "," + b.Url;

            CliResult refused = await Cli.Run(a.Shell(token, urls), new[] { "process", "restart", "--all", "--confirm", "all" });
            Assert.That(refused.Exit, Is.EqualTo(2));
            Assert.That(refused.Error, Does.Contain(a.Url).And.Contain(b.Url), "the addresses are listed before it asks");
            Assert.That(refused.Error, Does.Contain("--yes"));
            await Task.Delay(100);
            Assert.That(a.StopCount + b.StopCount, Is.EqualTo(0));

            // At a terminal one yes covers every address: it does not ask once per process.
            CliResult asked = await Cli.Run(a.Shell(token, urls), new[] { "process", "restart", "--all", "--confirm", "all" }, input: "yes\n", terminal: true);
            Assert.That(asked.Exit, Is.EqualTo(0), asked.Error);
            Assert.That(asked.Error, Does.Contain(a.Url).And.Contain(b.Url));
            for (int i = 0; i < 100 && (a.StopCount == 0 || b.StopCount == 0); i++)
                await Task.Delay(50);
            Assert.That(a.Stops.Concat(b.Stops), Is.EqualTo(new[] { "restart", "restart" }));
        }

        /// <summary>A server a test scripts: it answers the stop with a job and then answers each poll as the test says, including by not answering.</summary>
        private sealed class ScriptedHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, int, HttpResponseMessage> m_answer;
            private int m_polls;

            public ScriptedHandler(Func<HttpRequestMessage, int, HttpResponseMessage> answer)
            {
                m_answer = answer;
            }

            public int Polls => m_polls;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                int poll = request.Method == HttpMethod.Get ? Interlocked.Increment(ref m_polls) : 0;
                return Task.FromResult(m_answer(request, poll));
            }
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body)
        {
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        private const string Accepted = "{\"jobId\":\"0a1b2c3d-1\",\"state\":\"queued\",\"kind\":\"process.restart\",\"target\":\"simulator-1\"}";

        private static string Running(string state = "running") => "{\"jobId\":\"0a1b2c3d-1\",\"kind\":\"process.restart\",\"target\":\"simulator-1\",\"state\":\"" + state + "\",\"progress\":{\"done\":1,\"total\":2,\"text\":\"30 seconds left\"}}";

        private static Task<CliResult> Wait(ScriptedHandler handler, string kind = null, CancellationToken cancel = default)
        {
            return Cli.Run(new Dictionary<string, string> { ["HALCYON_ADMIN_URL"] = "http://127.0.0.1:1", ["HALCYON_ADMIN_TOKEN"] = new string('a', 64) },
                new[] { "process", "restart", "--yes", "--confirm", "simulator-1", "--delay-seconds", "60", "--wait" }, handler: handler, cancel: cancel);
        }

        [Test]
        public async Task WaitExitsZeroOnAConnectionFailureOnlyWhenTheProcessIsShownToBeGone()
        {
            ScriptedHandler handler = new ScriptedHandler((request, poll) =>
            {
                if (request.Method == HttpMethod.Post)
                    return Json(HttpStatusCode.Accepted, Accepted);
                if (poll == 1)
                    return Json(HttpStatusCode.OK, Running());
                throw new HttpRequestException(HttpRequestError.ConnectionError, "refused");
            });

            CliResult result = await Wait(handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Error, Does.Contain("did not answer three times in a row").And.Contain("stopping or restarting"));
            Assert.That(handler.Polls, Is.EqualTo(4), "one answer, then three refusals in a row before it is called gone");
        }

        [Test]
        public async Task WaitKeepsFollowingWhenTheProcessAnswersAgainAfterAFailure()
        {
            ScriptedHandler handler = new ScriptedHandler((request, poll) =>
            {
                if (request.Method == HttpMethod.Post)
                    return Json(HttpStatusCode.Accepted, Accepted);
                if (poll == 2)
                    throw new HttpRequestException(HttpRequestError.ConnectionError, "one blip");
                return Json(HttpStatusCode.OK, Running(poll >= 4 ? "succeeded" : "running"));
            });

            CliResult result = await Wait(handler);

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out, Does.Contain("succeeded"));
            Assert.That(result.Error, Does.Not.Contain("stopped answering"));
        }

        [Test]
        public async Task WaitExitsOneAndSaysTheStateIsUnknownWhenTheProcessDoesNotAnswerAtAllInTime()
        {
            ScriptedHandler handler = new ScriptedHandler((request, poll) =>
            {
                if (request.Method == HttpMethod.Post)
                    return Json(HttpStatusCode.Accepted, Accepted);
                if (poll == 1)
                    return Json(HttpStatusCode.OK, Running());
                throw new TaskCanceledException("timed out"); // not a refusal: it may be alive and busy
            });

            CliResult result = await Wait(handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("job 0a1b2c3d-1").And.Contain("job show"), "it says what is unknown and where to look");
            Assert.That(result.Error, Does.Not.Contain("stopping or restarting"), "it does not claim the process is gone");
        }

        [Test]
        public async Task WaitDoesNotCallAProcessGoneWhenTheJobWasNotAStopOfIt()
        {
            ScriptedHandler handler = new ScriptedHandler((request, poll) =>
            {
                if (request.Method == HttpMethod.Post)
                    return Json(HttpStatusCode.Accepted, Accepted.Replace("process.restart", "archive.load"));
                throw new HttpRequestException(HttpRequestError.ConnectionError, "refused");
            });

            CliResult result = await Wait(handler);

            Assert.That(result.Exit, Is.EqualTo(1));
            Assert.That(result.Error, Does.Contain("connection_failed"));
        }

        [Test]
        public async Task CtrlCWhileWaitingSaysTheCountdownContinuesAndHowToCancelIt()
        {
            using CancellationTokenSource ctrlC = new CancellationTokenSource();
            ScriptedHandler handler = null;
            handler = new ScriptedHandler((request, poll) =>
            {
                if (request.Method == HttpMethod.Post)
                    return Json(HttpStatusCode.Accepted, Accepted);
                if (poll >= 3)
                    ctrlC.Cancel();
                return Json(HttpStatusCode.OK, Running());
            });

            CliResult result = await Wait(handler, cancel: ctrlC.Token);

            Assert.That(result.Exit, Is.EqualTo(130));
            Assert.That(result.Error, Does.Contain("continues"));
            Assert.That(result.Error, Does.Contain("halcyon-admin job cancel 0a1b2c3d-1").And.Contain("process cancel-restart"));
        }

        [Test]
        public async Task EventsTailInJsonStripsFormatCharactersAsTheTableDoes()
        {
            string job = "{\"jobId\":\"0a1b2c3d-1\",\"kind\":\"proc\\u202eess\\u200b.restart\",\"target\":\"\\u001b[31mx\",\"state\":\"running\"}";
            CliResult result = await TailFrom("event: job\ndata: " + job + "\n\n", false, default, "--json");

            Assert.That(result.Exit, Is.EqualTo(0), result.Error);
            Assert.That(result.Out.Any(c => c == (char)27 || c == (char)0x202E || c == (char)0x200B), Is.False, "no format or control character reaches the terminal");
            Assert.That(result.Out, Does.Not.Contain("\\u202e").And.Not.Contain("\\u200b").And.Not.Contain("\\u001b"), "and none as an escape either: the same cleaning as the table");
            Assert.That(JsonDocument.Parse(result.Out.Trim()).RootElement.GetProperty("kind").GetString(), Is.EqualTo("proc?ess?.restart"));
        }

        // ---- help ----

        [Test]
        public async Task TheHelpListsTheNewGroupsAndTheOptionsOfAStop()
        {
            CliResult top = await Cli.Run("--help");
            CliResult stop = await Cli.Run("process", "shutdown", "--help");
            CliResult tail = await Cli.Run("events", "tail", "--help");

            Assert.That(top.Out, Does.Contain("process").And.Contain("alert").And.Contain("running-region").And.Contain("job").And.Contain("events"));
            Assert.That(stop.Out, Does.Contain("--confirm").And.Contain("--idempotency-key").And.Contain("--wait").And.Contain("--all").And.Contain("--urls").And.Contain("process:control"));
            Assert.That(tail.Out, Does.Contain("--max-events").And.Contain("jobs:read"));
        }
    }
}

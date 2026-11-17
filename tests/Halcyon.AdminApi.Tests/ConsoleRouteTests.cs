using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Consoles;
using Halcyon.AdminApi.Tokens;
using NUnit.Framework;
using OpenSim.Framework.Console;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// The console routes (brief 10 stage 4) against a real <see cref="CommandConsole"/> with test commands, through HTTP:
    /// running a command and getting its own output back, the stream with its scrollback, resume, heartbeat and the token
    /// checked again at each heartbeat, the scopes, and what is never logged.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public sealed class ConsoleRouteTests
    {
        private sealed class ConsoleFixture : IDisposable
        {
            public readonly CommandConsole Console = new CommandConsole("Test");
            public readonly ManualResetEventSlim Release = new ManualResetEventSlim(false);
            public readonly AuthFixture Auth;

            public ConsoleFixture(ConsoleRouteOptions options = null)
            {
                Console.Commands.AddCommand("test", false, "say", "say <words>", "Says the words", (module, args) =>
                    Console.Output("said " + String.Join(" ", args.Skip(1))));
                Console.Commands.AddCommand("test", false, "ask", "ask", "Asks for a name", (module, args) =>
                    Console.Output("got " + Console.CmdPrompt("First name")));
                Console.Commands.AddCommand("test", false, "boom", "boom <word>", "Throws", (module, args) =>
                    throw new InvalidOperationException("the message holds " + args[1]));
                Console.Commands.AddCommand("test", false, "slow", "slow", "Waits to be released", (module, args) =>
                {
                    Console.Output("slow started");
                    Release.Wait(TimeSpan.FromSeconds(30));
                    Console.Output("slow finished");
                });
                Console.Commands.AddCommand("test", false, "mixed", "mixed", "Writes, and has others write", (module, args) =>
                {
                    Console.Output("mine");
                    Console.Notice("my notice {0}", 1);

                    // Work the command starts is its own; a thread it does not start is not (it runs without the command's flow).
                    Task.Run(() => Console.Output("my child")).Wait();
                    Thread other = new Thread(() => Console.Output("someone else"));
                    using (ExecutionContext.SuppressFlow())
                        other.Start();
                    other.Join();
                });
                Console.Commands.AddCommand("test", false, "stop", "stop", "Stops the API, as quit does", (module, args) =>
                {
                    Console.Output("stopping");
                    Auth.Api.Server.Dispose();
                });

                foreach (string stopping in new[] { "quit", "shutdown", "restart" })
                    Console.Commands.AddCommand("test", false, stopping, stopping, "Stops or restarts the process", (module, args) => Console.Output(stopping + " ran"));

                // What only the terminal may run (the simulator registers the same three), and what shows a secret.
                Console.Commands.AddCommand("test", false, "config set", "config set <section> <key> <value>", "Sets", (module, args) => Ran("config set"));
                Console.Commands.AddCommand("test", false, "config save", "config save", "Saves", (module, args) => Ran("config save"));
                Console.Commands.AddCommand("test", false, "command-script", "command-script <file>", "Runs a file", (module, args) => Ran("command-script"));
                foreach (string restricted in new[] { "config set", "config save", "command-script" })
                    Console.Commands.RestrictToTerminal(restricted);
                Console.Commands.AddCommand("test", false, "config get", "config get <key> <value>", "Shows a setting", (module, args) =>
                    Console.Notice("{0}", new object[] { "CONFIG GET " + args[3] + ": " + ConsoleRedaction.Value(args[3], args[4]) }));
                Console.Commands.AddCommand("test", false, "caps", "caps <path>", "Shows a capability", (module, args) =>
                    Console.Output("seed " + ConsoleRedaction.Secret(args[1])));

                Auth = new AuthFixture(moreGroups: new[] { ConsoleRoutes.Group(Console, options ?? Fast()) });
            }

            /// <summary>The commands that ran, by name, among those that only the terminal may run.</summary>
            public readonly List<string> TerminalOnlyRan = new List<string>();

            private void Ran(string command)
            {
                lock (TerminalOnlyRan)
                    TerminalOnlyRan.Add(command);
            }

            public async Task<string> ServiceToken(string owner, params string[] scopes)
            {
                using HttpResponseMessage made = await Auth.Send(HttpMethod.Post, "/v1/tokens", owner, new { label = "test", scopes });
                Assert.That(made.StatusCode, Is.EqualTo(HttpStatusCode.Created), await made.Content.ReadAsStringAsync());
                using JsonDocument body = JsonDocument.Parse(await made.Content.ReadAsStringAsync());
                return body.RootElement.GetProperty("token").GetString();
            }

            public async Task<(HttpStatusCode Status, JsonElement Body)> Run(string token, string command)
            {
                using HttpResponseMessage response = await Auth.Send(HttpMethod.Post, "/v1/console/commands", token, new { command });
                string text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
            }

            public void Dispose()
            {
                Release.Set();
                Auth.Dispose();
            }
        }

        private static ConsoleRouteOptions Fast()
        {
            return new ConsoleRouteOptions
            {
                Heartbeat = TimeSpan.FromMilliseconds(300),
                CommandWait = TimeSpan.FromSeconds(5),
                BusyWait = TimeSpan.FromMilliseconds(200),
            };
        }

        private static string[] Output(JsonElement body)
        {
            return body.GetProperty("output").EnumerateArray().Select(e => e.GetString()).ToArray();
        }

        [Test]
        public async Task ACommandRunsAndItsOutputComesBack()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            (HttpStatusCode status, JsonElement body) = await fixture.Run(token, "say hello world");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("status").GetString(), Is.EqualTo(CommandStatus.Completed));
            Assert.That(Output(body), Is.EqualTo(new[] { "said hello world" }));
            Assert.That(body.GetProperty("truncated").GetBoolean(), Is.False);
        }

        [Test]
        public async Task AnOutputSubscriberThatThrowsDoesNotFailTheCommand()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");
            fixture.Console.OnOutput += text => throw new NullReferenceException("a stale viewer console");

            (_, JsonElement body) = await fixture.Run(token, "mixed");

            Assert.That(body.GetProperty("status").GetString(), Is.EqualTo(CommandStatus.Completed));
            Assert.That(Output(body), Is.EqualTo(new[] { "mine", "my notice 1", "my child" }));
        }

        [Test]
        public async Task AnAbbreviationRunsTheCommandItNamesAndHelpWorks()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            (_, JsonElement abbreviated) = await fixture.Run(token, "sa hi");
            (_, JsonElement help) = await fixture.Run(token, "help all");

            Assert.That(Output(abbreviated), Is.EqualTo(new[] { "said hi" }));
            Assert.That(String.Join("\n", Output(help)), Does.Contain("say <words>"));
        }

        [Test]
        public async Task AnUnknownCommandRunsNothingAndSaysSo()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            (HttpStatusCode status, JsonElement body) = await fixture.Run(token, "frobnicate the grid");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("status").GetString(), Is.EqualTo(CommandStatus.UnknownCommand));
            Assert.That(Output(body), Is.Empty);
        }

        [Test]
        public async Task ACommandThatAsksForInputFailsInsteadOfReadingTheTerminal()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            (HttpStatusCode status, JsonElement body) = await fixture.Run(token, "ask");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("status").GetString(), Is.EqualTo(CommandStatus.NeedsInput));
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("First name"));
            Assert.That(Output(body), Is.Empty, "nothing after the prompt ran");
        }

        [Test]
        public async Task AFailedCommandIsReportedAndItsMessageAndLineStayOutOfTheLog()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            using LogCapture log = new LogCapture();
            (HttpStatusCode status, JsonElement body) = await fixture.Run(token, "boom hunter2-secret");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("status").GetString(), Is.EqualTo(CommandStatus.Failed));
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("InvalidOperationException"));
            Assert.That(body.GetRawText(), Does.Not.Contain("hunter2-secret"));
            string logged = String.Join("\n", log.Lines);
            Assert.That(logged, Does.Contain("InvalidOperationException"));
            Assert.That(logged, Does.Contain("\"boom\""), "the audit line names the command");
            Assert.That(logged, Does.Not.Contain("hunter2-secret"), "neither the command line nor the exception's message is logged");
        }

        [Test]
        public async Task TheLogNamesTheAdministratorByIdAndNeverHoldsTheLineTheTokenOrAName()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            using LogCapture log = new LogCapture();
            await fixture.Run(token, "say create user Some Body s3cret-password");
            await fixture.Run(token, "s3cret-not-a-command");

            string logged = String.Join("\n", log.Lines);
            Assert.That(logged, Does.Contain(fixture.Auth.Admin.ID.ToString()), "the audit line names who, by id");
            Assert.That(logged, Does.Contain("\"say\""));
            Assert.That(logged, Does.Contain("(not a command's name)"));
            foreach (string secret in new[] { "s3cret", "Some Body", token, token.Substring(token.Length - 16), "Grid Owner" })
                Assert.That(logged, Does.Not.Contain(secret));
        }

        [Test]
        public async Task OnlyTheCommandsOwnWorkIsInItsAnswer()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");
            List<string> all = new List<string>();
            fixture.Console.OnOutput += text => { lock (all) all.Add(text); };

            (_, JsonElement body) = await fixture.Run(token, "mixed");

            Assert.That(body.GetProperty("status").GetString(), Is.EqualTo(CommandStatus.Completed));
            Assert.That(Output(body), Is.EqualTo(new[] { "mine", "my notice 1", "my child" }));
            lock (all)
                Assert.That(all, Does.Contain("someone else"), "the console still wrote the other thread's line");
        }

        [Test]
        public async Task ASlowCommandAnswersRunningAndHoldsTheConsoleUntilItEnds()
        {
            ConsoleRouteOptions options = Fast();
            options.CommandWait = TimeSpan.FromMilliseconds(400);
            using ConsoleFixture fixture = new ConsoleFixture(options);
            string token = await fixture.Auth.TokenFor("Grid Owner");

            (HttpStatusCode status, JsonElement body) = await fixture.Run(token, "slow");
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("status").GetString(), Is.EqualTo(CommandStatus.Running));
            Assert.That(Output(body), Is.EqualTo(new[] { "slow started" }));

            (HttpStatusCode busy, JsonElement refused) = await fixture.Run(token, "say hi");
            Assert.That(busy, Is.EqualTo(HttpStatusCode.Conflict));
            Assert.That(refused.GetProperty("error").GetString(), Is.EqualTo(ConsoleRoutes.ConsoleBusy));

            fixture.Release.Set();
            HttpStatusCode after = HttpStatusCode.Conflict;
            JsonElement next = default;
            for (int i = 0; i < 50 && after == HttpStatusCode.Conflict; i++)
                (after, next) = await fixture.Run(token, "say hi");
            Assert.That(after, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(Output(next), Is.EqualTo(new[] { "said hi" }), "the slow command's last line went to the console, not to this answer");
        }

        [TestCase("quit")]
        [TestCase("shutdown")]
        [TestCase("restart")]
        [TestCase("qui")]
        public async Task StoppingOrRestartingTheProcessIsNotHeldUpByAWedgedCommand(string command)
        {
            ConsoleRouteOptions options = Fast();
            options.CommandWait = TimeSpan.FromMilliseconds(400);
            using ConsoleFixture fixture = new ConsoleFixture(options);
            string admin = await fixture.Auth.TokenFor("Grid Owner");

            (_, JsonElement wedged) = await fixture.Run(admin, "slow");
            Assert.That(wedged.GetProperty("status").GetString(), Is.EqualTo(CommandStatus.Running));
            (HttpStatusCode busy, _) = await fixture.Run(admin, "say hi");
            Assert.That(busy, Is.EqualTo(HttpStatusCode.Conflict), "the console is held, as it was");

            using LogCapture log = new LogCapture();
            (HttpStatusCode status, JsonElement body) = await fixture.Run(admin, command);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "does not wait for the command that holds the console");
            Assert.That(body.GetProperty("status").GetString(), Is.EqualTo(CommandStatus.Completed));
            Assert.That(Output(body), Has.Length.EqualTo(1).And.Some.Contains(" ran"));
            Assert.That(String.Join("\n", log.Lines), Does.Contain("runs the console command \"" + (command == "qui" ? "quit" : command) + "\""), "still audited");

            // Still needs the scope: a console:read token cannot, and nothing runs.
            string reader = await fixture.ServiceToken(admin, Scopes.ConsoleRead);
            (HttpStatusCode refused, _) = await fixture.Run(reader, command);
            Assert.That(refused, Is.EqualTo(HttpStatusCode.Forbidden));

            // The wedged command still holds the gate for every other command.
            (HttpStatusCode stillBusy, _) = await fixture.Run(admin, "say hi");
            Assert.That(stillBusy, Is.EqualTo(HttpStatusCode.Conflict));
        }

        [Test]
        public async Task ACommandThatStopsTheApiStillGetsItsAnswer()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            (HttpStatusCode status, JsonElement body) = await fixture.Run(token, "stop");

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body.GetProperty("status").GetString(), Is.AnyOf(CommandStatus.Running, CommandStatus.Completed));
            Assert.That(Output(body), Does.Contain("stopping"));
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("say one\nsay two")]
        [TestCase("say one\rtwo")]
        [TestCase("say one\0two")]
        [TestCase("say \u001b[2J\u001b]0;owned\u0007", Description = "ESC: terminal escape injection")]
        [TestCase("say bell\u0007")]
        [TestCase("say back\u0008space")]
        [TestCase("say a\tb", Description = "a tab is a control character too")]
        [TestCase("say \u007fdel")]
        [TestCase("say \u0085next line", Description = "C1")]
        [TestCase("say \u009b31m", Description = "C1: the single-character CSI")]
        public async Task ABadCommandLineIsRefused(string command)
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");
            List<string> all = new List<string>();
            fixture.Console.OnOutput += text => { lock (all) all.Add(text); };

            (HttpStatusCode status, JsonElement body) = await fixture.Run(token, command);

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo("invalid_request"));
            lock (all)
                Assert.That(all, Is.Empty, "nothing ran, so nothing reached the console");
        }

        [TestCase("say caf\u00e9 \u00fcber \u65e5\u672c\u8a9e")]
        [TestCase("say   spaced   out  ")]
        [TestCase("say \"quoted words\"")]
        public async Task OrdinaryTextIncludingNonAsciiLettersIsAccepted(string command)
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            (HttpStatusCode status, _) = await fixture.Run(token, command);

            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
        }

        [Test]
        public async Task ATooLongCommandLineIsRefused()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            (HttpStatusCode status, _) = await fixture.Run(token, "say " + new string('x', ConsoleRouteOptions.MaxCommandLength));

            Assert.That(status, Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test]
        public async Task EachRouteNeedsItsScopeAndATokenAndRefusesAsEveryRouteDoes()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string admin = await fixture.Auth.TokenFor("Grid Owner");
            string reader = await fixture.ServiceToken(admin, Scopes.ConsoleRead);
            string executor = await fixture.ServiceToken(admin, Scopes.ConsoleExecute);
            List<string> all = new List<string>();
            fixture.Console.OnOutput += text => { lock (all) all.Add(text); };

            (HttpStatusCode readerRuns, JsonElement forbidden) = await fixture.Run(reader, "say no");
            Assert.That(readerRuns, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(forbidden.GetProperty("error").GetString(), Is.EqualTo("forbidden"));
            lock (all)
                Assert.That(all, Does.Not.Contain("said no"), "nothing ran");

            using (HttpResponseMessage executorStreams = await fixture.Auth.Send(HttpMethod.Get, "/v1/console/stream", executor))
                Assert.That(executorStreams.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));

            (HttpStatusCode executorRuns, _) = await fixture.Run(executor, "say yes");
            Assert.That(executorRuns, Is.EqualTo(HttpStatusCode.OK));

            // No token, and a token that is not one: the same 401 as every other route gives.
            using HttpResponseMessage reference = await fixture.Auth.Send(HttpMethod.Get, "/v1/auth/whoami", null);
            string referenceBody = await reference.Content.ReadAsStringAsync();
            foreach (string token in new[] { null, "not-a-token", new string('A', 64) })
            {
                foreach ((HttpMethod method, string path) in new[] { (HttpMethod.Post, "/v1/console/commands"), (HttpMethod.Get, "/v1/console/stream") })
                {
                    using HttpResponseMessage refused = await fixture.Auth.Send(method, path, token, method == HttpMethod.Post ? new { command = "say no" } : null);
                    Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), path);
                    Assert.That(refused.Headers.WwwAuthenticate.ToString(), Is.EqualTo("Bearer"), path);
                    Assert.That(await refused.Content.ReadAsStringAsync(), Is.EqualTo(referenceBody), path);
                }
            }
            lock (all)
                Assert.That(all, Does.Not.Contain("said no"), "nothing ran");
        }

        [TestCase("config set Db password hunter2")]
        [TestCase("config save")]
        [TestCase("command-script /tmp/commands.txt")]
        [TestCase("conf se Db password hunter2")]
        [TestCase("command-s /tmp/commands.txt")]
        public async Task ACommandOnlyTheTerminalMayRunIsRefusedAndNothingRuns(string command)
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");
            using LogCapture log = new LogCapture();

            (HttpStatusCode status, JsonElement body) = await fixture.Run(token, command);

            Assert.That(status, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(body.GetProperty("error").GetString(), Is.EqualTo(ConsoleRoutes.ForbiddenCommand));
            Assert.That(body.GetProperty("message").GetString(), Does.Contain("only be run at the console"));
            Assert.That(body.GetRawText(), Does.Not.Contain("hunter2"), "the arguments are not echoed");
            lock (fixture.TerminalOnlyRan)
                Assert.That(fixture.TerminalOnlyRan, Is.Empty, "nothing ran");
            Assert.That(String.Join("\n", log.Lines), Does.Not.Contain("hunter2"));

            // The same commands at the terminal run as ever, and a command beside them is not affected by the refusal.
            Assert.That(fixture.Console.RunCommand(command), Is.True);
            lock (fixture.TerminalOnlyRan)
                Assert.That(fixture.TerminalOnlyRan, Has.Count.EqualTo(1));
            (HttpStatusCode next, JsonElement allowed) = await fixture.Run(token, "config get Db host db.example");
            Assert.That(next, Is.EqualTo(HttpStatusCode.OK), "the gate is released after a refusal");
            Assert.That(Output(allowed), Is.EqualTo(new[] { "CONFIG GET host: db.example" }));
        }

        [Test]
        public async Task ASecretSettingIsRedactedInTheAnswerAndInWhatAStreamSees()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string admin = await fixture.Auth.TokenFor("Grid Owner");
            string reader = await fixture.ServiceToken(admin, Scopes.ConsoleRead);

            using EventReader attached = await EventReader.Open(fixture.Auth.Http, reader);
            Assert.That(await attached.Next(Wait), Is.EqualTo(new[] { ": console stream" }));

            (_, JsonElement secret) = await fixture.Run(admin, "config get Db db_password hunter2");
            (_, JsonElement plain) = await fixture.Run(admin, "config get Db region_name Home");
            (_, JsonElement capability) = await fixture.Run(admin, "caps /CAPS/6f1e-seed/");
            fixture.Console.RunCommand("config get Db api_token typed-at-the-terminal");

            Assert.That(Output(secret), Is.EqualTo(new[] { "CONFIG GET db_password: [redacted]" }));
            Assert.That(Output(plain), Is.EqualTo(new[] { "CONFIG GET region_name: Home" }));
            Assert.That(Output(capability), Is.EqualTo(new[] { "seed [redacted]" }));

            // The stream that was attached while the commands ran saw the same, and so does one that attaches afterwards
            // (the scrollback): whoever ran the command, typed or through the API.
            List<string> seen = new List<string>();
            for (int i = 0; i < 4; i++)
                seen.Add((await attached.NextLine(Wait)).Data.GetProperty("text").GetString());
            using EventReader later = await EventReader.Open(fixture.Auth.Http, reader);
            for (int i = 0; i < 4; i++)
                seen.Add((await later.NextLine(Wait)).Data.GetProperty("text").GetString());

            string all = String.Join("\n", seen);
            foreach (string value in new[] { "hunter2", "/CAPS/6f1e-seed/", "typed-at-the-terminal", "\uE000", "\uE001" })
                Assert.That(all, Does.Not.Contain(value));
            Assert.That(seen.Take(4), Is.EqualTo(new[]
            {
                "CONFIG GET db_password: [redacted]", "CONFIG GET region_name: Home", "seed [redacted]", "CONFIG GET api_token: [redacted]",
            }));
            Assert.That(seen.Skip(4), Is.EqualTo(seen.Take(4)));
        }

        [Test]
        public async Task ARefusedAttemptLeavesAnAuditLineThatNeverHoldsTheToken()
        {
            ConsoleRouteOptions options = Fast();
            options.CommandWait = TimeSpan.FromMilliseconds(300);
            using ConsoleFixture fixture = new ConsoleFixture(options);
            string admin = await fixture.Auth.TokenFor("Grid Owner");
            string reader = await fixture.ServiceToken(admin, Scopes.ConsoleRead);
            string readerId = (await fixture.Auth.Store.ValidateAsync(reader)).Principal.TokenId;
            string guess = "guessed-" + new string('Q', 56);

            using LogCapture log = new LogCapture();
            for (int i = 0; i < 25; i++)
                await fixture.Run(guess, "say hi");
            await fixture.Run(null, "say hi");
            (HttpStatusCode forbidden, _) = await fixture.Run(reader, "say hi");
            await fixture.Run(admin, "slow");
            (HttpStatusCode busy, _) = await fixture.Run(admin, "say hi");
            await fixture.Run(admin, "config set Db password hunter2");

            Assert.That(forbidden, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(busy, Is.EqualTo(HttpStatusCode.Conflict));
            string[] lines = log.Lines.Where(l => l.Contains("Refused ")).ToArray();
            string all = String.Join("\n", log.Lines);

            Assert.That(lines.Count(l => l.Contains("Refused 401 on POST /v1/console/commands: from ")), Is.EqualTo(1),
                "26 attempts with a bad token or none, from one address: one line, the rest counted: " + String.Join("\n", lines));
            Assert.That(lines.Single(l => l.Contains("Refused 403 on POST /v1/console/commands") && l.Contains(readerId)), Does.Contain("user " + fixture.Auth.Admin.ID));
            Assert.That(lines.Count(l => l.Contains("Refused 409 on POST /v1/console/commands: user " + fixture.Auth.Admin.ID)), Is.EqualTo(1));
            Assert.That(lines.Count(l => l.Contains("Refused 403 on POST /v1/console/commands: user " + fixture.Auth.Admin.ID)), Is.EqualTo(1),
                "a command only the terminal may run is a refusal too");
            foreach (string secret in new[] { guess, guess.Substring(guess.Length - 16), admin, reader, reader.Substring(reader.Length - 16), "hunter2", "Grid Owner" })
                Assert.That(all, Does.Not.Contain(secret));
        }

        [Test]
        public async Task AFloodOfRefusalsIsNotAFloodOfLogLines()
        {
            using ConsoleFixture fixture = new ConsoleFixture();

            using LogCapture log = new LogCapture();
            for (int i = 0; i < 200; i++)
            {
                using HttpResponseMessage refused = await fixture.Auth.Send(HttpMethod.Get, "/v1/console/stream", "not-a-token-" + i);
                Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            }

            Assert.That(log.Lines.Count(l => l.Contains("Refused 401")), Is.EqualTo(1));
        }

        [Test]
        public void TheAuditCountsWhatItLeavesOutAndSaysSoInTheNextLine()
        {
            long now = 0;
            Halcyon.AdminApi.Auth.RefusalAudit audit = new Halcyon.AdminApi.Auth.RefusalAudit(() => now);

            Assert.That(audit.Admit("a", out int first), Is.True);
            Assert.That(first, Is.EqualTo(0));
            for (int i = 0; i < 3; i++)
                Assert.That(audit.Admit("a", out _), Is.False);
            Assert.That(audit.Admit("b", out _), Is.True, "another refusal is its own");

            now = (long)Halcyon.AdminApi.Auth.RefusalAudit.Window.TotalMilliseconds;
            Assert.That(audit.Admit("a", out int skipped), Is.True);
            Assert.That(skipped, Is.EqualTo(3));
            Assert.That(audit.Admit("a", out _), Is.False);

            // A flood of different callers shares one counter instead of growing the table.
            now += 1;
            int logged = 0;
            for (int i = 0; i < 5000; i++)
            {
                if (audit.Admit("caller " + i, out _))
                    logged++;
            }
            Assert.That(logged, Is.LessThanOrEqualTo(520));
        }

        [Test]
        public async Task TheStoreDownRefusesWith503()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");
            fixture.Auth.Store.Down = true;

            (HttpStatusCode status, _) = await fixture.Run(token, "say hi");

            Assert.That(status, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        }

        /// <summary>Reads server-sent events off a response, one at a time, with a timeout.</summary>
        private sealed class EventReader : IDisposable
        {
            private readonly HttpResponseMessage m_response;
            private readonly StreamReader m_reader;

            private EventReader(HttpResponseMessage response, Stream body)
            {
                m_response = response;
                m_reader = new StreamReader(body, Encoding.UTF8);
            }

            public HttpResponseMessage Response => m_response;

            public static async Task<EventReader> Open(HttpClient http, string token, string lastEventId = null)
            {
                HttpRequestMessage request = AuthFixture.With(HttpMethod.Get, "/v1/console/stream", token);
                if (lastEventId != null)
                    request.Headers.Add("Last-Event-ID", lastEventId);
                HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                return new EventReader(response, await response.Content.ReadAsStreamAsync());
            }

            /// <summary>The next event or comment block, as its lines; null when the stream ended.</summary>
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

            /// <summary>The next line event (skipping comments and gaps), as its id and JSON.</summary>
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

            /// <summary>Reads until the stream ends; false if it is still open after the timeout.</summary>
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

        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

        [Test]
        public async Task TheStreamSendsTheScrollbackThenNewLines()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");
            fixture.Console.Output("before one");
            fixture.Console.Output("before two");

            using EventReader stream = await EventReader.Open(fixture.Auth.Http, token);
            Assert.That(stream.Response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(stream.Response.Content.Headers.ContentType.MediaType, Is.EqualTo("text/event-stream"));
            Assert.That(stream.Response.Headers.CacheControl.ToString(), Is.EqualTo("no-store"));

            (string firstId, JsonElement first) = await stream.NextLine(Wait);
            (_, JsonElement second) = await stream.NextLine(Wait);
            Assert.That(first.GetProperty("text").GetString(), Is.EqualTo("before one"));
            Assert.That(first.GetProperty("line").GetInt64(), Is.EqualTo(1));
            Assert.That(firstId, Does.Match("^[0-9a-f]{8}-1$"));
            Assert.That(second.GetProperty("text").GetString(), Is.EqualTo("before two"));

            await fixture.Run(token, "say live");
            (_, JsonElement live) = await stream.NextLine(Wait);
            Assert.That(live.GetProperty("text").GetString(), Is.EqualTo("said live"));
            Assert.That(live.GetProperty("line").GetInt64(), Is.EqualTo(3));
        }

        [Test]
        public async Task LastEventIdResumesAfterTheLineItNames()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");
            fixture.Console.Output("one");
            fixture.Console.Output("two");
            fixture.Console.Output("three");

            string idOfOne;
            using (EventReader first = await EventReader.Open(fixture.Auth.Http, token))
                (idOfOne, _) = await first.NextLine(Wait);

            using EventReader resumed = await EventReader.Open(fixture.Auth.Http, token, idOfOne);
            (_, JsonElement next) = await resumed.NextLine(Wait);
            Assert.That(next.GetProperty("text").GetString(), Is.EqualTo("two"));
        }

        [Test]
        public async Task AnIdFromAnotherRunOfTheProcessGetsAGapOfUnknownSizeThenTheScrollback()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");
            fixture.Console.Output("one");

            using EventReader stream = await EventReader.Open(fixture.Auth.Http, token, "0badc0de-17");
            List<string> block;
            do
                block = await stream.Next(Wait);
            while (block.All(l => l.StartsWith(":", StringComparison.Ordinal)));

            Assert.That(block, Is.EqualTo(new[] { "event: gap", "data: {\"missed\":null}" }));
            (_, JsonElement line) = await stream.NextLine(Wait);
            Assert.That(line.GetProperty("text").GetString(), Is.EqualTo("one"));
        }

        [Test]
        public async Task TheStreamSendsHeartbeats()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            using EventReader stream = await EventReader.Open(fixture.Auth.Http, token);
            List<string> greeting = await stream.Next(Wait);
            List<string> heartbeat = await stream.Next(Wait);

            Assert.That(greeting, Is.EqualTo(new[] { ": console stream" }));
            Assert.That(heartbeat, Is.EqualTo(new[] { ": heartbeat" }));
        }

        [Test]
        public async Task ARevokedTokenEndsTheStreamAtTheNextHeartbeat()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string admin = await fixture.Auth.TokenFor("Grid Owner");
            string reader = await fixture.ServiceToken(admin, Scopes.ConsoleRead);

            using EventReader stream = await EventReader.Open(fixture.Auth.Http, reader);
            Assert.That(await stream.Next(Wait), Is.EqualTo(new[] { ": console stream" }));

            using (HttpResponseMessage revoked = await fixture.Auth.Send(HttpMethod.Post, "/v1/tokens/revoke-all?user=" + fixture.Auth.Admin.ID, admin))
                Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            Assert.That(await stream.Ends(TimeSpan.FromSeconds(5)), Is.True, "the stream ended");

            using HttpResponseMessage again = await fixture.Auth.Send(HttpMethod.Get, "/v1/console/stream", reader);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "a reconnect is refused");
        }

        [Test]
        public async Task AnOpenStreamDoesNotKeepALoginFromIdlingOut()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            IssuedToken login = await fixture.Auth.Store.CreateAsync(new NewPrincipal
            {
                Kind = PrincipalKind.User,
                UserId = fixture.Auth.Admin.ID.Guid,
                UserName = "Grid Owner",
                Scopes = new[] { Scopes.ConsoleRead },
                GodLevel = 250,
                Label = "login",
                Origin = "login",
                IdleTimeout = TimeSpan.FromSeconds(1.5),
                Lifetime = TimeSpan.FromMinutes(5),
            });

            // The stream is open (the request itself is a use of the token) and re-checks it at every heartbeat, 300 ms; nobody
            // else uses the login. Heartbeats that slid the idle timeout would keep it alive for the five minutes of its cap.
            using EventReader stream = await EventReader.Open(fixture.Auth.Http, login.Token);
            Assert.That(await stream.Next(Wait), Is.EqualTo(new[] { ": console stream" }));

            Assert.That(await stream.Ends(TimeSpan.FromSeconds(8)), Is.True, "the idle login lapsed and the stream ended with it");
            Assert.That(fixture.Auth.Store.PeekCalls, Is.GreaterThan(0), "the heartbeats looked at the token without using it");
            using HttpResponseMessage again = await fixture.Auth.Send(HttpMethod.Get, "/v1/console/stream", login.Token);
            Assert.That(again.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), "and the login is gone");
        }

        [Test]
        public async Task AStoreThatGoesDownEndsTheStream()
        {
            using ConsoleFixture fixture = new ConsoleFixture();
            string token = await fixture.Auth.TokenFor("Grid Owner");

            using EventReader stream = await EventReader.Open(fixture.Auth.Http, token);
            Assert.That(await stream.Next(Wait), Is.EqualTo(new[] { ": console stream" }));
            fixture.Auth.Store.Down = true;

            Assert.That(await stream.Ends(TimeSpan.FromSeconds(5)), Is.True);
        }

        [Test]
        public async Task StoppingTheServerEndsTheStream()
        {
            ConsoleRouteOptions options = Fast();
            options.Heartbeat = TimeSpan.FromMinutes(5);
            using ConsoleFixture fixture = new ConsoleFixture(options);
            string token = await fixture.Auth.TokenFor("Grid Owner");

            using EventReader stream = await EventReader.Open(fixture.Auth.Http, token);
            Assert.That(await stream.Next(Wait), Is.EqualTo(new[] { ": console stream" }));
            Task stopped = Task.Run(() => fixture.Auth.Api.Server.Dispose());

            Assert.That(await stream.Ends(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(stopped.Wait(TimeSpan.FromSeconds(5)), Is.True, "stopping did not wait for the stream to time out");
        }

        [Test]
        public async Task OnlySoManyStreamsAreOpenAtOnce()
        {
            ConsoleRouteOptions options = Fast();
            options.MaxStreams = 2;
            using ConsoleFixture fixture = new ConsoleFixture(options);
            string token = await fixture.Auth.TokenFor("Grid Owner");

            using EventReader one = await EventReader.Open(fixture.Auth.Http, token);
            using EventReader two = await EventReader.Open(fixture.Auth.Http, token);
            await one.Next(Wait);
            await two.Next(Wait);
            using (HttpResponseMessage third = await fixture.Auth.Send(HttpMethod.Get, "/v1/console/stream", token))
            {
                Assert.That(third.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
                Assert.That((await ApiServerFixture.ReadError(third)).Error, Is.EqualTo("unavailable"));
            }

            one.Dispose();
            HttpStatusCode status = HttpStatusCode.ServiceUnavailable;
            for (int i = 0; i < 50 && status == HttpStatusCode.ServiceUnavailable; i++)
            {
                using EventReader retry = await EventReader.Open(fixture.Auth.Http, token);
                status = retry.Response.StatusCode;
                if (status == HttpStatusCode.ServiceUnavailable)
                    await Task.Delay(100);
            }
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK), "a closed stream frees its place");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Halcyon.Framework;
using Halcyon.Framework.Console;

namespace Halcyon.AdminApi.Consoles
{
    /// <summary>
    /// The <c>console</c> route group (brief 10 stage 4), the replacement of the remote console and of the XML-RPC remote
    /// admin's <c>Console.Command</c>: <c>POST /v1/console/commands</c> (scope <c>console:execute</c>) runs one command on this
    /// process's console and answers with its output; <c>GET /v1/console/stream</c> (scope <c>console:read</c>) is the console's
    /// output as server-sent events. Every process with a console serves it, and each is about its own console: a client
    /// talks to the process it means.
    ///
    /// Nothing here logs a command line or a line of output: a command line can hold a password (<c>create user</c>) or a
    /// name. The audit line names the administrator by id, the token by identifier, and the command by its first word only
    /// when that word is a command's name.
    /// </summary>
    public static class ConsoleRoutes
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string Tag = "console";

        public const string ConsoleBusy = "console_busy";

        /// <summary>The error code (<c>403</c>) of a command that only the terminal may run (<c>config set</c>, <c>config save</c>, <c>command-script</c>): nothing ran.</summary>
        public const string ForbiddenCommand = "forbidden_command";

        /// <summary>What a stream's lines are sent as, so the OpenAPI document can say so.</summary>
        public const string EventStream = "text/event-stream";

        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        /// <param name="console">This process's console (<c>MainConsole.Instance</c>).</param>
        public static AdminApiRouteGroup Group(ICommandConsole console, ConsoleRouteOptions options = null)
        {
            if (console == null)
                throw new ArgumentNullException(nameof(console));
            options ??= new ConsoleRouteOptions();
            options.Check();

            ConsoleFeed feed = new ConsoleFeed(console, options.MaxStreams);
            ConsoleRunner runner = new ConsoleRunner(feed, options);

            return new AdminApiRouteGroup("console", group =>
            {
                group.WithTags(Tag);

                group.MapPost("/commands", (CommandRequest body, HttpContext context, IHostApplicationLifetime lifetime) => Run(runner, body, context, lifetime))
                    .RequireScope(Scopes.ConsoleExecute)
                    .WithName("runConsoleCommand")
                    .WithSummary("Runs one command on this process's console and answers with the lines its work wrote, and how it ended. Commands from the API run one at a time.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                        StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/stream", (HttpContext context, ITokenStore store, IHostApplicationLifetime lifetime) => Stream(feed, options, context, store, lifetime))
                    .RequireScope(Scopes.ConsoleRead)
                    .WithName("streamConsole")
                    .WithSummary("This process's console output as server-sent events: the scrollback (after Last-Event-ID, if given), then each line as it is written; a heartbeat comment, and a check of the token, every 15 seconds.")
                    .Produces<ConsoleLine>(StatusCodes.Status200OK, EventStream)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status503ServiceUnavailable);
            }, feed);
        }

        private static async Task<Results<Ok<CommandResult>, JsonHttpResult<ApiError>>> Run(ConsoleRunner runner, CommandRequest body, HttpContext context, IHostApplicationLifetime lifetime)
        {
            string command = body?.Command?.Trim();
            if (String.IsNullOrEmpty(command) || command.Length > ConsoleRouteOptions.MaxCommandLength || command.Any(Char.IsControl))
            {
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest,
                    "Give command: one console command line of 1 to " + ConsoleRouteOptions.MaxCommandLength + " characters, with no control characters (no line break, tab or escape).");
            }

            CommandResult result = await runner.RunAsync(command, context.Principal(), lifetime.ApplicationStopping);
            if (result == null)
            {
                context.Response.Headers.RetryAfter = "1";
                return AuthRoutes.Error(StatusCodes.Status409Conflict, ConsoleBusy, "Another command from the API is still running on this console; try again shortly.");
            }
            if (result.Status == CommandStatus.ForbiddenCommand)
                return AuthRoutes.Error(StatusCodes.Status403Forbidden, ForbiddenCommand, result.Message);
            return TypedResults.Ok(result);
        }

        /// <summary>
        /// The stream: <c>id: &lt;run&gt;-&lt;line&gt;</c> and <c>data: {"line": n, "text": "..."}</c> per line (the default
        /// <c>message</c> event), <c>event: gap</c> with <c>data: {"missed": n}</c> where lines were dropped (n is null when
        /// unknown), and a comment as heartbeat. It ends when the client goes, the process stops, or the token is no longer
        /// valid when checked at a heartbeat; a reconnect with that token then gets the usual 401.
        /// </summary>
        private static async Task Stream(ConsoleFeed feed, ConsoleRouteOptions options, HttpContext context, ITokenStore store, IHostApplicationLifetime lifetime)
        {
            string lastEventId = context.Request.Headers["Last-Event-ID"].Count == 1 ? context.Request.Headers["Last-Event-ID"][0] : null;
            ConsoleStream stream = feed.Open(lastEventId);
            if (stream == null)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "5";
                await context.Response.WriteAsJsonAsync(new ApiError(ApiError.Unavailable, "Too many console streams are open on this process; try again later."));
                return;
            }

            using (stream)
            using (CancellationTokenSource ended = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping))
            {
                CancellationToken cancel = ended.Token;
                HttpResponse response = context.Response;
                response.StatusCode = StatusCodes.Status200OK;
                response.ContentType = EventStream + "; charset=utf-8";
                response.Headers["X-Accel-Buffering"] = "no";
                context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

                // The token as sent, to check again at each heartbeat; it is never logged or written anywhere.
                string token = BearerHandler.BearerValue(context.Request.Headers.Authorization.ToString()) ?? String.Empty;

                StringBuilder text = new StringBuilder();
                text.Append(": console stream\n\n");
                // A resume from another run of the process: what was missed is unknown. Otherwise the first line's gap says it.
                if (stream.MissedAtStart == null)
                    Gap(text, null);
                foreach (ConsoleLine line in stream.Backlog)
                    Line(text, feed, stream, line);

                try
                {
                    await Send(response, text, cancel);

                    DateTime nextHeartbeat = DateTime.UtcNow + options.Heartbeat;
                    while (!cancel.IsCancellationRequested)
                    {
                        TimeSpan untilHeartbeat = nextHeartbeat - DateTime.UtcNow;
                        if (untilHeartbeat > TimeSpan.Zero)
                        {
                            using CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                            wait.CancelAfter(untilHeartbeat);
                            try
                            {
                                if (!await stream.Reader.WaitToReadAsync(wait.Token))
                                    return; // the feed closed: the process is stopping
                            }
                            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                            {
                                // The heartbeat is due.
                            }

                            while (text.Length < 64 * 1024 && stream.Reader.TryRead(out ConsoleLine line))
                                Line(text, feed, stream, line);
                        }

                        if (DateTime.UtcNow >= nextHeartbeat)
                        {
                            if (!await StillValid(store, token))
                                return;
                            text.Append(": heartbeat\n\n");
                            nextHeartbeat = DateTime.UtcNow + options.Heartbeat;
                        }

                        if (text.Length > 0)
                            await Send(response, text, cancel);
                    }
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    // The client went, or the process is stopping.
                }
            }
        }

        /// <summary>Whether the stream's token still holds (not revoked, not expired, the scope still in it); a store that is down ends the stream too.</summary>
        private static async Task<bool> StillValid(ITokenStore store, string token)
        {
            try
            {
                // A look, not a use: it must not slide the token's idle timeout (review F4), so an open stream does not keep a login alive.
                TokenCheck check = await store.PeekAsync(token);
                return check.IsValid && check.Principal.HasScope(Scopes.ConsoleRead);
            }
            catch (TokenStoreUnavailableException)
            {
                return false;
            }
        }

        private static void Line(StringBuilder text, ConsoleFeed feed, ConsoleStream stream, ConsoleLine line)
        {
            long? gap = stream.Gap(line);
            if (gap == null)
                return;
            if (gap > 0)
                Gap(text, gap);
            text.Append("id: ").Append(feed.EventId(line)).Append('\n');
            text.Append("data: ").Append(JsonSerializer.Serialize(line, s_json)).Append("\n\n");
        }

        private static void Gap(StringBuilder text, long? missed)
        {
            text.Append("event: gap\n");
            text.Append("data: {\"missed\":").Append(missed == null ? "null" : missed.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("}\n\n");
        }

        private static async Task Send(HttpResponse response, StringBuilder text, CancellationToken cancel)
        {
            await response.WriteAsync(text.ToString(), Encoding.UTF8, cancel);
            await response.Body.FlushAsync(cancel);
            text.Clear();
        }
    }

    /// <summary>
    /// Runs the API's commands on the console, one at a time, each on a thread of its own with its output captured and
    /// with no input (a prompt fails the command rather than read the terminal), and waits a bounded time for each.
    /// </summary>
    internal sealed class ConsoleRunner
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private readonly ConsoleFeed m_feed;
        private readonly ConsoleRouteOptions m_options;
        private readonly SemaphoreSlim m_gate = new SemaphoreSlim(1, 1);

        public ConsoleRunner(ConsoleFeed feed, ConsoleRouteOptions options)
        {
            m_feed = feed;
            m_options = options;
        }

        /// <returns>How it went; null when another command from the API still held the console after <see cref="ConsoleRouteOptions.BusyWait"/>.</returns>
        public async Task<CommandResult> RunAsync(string command, PrincipalDocument principal, CancellationToken stopping)
        {
            // Stopping or restarting the process must not wait for a command that is wedged (review F3): these three skip the
            // one-at-a-time gate, still need the scope, and are audited like any other.
            string root = RootCommand(command);
            bool holdsGate = !BypassesGate(root);
            if (holdsGate)
            {
                try
                {
                    if (!await m_gate.WaitAsync(m_options.BusyWait, stopping))
                        return null;
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }

            string name = root == null ? "(not a command's name)" : "\"" + root + "\"";
            m_log.InfoFormat("[ADMIN API]: User {0} runs the console command {1} ({2} token {3}).", principal.UserId, name,
                principal.Kind.ToString().ToLowerInvariant(), principal.TokenId);

            CommandCapture capture = new CommandCapture();
            Task<CommandResult> run;
            try
            {
                run = Task.Factory.StartNew(() => Execute(command, capture, name, principal.TokenId), CancellationToken.None,
                    TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            catch
            {
                if (holdsGate)
                    m_gate.Release();
                throw;
            }
            if (holdsGate)
                _ = run.ContinueWith(_ => m_gate.Release(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

            Task finished = await Task.WhenAny(run, Task.Delay(m_options.CommandWait, stopping));
            CommandResult result = finished == run
                ? await run
                : new CommandResult(CommandStatus.Running, null, false, stopping.IsCancellationRequested
                    ? "The process is stopping; the command may still be running."
                    : "The command had not finished after " + (int)m_options.CommandWait.TotalSeconds + " seconds and carries on; the console stream shows the rest of its output.");

            IReadOnlyList<string> output = capture.Close();
            if (finished == run)
                m_log.InfoFormat("[ADMIN API]: The console command {0} (token {1}): {2}.", name, principal.TokenId, result.Status);
            return result with { Output = output, Truncated = capture.Truncated };
        }

        private CommandResult Execute(string command, CommandCapture capture, string name, string tokenId)
        {
            try
            {
                // These scopes are AsyncLocal: a long-lived thread that the command starts (a region's threads, after "create region")
                // keeps them for its life. Its output stays in the capture (closed once the answer is given, bounded, and not
                // added to any more), and it too has no input and counts as an API caller; harmless today, because nothing such a
                // thread runs reads the terminal or runs a command that only the terminal may.
                bool ran;
                using (ConsoleBase.WithoutInput())
                using (ConsoleBase.AsApiCaller())
                using (m_feed.Capture(capture))
                    ran = m_feed.Console.RunCommand(command);

                return ran
                    ? new CommandResult(CommandStatus.Completed, null, false, "The command ran.")
                    : new CommandResult(CommandStatus.UnknownCommand, null, false, "No command (or more than one) has that name; \"help\" lists them.");
            }
            catch (Exception e) when (Find<CommandForbiddenException>(e) != null)
            {
                // Nothing ran. The command's registered name is not a secret.
                return new CommandResult(CommandStatus.ForbiddenCommand, null, false, Find<CommandForbiddenException>(e).Message);
            }
            catch (Exception e) when (InputWanted(e) != null)
            {
                return new CommandResult(CommandStatus.NeedsInput, null, false,
                    "The command asked for input (\"" + InputWanted(e).Prompt + "\"), which the API cannot give; give every argument on the command line.");
            }
            catch (Exception e)
            {
                // The type and where, not the message: a command's exception may quote its arguments.
                m_log.ErrorFormat("[ADMIN API]: The console command {0} (token {1}) failed with {2}:\n{3}", name, tokenId, e.GetType().FullName, e.StackTrace);
                return new CommandResult(CommandStatus.Failed, null, false, "The command failed (" + e.GetType().Name + "); the process's log says where.");
            }
        }

        private static ConsoleInputUnavailableException InputWanted(Exception e)
        {
            return Find<ConsoleInputUnavailableException>(e);
        }

        private static T Find<T>(Exception e) where T : Exception
        {
            for (Exception inner = e; inner != null; inner = inner.InnerException)
            {
                if (inner is T wanted)
                    return wanted;
            }
            return null;
        }

        /// <summary>The commands that stop or restart the process: they do not wait for the console to be free.</summary>
        internal static readonly IReadOnlyList<string> StoppingCommands = new[] { "quit", "shutdown", "restart" };

        private static bool BypassesGate(string rootCommand)
        {
            return rootCommand != null && StoppingCommands.Contains(rootCommand, StringComparer.Ordinal);
        }

        /// <summary>
        /// The name of the command the line's first word starts, as the console would resolve it (an exact name, or an
        /// abbreviation that fits one command); null when it names none. A command's name is never a secret; the rest of the
        /// line, which can be, is not looked at.
        /// </summary>
        private string RootCommand(string command)
        {
            try
            {
                string[] parts = Parser.Parse(command);
                if (parts.Length == 0)
                    return null;
                string first = parts[0];
                string[] roots = m_feed.Console.Commands.FindNextOption(Array.Empty<string>(), true)
                    .Where(r => r.Length > 0 && r != "<cr>" && !r.StartsWith("Command help:", StringComparison.Ordinal)).ToArray();
                string exact = roots.FirstOrDefault(r => String.Equals(r, first, StringComparison.Ordinal));
                if (exact != null)
                    return exact;
                string[] prefixed = roots.Where(r => r.StartsWith(first, StringComparison.Ordinal)).ToArray();
                return prefixed.Length == 1 ? prefixed[0] : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}

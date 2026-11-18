using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Events;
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
        /// The stream: <c>id: &lt;run&gt;-&lt;line&gt;</c> and <c>data: {"line": n, "text": "..."}</c> per line (the default <c>message</c> event), gaps and heartbeats
        /// as <see cref="ServerSentEvents"/> sends them (the machinery is shared with the job event stream): it ends when the client goes, the process
        /// stops, or the token is no longer valid when checked at a heartbeat.
        /// </summary>
        private static Task Stream(ConsoleFeed feed, ConsoleRouteOptions options, HttpContext context, ITokenStore store, IHostApplicationLifetime lifetime)
        {
            return ServerSentEvents.RunAsync(context, feed.Events, store, lifetime, options.Heartbeat, Scopes.ConsoleRead, "console", "console stream",
                null, line => JsonSerializer.Serialize(line, s_json), options.MaxStreamLifetime);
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

using System;
using System.Collections.Generic;

namespace Halcyon.AdminApi.Consoles
{
    /// <summary>The body of <c>POST /v1/console/commands</c>: one console command line, as typed at the console.</summary>
    public sealed record CommandRequest(string Command);

    /// <summary>
    /// The answer of <c>POST /v1/console/commands</c>: how the command ended (<see cref="CommandStatus"/>), the lines its work
    /// wrote to the console while it ran (log lines of that work included), and a note for people.
    /// </summary>
    public sealed record CommandResult(string Status, IReadOnlyList<string> Output, bool Truncated, string Message);

    /// <summary>The values of <see cref="CommandResult.Status"/>. The console gives no exit code; these are what it can tell.</summary>
    public static class CommandStatus
    {
        /// <summary>The line named a command, which ran and returned.</summary>
        public const string Completed = "completed";

        /// <summary>The line named no command, or more than one (an abbreviation that fits several). Nothing ran.</summary>
        public const string UnknownCommand = "unknown_command";

        /// <summary>The command asked for input, which cannot be given here; give every argument on the line.</summary>
        public const string NeedsInput = "needs_input";

        /// <summary>The command threw; its exception's type is in the message and the details in the process's log.</summary>
        public const string Failed = "failed";

        /// <summary>
        /// The command had not returned when the answer was due (it waits at most a set time), or the process began stopping
        /// (a <c>quit</c>): it carries on, and what it writes from now on is in the console stream only.
        /// </summary>
        public const string Running = "running";

        /// <summary>
        /// Not a status that is answered with <c>200</c>: the command is one only the terminal may run, so the route answers
        /// <c>403 forbidden_command</c> and nothing ran.
        /// </summary>
        internal const string ForbiddenCommand = "forbidden_command";

        public static readonly IReadOnlyList<string> All = new[] { Completed, UnknownCommand, NeedsInput, Failed, Running };
    }

    /// <summary>How the console routes behave; the defaults suit a process, tests shorten them.</summary>
    public sealed class ConsoleRouteOptions
    {
        /// <summary>
        /// How often an open stream sends a heartbeat comment, and checks again that its token is still valid (a revoked or
        /// expired token ends the stream at the next heartbeat at the latest).
        /// </summary>
        public TimeSpan Heartbeat { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>How long a command is waited for before the answer says <see cref="CommandStatus.Running"/>.</summary>
        public TimeSpan CommandWait { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>How long a command waits for the one before it (commands from the API run one at a time) before <c>409</c>.</summary>
        public TimeSpan BusyWait { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>The streams one process keeps open at once; past it a new one gets <c>503</c>.</summary>
        public int MaxStreams { get; set; } = 16;

        /// <summary>How long one console stream lives at most; it then ends and the client resumes with <c>Last-Event-ID</c>.</summary>
        public TimeSpan MaxStreamLifetime { get; set; } = Halcyon.AdminApi.Events.ServerSentEvents.DefaultMaxLifetime;

        /// <summary>The longest command line taken.</summary>
        public const int MaxCommandLength = 4096;

        internal void Check()
        {
            if (Heartbeat <= TimeSpan.Zero || CommandWait <= TimeSpan.Zero || BusyWait < TimeSpan.Zero || MaxStreams < 1 || MaxStreamLifetime <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(ConsoleRouteOptions), "The console route options must be positive.");
        }
    }
}

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Events;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Halcyon.Framework.Console;
using log4net.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace Halcyon.AdminApi.Diagnostics
{
    /// <summary>The body of <c>PUT /v1/diagnostics/log-level</c>.</summary>
    public sealed record LogLevelRequest(string Level);

    /// <summary>The answer of <c>PUT /v1/diagnostics/log-level</c>: the level now in force and the one it replaced (a name that may be one the route never sets, <c>ALL</c> or <c>OFF</c>, if the console set it).</summary>
    public sealed record LogLevelResult(string Level, string Previous);

    /// <summary>How the diagnostics routes behave; the defaults suit a process, tests shorten them.</summary>
    public sealed class DiagnosticsOptions
    {
        /// <summary>How often an open log stream sends a heartbeat comment, and checks again that its token is still valid.</summary>
        public TimeSpan Heartbeat { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>The log streams one process keeps open at once; past it a new one gets <c>503</c>.</summary>
        public int MaxStreams { get; set; } = LogFeed.DefaultMaxStreams;

        /// <summary>How long one log stream lives at most; it then ends and the client resumes with <c>Last-Event-ID</c>.</summary>
        public TimeSpan MaxStreamLifetime { get; set; } = ServerSentEvents.DefaultMaxLifetime;

        internal void Check()
        {
            if (Heartbeat <= TimeSpan.Zero || MaxStreams < 1 || MaxStreamLifetime <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(DiagnosticsOptions), "The diagnostics route options must be positive.");
        }
    }

    /// <summary>
    /// The <c>diagnostics</c> route group (ADR 0037, brief 43 stage 4), served by every process that has a console: <c>GET /v1/diagnostics/log</c> (<c>diagnostics:read</c>), the
    /// process's log lines as server-sent events, and <c>PUT /v1/diagnostics/log-level</c> (<c>diagnostics:write</c>), the level of the console appender. They are the typed replacement
    /// of the console stream's one legitimate use: reading the log. The stream carries the log and never a command's output, every line cleaned first (<see cref="LogRedaction"/>), and
    /// ends at a heartbeat once its token is no longer valid, exactly as the console stream does.
    ///
    /// Nothing here logs a line of the log or the level a caller typed: the audit line names the administrator by id and carries the level only as one of four fixed words.
    /// </summary>
    public static class DiagnosticsRoutes
    {
        public const string Tag = "diagnostics";

        /// <summary>The levels the route sets: nothing below <c>DEBUG</c> (<c>ALL</c>) and nothing silent (<c>FATAL</c> and <c>OFF</c>), so one request cannot flood the console or blind it. The console command keeps its full range.</summary>
        public static readonly string[] Levels = { "DEBUG", "INFO", "WARN", "ERROR" };

        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        /// <summary>The console appender of this process's log configuration (the one named <c>Console</c>, as <c>BaseHalcyonServer</c> looks for it), or null when there is none.</summary>
        public static AnsiConsoleAppender FindConsoleAppender()
        {
            foreach (log4net.Appender.IAppender appender in log4net.LogManager.GetRepository().GetAppenders())
            {
                if (appender.Name == "Console" && appender is AnsiConsoleAppender ansi)
                    return ansi;
            }
            return null;
        }

        /// <param name="appender">This process's console appender (<see cref="FindConsoleAppender"/>); null serves the group with both routes answering <c>503</c>.</param>
        public static AdminApiRouteGroup Group(AnsiConsoleAppender appender, DiagnosticsOptions options = null)
        {
            options ??= new DiagnosticsOptions();
            options.Check();

            LogFeed feed = appender == null ? null : new LogFeed(appender, options.MaxStreams);

            // The level this route sets (and the console's) is a threshold, and the audit lines are written at INFO: without this, raising it would hide the record of who raised it.
            appender?.AlwaysShow(AdminAudit.LoggerName);

            return new AdminApiRouteGroup("diagnostics", group =>
            {
                group.WithTags(Tag);

                group.MapGet("/log", (HttpContext context, ITokenStore store, IHostApplicationLifetime lifetime) => Stream(feed, options, context, store, lifetime))
                    .RequireScope(Scopes.DiagnosticsRead)
                    .WithName("streamLog")
                    .WithSummary("This process's log as server-sent events: the scrollback (after Last-Event-ID, if given), then each line as it is logged ({line, time, level, text}, event id <run>-<line>); a heartbeat comment, and a check of the token, every 15 seconds. The log only, never a command's output; every line is cleaned of what looks like a secret first (capability paths, tokens, connection strings, hashes, emails: [redacted: ...]). At most 16 streams per process, 3 per administrator.")
                    .Produces<LogLine>(StatusCodes.Status200OK, ServerSentEvents.ContentType)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPut("/log-level", (LogLevelRequest body, HttpContext context, AdminOperations ops) => SetLevel(appender, body, context, ops))
                    .RequireScope(Scopes.DiagnosticsWrite)
                    .WithName("setLogLevel")
                    .WithSummary("Sets the level of the console appender: DEBUG, INFO, WARN or ERROR (the level of the terminal and of the log stream; the log file's level is not changed). OFF, ALL and FATAL are not set here. Idempotent.")
                    .Produces<LogLevelResult>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
            }, feed);
        }

        private static Task Stream(LogFeed feed, DiagnosticsOptions options, HttpContext context, ITokenStore store, IHostApplicationLifetime lifetime)
        {
            if (feed == null)
                return NoAppender().ExecuteAsync(context);

            return ServerSentEvents.RunAsync(context, feed.Events, store, lifetime, options.Heartbeat, Scopes.DiagnosticsRead, "log", "log stream",
                null, line => JsonSerializer.Serialize(line, s_json), options.MaxStreamLifetime);
        }

        private static Task<IResult> SetLevel(AnsiConsoleAppender appender, LogLevelRequest body, HttpContext context, AdminOperations ops)
        {
            if (appender == null)
                return Task.FromResult(NoAppender());

            string name = Levels.FirstOrDefault(l => String.Equals(l, body?.Level, StringComparison.OrdinalIgnoreCase));
            if (name == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("level: give DEBUG, INFO, WARN or ERROR."));

            Level level = name switch { "DEBUG" => Level.Debug, "INFO" => Level.Info, "WARN" => Level.Warn, _ => Level.Error };
            return ops.RunAsync(context, new OperationSpec("diagnostics.log-level." + name.ToLowerInvariant(), "log", RateClass.Write, Idempotent: false, AuditFirst: true), body, () =>
            {
                string previous = (appender.Threshold ?? Level.All).Name;
                appender.Threshold = level;
                return Task.FromResult(OperationOutcome.Ok(new LogLevelResult(name, previous)));
            });
        }

        private static IResult NoAppender()
        {
            return OperationErrors.Error(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "This process has no console appender in its log configuration, so it has no log to read or set.");
        }
    }
}

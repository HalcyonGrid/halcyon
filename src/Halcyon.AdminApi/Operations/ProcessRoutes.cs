using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Operations
{
    /// <summary>One region a simulator process hosts, as <c>GET /v1/process</c> lists it.</summary>
    public sealed record ProcessRegion(string Id, string Name);

    /// <summary>What the exit codes of a process mean (ADR 0037 decision 5); <c>restart</c> is null for a process that has no restart.</summary>
    public sealed record ProcessExitCodes(int? Restart, int Shutdown, int Signal);

    /// <summary>The answer of <c>GET /v1/process</c>.</summary>
    public sealed record ProcessInfo(string Name, string Version, DateTimeOffset StartedAt, long UptimeSeconds, string RunId, IReadOnlyList<ProcessRegion> Regions, ProcessExitCodes ExitCodes);

    /// <summary>The body of <c>POST /v1/process/shutdown</c> and <c>/restart</c>.</summary>
    public sealed record StopRequest(int? DelaySeconds, string Message, string RunId, string Confirm);

    /// <summary>The answer when the process starts to stop at once: the exit code it ends with, and the run that is ending.</summary>
    public sealed record StopResult(int ExitCode, string RunId);

    /// <summary>
    /// What a hosting process gives the <c>process</c> routes. Concrete, not an interface (AGENTS.md rule 2): the simulator, the user server and the grid
    /// server each build one from their own pieces, and tests build one from delegates.
    /// </summary>
    public sealed class ProcessControl
    {
        /// <summary>The process's name: what <c>confirm</c> must be for a shutdown or a restart (the guard against the wrong process).</summary>
        public string Name { get; init; }

        public string Version { get; init; }

        public DateTimeOffset StartedAt { get; init; }

        /// <summary>The regions the process hosts now (a simulator's); null for a grid server.</summary>
        public Func<IReadOnlyList<ProcessRegion>> Regions { get; init; }

        /// <summary>Stops the process with its explicit shutdown (exit code <see cref="ShutdownExitCode"/>). Does not return.</summary>
        public Action Shutdown { get; init; }

        /// <summary>Restarts the process (exit code <see cref="RestartExitCode"/>), ending every region in it. Null for a process with no restart: the route is not served.</summary>
        public Action Restart { get; init; }

        /// <summary>Tells every agent of every region in the process, once. Null for a process with no agents (a grid server): a countdown is then silent.</summary>
        public Func<string, Task> Alert { get; init; }

        /// <summary>Waits for a time. <see cref="Task.Delay(TimeSpan, CancellationToken)"/> unless a test says otherwise.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (time, cancel) => Task.Delay(time, cancel);

        public const int RestartExitCode = 63;
        public const int ShutdownExitCode = 64;
        public const int SignalExitCode = 0;
    }

    /// <summary>
    /// The <c>process</c> route group (ADR 0037 decisions 5 and 7 to 9): <c>GET /v1/process</c> (<c>diagnostics:read</c>), and <c>POST</c> and <c>DELETE</c> of
    /// <c>/v1/process/shutdown</c> and <c>/v1/process/restart</c> (<c>process:control</c>). A shutdown exits with 64 and a restart with 63, **ending the process
    /// with every region in it: there is no per-region restart here**. Both are destructive (<c>confirm</c> is the process's name), take
    /// <c>runId</c> (a request for a run that is not the current one is <c>409 stale_run</c>), accept an <c>Idempotency-Key</c> and, with
    /// <c>delaySeconds</c>, count down as a cancellable job with alerts to every agent. The simulator adds its own routes to this group through
    /// <paramref name="more"/>, because a group is one path segment and a server refuses it given twice.
    /// </summary>
    public static class ProcessRoutes
    {
        public const string Tag = "process";
        public const string StopJobKey = "process:stop";
        public const int MaxDelaySeconds = 24 * 60 * 60;
        public const int MaxMessageLength = AlertText.CountdownMessageLength;

        public static AdminApiRouteGroup Group(ProcessControl control, Action<RouteGroupBuilder> more = null)
        {
            if (control == null)
                throw new ArgumentNullException(nameof(control));
            if (String.IsNullOrEmpty(control.Name) || control.Shutdown == null)
                throw new ArgumentException("A process has a name and a shutdown.", nameof(control));

            return new AdminApiRouteGroup("process", group =>
            {
                group.WithTags(Tag);

                group.MapGet("", (HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(Describe(control, ops.Run)))))
                    .RequireScope(Scopes.DiagnosticsRead)
                    .WithName("getProcess")
                    .WithSummary("The process's name (what confirm must be for a shutdown or restart), version, uptime, runId, the regions it hosts and what its exit codes mean.")
                    .Produces<ProcessInfo>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                MapStop(group, control, "shutdown", "Shutdown", ProcessControl.ShutdownExitCode, control.Shutdown);
                if (control.Restart != null)
                    MapStop(group, control, "restart", "Restart", ProcessControl.RestartExitCode, control.Restart);

                more?.Invoke(group);
            });
        }

        private static ProcessInfo Describe(ProcessControl control, string run)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            return new ProcessInfo(control.Name, control.Version, control.StartedAt, Math.Max(0, (long)(now - control.StartedAt).TotalSeconds), run,
                control.Regions?.Invoke() ?? Array.Empty<ProcessRegion>(), new ProcessExitCodes(control.Restart == null ? null : ProcessControl.RestartExitCode, ProcessControl.ShutdownExitCode, ProcessControl.SignalExitCode));
        }

        private static void MapStop(RouteGroupBuilder group, ProcessControl control, string verb, string title, int exitCode, Action stop)
        {
            string op = "process." + verb;
            string endsWith = verb == "restart"
                ? "Ends the whole process, every region in it included, with exit code 63; there is no per-region restart here (a supervisor starts the process again)."
                : "Ends the whole process with exit code 64; under Compose or Kubernetes a supervisor that restarts on any exit starts it again.";

            group.MapPost("/" + verb, (StopRequest body, HttpContext context, AdminOperations ops) => Stop(control, ops, context, body, op, verb, exitCode, stop))
                .RequireScope(Scopes.ProcessControl)
                .Destructive("the process's name (from GET /v1/process)")
                .WithName(verb + "Process")
                .WithSummary(title + " the process, now or after delaySeconds of countdown alerts to every agent. " + endsWith)
                .Produces<StopResult>(StatusCodes.Status200OK)
                .Produces<JobAccepted>(StatusCodes.Status202Accepted)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict, StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapDelete("/" + verb, (HttpContext context, AdminOperations ops) => CancelStop(ops, context, op + ".cancel", op))
                .RequireScope(Scopes.ProcessControl)
                .WithName("cancel" + title + "Process")
                .WithSummary("Cancels the countdown of a " + verb + " that has not yet fired (agents are told it was aborted); 404 job_not_found when none is counting.")
                .Produces<JobDocument>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests,
                    StatusCodes.Status503ServiceUnavailable);
        }

        private static Task<IResult> Stop(ProcessControl control, AdminOperations ops, HttpContext context, StopRequest body, string op, string verb, int exitCode, Action stop)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body with confirm (and optionally delaySeconds, message and runId)."));
            if (body.DelaySeconds != null && (body.DelaySeconds < 0 || body.DelaySeconds > MaxDelaySeconds))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("delaySeconds is from 0 to " + MaxDelaySeconds + "."));
            if (body.Message != null)
            {
                // The operator's text leads the countdown's alerts and is shown to agents: the alert rules apply. With no countdown there is no alert, and a text that would be dropped in
                // silence is refused aloud instead.
                if ((body.DelaySeconds ?? 0) == 0)
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("message is the lead of the countdown's alerts: give delaySeconds (1 to " + MaxDelaySeconds + ") too, or leave the message out."));
                string problem = AlertText.Problem(body.Message, MaxMessageLength);
                if (problem != null)
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("message: " + problem));
            }
            if (body.RunId != null && body.RunId.Length > 64)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("runId is the value GET /v1/process gave."));

            OperationSpec spec = new OperationSpec(op, control.Name, RateClass.Destructive, control.Name, body.Confirm);
            return ops.RunAsync(context, spec, body, () =>
            {
                // The second guard against a retry that lands on the process a restart started (the first is the idempotency record).
                if (body.RunId != null && !String.Equals(body.RunId, ops.Run, StringComparison.Ordinal))
                {
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.StaleRun,
                        "That runId is not this process's current run: the process has restarted since. Read GET /v1/process again."));
                }

                int delay = body.DelaySeconds ?? 0;
                StopResult result = new StopResult(exitCode, ops.Run);
                if (delay == 0)
                    return Task.FromResult(OperationOutcome.Ok(result, stop));

                JobStartResult started = ops.Jobs.Start(new JobSpec(op, control.Name, Scopes.ProcessControl, StopJobKey), job => Count(control, job, verb, delay, body.Message, result, stop));
                return Task.FromResult(started.Started != null
                    ? OperationOutcome.Accepted(started.Started)
                    : OperationOutcome.Busy(OperationErrors.ProcessBusy, "A shutdown or restart of this process is already counting down; cancel it first.", started.BusyJobId));
            });
        }

        private static async Task<object> Count(ProcessControl control, JobContext job, string verb, int delay, string message, StopResult result, Action stop)
        {
            string what = verb == "restart" ? "restart" : "shut down";
            string lead = String.IsNullOrWhiteSpace(message) ? "This server will " + what : message.Trim();
            try
            {
                await Countdown.RunAsync(delay, control.Delay, async left =>
                {
                    job.Progress(delay - left, delay, left + " seconds left");
                    if (control.Alert != null)
                        await control.Alert(CountdownText(left, lead));
                }, job.Cancel);

                // The point of no return: commit, or find a cancel got here first. Past it a DELETE is 409 job_committed and the process stops.
                if (!job.TryCommit())
                    throw new OperationCanceledException(job.Cancel);
            }
            catch (OperationCanceledException)
            {
                // Told only when somebody cancelled it: a process that is stopping cancels its jobs too, and nobody aborted that.
                if (job.CancelRequested && control.Alert != null)
                    await control.Alert("The " + verb + " was aborted.");
                throw;
            }

            // The job stays running while the process stops (a real stop does not return: the process ends with the job): a DELETE in that time is 409 job_committed, never "no such countdown".
            await Task.Run(stop);
            return result;
        }

        /// <summary>The text of a countdown's alert: the time left first (so no alert is cut where it matters), then the operator's lead.</summary>
        public static string CountdownText(int secondsLeft, string lead)
        {
            return "In " + Describe(secondsLeft) + ": " + lead;
        }

        private static string Describe(int seconds)
        {
            if (seconds >= 120 && seconds % 60 == 0)
                return seconds / 60 + " minutes";
            return seconds + (seconds == 1 ? " second" : " seconds");
        }

        private static Task<IResult> CancelStop(AdminOperations ops, HttpContext context, string op, string stopOp)
        {
            return ops.RunAsync(context, new OperationSpec(op, "process", RateClass.Write, Idempotent: false), null, () =>
            {
                JobDocument counting = ops.Jobs.FindActive(StopJobKey);
                if (counting == null || !String.Equals(counting.Kind, stopOp, StringComparison.Ordinal))
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.JobNotFound, "No such countdown is running."));

                switch (ops.Jobs.Cancel(counting.JobId))
                {
                    case JobCancelResult.Committed:
                        return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.JobCommitted,
                            "The countdown is over and the process will stop: it can no longer be cancelled."));
                    case JobCancelResult.NotCancellable:
                    case JobCancelResult.NotFound:
                        return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.JobNotFound, "No such countdown is running."));
                    default:
                        return Task.FromResult(OperationOutcome.Ok(ops.Jobs.Get(counting.JobId)));
                }
            });
        }
    }
}

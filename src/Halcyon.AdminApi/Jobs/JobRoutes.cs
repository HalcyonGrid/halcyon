using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Events;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace Halcyon.AdminApi.Jobs
{
    /// <summary>The answer of <c>GET /v1/jobs</c>: the newest jobs first, at most <see cref="JobStore.MaxListed"/>.</summary>
    public sealed record JobList(IReadOnlyList<JobDocument> Jobs);

    /// <summary>This process's run tag, made once: the prefix of every job and event id, and <c>runId</c> in <c>GET /v1/process</c>.</summary>
    public static class ProcessRun
    {
        public static readonly string Id = JobStore.NewRunTag();
    }

    /// <summary>
    /// The <c>jobs</c> and <c>events</c> route groups every API-hosting process serves (ADR 0037 decision 6): reading a job and the stream of job events
    /// need <c>jobs:read</c>; cancelling a job needs <c>jobs:read</c> to reach the route and then the scope that started the job (the route itself
    /// decides, as <c>docs/admin-api.md</c> says), so a token that may only look cannot stop anything, and one that may start a restart may stop its countdown.
    /// </summary>
    public static class JobRoutes
    {
        public const string Tag = "jobs";

        /// <summary>The server-sent events stream of every job's changes; the <c>event:</c> name is <c>job</c>.</summary>
        public const string JobEventName = "job";

        /// <summary>The kind of every job a content route starts (<c>content.archive.load</c> ...).</summary>
        public const string ContentKindPrefix = "content.";

        /// <summary>
        /// What a caller may see of a job. The result of a content job names the files in the content folder (and counts what an archive held), which <c>jobs:read</c> alone must not show: a caller without
        /// <c>content:read</c> gets the job (its kind, target, state, progress and error) with <c>result</c> left out. Applied to <c>GET /v1/jobs</c>, <c>GET /v1/jobs/{id}</c>, a cancel's answer and every event of
        /// <c>GET /v1/events</c>.
        /// </summary>
        public static JobDocument ForCaller(JobDocument job, PrincipalDocument caller)
        {
            if (job != null && job.Result != null && job.Kind.StartsWith(ContentKindPrefix, StringComparison.Ordinal) && (caller == null || !caller.HasScope(Scopes.ContentRead)))
                return job with { Result = null };
            return job;
        }

        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        public static AdminApiRouteGroup JobsGroup()
        {
            return new AdminApiRouteGroup("jobs", group =>
            {
                group.WithTags(Tag);

                group.MapGet("", (HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(new JobList(ops.Jobs.List().Select(j => ForCaller(j, context.Principal())).ToList())))))
                    .RequireScope(Scopes.JobsRead)
                    .WithName("listJobs")
                    .WithSummary("The jobs of this process, newest first, at most 200. Finished jobs are kept for [AdminApi] job_retention_minutes.")
                    .Produces<JobList>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/{id}", (string id, HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult(Find(ops.Jobs, id, context.Principal()))))
                    .RequireScope(Scopes.JobsRead)
                    .WithName("getJob")
                    .WithSummary("One job: its state, progress, result or error. An id from before a restart of the process is 404 job_not_found, and says so.")
                    .Produces<JobDocument>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/{id}", (string id, HttpContext context, AdminOperations ops) => Cancel(id, context, ops))
                    .RequireScope(Scopes.JobsRead)
                    .WithName("cancelJob")
                    .WithSummary("Cancels a job where the work can stop (a countdown, a queued job, an archive load between objects): 409 not_cancellable where it cannot. "
                        + "Needs jobs:read to reach the route and the scope that started the job to cancel it (403 forbidden otherwise).")
                    .Produces<JobDocument>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                        StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
            });
        }

        /// <param name="heartbeat">How often the stream sends a heartbeat and checks its token again; null: 15 seconds.</param>
        /// <param name="maxLifetime">How long one stream lives at most; null: an hour (the client resumes with <c>Last-Event-ID</c>).</param>
        public static AdminApiRouteGroup EventsGroup(TimeSpan? heartbeat = null, TimeSpan? maxLifetime = null)
        {
            TimeSpan beat = heartbeat ?? TimeSpan.FromSeconds(15);
            if (beat <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(heartbeat));
            TimeSpan lifetimeOfAStream = maxLifetime ?? ServerSentEvents.DefaultMaxLifetime;
            if (lifetimeOfAStream <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(maxLifetime));

            return new AdminApiRouteGroup("events", group =>
            {
                group.WithTags(Tag);

                group.MapGet("", (HttpContext context, AdminOperations ops, ITokenStore store, IHostApplicationLifetime lifetime) =>
                        ServerSentEvents.RunAsync(context, ops.Jobs.Events, store, lifetime, beat, Scopes.JobsRead, "event", "job events", JobEventName,
                            e => JsonSerializer.Serialize(ForCaller(e.Job, context.Principal()), s_json), lifetimeOfAStream))
                    .RequireScope(Scopes.JobsRead)
                    .WithName("streamEvents")
                    .WithSummary("Every job's changes as server-sent events (event: job, data: the job document), resumable with Last-Event-ID; a heartbeat comment, and a check of the token, every 15 seconds. At most 16 streams per process.")
                    .Produces<JobDocument>(StatusCodes.Status200OK, ServerSentEvents.ContentType)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static IResult Find(JobStore jobs, string id, PrincipalDocument caller)
        {
            JobDocument job = jobs.Get(id);
            if (job != null)
                return TypedResults.Ok(ForCaller(job, caller));
            return NotFound(jobs, id);
        }

        private static IResult NotFound(JobStore jobs, string id)
        {
            return OperationErrors.Error(StatusCodes.Status404NotFound, OperationErrors.JobNotFound, jobs.IsFromAnotherRun(id)
                ? "That job is from before this process restarted: its jobs ended with it."
                : "There is no such job (it never existed, or it finished and was dropped after job_retention_minutes).");
        }

        private static Task<IResult> Cancel(string id, HttpContext context, AdminOperations ops)
        {
            // The id names the target of the audit line only when it has the shape of a job id: a path segment an operator typed is never logged.
            string target = id != null && System.Text.RegularExpressions.Regex.IsMatch(id, "^[0-9a-f]{8}-[0-9]{1,18}\\z") ? id : "(invalid)";
            return ops.RunAsync(context, new OperationSpec("job.cancel", target, RateClass.Write, Idempotent: false), null, () =>
            {
                JobStore jobs = ops.Jobs;
                string startedWith = jobs.StartingScope(id);
                if (startedWith == null)
                    return Task.FromResult(NotFoundOutcome(jobs, id));

                // Cancelling needs the scope that started the job: jobs:read got the caller to the route, and is not enough to stop anything.
                if (!context.Principal().HasScope(startedWith))
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status403Forbidden, ApiError.Forbidden, "The token does not allow this."));

                switch (jobs.Cancel(id))
                {
                    case JobCancelResult.Cancelled:
                        return Task.FromResult(OperationOutcome.Ok(ForCaller(jobs.Get(id), context.Principal())));
                    case JobCancelResult.Committed:
                        return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.JobCommitted,
                            "That job has committed to what it does (the process will stop) and can no longer be cancelled."));
                    case JobCancelResult.NotCancellable:
                        return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.NotCancellable,
                            "That job cannot be cancelled: it has finished, or its work cannot stop part way."));
                    default:
                        return Task.FromResult(NotFoundOutcome(jobs, id));
                }
            });
        }

        private static OperationOutcome NotFoundOutcome(JobStore jobs, string id)
        {
            return OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.JobNotFound, jobs.IsFromAnotherRun(id)
                ? "That job is from before this process restarted: its jobs ended with it."
                : "There is no such job (it never existed, or it finished and was dropped after job_retention_minutes).");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Operations;
using Halcyon.Region.Framework.Scenes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Halcyon
{
    /// <summary>The body of <c>DELETE /v1/running-regions/{id}</c>: <c>confirm</c> is the region's name.</summary>
    public sealed record OfflineRequest(string Confirm, int? DelaySeconds, string Message, bool? DryRun);

    /// <summary>What taking the region offline would do: the region and the agents it would log out. Nothing was done.</summary>
    public sealed record OfflineDryRun(bool DryRun, string RegionName, int Agents);

    /// <summary>The body of <c>POST /v1/running-regions</c>: the id of a region this process is configured for.</summary>
    public sealed record OnlineRequest(string RegionId);

    /// <summary>The result of a finished offline, online or restart job.</summary>
    public sealed record RegionJobResult(string RegionId, string Name, string State);

    /// <summary>The result of a finished backup job.</summary>
    public sealed record BackupResult(string RegionId, bool Persisted);

    /// <summary>The body of <c>POST /v1/running-regions/{id}/restart</c>.</summary>
    public sealed record RegionRestartRequest(int? DelaySeconds, string Message);

    /// <summary>Whether the process admits viewer logins (the body of <c>PUT /v1/process/logins</c> and the answer of the <c>GET</c>).</summary>
    public sealed record LoginsState(bool Enabled);

    /// <summary>The objects could not be persisted: a region is not closed over changes the database does not have.</summary>
    public sealed class BackupFailedException : Exception
    {
        public BackupFailedException()
            : base("The region's objects could not be saved.")
        {
        }
    }

    /// <summary>The definition was found but the region could not be created.</summary>
    public sealed class RegionNotCreatedException : Exception
    {
        public RegionNotCreatedException()
            : base("The region could not be created.")
        {
        }
    }

    /// <summary>
    /// The lifecycle of a running region (ADR 0037 decision 5a, brief 43 stage 2; <c>regions:control</c>): backup now, take a region <b>offline</b> inside its process and bring a defined one
    /// <b>online</b>, with the process staying up, and the process's viewer logins on or off. It works the same under every supervisor and needs only this API. **Taking a region offline deletes
    /// nothing**: the objects are persisted (and the persisting is waited for; if it fails the region stays up), the agents are logged out with the message, the region deregisters from the grid and
    /// its scene closes; the objects, parcels and settings stay in the database, so the region can be brought online again here or by another process (moving a region is how load is balanced).
    /// </summary>
    internal static class SimulatorLifecycleRoutes
    {
        /// <summary>One lifecycle job at a time per region (and, with it, one heavy job: archive load and nuke use the same key): a second gets <c>409 region_busy</c> with the running job's id.</summary>
        public static OperationOutcome StartRegionJob(AdminOperations ops, string kind, string regionId, string scope, Func<JobContext, Task<object>> work, bool cancellable = false)
        {
            JobStartResult started = ops.Jobs.Start(new JobSpec(kind, regionId, scope, "region:" + regionId, cancellable), work);
            return started.Started != null
                ? OperationOutcome.Accepted(started.Started)
                : OperationOutcome.Busy(OperationErrors.RegionBusy, "Another job is running on this region.", started.BusyJobId);
        }

        // ---- the process's logins ----

        public static void MapProcess(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapGet("/logins", (HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(new LoginsState(ctx.Lifecycle.LoginsEnabled())))))
                .RequireScope(Scopes.RegionsRead)
                .WithName("getProcessLogins")
                .WithSummary("Whether this process admits viewer logins.")
                .Produces<LoginsState>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPut("/logins", (LoginsState body, HttpContext context, AdminOperations ops) =>
                {
                    if (body == null)
                        return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: enabled (true or false)."));
                    return ops.RunAsync(context, new OperationSpec("regions.logins", ctx.Control.Name, RateClass.Write, Idempotent: false), body, () =>
                    {
                        ctx.Lifecycle.SetLogins(body.Enabled);
                        return Task.FromResult(OperationOutcome.Ok(new LoginsState(ctx.Lifecycle.LoginsEnabled())));
                    });
                })
                .RequireScope(Scopes.RegionsControl)
                .WithName("setProcessLogins")
                .WithSummary("Turns this process's viewer logins on or off (agents already in a region stay). Idempotent: the same body gives the same state.")
                .Produces<LoginsState>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        // ---- the running regions' lifecycle ----

        public static void MapRegion(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapPost("/{id}/backup", (string id, HttpContext context, AdminOperations ops) => Backup(ctx, id, context, ops))
                .RequireScope(Scopes.RegionsControl)
                .WithName("backupRunningRegion")
                .WithSummary("Persists every changed object of one running region now, as a job (one at a time per region); the job fails when the objects could not be saved.")
                .Produces<JobAccepted>(StatusCodes.Status202Accepted)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapDelete("/{id}", (string id, [FromBody] OfflineRequest body, HttpContext context, AdminOperations ops) => Offline(ctx, id, body, context, ops))
                .RequireScope(Scopes.RegionsControl)
                .Destructive("the region's name")
                .WithName("takeRegionOffline")
                .WithSummary("Takes a running region offline inside this process, which stays up: after delaySeconds of alerts its agents are logged out with the message, its objects are persisted (waited for: if that fails the region stays up), it deregisters from the grid and its scene closes. DELETES NOTHING: objects, parcels and settings stay in the database, so the region can be brought online again, here or in another process. A job, cancellable while it counts down. dryRun answers the agent count. The region stays offline across a process restart only if its definition is disabled (PUT /v1/regions/{id}).")
                .Produces<OfflineDryRun>(StatusCodes.Status200OK)
                .Produces<JobAccepted>(StatusCodes.Status202Accepted)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        /// <summary>The route that brings a defined region online: <c>POST /v1/running-regions</c>, mapped on the group's root.</summary>
        public static void MapOnline(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapPost("", (OnlineRequest body, HttpContext context, AdminOperations ops) => Online(ctx, body, context, ops))
                .RequireScope(Scopes.RegionsControl)
                .WithName("bringRegionOnline")
                .WithSummary("Loads a region this process is configured for (its region file, or a definition assigned to it) and that is not running: it registers with the grid and opens to logins, as a job. 404 region_not_found for a region that is not this process's, 409 region_running for one that is, 409 region_disabled for a definition whose enabled is false (enable it first: PUT /v1/regions/{id}), 409 too_many_regions while this process already runs one, 409 region_registered_elsewhere while the grid has it registered to another process (offline there first).")
                .Produces<JobAccepted>(StatusCodes.Status202Accepted)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static Task<IResult> Backup(SimulatorContext ctx, string id, HttpContext context, AdminOperations ops)
        {
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            string regionId = scene.RegionInfo.RegionID.ToString();
            return ops.RunAsync(context, new OperationSpec("regions.backup", regionId, RateClass.Write), null, () =>
                Task.FromResult(StartRegionJob(ops, "regions.backup", regionId, Scopes.RegionsControl, job => Task.Run(() =>
                {
                    if (!scene.BackupNow())
                        throw new BackupFailedException();
                    return (object)new BackupResult(regionId, true);
                }))));
        }

        private static string Problem(int? delaySeconds, string message)
        {
            if (delaySeconds != null && (delaySeconds < 0 || delaySeconds > ProcessRoutes.MaxDelaySeconds))
                return "delaySeconds is from 0 to " + ProcessRoutes.MaxDelaySeconds + ".";
            if (message != null)
            {
                if ((delaySeconds ?? 0) == 0)
                    return "message leads the countdown's alerts and is what the agents are told as they are logged out: give delaySeconds (1 to " + ProcessRoutes.MaxDelaySeconds + ") too, or leave the message out.";
                string problem = AlertText.Problem(message, ProcessRoutes.MaxMessageLength);
                if (problem != null)
                    return "message: " + problem;
            }
            return null;
        }

        private static Task<IResult> Offline(SimulatorContext ctx, string id, OfflineRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body with confirm (the region's name) and optionally delaySeconds, message and dryRun."));
            string problem = Problem(body.DelaySeconds, body.Message);
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(problem));

            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            string regionId = scene.RegionInfo.RegionID.ToString();
            string name = scene.RegionInfo.RegionName;
            bool dryRun = body.DryRun == true;
            OperationSpec spec = new OperationSpec(dryRun ? "regions.offline.dry-run" : "regions.offline", regionId, dryRun ? RateClass.Read : RateClass.Destructive, name, body.Confirm, Idempotent: !dryRun);
            return ops.RunAsync(context, spec, body, () =>
            {
                if (dryRun)
                    return Task.FromResult(OperationOutcome.Ok(new OfflineDryRun(true, name, SimulatorOperationRoutes.RootAgents(scene).Count)));

                int delay = body.DelaySeconds ?? 0;
                return Task.FromResult(StartRegionJob(ops, "regions.offline", regionId, Scopes.RegionsControl, job => TakeOffline(ctx, scene, job, delay, body.Message), cancellable: true));
            });
        }

        /// <summary>
        /// The offline job: the optional countdown (cancellable), then the point of no return (<see cref="JobContext.TryCommit"/>: a cancel after it is <c>409 job_committed</c>), then the objects are persisted
        /// and waited for (a failure ends the job with the region still up), the agents are logged out with the message and the scene is closed by the simulator's close path.
        /// </summary>
        private static async Task<object> TakeOffline(SimulatorContext ctx, Scene scene, JobContext job, int delay, string message)
        {
            string lead = String.IsNullOrWhiteSpace(message) ? "This region is going offline" : message.Trim();
            try
            {
                if (delay > 0)
                {
                    await Countdown.RunAsync(delay, ctx.Lifecycle.Delay, left =>
                    {
                        job.Progress(delay - left, delay, left + " seconds left");
                        SimulatorOperationRoutes.AlertScenes(new List<Scene> { scene }, ProcessRoutes.CountdownText(left, lead));
                        return Task.CompletedTask;
                    }, job.Cancel);
                }

                if (!job.TryCommit())
                    throw new OperationCanceledException(job.Cancel);
            }
            catch (OperationCanceledException)
            {
                if (job.CancelRequested && delay > 0)
                    SimulatorOperationRoutes.AlertScenes(new List<Scene> { scene }, "Taking this region offline was aborted.");
                throw;
            }

            return await ClosePersistedRegion(ctx, scene, lead);
        }

        /// <summary>Persists the objects (a failure throws and the region stays up), logs the agents out with the message and takes the scene out of the process.</summary>
        private static async Task<object> ClosePersistedRegion(SimulatorContext ctx, Scene scene, string lead)
        {
            string regionId = scene.RegionInfo.RegionID.ToString();
            string name = scene.RegionInfo.RegionName;
            await ctx.Lifecycle.Gate.WaitAsync();
            try
            {
                if (!await Task.Run(scene.BackupNow))
                    throw new BackupFailedException();

                foreach (ScenePresence agent in SimulatorOperationRoutes.RootAgents(scene))
                    scene.KickAgent(agent, lead);

                // Persist again once the agents are out: what was edited between the first persist and the kick (a script, an agent's last second) is saved too, and if this one fails the region
                // stays up (the agents are out, nothing is lost: the objects are still marked changed). What is left is what the scene's own close persists last: a script's edit in the
                // milliseconds between this persist and the close. That final persist cannot fail the close (it has begun); a failure of it is logged.
                if (!await Task.Run(scene.BackupNow))
                    throw new BackupFailedException();

                await Task.Run(() => ctx.Lifecycle.Offline(scene));
                return new RegionJobResult(regionId, name, "offline");
            }
            finally
            {
                ctx.Lifecycle.Gate.Release();
            }
        }

        private static Task<IResult> Online(SimulatorContext ctx, OnlineRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null || !Guid.TryParseExact(body.RegionId ?? String.Empty, "D", out Guid id) || id == Guid.Empty)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: regionId, the id of a region this process is configured for."));

            string regionId = id.ToString();
            return ops.RunAsync(context, new OperationSpec("regions.online", regionId, RateClass.Write), body, async () =>
            {
                List<Scene> running = SimulatorOperationRoutes.Snapshot(ctx.Scenes);
                if (running.Any(s => s.RegionInfo.RegionID.Guid == id))
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.RegionRunning, "This process is already running that region.");
                if (running.Count > 0)
                {
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.TooManyRegions,
                        "This process runs one region at a time (several regions in one simulator are not supported yet): take the running region offline first, or use another process.");
                }

                RegionLifecycle.Definition definition = await Task.Run(() => ctx.Lifecycle.FindDefinition(id));
                switch (definition.Lookup)
                {
                    case DefinitionLookup.NotThisProcess:
                        return OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.RegionNotFound, "This process is not configured for a region with that id.");
                    case DefinitionLookup.Disabled:
                        return OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.RegionDisabled, "That region's definition is disabled: enable it first (PUT /v1/regions/{id} with enabled true).");
                    case DefinitionLookup.SourceUnavailable:
                        return OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "This process's region definitions could not be read; its log says why.");
                }

                // Another process serves it: the grid server would take a second registration over the first, and two processes would serve one region. Offline there first.
                if (ctx.Lifecycle.RegisteredElsewhere != null && await Task.Run(() => ctx.Lifecycle.RegisteredElsewhere(definition.Region)))
                {
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.RegionRegisteredElsewhere,
                        "The grid has this region registered to another process: take it offline there first (DELETE /v1/running-regions/{id}), then bring it online here.");
                }

                return StartRegionJob(ops, "regions.online", regionId, Scopes.RegionsControl, job => BringOnline(ctx, definition.Region, regionId));
            });
        }

        private static async Task<object> BringOnline(SimulatorContext ctx, Halcyon.Framework.RegionInfo region, string regionId)
        {
            await ctx.Lifecycle.Gate.WaitAsync();
            try
            {
                if (SimulatorOperationRoutes.Snapshot(ctx.Scenes).Count > 0)
                    throw new InvalidOperationException("This process already runs a region.");

                Scene scene = await Task.Run(() => ctx.Lifecycle.Online(region));
                if (scene == null)
                    throw new RegionNotCreatedException();
                return new RegionJobResult(regionId, scene.RegionInfo.RegionName, "online");
            }
            finally
            {
                ctx.Lifecycle.Gate.Release();
            }
        }
    }
}

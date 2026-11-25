using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Content;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Operations;
using Halcyon.Region.CoreModules.World.Archiver;
using Halcyon.Region.CoreModules.World.Terrain;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Halcyon
{
    /// <summary>The body of <c>POST /v1/running-regions/{id}/archives:load</c>. <c>file</c> is a name in the content folder; <c>confirm</c> is <c>load</c>.</summary>
    public sealed record ArchiveLoadRequest(string File, bool? AllowReassign, bool? IgnoreErrors, List<string> AllowedIds, string Confirm, bool? DryRun);

    /// <summary>The body of <c>POST /v1/running-regions/{id}/archives:save</c>.</summary>
    public sealed record ArchiveSaveRequest(string File, bool? StoreAssets, List<string> AllowedCreators, bool? Overwrite);

    /// <summary>The body of <c>POST /v1/running-regions/{id}/archives:scan</c>.</summary>
    public sealed record ArchiveScanRequest(string File);

    /// <summary>What a dry run of a load counted: the archive's objects and assets, what it would replace, and the objects the region holds now. Nothing was done.</summary>
    public sealed record ArchiveLoadDryRun(bool DryRun, string File, int ArchiveObjects, int ArchiveAssets, bool ReplacesTerrain, bool ReplacesSettings, int RegionObjects);

    /// <summary>The result of a finished load job.</summary>
    public sealed record ArchiveLoadJobResult(string File, int ObjectsInArchive, int ObjectsLoaded, int AssetsRestored, int AssetsFailed, int ObjectsSkippedNoCopy, int ObjectsAlreadyExisted);

    /// <summary>The result of a finished save job.</summary>
    public sealed record ArchiveSaveJobResult(string File, int Objects, int AssetsFound, int AssetsMissing);

    public sealed record ArchiveCreatorModel(string Id, int Assets);

    /// <summary>The result of a finished scan job: what it looked at and who created the assets the objects use (most assets first).</summary>
    public sealed record ArchiveScanJobResult(string File, int Objects, int Parts, int Items, IReadOnlyList<ArchiveCreatorModel> Creators);

    public sealed record TerrainFillRequest(double? Value, string Confirm);

    public sealed record TerrainAmountRequest(double? Amount);

    public sealed record TerrainFactorRequest(double? Factor);

    public sealed record TerrainFlipRequest(string Direction);

    public sealed record TerrainRescaleRequest(double? Min, double? Max);

    public sealed record TerrainConfirmRequest(string Confirm);

    /// <summary>
    /// The body of <c>POST /v1/running-regions/{id}/terrain:load</c>. The four optional numbers together load one section of a larger heightmap file (the console's <c>terrain load-tile</c>): the file's width and
    /// height in regions and the region coordinates of its first section; all four or none.
    /// </summary>
    public sealed record TerrainLoadRequest(string File, string Confirm, int? FileWidth, int? FileHeight, int? StartX, int? StartY);

    public sealed record TerrainSaveRequest(string File, bool? Overwrite);

    /// <summary>The answer of a terrain route that changed the heightmap: it is replaced in the region now and written to the database with its next tick.</summary>
    public sealed record TerrainResult(string Operation, bool Applied);

    /// <summary>The answer of a terrain save: the file written (a name in the content folder).</summary>
    public sealed record TerrainSaveResult(string File);

    /// <summary>
    /// The <c>content</c> routes of a region process (ADR 0037 decision 8, brief 43 stage 3; <c>content:read</c>, <c>content:write</c>): the content folder's listing, archives (OAR) loaded into, saved from and scanned for a
    /// region, and the region's terrain. **Every request names a file in the one configured folder, never a path**, and every route names its region by id, never the console's selected one. Archive routes
    /// are jobs (one heavy job per region, <c>region_busy</c>), cancellable until the load's point of no return; terrain routes answer at once and refuse while a job holds the region. The destructive routes
    /// (<c>archives:load</c>, <c>terrain:load</c>, <c>terrain:fill</c>, <c>terrain:revert</c>) need <c>confirm</c>, and a load into a region can be dry-run. The XML object formats and the inventory archives
    /// have no route (ADR 0037, the owner's decision 5 of 2026-11-17).
    /// </summary>
    internal static class SimulatorContentRoutes
    {
        public const string LoadConfirmation = "load";
        public const string FillConfirmation = "fill";
        public const string RevertConfirmation = "revert";
        public const int MaxListedIds = 1000;
        public const double MaxTerrainValue = 10000;

        // ---- the folder's listing ----

        public static void MapProcess(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapGet("/content", (HttpContext context, AdminOperations ops) =>
                    ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(ctx.Content.List()))))
                .RequireScope(Scopes.ContentRead)
                .WithName("listContent")
                .WithSummary("The regular files in this process's content folder ([AdminApi] content_directory): name, size and modified time, by name, at most 1000. The administrator puts a file there, or collects one, by their own means; the API moves no file bytes. Never the folder's path.")
                .Produces<ContentList>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        // ---- the routes of one region ----

        public static void MapRegion(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapPost("/{id}/archives:scan", (string id, ArchiveScanRequest body, HttpContext context, AdminOperations ops) => Scan(ctx, id, body, context, ops))
                .RequireScope(Scopes.ContentRead)
                .WithName("scanArchive")
                .WithSummary("Reads an archive in the content folder and reports who created the assets its objects use, as a job (one heavy job per region). Changes nothing: it is not recorded in asset_creators (the console's scan records it).")
                .Produces<JobAccepted>(StatusCodes.Status202Accepted)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/archives:load", (string id, ArchiveLoadRequest body, HttpContext context, AdminOperations ops) => Load(ctx, id, body, context, ops))
                .RequireScope(Scopes.ContentWrite)
                .Destructive(LoadConfirmation)
                .WithName("loadArchive")
                .WithSummary("Loads an archive from the content folder into ONE region, REPLACING its objects (no-copy ones stay), terrain and settings, as a job (one heavy job per region). Nothing of the region is touched until the whole archive has been read: a job cancelled before that, or an archive that cannot be read, leaves the region as it was; after it a cancel is 409 job_committed. dryRun counts what the archive holds and what would be replaced and changes nothing. allowedIds makes a filtered load.")
                .Produces<ArchiveLoadDryRun>(StatusCodes.Status200OK)
                .Produces<JobAccepted>(StatusCodes.Status202Accepted)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/archives:save", (string id, ArchiveSaveRequest body, HttpContext context, AdminOperations ops) => Save(ctx, id, body, context, ops))
                .RequireScope(Scopes.ContentWrite)
                .WithName("saveArchive")
                .WithSummary("Saves ONE region to an archive in the content folder, as a job (one heavy job per region). The file is written under a temporary name and renamed when complete: a failed or cancelled save leaves nothing under the name. An existing file is 409 file_exists unless overwrite is true. allowedCreators makes a portable archive (assets included, only those the listed creators made).")
                .Produces<JobAccepted>(StatusCodes.Status202Accepted)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            MapTerrain(group, ctx);
        }

        // ---- archives ----

        /// <summary>The request's file name as the rules say, or the 400 that refuses it before the folder is touched.</summary>
        private static IResult CheckName(string file)
        {
            string problem = ContentFileName.Problem(file);
            return problem == null ? null : OperationErrors.Error(StatusCodes.Status400BadRequest, OperationErrors.InvalidFileName, problem);
        }

        /// <summary>What a failed resolution is answered with.</summary>
        private static OperationOutcome Refusal(ContentResolution resolution)
        {
            switch (resolution.Status)
            {
                case ContentStatus.NotFound:
                    return OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.FileNotFound, "There is no such file in the content folder.");
                case ContentStatus.Exists:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.FileExists, "That file exists in the content folder: send overwrite true to replace it. Nothing was written.");
                default:
                    return OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidFileName, "That name is not a regular file with content in the content folder (a directory, an empty file or a special file).");
            }
        }

        /// <summary>An archive over <c>content_max_archive_mb</c> is refused before a job starts; null when it is within it.</summary>
        private static OperationOutcome TooLarge(SimulatorContext ctx, string fullPath)
        {
            return ctx.Limits.Exceeds(new FileInfo(fullPath).Length)
                ? OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidRequest, "That archive is larger than [AdminApi] content_max_archive_mb (" + ctx.Limits.MaxArchiveBytes / (1024 * 1024) + " MiB). Nothing was done.")
                : null;
        }

        /// <summary>Not an "exists" and not a bad name: the disk, the permissions or the file system said no. The log has the exception's type.</summary>
        private static OperationOutcome WriteFailed()
        {
            return OperationOutcome.Refused(StatusCodes.Status500InternalServerError, ApiError.InternalError,
                "The file could not be written (the disk is full, the folder is not writable, or the file system refuses the name). Nothing is under the name; the process's log says why.");
        }

        private static OperationOutcome NoArchiver()
        {
            return OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "This region has no archiver loaded.");
        }

        private static Task<IResult> Scan(SimulatorContext ctx, string id, ArchiveScanRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: file, a name in the content folder."));
            IResult name = CheckName(body.File);
            if (name != null)
                return Task.FromResult(name);
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            string regionId = scene.RegionInfo.RegionID.ToString();
            string file = body.File;
            return ops.RunAsync(context, new OperationSpec("content.archive.scan", regionId, RateClass.Write, File: file), body, () =>
            {
                ContentResolution resolved = ctx.Content.ResolveExisting(file);
                if (resolved.Status != ContentStatus.Ok)
                    return Task.FromResult(Refusal(resolved));
                IRegionArchiverModule archiver = scene.RequestModuleInterface<IRegionArchiverModule>();
                if (archiver == null)
                    return Task.FromResult(NoArchiver());
                OperationOutcome large = TooLarge(ctx, resolved.FullPath);
                if (large != null)
                    return Task.FromResult(large);

                return Task.FromResult(SimulatorLifecycleRoutes.StartRegionJob(ops, "content.archive.scan", regionId, Scopes.ContentRead, job => Task.Run(() =>
                {
                    job.Progress(0, null, "reading the archive");
                    ArchiveScanResult scan = archiver.ScanArchive(resolved.FullPath, job.Cancel, ctx.Limits);
                    return (object)new ArchiveScanJobResult(file, scan.Objects, scan.Parts, scan.Items, scan.Creators.Select(c => new ArchiveCreatorModel(c.Id.ToString("D"), c.Assets)).ToList());
                }), cancellable: true));
            });
        }

        private static string ParseIds(List<string> ids, string field, out HashSet<UUID> parsed)
        {
            parsed = null;
            if (ids == null)
                return null;
            // An empty list is not "no filter": a filtered load that allows nobody would delete the region's objects and load none, and a portable archive of no creator's assets is no archive. Leave the field out.
            if (ids.Count == 0 || ids.Count > MaxListedIds)
                return field + " is a list of 1 to " + MaxListedIds + " UUIDs (leave it out for none).";

            parsed = new HashSet<UUID>();
            foreach (string text in ids)
            {
                if (!Guid.TryParseExact(text ?? String.Empty, "D", out Guid id) || id == Guid.Empty)
                    return field + " is a list of UUIDs (not the nil one).";
                parsed.Add(new UUID(id));
            }
            return null;
        }

        private static Task<IResult> Load(SimulatorContext ctx, string id, ArchiveLoadRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: file (a name in the content folder), confirm (load) and optionally dryRun, allowReassign, ignoreErrors and allowedIds."));
            IResult name = CheckName(body.File);
            if (name != null)
                return Task.FromResult(name);
            string problem = ParseIds(body.AllowedIds, "allowedIds", out HashSet<UUID> allowed);
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(problem));
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            string regionId = scene.RegionInfo.RegionID.ToString();
            string file = body.File;
            bool dryRun = body.DryRun == true;
            bool reassign = body.AllowReassign == true;
            // The console's filtered load ignores groups it cannot read; the same default here, and an explicit value wins.
            bool skipErrors = body.IgnoreErrors ?? allowed != null;
            OperationSpec spec = new OperationSpec(dryRun ? "content.archive.load.dry-run" : "content.archive.load", regionId, dryRun ? RateClass.Write : RateClass.Destructive, LoadConfirmation, body.Confirm,
                Idempotent: !dryRun, File: file);

            return ops.RunAsync(context, spec, body, async () =>
            {
                ContentResolution resolved = ctx.Content.ResolveExisting(file);
                if (resolved.Status != ContentStatus.Ok)
                    return Refusal(resolved);
                IRegionArchiverModule archiver = scene.RequestModuleInterface<IRegionArchiverModule>();
                if (archiver == null)
                    return NoArchiver();
                OperationOutcome large = TooLarge(ctx, resolved.FullPath);
                if (large != null)
                    return large;

                if (dryRun)
                {
                    try
                    {
                        ArchiveContents contents = await Task.Run(() => archiver.InspectArchive(resolved.FullPath, context.RequestAborted, ctx.Limits));
                        return OperationOutcome.Ok(new ArchiveLoadDryRun(true, file, contents.Objects, contents.Assets, contents.HasTerrain, contents.HasSettings, scene.CountAllObjects()));
                    }
                    catch (ArchiveTooLargeException)
                    {
                        return OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidRequest, "That archive, or an entry of it, is larger than [AdminApi] content_max_archive_mb or content_max_entry_mb.");
                    }
                    catch (ArchiveReadFailedException)
                    {
                        return OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidRequest, "That file could not be read as an archive.");
                    }
                    catch (OperationCanceledException)
                    {
                        return OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The request was cancelled.");
                    }
                }

                return SimulatorLifecycleRoutes.StartRegionJob(ops, "content.archive.load", regionId, Scopes.ContentWrite, job => Task.Run(() =>
                {
                    job.Progress(0, null, "reading the archive");
                    bool reachedCommit = false;
                    try
                    {
                        ArchiveLoadResult result = archiver.LoadArchive(resolved.FullPath, reassign, skipErrors, allowed, job.Cancel, () => reachedCommit = job.TryCommit(),
                            (done, total) => job.Progress(done, total, "objects loaded"), ctx.Limits);
                        return (object)new ArchiveLoadJobResult(file, result.ObjectsInArchive, result.ObjectsLoaded, result.AssetsRestored, result.AssetsFailed, result.ObjectsSkippedNoCopy, result.ObjectsAlreadyExisted);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception e)
                    {
                        // Before the point of no return nothing of the region was touched; after it the terrain, the settings or the objects may be partly replaced.
                        throw reachedCommit
                            ? new JobFailedException("load_failed_region_may_be_changed", "The load failed after it began replacing the region's content: the region may be partly changed (its terrain and settings first, then its objects). The process's log says why.", e)
                            : new JobFailedException("load_failed_region_unchanged", "The load failed before it changed anything: the region was not changed. The process's log says why.", e);
                    }
                }), cancellable: true);
            });
        }

        private static Task<IResult> Save(SimulatorContext ctx, string id, ArchiveSaveRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: file (a name in the content folder), storeAssets (true or false) and optionally overwrite and allowedCreators."));
            IResult name = CheckName(body.File);
            if (name != null)
                return Task.FromResult(name);
            if (body.StoreAssets == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("storeAssets is true or false: whether the archive carries the assets."));
            string problem = ParseIds(body.AllowedCreators, "allowedCreators", out HashSet<UUID> creators);
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(problem));
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            string regionId = scene.RegionInfo.RegionID.ToString();
            string file = body.File;
            bool overwrite = body.Overwrite == true;
            bool storeAssets = body.StoreAssets == true;
            return ops.RunAsync(context, new OperationSpec("content.archive.save", regionId, RateClass.Write, File: file), body, () =>
            {
                ContentResolution resolved = ctx.Content.ResolveTarget(file, overwrite);
                if (resolved.Status != ContentStatus.Ok)
                    return Task.FromResult(Refusal(resolved));
                IRegionArchiverModule archiver = scene.RequestModuleInterface<IRegionArchiverModule>();
                if (archiver == null)
                    return Task.FromResult(NoArchiver());

                return Task.FromResult(SimulatorLifecycleRoutes.StartRegionJob(ops, "content.archive.save", regionId, Scopes.ContentWrite, async job =>
                {
                    job.Progress(0, null, "writing the archive");
                    ArchiveSaveResult result = await archiver.SaveArchiveAsync(resolved.FullPath, storeAssets, creators, overwrite, job.Cancel);
                    return (object)new ArchiveSaveJobResult(file, result.Objects, result.AssetsFound, result.AssetsMissing);
                }, cancellable: true));
            });
        }

        // ---- terrain ----

        private static void MapTerrain(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapPost("/{id}/terrain:fill", (string id, TerrainFillRequest body, HttpContext context, AdminOperations ops) => Fill(ctx, id, body, context, ops))
                .RequireScope(Scopes.ContentWrite)
                .Destructive(FillConfirmation)
                .WithName("fillTerrain")
                .WithSummary("Sets every height of ONE region's terrain to value (meters, within -10000 to 10000), REPLACING the terrain. Answers at once; 409 region_busy while a job holds the region.")
                .Produces<TerrainResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/terrain:elevate", (string id, TerrainAmountRequest body, HttpContext context, AdminOperations ops) =>
                    Adjust(ctx, id, "elevate", body?.Amount, context, ops, (terrain, v) => terrain.Elevate(v), (r, v) => (r.Min + v, r.Max + v)))
                .RequireScope(Scopes.ContentWrite)
                .WithName("elevateTerrain")
                .WithSummary("Raises every height of ONE region's terrain by amount meters.")
                .Produces<TerrainResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/terrain:lower", (string id, TerrainAmountRequest body, HttpContext context, AdminOperations ops) =>
                    Adjust(ctx, id, "lower", body?.Amount, context, ops, (terrain, v) => terrain.Lower(v), (r, v) => (r.Min - v, r.Max - v)))
                .RequireScope(Scopes.ContentWrite)
                .WithName("lowerTerrain")
                .WithSummary("Lowers every height of ONE region's terrain by amount meters.")
                .Produces<TerrainResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/terrain:multiply", (string id, TerrainFactorRequest body, HttpContext context, AdminOperations ops) =>
                    Adjust(ctx, id, "multiply", body?.Factor, context, ops, (terrain, v) => terrain.Multiply(v), (r, v) => (r.Min * v, r.Max * v)))
                .RequireScope(Scopes.ContentWrite)
                .WithName("multiplyTerrain")
                .WithSummary("Multiplies every height of ONE region's terrain by factor.")
                .Produces<TerrainResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/terrain:flip", (string id, TerrainFlipRequest body, HttpContext context, AdminOperations ops) => Flip(ctx, id, body, context, ops))
                .RequireScope(Scopes.ContentWrite)
                .WithName("flipTerrain")
                .WithSummary("Mirrors ONE region's terrain about the x or y axis (direction is \"x\" or \"y\").")
                .Produces<TerrainResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/terrain:rescale", (string id, TerrainRescaleRequest body, HttpContext context, AdminOperations ops) => Rescale(ctx, id, body, context, ops))
                .RequireScope(Scopes.ContentWrite)
                .WithName("rescaleTerrain")
                .WithSummary("Rescales ONE region's terrain to fit between min and max (meters). A flat terrain has nothing to stretch (400); equal limits flatten it at that height.")
                .Produces<TerrainResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/terrain:bake", (string id, HttpContext context, AdminOperations ops) => Simple(ctx, id, "bake", context, ops, terrain => terrain.Bake()))
                .RequireScope(Scopes.ContentWrite)
                .WithName("bakeTerrain")
                .WithSummary("Saves ONE region's current terrain as its revert map (replacing the old revert map).")
                .Produces<TerrainResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/terrain:revert", (string id, TerrainConfirmRequest body, HttpContext context, AdminOperations ops) => Revert(ctx, id, body, context, ops))
                .RequireScope(Scopes.ContentWrite)
                .Destructive(RevertConfirmation)
                .WithName("revertTerrain")
                .WithSummary("Loads ONE region's revert map (what bake last saved, or the terrain as it was loaded) into its terrain, REPLACING the terrain.")
                .Produces<TerrainResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/terrain:load", (string id, TerrainLoadRequest body, HttpContext context, AdminOperations ops) => LoadTerrain(ctx, id, body, context, ops))
                .RequireScope(Scopes.ContentWrite)
                .Destructive(LoadConfirmation)
                .WithName("loadTerrain")
                .WithSummary("Loads a heightmap file from the content folder into ONE region's terrain, REPLACING it (the extension chooses the format; the file must be the region's size). fileWidth, fileHeight, startX and startY together load one section of a larger file. Answers at once.")
                .Produces<TerrainResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/terrain:save", (string id, TerrainSaveRequest body, HttpContext context, AdminOperations ops) => SaveTerrain(ctx, id, body, context, ops))
                .RequireScope(Scopes.ContentWrite)
                .WithName("saveTerrain")
                .WithSummary("Saves ONE region's terrain to a heightmap file in the content folder (the extension chooses the format). Written under a temporary name and renamed when complete; an existing file is 409 file_exists unless overwrite is true.")
                .Produces<TerrainSaveResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static string ValueProblem(double? value, string field)
        {
            if (value == null)
                return "Give " + field + ", a number.";
            if (!Double.IsFinite(value.Value) || Math.Abs(value.Value) > MaxTerrainValue)
                return field + " is a number from -" + MaxTerrainValue + " to " + MaxTerrainValue + ".";
            return null;
        }

        /// <summary>The terrain operations answer at once and are refused while a job holds the region (an archive load replaces the terrain at its point of no return).</summary>
        private static OperationOutcome BusyRegion(AdminOperations ops, Scene scene)
        {
            JobDocument active = ops.Jobs.FindActive("region:" + scene.RegionInfo.RegionID);
            return active == null ? null : OperationOutcome.Busy(OperationErrors.RegionBusy, "Another job is running on this region.", active.JobId);
        }

        /// <summary>Why the heights an operation would leave are not acceptable (null when they are): not finite or beyond <see cref="MaxTerrainValue"/> either way, judged on the result and not only on the operand.</summary>
        private static string ResultProblem(double min, double max)
        {
            if (!Double.IsFinite(min) || !Double.IsFinite(max) || Math.Abs(min) > MaxTerrainValue || Math.Abs(max) > MaxTerrainValue)
                return "That would leave heights outside -" + MaxTerrainValue + " to " + MaxTerrainValue + " meters (the terrain's range). Nothing was changed.";
            return null;
        }

        private static async Task<OperationOutcome> Apply(SimulatorContext ctx, AdminOperations ops, Scene scene, string operation, Action<ITerrainModule> change,
            Func<(double Min, double Max), (double Min, double Max)> after = null)
        {
            OperationOutcome busy = BusyRegion(ops, scene);
            if (busy != null)
                return busy;
            ITerrainModule terrain = scene.RequestModuleInterface<ITerrainModule>();
            if (terrain == null)
                return OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "This region has no terrain module loaded.");

            if (after != null)
            {
                (double min, double max) = after(terrain.HeightRange());
                string problem = ResultProblem(Math.Min(min, max), Math.Max(min, max));
                if (problem != null)
                    return OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidRequest, problem);
            }

            try
            {
                await Task.Run(() => change(terrain));
            }
            catch (TerrainException)
            {
                return OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidRequest, "The terrain could not be changed that way (the log says why).");
            }

            return OperationOutcome.Ok(new TerrainResult(operation, true));
        }

        private static Task<IResult> Adjust(SimulatorContext ctx, string id, string operation, double? value, HttpContext context, AdminOperations ops, Action<ITerrainModule, double> change,
            Func<(double Min, double Max), double, (double Min, double Max)> after)
        {
            string problem = ValueProblem(value, operation == "multiply" ? "factor" : "amount");
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(problem));
            if (operation == "multiply" && value == 0)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("A factor of 0 flattens the whole terrain: use terrain:fill (it needs its confirmation, and a fill at 0 is the same)."));
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            double v = value.Value;
            return ops.RunAsync(context, new OperationSpec("content.terrain." + operation, scene.RegionInfo.RegionID.ToString(), RateClass.Write), new { operation, value = v },
                () => Apply(ctx, ops, scene, operation, terrain => change(terrain, v), range => after(range, v)));
        }

        private static Task<IResult> Simple(SimulatorContext ctx, string id, string operation, HttpContext context, AdminOperations ops, Action<ITerrainModule> change)
        {
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());
            return ops.RunAsync(context, new OperationSpec("content.terrain." + operation, scene.RegionInfo.RegionID.ToString(), RateClass.Write), new { operation }, () => Apply(ctx, ops, scene, operation, change));
        }

        private static Task<IResult> Flip(SimulatorContext ctx, string id, TerrainFlipRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null || (body.Direction != "x" && body.Direction != "y"))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("direction is \"x\" or \"y\"."));
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());
            string direction = body.Direction;
            return ops.RunAsync(context, new OperationSpec("content.terrain.flip", scene.RegionInfo.RegionID.ToString(), RateClass.Write), body, () => Apply(ctx, ops, scene, "flip", terrain => terrain.Flip(direction)));
        }

        private static Task<IResult> Rescale(SimulatorContext ctx, string id, TerrainRescaleRequest body, HttpContext context, AdminOperations ops)
        {
            string problem = ValueProblem(body?.Min, "min") ?? ValueProblem(body?.Max, "max");
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(problem));
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());
            double min = body.Min.Value;
            double max = body.Max.Value;
            if (min == max)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Equal limits flatten the whole terrain: use terrain:fill (it needs its confirmation)."));
            return ops.RunAsync(context, new OperationSpec("content.terrain.rescale", scene.RegionInfo.RegionID.ToString(), RateClass.Write), body, () => Apply(ctx, ops, scene, "rescale", terrain => terrain.Rescale(min, max), range => (min, max)));
        }

        private static Task<IResult> Fill(SimulatorContext ctx, string id, TerrainFillRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: value (meters) and confirm (fill)."));
            string problem = ValueProblem(body.Value, "value");
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(problem));
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());
            double value = body.Value.Value;
            return ops.RunAsync(context, new OperationSpec("content.terrain.fill", scene.RegionInfo.RegionID.ToString(), RateClass.Destructive, FillConfirmation, body.Confirm), body,
                () => Apply(ctx, ops, scene, "fill", terrain => terrain.Fill(value)));
        }

        private static Task<IResult> Revert(SimulatorContext ctx, string id, TerrainConfirmRequest body, HttpContext context, AdminOperations ops)
        {
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());
            return ops.RunAsync(context, new OperationSpec("content.terrain.revert", scene.RegionInfo.RegionID.ToString(), RateClass.Destructive, RevertConfirmation, body?.Confirm), body,
                () => Apply(ctx, ops, scene, "revert", terrain => terrain.Revert()));
        }

        private static Task<IResult> LoadTerrain(SimulatorContext ctx, string id, TerrainLoadRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: file (a name in the content folder), confirm (load) and optionally tile."));
            IResult name = CheckName(body.File);
            if (name != null)
                return Task.FromResult(name);
            bool tiled = body.FileWidth != null || body.FileHeight != null || body.StartX != null || body.StartY != null;
            if (tiled && (body.FileWidth is not > 0 or > 4096 || body.FileHeight is not > 0 or > 4096 || body.StartX is not >= 0 || body.StartY is not >= 0))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("A tile is all of fileWidth and fileHeight (1 to 4096 regions) and startX and startY (the region coordinates of the file's first section, 0 or more), or none of them."));
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            string file = body.File;
            return ops.RunAsync(context, new OperationSpec("content.terrain.load", scene.RegionInfo.RegionID.ToString(), RateClass.Destructive, LoadConfirmation, body.Confirm, File: file), body, async () =>
            {
                ContentResolution resolved = ctx.Content.ResolveExisting(file);
                if (resolved.Status != ContentStatus.Ok)
                    return Refusal(resolved);

                bool inTile = true;
                OperationOutcome outcome = await Apply(ctx, ops, scene, "load", terrain =>
                {
                    if (!tiled)
                        terrain.LoadFromFile(resolved.FullPath);
                    else
                        inTile = terrain.LoadFromFile(resolved.FullPath, body.FileWidth.Value, body.FileHeight.Value, body.StartX.Value, body.StartY.Value);
                });
                return inTile ? outcome : OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidRequest, "This region is not inside the tile that file covers: nothing was loaded.");
            });
        }

        private static Task<IResult> SaveTerrain(SimulatorContext ctx, string id, TerrainSaveRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: file (a name in the content folder) and optionally overwrite."));
            IResult name = CheckName(body.File);
            if (name != null)
                return Task.FromResult(name);
            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            string file = body.File;
            bool overwrite = body.Overwrite == true;
            return ops.RunAsync(context, new OperationSpec("content.terrain.save", scene.RegionInfo.RegionID.ToString(), RateClass.Write, File: file), body, async () =>
            {
                ContentResolution resolved = ctx.Content.ResolveTarget(file, overwrite);
                if (resolved.Status != ContentStatus.Ok)
                    return Refusal(resolved);
                OperationOutcome busy = BusyRegion(ops, scene);
                if (busy != null)
                    return busy;
                ITerrainModule terrain = scene.RequestModuleInterface<ITerrainModule>();
                if (terrain == null)
                    return OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "This region has no terrain module loaded.");

                try
                {
                    await Task.Run(() => terrain.SaveToFile(resolved.FullPath, overwrite));
                }
                catch (TerrainWriteException)
                {
                    return WriteFailed();
                }
                catch (TerrainException)
                {
                    return OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.InvalidRequest, "The terrain could not be saved to that file name (an extension with no format, or a format that cannot save).");
                }
                catch (IOException) when (!overwrite && File.Exists(resolved.FullPath))
                {
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.FileExists, "That file exists in the content folder: send overwrite true to replace it. Nothing was written.");
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    return WriteFailed();
                }

                return OperationOutcome.Ok(new TerrainSaveResult(file));
            });
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Jobs;
using Halcyon.AdminApi.Operations;
using Halcyon.Region.Framework.Scenes;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Halcyon
{
    /// <summary>One blacklist entry as the API shows it: <c>kind</c> (<c>owner</c>, <c>creator</c>, <c>name</c> or <c>user</c>) and <c>value</c> (a UUID, or the name's text).</summary>
    public sealed record BlacklistEntryModel(string Kind, string Value);

    public sealed record BlacklistList(IReadOnlyList<BlacklistEntryModel> Entries);

    /// <summary>The body of <c>POST /v1/process/blacklist</c>.</summary>
    public sealed record BlacklistAddRequest(string Kind, string Value);

    /// <summary>Whether the entry was new, and whether the file that keeps the blacklist across a restart was written.</summary>
    public sealed record BlacklistAddResult(bool Added, bool Persisted);

    public sealed record BlacklistRemoveResult(bool Removed, bool Persisted);

    /// <summary>The body of <c>POST /v1/process/blacklist:clear</c>.</summary>
    public sealed record BlacklistClearRequest(string Confirm);

    public sealed record BlacklistClearResult(int Cleared);

    /// <summary>The body of <c>POST /v1/running-regions/{id}/nuke</c>: the owner (a UUID, or <c>all</c> for every owner but attachments), the confirmation (the same text) and an optional dry run.</summary>
    public sealed record NukeRequest(string OwnerId, string Confirm, bool? DryRun);

    /// <summary>The body of <c>POST /v1/running-regions/{id}/blacklist:purge</c>: delete what an entry names from the region. <c>confirm</c> is <c>purge</c>.</summary>
    public sealed record PurgeRequest(string Kind, string Value, string Confirm, bool? DryRun, bool? ConfirmMany);

    /// <summary>What a dry run counted and did not delete.</summary>
    public sealed record DryRunResult(bool DryRun, int Objects, int Prims, int Total);

    /// <summary>The result of a finished nuke or purge job.</summary>
    public sealed record DeletedResult(int Deleted);

    /// <summary>
    /// The <c>moderation</c> routes of a region process (ADR 0037, brief 43 stage 2; <c>moderation:write</c>): the blacklist (entries are added and removed by kind and value, and nothing is deleted by adding
    /// one: the console's add deleted every matching object), and the two routes that delete content, per region, with <c>confirm</c>, a dry run and a job: <c>nuke</c> (the owner's objects) and
    /// <c>blacklist:purge</c> (the objects an entry names). **Deleting a region's content is always one of these two explicit, confirmed operations; nothing else in the API does it.**
    /// </summary>
    internal static class SimulatorModerationRoutes
    {
        public const string PurgeConfirmation = "purge";
        public const string ClearConfirmation = "clear";
        public const int MaxNameLength = 255;
        public const int MinNameLength = 3;

        // One blacklist change at a time: each scene's lists are plain lists, and the file that keeps them is rewritten by every change.
        private static readonly object s_blacklistLock = new object();

        // ---- the process's blacklist ----

        public static void MapProcess(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapGet("/blacklist", (HttpContext context, AdminOperations ops) => ops.ReadAsync(context, () => Task.FromResult<IResult>(TypedResults.Ok(List(ctx)))))
                .RequireScope(Scopes.DiagnosticsRead)
                .WithName("listBlacklist")
                .WithSummary("The blacklist this process's regions enforce: each entry's kind (owner, creator, name or user) and value.")
                .Produces<BlacklistList>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/blacklist", (BlacklistAddRequest body, HttpContext context, AdminOperations ops) => Add(ctx, body, context, ops))
                .RequireScope(Scopes.ModerationWrite)
                .WithName("addBlacklistEntry")
                .WithSummary("Adds a blacklist entry to every region of this process: objects of an owner, objects with a part by a creator, objects whose name starts with a text, or a user (kicked if here, and refused entry). **Deletes nothing**: objects already there stay until blacklist:purge.")
                .Produces<BlacklistAddResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict, StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapDelete("/blacklist", (string kind, string value, HttpContext context, AdminOperations ops) => Remove(ctx, kind, value, context, ops))
                .RequireScope(Scopes.ModerationWrite)
                .WithName("removeBlacklistEntry")
                .WithSummary("Removes one blacklist entry (the query's kind and value) from every region of this process.")
                .Produces<BlacklistRemoveResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests,
                    StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/blacklist:clear", (BlacklistClearRequest body, HttpContext context, AdminOperations ops) => Clear(ctx, body, context, ops))
                .RequireScope(Scopes.ModerationWrite)
                .Destructive("clear")
                .WithName("clearBlacklist")
                .WithSummary("Removes every blacklist entry of every kind from every region of this process: it lifts every ban.")
                .Produces<BlacklistClearResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static BlacklistList List(SimulatorContext ctx)
        {
            lock (s_blacklistLock)
            {
                return new BlacklistList(SimulatorOperationRoutes.Snapshot(ctx.Scenes).SelectMany(s => s.GetBlacklistEntries()).Distinct()
                    .Select(e => new BlacklistEntryModel(e.Kind.ToString().ToLowerInvariant(), e.Value)).ToList());
            }
        }

        /// <summary>Reads a kind and a value: a UUID for owner, creator and user (never the nil one), a short text of no control characters or quotes for a name. Null when fine, or what is wrong.</summary>
        internal static string Parse(string kindText, string value, out BlacklistKind kind, out Guid id, out string name)
        {
            kind = BlacklistKind.Owner;
            id = Guid.Empty;
            name = null;
            switch (kindText)
            {
                case "owner": kind = BlacklistKind.Owner; break;
                case "creator": kind = BlacklistKind.Creator; break;
                case "name": kind = BlacklistKind.Name; break;
                case "user": kind = BlacklistKind.User; break;
                default: return "kind is one of owner, creator, name and user.";
            }

            if (String.IsNullOrWhiteSpace(value))
                return "value is the UUID (or, for a name, the text the objects' names start with).";

            if (kind == BlacklistKind.Name)
            {
                name = value.Trim();
                if (name.Length < MinNameLength || name.Length > MaxNameLength)
                    return "a name entry is " + MinNameLength + " to " + MaxNameLength + " characters (a shorter one matches too much).";
                if (name.Any(c => c == '"' || c == '\\'))
                    return "a name entry has no quote or backslash.";
                // A character that a comparison may ignore (zero-width, soft hyphen, combining marks), a control, separator, surrogate, private-use or unassigned one would make an entry that
                // matches names it does not look like, or all of them.
                int index = 0;
                while (index < name.Length)
                {
                    if (!System.Text.Rune.TryGetRuneAt(name, index, out System.Text.Rune rune))
                        return "a name entry is valid Unicode text.";
                    index += rune.Utf16SequenceLength;
                    switch (System.Text.Rune.GetUnicodeCategory(rune))
                    {
                        case System.Globalization.UnicodeCategory.Format:
                        case System.Globalization.UnicodeCategory.LineSeparator:
                        case System.Globalization.UnicodeCategory.ParagraphSeparator:
                        case System.Globalization.UnicodeCategory.NonSpacingMark:
                        case System.Globalization.UnicodeCategory.SpacingCombiningMark:
                        case System.Globalization.UnicodeCategory.EnclosingMark:
                        case System.Globalization.UnicodeCategory.Control:
                        case System.Globalization.UnicodeCategory.Surrogate:
                        case System.Globalization.UnicodeCategory.PrivateUse:
                        case System.Globalization.UnicodeCategory.OtherNotAssigned:
                            return "a name entry is plain text: no control, format, zero-width, combining, separator, private-use or unassigned character.";
                    }
                }
                return null;
            }

            if (!Guid.TryParseExact(value, "D", out id) || id == Guid.Empty)
                return "value is a UUID (not the nil one).";
            return null;
        }

        private static IResult NoRegion()
        {
            return OperationErrors.Error(StatusCodes.Status409Conflict, OperationErrors.RegionNotFound, "This process runs no region, and the blacklist belongs to running regions.");
        }

        private static Task<IResult> Add(SimulatorContext ctx, BlacklistAddRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: kind and value."));
            string problem = Parse(body.Kind, body.Value, out BlacklistKind kind, out Guid id, out string name);
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(problem));

            return ops.RunAsync(context, new OperationSpec("moderation.blacklist.add", ctx.Control.Name, RateClass.Write, Subject: id == Guid.Empty ? null : id), body, () =>
            {
                List<Scene> scenes = SimulatorOperationRoutes.Snapshot(ctx.Scenes);
                if (scenes.Count == 0)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.RegionNotFound, "This process runs no region, and the blacklist belongs to running regions."));

                lock (s_blacklistLock)
                {
                    bool added = false;
                    bool persisted = true;
                    foreach (Scene scene in scenes)
                    {
                        added |= scene.AddBlacklistEntry(kind, new UUID(id), name);
                        persisted &= scene.SaveBlacklists();
                    }
                    return Task.FromResult(OperationOutcome.Ok(new BlacklistAddResult(added, persisted)));
                }
            });
        }

        private static Task<IResult> Remove(SimulatorContext ctx, string kindText, string value, HttpContext context, AdminOperations ops)
        {
            string problem = Parse(kindText, value, out BlacklistKind kind, out Guid id, out string name);
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(problem));

            return ops.RunAsync(context, new OperationSpec("moderation.blacklist.remove", ctx.Control.Name, RateClass.Write, Idempotent: false, Subject: id == Guid.Empty ? null : id), null, () =>
            {
                List<Scene> scenes = SimulatorOperationRoutes.Snapshot(ctx.Scenes);
                if (scenes.Count == 0)
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.RegionNotFound, "This process runs no region, and the blacklist belongs to running regions."));

                lock (s_blacklistLock)
                {
                    bool removed = false;
                    bool persisted = true;
                    foreach (Scene scene in scenes)
                    {
                        removed |= scene.RemoveBlacklistEntry(kind, new UUID(id), name, out bool saved);
                        persisted &= saved;
                    }
                    return Task.FromResult(OperationOutcome.Ok(new BlacklistRemoveResult(removed, persisted)));
                }
            });
        }

        private static Task<IResult> Clear(SimulatorContext ctx, BlacklistClearRequest body, HttpContext context, AdminOperations ops)
        {
            OperationSpec spec = new OperationSpec("moderation.blacklist.clear", ctx.Control.Name, RateClass.Destructive, ClearConfirmation, body?.Confirm);
            return ops.RunAsync(context, spec, body, () =>
            {
                lock (s_blacklistLock)
                {
                    int cleared = SimulatorOperationRoutes.Snapshot(ctx.Scenes).Select(s => s.GetBlacklistEntries()).DefaultIfEmpty(Array.Empty<BlacklistEntry>()).Max(e => e.Count);
                    foreach (Scene scene in SimulatorOperationRoutes.Snapshot(ctx.Scenes))
                        scene.BlacklistClear();
                    return Task.FromResult(OperationOutcome.Ok(new BlacklistClearResult(cleared)));
                }
            });
        }

        // ---- the two routes that delete content, per region ----

        public static void MapRegion(RouteGroupBuilder group, SimulatorContext ctx)
        {
            group.MapPost("/{id}/nuke", (string id, NukeRequest body, HttpContext context, AdminOperations ops) => Nuke(ctx, id, body, context, ops))
                .RequireScope(Scopes.ModerationWrite)
                .Destructive("the owner's UUID (as sent in ownerId), or all")
                .WithName("nukeRegion")
                .WithSummary("Deletes every object of one owner from ONE region, from the region and the database (ownerId \"all\": every owner's, attachments spared), as a job: one heavy job per region. The owner is also barred from rezzing for an hour. dryRun counts what it would delete and deletes nothing. It deletes objects, never the region, its parcels or its settings.")
                .Produces<DryRunResult>(StatusCodes.Status200OK)
                .Produces<JobAccepted>(StatusCodes.Status202Accepted)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status422UnprocessableEntity,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/{id}/blacklist:purge", (string id, PurgeRequest body, HttpContext context, AdminOperations ops) => Purge(ctx, id, body, context, ops))
                .RequireScope(Scopes.ModerationWrite)
                .Destructive("purge")
                .WithName("purgeBlacklistMatches")
                .WithSummary("Deletes the objects one blacklist entry names (the kind and value of the body) from ONE region, from the region and the database, as a job: one heavy job per region. dryRun counts and deletes nothing. The entry itself is added or removed by /v1/process/blacklist.")
                .Produces<DryRunResult>(StatusCodes.Status200OK)
                .Produces<JobAccepted>(StatusCodes.Status202Accepted)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static Task<IResult> Nuke(SimulatorContext ctx, string id, NukeRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: ownerId (a UUID, or all), confirm (the same) and optionally dryRun."));

            Guid owner = Guid.Empty;
            bool everyone = String.Equals(body.OwnerId, "all", StringComparison.Ordinal);
            if (!everyone && (!Guid.TryParseExact(body.OwnerId ?? String.Empty, "D", out owner) || owner == Guid.Empty))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("ownerId is the owner's UUID (not the nil one), or the word all."));

            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            // What confirm must be is the owner as the canonical text, so "ALL" and an upper-case UUID are mismatches: exact, as every confirmation is.
            string expected = everyone ? "all" : owner.ToString("D");
            string regionId = scene.RegionInfo.RegionID.ToString();
            bool dryRun = body.DryRun == true;
            OperationSpec spec = new OperationSpec(dryRun ? "moderation.nuke.dry-run" : "moderation.nuke", regionId, dryRun ? RateClass.Read : RateClass.Destructive, expected, body.Confirm,
                Idempotent: !dryRun, Subject: everyone ? null : owner);

            return ops.RunAsync(context, spec, body, () =>
            {
                UUID who = everyone ? UUID.Zero : new UUID(owner);
                if (dryRun)
                {
                    ObjectCount count = scene.CountObjectsOwnedBy(who);
                    return Task.FromResult(OperationOutcome.Ok(new DryRunResult(true, count.Objects, count.Prims, scene.CountAllObjects())));
                }

                return Task.FromResult(SimulatorLifecycleRoutes.StartRegionJob(ops, "moderation.nuke", regionId, Scopes.ModerationWrite, job => Task.Run(() =>
                {
                    int deleted = scene.NukeObjectsOwnedBy(who, job.Cancel, (done, total) => job.Progress(done, total, "objects deleted"));
                    return (object)new DeletedResult(deleted);
                }), cancellable: true));
            });
        }

        private static Task<IResult> Purge(SimulatorContext ctx, string id, PurgeRequest body, HttpContext context, AdminOperations ops)
        {
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("Give a body: kind, value, confirm (purge) and optionally dryRun."));
            string problem = Parse(body.Kind, body.Value, out BlacklistKind kind, out Guid entryId, out string name);
            if (problem != null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(problem));

            Scene scene = SimulatorOperationRoutes.Find(ctx.Scenes, id);
            if (scene == null)
                return Task.FromResult(SimulatorOperationRoutes.NoSuchRegion());

            string regionId = scene.RegionInfo.RegionID.ToString();
            bool dryRun = body.DryRun == true;
            OperationSpec spec = new OperationSpec(dryRun ? "moderation.purge.dry-run" : "moderation.purge", regionId, dryRun ? RateClass.Read : RateClass.Destructive, PurgeConfirmation, body.Confirm,
                Idempotent: !dryRun, Subject: entryId == Guid.Empty ? null : entryId);

            return ops.RunAsync(context, spec, body, () =>
            {
                UUID uuid = new UUID(entryId);
                if (dryRun)
                {
                    ObjectCount count = scene.CountBlacklistMatches(kind, uuid, name);
                    return Task.FromResult(OperationOutcome.Ok(new DryRunResult(true, count.Objects, count.Prims, scene.CountAllObjects())));
                }

                // A purge that would take more than half of what the region holds is probably a mistake (a short name): it must say so.
                ObjectCount wouldGo = scene.CountBlacklistMatches(kind, uuid, name);
                int total = scene.CountAllObjects();
                if (body.ConfirmMany != true && wouldGo.Objects * 2 > total)
                {
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status400BadRequest, OperationErrors.ConfirmationRequired,
                        "This purge would delete " + wouldGo.Objects + " of the region's " + total + " objects, more than half: run it with dryRun to see, and send \"confirmMany\": true to go on. Nothing was deleted."));
                }

                return Task.FromResult(SimulatorLifecycleRoutes.StartRegionJob(ops, "moderation.purge", regionId, Scopes.ModerationWrite, job => Task.Run(() =>
                {
                    int deleted = scene.PurgeBlacklistMatches(kind, uuid, name, job.Cancel, (done, total) => job.Progress(done, total, "objects deleted"));
                    return (object)new DeletedResult(deleted);
                }), cancellable: true));
            });
        }
    }
}

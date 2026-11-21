using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Names;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Names
{
    /// <summary>One reserved name pattern as the list shows it.</summary>
    public sealed record ReservedPatternModel(long Id, string Pattern, DateTimeOffset Created, string CreatedBy);

    /// <summary>The reserved list: the stored patterns, and whether the grid's own name (from the configuration, not a row) is reserved too.</summary>
    public sealed record ReservedListModel(IReadOnlyList<ReservedPatternModel> Patterns, int Limit, bool GridNameReserved);

    public sealed record AddReservedRequest(string Pattern);

    /// <summary>The answer to the removal of a pattern.</summary>
    public sealed record ReservedRemovedModel(long Id, bool Removed);

    /// <summary>One existing name that conflicts: <see cref="Kind"/> is <c>lookalike</c> or <c>reserved</c>; <see cref="OtherIds"/> are the others of its set it looks like.</summary>
    public sealed record NameConflictModel(string Id, string Name, string Kind, IReadOnlyList<string> OtherIds);

    /// <summary>One page of the conflict report. <see cref="Next"/> is the cursor of the next page, or null at the end; <see cref="Unrecorded"/> is how many names of this page have no skeleton recorded (run the backfill).</summary>
    public sealed record ConflictPageModel(string Set, IReadOnlyList<NameConflictModel> Conflicts, int Scanned, int Unrecorded, string Next);

    /// <summary>One page of the backfill.</summary>
    public sealed record BackfillPageModel(string Set, int Scanned, int Written, string Next);

    public sealed record LookalikeModel(string AccountId, string DisplayName);

    /// <summary>One page of the search for display names that look like a name.</summary>
    public sealed record LookalikePageModel(IReadOnlyList<LookalikeModel> Matches, int Scanned, string Next);

    /// <summary>
    /// The <c>names</c> routes (handoff brief 62, part B items 4 to 6; <c>names:read</c>, <c>names:write</c>, <c>names:override</c> for the create routes' <c>allowReservedName</c>), served by the user server: the
    /// operator's list of reserved name patterns, the backfill that records the skeletons of the accounts and groups that exist, the report of existing names that look alike or match a pattern, and the search for the
    /// display names that look like a name. <b>A route changes no name and no display name.</b> Every scan is one page of at most <see cref="NameAudit.PageLimit"/> names with the cursor of the next, so no call scans a
    /// table; the list is at most <see cref="ReservedNamePatterns.MaxPatterns"/> patterns. The writes are audited (an audit line names the operation and the pattern's id, never the pattern); the search for display names is audited too, by
    /// its operation and never its text. The list is not public: nothing here is served without a scope.
    /// </summary>
    public static class NameRoutes
    {
        public const string Tag = "names";

        public static AdminApiRouteGroup Group(MySQLNameStore store, NameGuard guard)
        {
            if (store == null)
                throw new ArgumentNullException(nameof(store));
            if (guard == null)
                throw new ArgumentNullException(nameof(guard));

            NameAudit audit = new NameAudit(store, guard);
            return new AdminApiRouteGroup("names", group =>
            {
                group.WithTags(Tag);

                group.MapGet("/reserved", (HttpContext context, AdminOperations ops) =>
                        ops.ReadAsync(context, () =>
                        {
                            IReadOnlyList<StoredPattern> stored = store.Patterns();
                            List<ReservedPatternModel> list = stored.Take(ReservedNamePatterns.MaxPatterns).Select(p => new ReservedPatternModel(p.Id, p.Pattern, DateTimeOffset.FromUnixTimeSeconds(p.CreatedUnix), p.CreatedBy)).ToList();
                            return Task.FromResult<IResult>(TypedResults.Ok(new ReservedListModel(list, ReservedNamePatterns.MaxPatterns, guard.GridNameReserved)));
                        }))
                    .RequireScope(Scopes.NamesRead)
                    .WithName("listReservedNames")
                    .WithSummary("The reserved name patterns (at most 200: plain text with * for any run of characters, matched against the case folded, skeletonised name with its combining marks removed; an account's user name is first.last, or first for a single-name account) and whether the grid's own name is reserved too. The list is not public.")
                    .Produces<ReservedListModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/reserved", (AddReservedRequest body, HttpContext context, AdminOperations ops) =>
                    {
                        if (body == null || !ReservedNamePatterns.IsValidPattern(body.Pattern))
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("pattern is 1 to " + ReservedNamePatterns.MaxPatternLength + " characters of plain text with * for any run of characters (not a regular expression), no white space at either end, no control or invisible character, and at least one character that is not *."));
                        Guid by = context.Principal().UserId;
                        return ops.RunAsync(context, new OperationSpec("names.reserved.add", "reserved-names", RateClass.Write, Idempotent: false), null, () =>
                        {
                            AddPatternOutcome outcome = store.AddPattern(body.Pattern, by, out long id);
                            switch (outcome)
                            {
                                case AddPatternOutcome.Duplicate:
                                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.PatternExists, "That pattern is in the list already (case and trailing spaces do not matter)."));
                                case AddPatternOutcome.ListFull:
                                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.PatternListFull, "The list holds as many patterns as it may (" + ReservedNamePatterns.MaxPatterns + "): remove one first."));
                                default:
                                    return Task.FromResult(OperationOutcome.Ok(new ReservedPatternModel(id, body.Pattern, DateTimeOffset.UtcNow, by.ToString("D"))));
                            }
                        });
                    })
                    .RequireScope(Scopes.NamesWrite)
                    .WithName("addReservedName")
                    .WithSummary("Adds a reserved name pattern. Every process sees it within five seconds, without a restart. Names that exist already are not changed. 409 pattern_exists, 409 pattern_list_full.")
                    .Produces<ReservedPatternModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/reserved/{id}", (string id, HttpContext context, AdminOperations ops) =>
                    {
                        if (!long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out long patternId) || patternId <= 0)
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of a pattern is the whole number the list shows."));
                        return ops.RunAsync(context, new OperationSpec("names.reserved.remove", "reserved-name-" + patternId.ToString(CultureInfo.InvariantCulture), RateClass.Write, Idempotent: false), null, () =>
                            Task.FromResult(store.RemovePattern(patternId)
                                ? OperationOutcome.Ok(new ReservedRemovedModel(patternId, true))
                                : OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.PatternNotFound, "There is no pattern with that id.")));
                    })
                    .RequireScope(Scopes.NamesWrite)
                    .WithName("removeReservedName")
                    .WithSummary("Removes a reserved name pattern by its id. Every process sees it within five seconds. Names that exist already are not changed. 404 pattern_not_found.")
                    .Produces<ReservedRemovedModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/conflicts", (string set, string cursor, int? limit, HttpContext context, AdminOperations ops) =>
                    {
                        if (!TrySet(set, out NameSet nameSet) || !ValidCursor(cursor) || limit < 1 || limit > NameAudit.PageLimit)
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("set is accounts, groups, regions or estates; cursor is the one an earlier page gave; limit is 1 to " + NameAudit.PageLimit + "."));
                        return ops.ReadAsync(context, () =>
                        {
                            ConflictPage page = audit.Conflicts(nameSet, cursor, limit ?? NameAudit.PageLimit);
                            return Task.FromResult<IResult>(TypedResults.Ok(new ConflictPageModel(set.ToLowerInvariant(), page.Items.Select(c => new NameConflictModel(c.Id, c.Name, c.Kind, c.OtherIds)).ToList(), page.Scanned, page.Unrecorded, page.Next)));
                        });
                    })
                    .RequireScope(Scopes.NamesRead)
                    .WithName("listNameConflicts")
                    .WithSummary("The names that exist already and conflict (a page of at most 200 names of the set and the cursor of the next): a name another of its set already holds a skeleton key of (lookalike, with the other ids) or one that matches a reserved pattern (reserved). A report: nothing is changed. unrecorded counts the names of the page with no skeleton recorded: run the backfill first.")
                    .Produces<ConflictPageModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/backfill", (string set, string cursor, int? limit, HttpContext context, AdminOperations ops) =>
                    {
                        if (!TrySet(set, out NameSet nameSet) || (nameSet != NameSet.Account && nameSet != NameSet.Group) || !ValidCursor(cursor) || limit < 1 || limit > NameAudit.PageLimit)
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("set is accounts or groups; cursor is the one an earlier page gave; limit is 1 to " + NameAudit.PageLimit + "."));
                        return ops.RunAsync(context, new OperationSpec("names.backfill", set.ToLowerInvariant(), RateClass.Write, Idempotent: false), null, () =>
                        {
                            BackfillPage page = audit.Backfill(nameSet, cursor, limit ?? NameAudit.PageLimit);
                            return Task.FromResult(OperationOutcome.Ok(new BackfillPageModel(set.ToLowerInvariant(), page.Scanned, page.Written, page.Next)));
                        });
                    })
                    .RequireScope(Scopes.NamesWrite)
                    .WithName("backfillNameSkeletons")
                    .WithSummary("Records the skeleton keys of one page of the accounts or the groups that exist (at most 200, and the cursor of the next page; run it again with the cursor until next is null). Bounded, safe to repeat; the first holder of a key keeps it and an existing conflict is never changed, only reported (conflicts). No name is changed.")
                    .Produces<BackfillPageModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/lookalikes", (string name, string cursor, int? limit, HttpContext context, AdminOperations ops) =>
                    {
                        if (string.IsNullOrEmpty(name) || name.Length > ConfusableSkeleton.MaxInputLength || !ValidCursor(cursor) || limit < 1 || limit > NameAudit.PageLimit)
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("name is 1 to " + ConfusableSkeleton.MaxInputLength + " characters; cursor is the one an earlier page gave; limit is 1 to " + NameAudit.PageLimit + "."));
                        return ops.RunAsync(context, new OperationSpec("names.lookalikes", "display-names", RateClass.Read, Idempotent: false), null, () =>
                        {
                            LookalikePage page = audit.DisplayNameLookalikes(name, cursor, limit ?? NameAudit.PageLimit);
                            return Task.FromResult(OperationOutcome.Ok(new LookalikePageModel(page.Matches.Select(m => new LookalikeModel(m.Id, m.Name)).ToList(), page.Scanned, page.Next)));
                        });
                    })
                    .RequireScope(Scopes.NamesRead)
                    .WithName("findLookalikeDisplayNames")
                    .WithSummary("The display names that look like a name (the same skeleton, either key): one page of at most 200 display names after the cursor, and the cursor of the next (null at the end). A read, audited by its operation and never its text; it restricts no display name (display names are not held to the look-alike rule).")
                    .Produces<LookalikePageModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static bool TrySet(string text, out NameSet set)
        {
            switch ((text ?? string.Empty).ToLowerInvariant())
            {
                case "accounts": set = NameSet.Account; return true;
                case "groups": set = NameSet.Group; return true;
                case "regions": set = NameSet.Region; return true;
                case "estates": set = NameSet.Estate; return true;
                default: set = NameSet.Account; return false;
            }
        }

        // A cursor is an id the API itself returned: a UUID or an estate's number. Anything else is refused before it reaches a query.
        private static bool ValidCursor(string cursor)
        {
            return cursor == null || (cursor.Length > 0 && cursor.Length <= 36 && cursor.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F') || c == '-'));
        }
    }
}

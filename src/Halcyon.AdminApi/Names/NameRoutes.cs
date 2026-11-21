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

    /// <summary>
    /// One page of the conflict report. <see cref="Next"/> is the cursor of the next page, or null at the end; <see cref="Unrecorded"/> is how many names of this page have no skeleton recorded (run the backfill);
    /// <see cref="UnrecordedTotal"/> is how many names of the whole set hold no key of their own (one count, given on the first page; null on a later page and for regions and estates).
    /// </summary>
    public sealed record ConflictPageModel(string Set, IReadOnlyList<NameConflictModel> Conflicts, int Scanned, int Unrecorded, string Next, int? UnrecordedTotal);

    /// <summary>How the keys of one set stand: its names, how many hold no key of their own, and how many keys have no owner.</summary>
    public sealed record NameSetStatusModel(string Set, int Names, int Unrecorded, int OrphanKeys);

    /// <summary>The look-alike policy (<c>off</c>, <c>warn</c> or <c>refuse</c>) and how the keys of the accounts and the groups stand: counts over the whole sets.</summary>
    public sealed record NameStatusModel(string Policy, IReadOnlyList<NameSetStatusModel> Sets);

    /// <summary>A key whose owner no longer exists: <see cref="Key"/> (the first 32 characters of its hash) is what <c>names release</c> takes.</summary>
    public sealed record OrphanKeyModel(string Key, string OwnerId, DateTimeOffset Recorded);

    /// <summary>One page of the orphan keys of a set.</summary>
    public sealed record OrphanPageModel(string Set, IReadOnlyList<OrphanKeyModel> Orphans, string Next);

    /// <summary>The answer to freeing one orphan key.</summary>
    public sealed record OrphanReleasedModel(string Set, string Key, bool Released);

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
                            return Task.FromResult<IResult>(TypedResults.Ok(new ConflictPageModel(set.ToLowerInvariant(), page.Items.Select(c => new NameConflictModel(c.Id, c.Name, c.Kind, c.OtherIds)).ToList(), page.Scanned, page.Unrecorded, page.Next, page.UnrecordedTotal)));
                        });
                    })
                    .RequireScope(Scopes.NamesRead)
                    .WithName("listNameConflicts")
                    .WithSummary("The names that exist already and conflict (a page of at most 200 names of the set and the cursor of the next): a name another of its set already holds a skeleton key of (lookalike, with the other ids) or one that matches a reserved pattern (reserved). A report: nothing is changed. unrecorded counts the names of the page with no skeleton recorded and unrecordedTotal (first page only) the names of the whole set that hold no key of their own: run the backfill, or see names status. It lists account and group names and ids, so names:read shows what users:read shows of an account's name: by design, an operator who reads look-alikes sees those names.")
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

                group.MapGet("/status", (HttpContext context, AdminOperations ops) =>
                        ops.ReadAsync(context, () =>
                        {
                            List<NameSetStatusModel> sets = new List<NameSetStatusModel>();
                            foreach ((string name, NameSet set) in new[] { ("accounts", NameSet.Account), ("groups", NameSet.Group) })
                            {
                                NameAudit.SetStatus status = audit.Status(set);
                                sets.Add(new NameSetStatusModel(name, status.Names, status.Unrecorded, status.OrphanKeys));
                            }

                            return Task.FromResult<IResult>(TypedResults.Ok(new NameStatusModel(guard.Mode.ToString().ToLowerInvariant(), sets)));
                        }))
                    .RequireScope(Scopes.NamesRead)
                    .WithName("getNameStatus")
                    .WithSummary("How the look-alike keys of the accounts and the groups stand, counted over the whole sets (not a page): the policy, the names of each set, how many hold no key of their own (unrecorded: not recorded yet, or every key of the name is another's; the user server records the first kind at every start, and names backfill does it on demand) and how many keys have no owner (orphanKeys: names orphans lists them). Counts only: no name.")
                    .Produces<NameStatusModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/orphans", (string set, string cursor, int? limit, HttpContext context, AdminOperations ops) =>
                    {
                        if (!TrySet(set, out NameSet nameSet) || (nameSet != NameSet.Account && nameSet != NameSet.Group) || !ValidKey(cursor, true) || limit < 1 || limit > NameAudit.PageLimit)
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("set is accounts or groups; cursor is the one an earlier page gave; limit is 1 to " + NameAudit.PageLimit + "."));
                        return ops.ReadAsync(context, () =>
                        {
                            OrphanPage page = audit.Orphans(nameSet, cursor, limit ?? NameAudit.PageLimit);
                            return Task.FromResult<IResult>(TypedResults.Ok(new OrphanPageModel(set.ToLowerInvariant(), page.Items.Select(o => new OrphanKeyModel(NameAudit.KeyId(o), o.OwnerId, DateTimeOffset.FromUnixTimeSeconds(o.RecordedUnix))).ToList(), page.Next)));
                        });
                    })
                    .RequireScope(Scopes.NamesRead)
                    .WithName("listOrphanNameKeys")
                    .WithSummary("The look-alike keys whose owner no longer exists, one page of at most 200 and the cursor of the next (a crash between recording a key and storing the account or group leaves one, and so does an account the website toolkit deleted): such a key reads as a look-alike of a name nobody has. Only keys older than ten minutes are listed (a creation under way is not an orphan). A read: names release frees one. It returns the owner's id, so names:read shows what users:read shows: by design.")
                    .Produces<OrphanPageModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/orphans/{set}/{key}", (string set, string key, HttpContext context, AdminOperations ops) =>
                    {
                        if (!TrySet(set, out NameSet nameSet) || (nameSet != NameSet.Account && nameSet != NameSet.Group) || !ValidKey(key, false))
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("set is accounts or groups; key is the 32 hexadecimal characters names orphans shows."));
                        string lower = key.ToLowerInvariant();
                        return ops.RunAsync(context, new OperationSpec("names.orphans.release", set.ToLowerInvariant() + "-key", RateClass.Write, Idempotent: false), null, () =>
                            Task.FromResult(audit.ReleaseOrphan(nameSet, lower)
                                ? OperationOutcome.Ok(new OrphanReleasedModel(set.ToLowerInvariant(), lower, true))
                                : OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.KeyNotFound, "There is no orphan key with that id (a key whose owner exists is never freed here).")));
                    })
                    .RequireScope(Scopes.NamesWrite)
                    .WithName("releaseOrphanNameKey")
                    .WithSummary("Frees one orphan key by its key id (names orphans lists them: the first 32 characters of the key's hash), so the name it blocked can be used again. Only an orphan is deleted: a key of an account or group that exists is never freed by this (404 key_not_found). The audit line names the set, never the key. No name is changed.")
                    .Produces<OrphanReleasedModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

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
                    .WithSummary("The display names that look like a name (the same skeleton, either key): one page of at most 200 display names after the cursor, and the cursor of the next (null at the end). A read, audited by its operation and never its text; it restricts no display name (display names are not held to the look-alike rule). It returns display names with the account ids they belong to, so names:read shows what users:read shows of an account: by design, an operator who reads look-alikes sees those names.")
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

        // An orphan key's id is 32 hexadecimal characters (the cursor of an earlier page is one, or absent). Never the whole 64-character hash: that is token-shaped, and the API refuses a token-shaped value in a URL.
        private static bool ValidKey(string text, bool optional)
        {
            if (text == null)
                return optional;

            return text.Length == MySQLNameStore.KeyIdLength && text.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));
        }

        // A cursor is an id the API itself returned: a UUID or an estate's number. Anything else is refused before it reaches a query.
        private static bool ValidCursor(string cursor)
        {
            return cursor == null || (cursor.Length > 0 && cursor.Length <= 36 && cursor.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F') || c == '-'));
        }
    }
}

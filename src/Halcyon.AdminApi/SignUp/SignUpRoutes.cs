using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.SignUp
{
    /// <summary>
    /// What an operator asks for when making a code. Anything left out is the default (one use, one week); <see cref="Unlimited"/> and <see cref="NoExpiry"/> say "no limit", and a number given with its
    /// "no limit" is a contradiction that is refused.
    /// </summary>
    public sealed record MakeInviteRequest(int? MaxUses, bool? Unlimited, int? LifetimeHours, bool? NoExpiry, string Label, string ForFirst, string ForLast);

    /// <summary>The code just made: <see cref="Code"/> is here once and in no list, log or audit line.</summary>
    public sealed record IssuedInviteModel(string Id, string Code, DateTimeOffset Created, DateTimeOffset? Expires, int? MaxUses, string Label, string ForFirst, string ForLast);

    /// <summary>A code as a list shows it: its label and counts, never the code and never its hash.</summary>
    public sealed record InviteModel(string Id, string Label, string State, int Uses, int? MaxUses, DateTimeOffset Created, DateTimeOffset? Expires, DateTimeOffset? Revoked, string CreatedBy, string ForFirst, string ForLast);

    public sealed record InviteListModel(IReadOnlyList<InviteModel> Invites, string Next);

    /// <summary>The answer to revoking one code.</summary>
    public sealed record InviteRevokedModel(string Id, string State);

    /// <summary>The answer to clearing one ended code.</summary>
    public sealed record InviteClearedModel(string Id, bool Cleared);

    /// <summary>Which codes a bulk action means. A state is required: forgetting the filter must never mean "all".</summary>
    public sealed record InviteFilterRequest(string State, Guid? CreatedBy, DateTimeOffset? CreatedBefore);

    public sealed record InvitesRetiredModel(int Retired);

    public sealed record InvitesClearedModel(int Cleared, int UsesRemoved);

    /// <summary>
    /// The <c>sign-up</c> routes (ADR 0051 decisions 5 and 14, handoff brief 123 item C1 stage 3; <c>signup:read</c>, <c>signup:write</c>), served by the user server: make an invitation code, list codes by label and
    /// count, revoke one, clear one that has ended, and the two bulk actions by a filter (<c>retire</c> stops the codes that can still be used, <c>clear</c> deletes the ones that cannot). <b>A code is in an answer once, the
    /// answer to making it.</b> It is never in a list, an audit line, a log line or an idempotency record (making is not idempotent, so no answer is kept for a replay); an audit line names the operation and the id of
    /// a code, never its label or its name.
    /// </summary>
    public static class SignUpRoutes
    {
        public const string Tag = "sign-up";

        public const int PageLimit = 200;

        public static AdminApiRouteGroup Group(SignUpInviteStore store)
        {
            if (store == null)
                throw new ArgumentNullException(nameof(store));

            return new AdminApiRouteGroup("sign-up", group =>
            {
                group.WithTags(Tag);

                group.MapPost("/invites", (MakeInviteRequest body, HttpContext context, AdminOperations ops) =>
                    {
                        Guid by = context.Principal().UserId;
                        InviteRequest request = new InviteRequest
                        {
                            MaxUses = body?.MaxUses,
                            Unlimited = body?.Unlimited ?? false,
                            LifetimeHours = body?.LifetimeHours,
                            NoExpiry = body?.NoExpiry ?? false,
                            Label = body?.Label,
                            ForFirst = body?.ForFirst,
                            ForLast = body?.ForLast,
                        };
                        return ops.RunAsync(context, new OperationSpec("sign-up.invite.make", "invites", RateClass.Write, Idempotent: false), null, () =>
                        {
                            IssuedInvite made = InviteIssuing.Issue(store, by, request, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                            switch (made.Outcome)
                            {
                                case InviteIssueOutcome.Issued:
                                    return Task.FromResult(OperationOutcome.Ok(new IssuedInviteModel(made.Id.ToString("D"), made.Code, DateTimeOffset.FromUnixTimeSeconds(made.Created),
                                        made.Expires == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(made.Expires), made.MaxUses, made.Label,
                                        made.ForFirst.Length == 0 ? null : made.ForFirst, made.ForLast.Length == 0 ? null : made.ForLast)));
                                case InviteIssueOutcome.BadUses:
                                    return Task.FromResult(Bad("maxUses is a whole number from 1 to " + InviteIssuing.MaxUsesLimit + ", or unlimited is true (not both)."));
                                case InviteIssueOutcome.BadLifetime:
                                    return Task.FromResult(Bad("lifetimeHours is a whole number of hours, 1 or more with no upper limit, or noExpiry is true (not both)."));
                                case InviteIssueOutcome.BadLabel:
                                    return Task.FromResult(Bad("label is one line of at most " + InviteIssuing.MaxLabelLength + " characters with no control character."));
                                default:
                                    return Task.FromResult(Bad("forFirst (and forLast) must be a name an account could have; forLast needs a forFirst."));
                            }
                        });
                    })
                    .RequireScope(Scopes.SignUpWrite)
                    .WithName("makeSignUpInvite")
                    .WithSummary("Makes an invitation code and answers it, once: only a hash is kept, and no list, log or audit line holds it. One use and one week unless chosen: maxUses (any positive count) or unlimited, lifetimeHours (1 or more, no upper limit) or noExpiry, an optional label (up to 64 characters), and forFirst/forLast to make the code serve only that account name. Not idempotent: a repeated request makes another code.")
                    .Produces<IssuedInviteModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/invites", (string state, string createdBy, string createdBefore, string cursor, int? limit, HttpContext context, AdminOperations ops) =>
                    {
                        if (!TryFilter(state ?? "all", createdBy, createdBefore, out InviteFilter filter) || !ValidCursor(cursor) || limit < 1 || limit > PageLimit)
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("state is live, partly_used, used_up, expired, revoked or all; createdBy is an account id; createdBefore is an ISO 8601 time; cursor is the one an earlier page gave; limit is 1 to " + PageLimit + "."));
                        return ops.ReadAsync(context, () =>
                        {
                            InvitePage page = store.List(filter, limit ?? 50, cursor);
                            return Task.FromResult<IResult>(TypedResults.Ok(new InviteListModel(page.Items.Select(Model).ToList(), page.Next)));
                        });
                    })
                    .RequireScope(Scopes.SignUpRead)
                    .WithName("listSignUpInvites")
                    .WithSummary("Lists invitation codes, oldest first, by label and count: id, label, state (live, partly_used, used_up, expired, revoked), uses, maxUses (null is unlimited), created, expires (null is never), who made it and the name it is for. Never a code or a hash. Filter by state, maker (createdBy) and time (createdBefore); next is the cursor of the next page.")
                    .Produces<InviteListModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/invites/{id}", (string id, HttpContext context, AdminOperations ops) =>
                    {
                        if (!Guid.TryParseExact(id, "D", out Guid inviteId))
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of a code is the UUID the list shows."));
                        return ops.RunAsync(context, new OperationSpec("sign-up.invite.revoke", "invite-" + inviteId.ToString("D"), RateClass.Write, Idempotent: false), null, () =>
                        {
                            switch (store.Revoke(inviteId, null))
                            {
                                case InviteRevokeResult.Revoked:
                                    return Task.FromResult(OperationOutcome.Ok(new InviteRevokedModel(inviteId.ToString("D"), "revoked")));
                                case InviteRevokeResult.AlreadyEnded:
                                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.InviteEnded, "That code has ended already (used up, expired or revoked); nothing changed."));
                                default:
                                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.InviteNotFound, "There is no code with that id."));
                            }
                        });
                    })
                    .RequireScope(Scopes.SignUpWrite)
                    .WithName("revokeSignUpInvite")
                    .WithSummary("Revokes one invitation code by its id: it can no longer be used. Accounts it already made stay. 409 invite_ended when it had ended already, 404 invite_not_found.")
                    .Produces<InviteRevokedModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/invites/{id}/clear", (string id, HttpContext context, AdminOperations ops) =>
                    {
                        if (!Guid.TryParseExact(id, "D", out Guid inviteId))
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of a code is the UUID the list shows."));
                        return ops.RunAsync(context, new OperationSpec("sign-up.invite.clear", "invite-" + inviteId.ToString("D"), RateClass.Write, Idempotent: false), null, () =>
                        {
                            switch (store.ClearOne(inviteId, null))
                            {
                                case InviteClearResult.Cleared:
                                    return Task.FromResult(OperationOutcome.Ok(new InviteClearedModel(inviteId.ToString("D"), true)));
                                case InviteClearResult.StillUsable:
                                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.InviteUsable, "That code can still be used: revoke it first. Only a code that can no longer be used is cleared."));
                                default:
                                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.InviteNotFound, "There is no code with that id."));
                            }
                        });
                    })
                    .RequireScope(Scopes.SignUpWrite)
                    .WithName("clearSignUpInvite")
                    .WithSummary("Deletes one invitation code that can no longer be used (used up, expired or revoked) with its record of uses. 409 invite_usable for a code that can still be used, 404 invite_not_found.")
                    .Produces<InviteClearedModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/invites/retire", (InviteFilterRequest body, HttpContext context, AdminOperations ops) =>
                    {
                        if (body == null || !TryFilter(body.State, body.CreatedBy, body.CreatedBefore, out InviteFilter filter))
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("state is required: live, partly_used, used_up, expired, revoked or all; createdBy is an account id; createdBefore is an ISO 8601 time."));
                        return ops.RunAsync(context, new OperationSpec("sign-up.invites.retire", "invites", RateClass.Write, Idempotent: false), null, () =>
                            Task.FromResult(OperationOutcome.Ok(new InvitesRetiredModel(store.Retire(filter)))));
                    })
                    .RequireScope(Scopes.SignUpWrite)
                    .WithName("retireSignUpInvites")
                    .WithSummary("Stops every chosen code that can still be used, a partly used one too, and answers how many (retired). A state is required (all for every code); createdBy and createdBefore narrow it. A code that has ended is left as it was.")
                    .Produces<InvitesRetiredModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/invites/clear", (InviteFilterRequest body, HttpContext context, AdminOperations ops) =>
                    {
                        if (body == null || !TryFilter(body.State, body.CreatedBy, body.CreatedBefore, out InviteFilter filter))
                            return Task.FromResult<IResult>(OperationErrors.BadRequest("state is required: live, partly_used, used_up, expired, revoked or all; createdBy is an account id; createdBefore is an ISO 8601 time."));
                        return ops.RunAsync(context, new OperationSpec("sign-up.invites.clear", "invites", RateClass.Write, Idempotent: false), null, () =>
                        {
                            InviteClearCount cleared = store.Clear(filter);
                            return Task.FromResult(OperationOutcome.Ok(new InvitesClearedModel(cleared.Codes, cleared.Uses)));
                        });
                    })
                    .RequireScope(Scopes.SignUpWrite)
                    .WithName("clearSignUpInvites")
                    .WithSummary("Deletes every chosen code that can no longer be used (used up, expired or revoked) with its record of uses, and answers how many of each (cleared, usesRemoved). A code that can still be used is never cleared. A state is required.")
                    .Produces<InvitesClearedModel>(StatusCodes.Status200OK)
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static OperationOutcome Bad(string message)
        {
            return OperationOutcome.Refused(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, message);
        }

        private static InviteModel Model(InviteRow r)
        {
            return new InviteModel(r.Id.ToString("D"), r.Label, InviteStates.Word(r.State), r.Uses, r.MaxUses, DateTimeOffset.FromUnixTimeSeconds(r.Created),
                r.Expires == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(r.Expires), r.Revoked == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(r.Revoked),
                r.CreatedBy.ToString("D"), string.IsNullOrEmpty(r.ForFirst) ? null : r.ForFirst, string.IsNullOrEmpty(r.ForLast) ? null : r.ForLast);
        }

        private static bool TryFilter(string state, string createdBy, string createdBefore, out InviteFilter filter)
        {
            filter = null;
            Guid? by = null;
            if (createdBy != null)
            {
                if (!Guid.TryParseExact(createdBy, "D", out Guid parsed))
                    return false;
                by = parsed;
            }

            DateTimeOffset? before = null;
            if (createdBefore != null)
            {
                if (!DateTimeOffset.TryParse(createdBefore, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
                    return false;
                before = parsed;
            }

            return TryFilter(state, by, before, out filter);
        }

        private static bool TryFilter(string state, Guid? createdBy, DateTimeOffset? createdBefore, out InviteFilter filter)
        {
            filter = null;
            InviteStateFilter chosen;
            switch (state)
            {
                case "all": chosen = InviteStateFilter.All; break;
                case "live": chosen = InviteStateFilter.Live; break;
                case "partly_used": chosen = InviteStateFilter.PartlyUsed; break;
                case "used_up": chosen = InviteStateFilter.UsedUp; break;
                case "expired": chosen = InviteStateFilter.Expired; break;
                case "revoked": chosen = InviteStateFilter.Revoked; break;
                default: return false;
            }

            filter = new InviteFilter(chosen, createdBy, createdBefore?.ToUnixTimeSeconds());
            return true;
        }

        // A cursor is the id of a code an earlier page ended at.
        private static bool ValidCursor(string cursor)
        {
            return cursor == null || Guid.TryParseExact(cursor, "D", out _);
        }
    }
}

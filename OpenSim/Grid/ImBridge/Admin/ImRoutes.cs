using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Tokens;
using Halcyon.ImBridge.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.ImBridge.Admin
{
    /// <summary>One link as the operator sees it. The phone account's name is here because the operator needs it to remove the account on the XMPP server; no resident's name is.</summary>
    internal sealed record LinkView(Guid AvatarId, string Account, string State, DateTimeOffset CreatedAt, DateTimeOffset? ActivatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? InviteExpiresAt)
    {
        public static LinkView Of(ImLink link)
        {
            return new LinkView(link.AvatarId, link.Account, StateName(link.State), DateTimeOffset.FromUnixTimeSeconds(link.CreatedAt),
                link.ActivatedAt == null ? null : DateTimeOffset.FromUnixTimeSeconds(link.ActivatedAt.Value),
                link.LastUsedAt == null ? null : DateTimeOffset.FromUnixTimeSeconds(link.LastUsedAt.Value),
                link.State == LinkState.Pending && link.InviteExpiresAt > 0 ? DateTimeOffset.FromUnixTimeSeconds(link.InviteExpiresAt) : null);
        }

        public static string StateName(LinkState state)
        {
            return state == LinkState.Pending ? "pending" : state == LinkState.Active ? "active" : "revoked";
        }
    }

    /// <summary>A page of links: <c>next</c> is the next offset, or null at the end.</summary>
    internal sealed record LinkListResult(IReadOnlyList<LinkView> Links, int Offset, int Limit, int? Next);

    /// <summary>What a revoke did, and what it did not: <c>changed</c> is true only when this call made the change.</summary>
    internal sealed record LinkRevokeResult(Guid AvatarId, string State, bool Changed, string Note);

    /// <summary>
    /// The <c>im</c> route group of the admin API (brief 41 stage 1 item 9, ADR 0019, ADR messaging/0001 point 6), served on the bridge's own <c>[AdminApi]</c> listener, where the bridge's
    /// tokens are checked like every process's: <c>GET /v1/im/links</c> and <c>GET /v1/im/links/{avatarId}</c> with <c>im:read</c>, <c>DELETE /v1/im/links/{avatarId}</c> with <c>im:write</c>.
    /// <b>No route creates a link</b>: a link is made by the resident, in-world, and by no one else.
    /// <para>
    /// A revoke is honest about what it does. The row becomes <c>revoked</c> and stays (so the phone account's name is never reused and the avatar cannot ask for another link until an
    /// operator deletes that row); messages in both directions stop with the next one, because each message reads the link; the phone account is left on the XMPP server for the operator
    /// to remove, and the phone is not told. A malformed id is <c>400</c>, an unknown link <c>404</c> (the pattern of the region definition routes), a database failure <c>503</c> with no text
    /// from the driver. The audit line names the caller and the avatar by id and never a name, a handle or a body.
    /// </para>
    /// </summary>
    internal static class ImRoutes
    {
        public const string Tag = "im";

        public const int MaxOffset = 100000;
        public const int MaxPage = 200;

        private const string RevokeNote = "Only the link was revoked. The phone account is left on the XMPP server for the operator to remove, and the phone is not told. Messages in both directions stop with the next one. "
            + "The row stays, so the account's name is not reused and the avatar cannot ask for a new link until an operator deletes it.";

        private static readonly log4net.ILog Log = log4net.LogManager.GetLogger(typeof(ImRoutes));

        public static AdminApiRouteGroup Group(ImStore store)
        {
            if (store == null)
                throw new ArgumentNullException(nameof(store));

            return new AdminApiRouteGroup("im", group =>
            {
                group.WithTags(Tag);

                group.MapGet("/links", (string state, string offset, string limit) => List(store, state, offset, limit))
                    .RequireScope(Scopes.ImRead)
                    .WithName("listImLinks")
                    .WithSummary("The links between avatars and phone accounts, a page at a time in avatar-id order (limit 1 to 200, default 50; offset 0 to 100000; next is the next offset or null); state narrows to pending, active or revoked.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/links/{avatarId}", (string avatarId) => Get(store, avatarId))
                    .RequireScope(Scopes.ImRead)
                    .WithName("getImLink")
                    .WithSummary("One link by the avatar's id. 404 when the avatar has none.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/links/{avatarId}", (string avatarId, HttpContext context) => Revoke(store, avatarId, context))
                    .RequireScope(Scopes.ImWrite)
                    .WithName("revokeImLink")
                    .WithSummary("Revokes the link (state revoked; the row stays). The phone account is left on the XMPP server and the phone is not told: the answer says so. changed is false when it was already revoked. 404 when the avatar has no link.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static async Task<Results<Ok<LinkListResult>, JsonHttpResult<ApiError>>> List(ImStore store, string stateText, string offsetText, string limitText)
        {
            int skip = 0, take = AccessRoutes.DefaultPage;
            if ((offsetText != null && (!int.TryParse(offsetText, NumberStyles.None, CultureInfo.InvariantCulture, out skip) || skip > MaxOffset))
                || (limitText != null && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out take) || take < 1 || take > MaxPage)))
                return Error(StatusCodes.Status400BadRequest, "invalid_request", "offset must be 0 to " + MaxOffset + " and limit from 1 to " + MaxPage + ".");

            LinkState? state = null;
            if (stateText != null)
            {
                switch (stateText)
                {
                    case "pending": state = LinkState.Pending; break;
                    case "active": state = LinkState.Active; break;
                    case "revoked": state = LinkState.Revoked; break;
                    default: return Error(StatusCodes.Status400BadRequest, "invalid_request", "state must be pending, active or revoked, or left out.");
                }
            }

            try
            {
                // One more than the page, to know whether there is a next one.
                IReadOnlyList<ImLink> rows = await store.ListLinksAsync(state, skip, take + 1, default).ConfigureAwait(false);
                return TypedResults.Ok(new LinkListResult(rows.Take(take).Select(LinkView.Of).ToList(), skip, take, rows.Count > take ? skip + take : null));
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                return Unavailable(e);
            }
        }

        private static async Task<Results<Ok<LinkView>, JsonHttpResult<ApiError>>> Get(ImStore store, string avatarId)
        {
            if (!TryId(avatarId, out Guid id))
                return BadId();

            try
            {
                ImLink link = await store.GetLinkByAvatarAsync(id, default).ConfigureAwait(false);
                return link == null ? NotFound() : TypedResults.Ok(LinkView.Of(link));
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                return Unavailable(e);
            }
        }

        private static async Task<Results<Ok<LinkRevokeResult>, JsonHttpResult<ApiError>>> Revoke(ImStore store, string avatarId, HttpContext context)
        {
            if (!TryId(avatarId, out Guid id))
                return BadId();

            PrincipalDocument caller = context.Principal();
            try
            {
                ImLink link = await store.GetLinkByAvatarAsync(id, default).ConfigureAwait(false);
                if (link == null)
                {
                    Audit(caller, id, "refused: not found");
                    return NotFound();
                }

                bool changed = link.State != LinkState.Revoked && await store.RevokeAsync(id, default).ConfigureAwait(false);
                Audit(caller, id, changed ? "revoked" : "already revoked");
                return TypedResults.Ok(new LinkRevokeResult(id, LinkView.StateName(LinkState.Revoked), changed, RevokeNote));
            }
            catch (Exception e) when (!(e is OperationCanceledException))
            {
                Audit(caller, id, "failed: " + e.GetType().Name);
                return Unavailable(e);
            }
        }

        // ---- answers --------------------------------------------------------------------------------------------------------------------------

        private static bool TryId(string text, out Guid id)
        {
            return Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;
        }

        private static JsonHttpResult<ApiError> Error(int status, string code, string message)
        {
            return TypedResults.Json(new ApiError(code, message), statusCode: status);
        }

        private static JsonHttpResult<ApiError> BadId()
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_request", "avatarId must be an avatar's UUID.");
        }

        private static JsonHttpResult<ApiError> NotFound()
        {
            return Error(StatusCodes.Status404NotFound, "link_not_found", "That avatar has no phone link.");
        }

        /// <summary>The driver's text carries SQL and values: the log has the type and the answer has the generic one.</summary>
        private static JsonHttpResult<ApiError> Unavailable(Exception e)
        {
            Log.Warn("[ADMIN API]: An im route could not reach the database (" + e.GetType().Name + ").");
            return TypedResults.Json(ApiError.ForStatus(StatusCodes.Status503ServiceUnavailable), statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        /// <summary>The audit line, in the form of the other routes' (<c>user ... token ... kind ... op ... target ... scope ... via ... outcome ...</c>): ids and one word, never a name or a handle.</summary>
        private static void Audit(PrincipalDocument caller, Guid target, string outcome)
        {
            Log.Info(String.Format(CultureInfo.InvariantCulture, "[ADMIN API]: user {0} token {1} kind {2} op {3} target {4} scope - via - outcome {5}",
                caller.UserId.ToString("D"), caller.TokenId, caller.Kind.ToString().ToLowerInvariant(), "im.revoke", target.ToString("D"), outcome));
        }
    }
}

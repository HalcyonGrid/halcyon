using System;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Grid
{
    /// <summary>The answer of ending an account's browser sessions: how many ended.</summary>
    public sealed record WebSessionsEndedResponse(int Ended);

    /// <summary>
    /// <c>DELETE /v1/users/{id}/web-sessions</c> (ADR 0051 decisions 10.5 and 14, brief 123 item C4 stage 1; <c>sessions:write</c>), in the user server's <c>users</c> group (a group is one path segment and a server refuses it given twice):
    /// ends every browser session of an account, as an operator does when a resident says a browser is not theirs. The user server's login service keeps the sessions and says how many it ended (none is not an error). The
    /// audit line carries the account's id as <c>subject</c> and nothing of a session. A store that cannot be reached is <c>503</c> and says nothing of why.
    /// </summary>
    public static class WebSessionRoutes
    {
        public static void Map(RouteGroupBuilder group, Func<Guid, int> end)
        {
            if (end == null)
                throw new ArgumentNullException(nameof(end));

            group.MapDelete("/{id}/web-sessions", (string id, HttpContext context, AdminOperations ops) => End(end, id, context, ops))
                .RequireScope(Scopes.SessionsWrite)
                .WithName("endAccountWebSessions")
                .WithSummary("Ends every browser session of an account (the pages' sign-in): the account is signed out of every browser at once, and says how many sessions ended (none is not an error). The viewer's own session is not touched. Idempotent. 503 when the shared store the sessions are kept in cannot be reached.")
                .Produces<WebSessionsEndedResponse>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static Task<IResult> End(Func<Guid, int> end, string id, HttpContext context, AdminOperations ops)
        {
            if (!Guid.TryParseExact(id ?? String.Empty, "D", out Guid user) || user == Guid.Empty)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of the account is a UUID."));

            return ops.RunAsync(context, new OperationSpec("sessions.web-end", "userserver", RateClass.Write, Subject: user), null, () =>
            {
                try
                {
                    return Task.FromResult(OperationOutcome.Ok(new WebSessionsEndedResponse(end(user))));
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The browser sessions could not be ended (" + e.GetType().Name + "): they may still stand."));
                }
            });
        }
    }
}

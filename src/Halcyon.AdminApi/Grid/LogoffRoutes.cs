using System;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Grid
{
    /// <summary>How logging an account off the grid ended.</summary>
    public enum LogoffResult
    {
        /// <summary>The region the account is in was told, and the account is marked offline.</summary>
        Done,

        UserNotFound,

        /// <summary>The account has no agent record, so there is no region to tell.</summary>
        NoAgentRecord,
    }

    /// <summary>The body of <c>POST /v1/users/{id}/logoff</c>: an optional text the agent is shown (an alert's rules).</summary>
    public sealed record LogoffRequest(string Message);

    /// <summary>The answer of a log-off.</summary>
    public sealed record LogoffResponse(bool LoggedOff);

    /// <summary>
    /// <c>POST /v1/users/{id}/logoff</c> (ADR 0037, brief 43 stage 2; <c>sessions:write</c>), in the user server's <c>users</c> group (a group is one path segment and a server refuses it given twice): the console's
    /// <c>logoff-user</c> by account id. It looks the account up, tells the region it is in (through the grid) to log it off and marks the agent offline. The user server is the process that knows where an
    /// account is; a region process kicks the agents it holds (<c>.../kick</c>). The audit line carries the account's id as <c>subject</c> and never the message.
    /// </summary>
    public static class LogoffRoutes
    {
        /// <summary>The text an agent is shown when the request gives none.</summary>
        public const string DefaultMessage = "You were logged off by the grid manager.";

        public static void Map(RouteGroupBuilder group, Func<Guid, string, LogoffResult> logoff)
        {
            if (logoff == null)
                throw new ArgumentNullException(nameof(logoff));

            group.MapPost("/{id}/logoff", (string id, HttpContext context, AdminOperations ops, LogoffRequest body = null) => LogOff(logoff, id, body, context, ops))
                .RequireScope(Scopes.SessionsWrite)
                .WithName("logoffAccount")
                .WithSummary("Logs an account off the grid: the region it is in is told, through the grid, to log the agent off (with the message, or the default text) and the agent is marked offline. 404 user_not_found; 404 agent_not_found when the account has no agent record, so there is no region to tell.")
                .Produces<LogoffResponse>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status422UnprocessableEntity, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static Task<IResult> LogOff(Func<Guid, string, LogoffResult> logoff, string id, LogoffRequest body, HttpContext context, AdminOperations ops)
        {
            if (!Guid.TryParseExact(id ?? String.Empty, "D", out Guid user) || user == Guid.Empty)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of the account is a UUID."));
            if (body?.Message != null)
            {
                string problem = AlertText.Problem(body.Message);
                if (problem != null)
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("message: " + problem));
            }

            return ops.RunAsync(context, new OperationSpec("sessions.logoff", "userserver", RateClass.Write, Subject: user), body, () =>
            {
                switch (logoff(user, body?.Message ?? DefaultMessage))
                {
                    case LogoffResult.UserNotFound:
                        return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, "user_not_found", "No account has that id."));
                    case LogoffResult.NoAgentRecord:
                        return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status404NotFound, OperationErrors.AgentNotFound, "That account has no agent record, so there is no region to tell."));
                    default:
                        return Task.FromResult(OperationOutcome.Ok(new LogoffResponse(true)));
                }
            });
        }
    }
}

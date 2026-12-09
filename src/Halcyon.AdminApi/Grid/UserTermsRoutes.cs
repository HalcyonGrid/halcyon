using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Grid
{
    /// <summary>One acceptance of the terms as an operator reads it: the version, when, and how (<c>sign-up</c>, <c>login</c> or <c>account-page</c>).</summary>
    public sealed record TermsAcceptanceModel(string Version, DateTimeOffset Accepted, string Via);

    /// <summary>
    /// What an operator reads of an account's terms: the version in force now (null when none), whether the account accepted it, and every version it accepted, newest first. Nothing else of the account.
    /// </summary>
    public sealed record UserTermsModel(string Version, bool AcceptedCurrent, IReadOnlyList<TermsAcceptanceModel> Accepted);

    /// <summary>
    /// <c>GET /v1/users/{id}/terms</c> (ADR 0051 decisions 8 and 14, brief 123 item C2; <c>users:read</c>), in the user server's <c>users</c> group (a group is one path segment and a server refuses it given twice): did this
    /// resident agree, and to what. The reader is the user server's own (<c>null</c> from it is "no such account"); a store that cannot answer is <c>503</c> and says nothing of why. It changes nothing, so nothing is audited.
    /// </summary>
    public static class UserTermsRoutes
    {
        public static void Map(RouteGroupBuilder group, Func<Guid, UserTermsModel> read)
        {
            if (read == null)
                throw new ArgumentNullException(nameof(read));

            group.MapGet("/{id}/terms", (string id, HttpContext context, AdminOperations ops) => Read(read, id, context, ops))
                .RequireScope(Scopes.UsersRead)
                .WithName("getAccountTerms")
                .WithSummary("The terms an account accepted: the version in force now (null when none is set), whether the account accepted it, and every version it accepted with the time and how (sign-up, login or account-page), newest first. 404 user_not_found.")
                .Produces<UserTermsModel>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static Task<IResult> Read(Func<Guid, UserTermsModel> read, string id, HttpContext context, AdminOperations ops)
        {
            if (!Guid.TryParseExact(id ?? String.Empty, "D", out Guid user) || user == Guid.Empty)
                return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of the account is a UUID."));

            return ops.ReadAsync(context, () =>
            {
                UserTermsModel model;
                try
                {
                    model = read(user);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    return Task.FromResult<IResult>(OperationErrors.Error(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The terms could not be read (" + e.GetType().Name + ")."));
                }

                if (model == null)
                    return Task.FromResult<IResult>(OperationErrors.Error(StatusCodes.Status404NotFound, "user_not_found", "No account has that id."));
                return Task.FromResult<IResult>(TypedResults.Ok(model));
            });
        }
    }
}

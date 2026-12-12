using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Grid
{
    /// <summary>The answer of making a password reset code: the code, shown <b>once</b> (only its hash is kept: no read, list, log line or audit line holds it) and when it ends.</summary>
    public sealed record PasswordResetCodeResponse(string Code, DateTimeOffset Expires);

    /// <summary>The answer of cancelling a code: whether the account had one.</summary>
    public sealed record PasswordResetCancelResponse(bool Removed);

    /// <summary>What the routes need of the user server: whether a reset channel is configured, and the making and the cancelling of the code (which carry the take-over check, the god refusal and the account's existence).</summary>
    public sealed class PasswordResetControl
    {
        /// <summary>True when <c>[PasswordReset] channels</c> holds a channel: with none the routes answer <c>409 password_reset_off</c> and store nothing.</summary>
        public Func<bool> Enabled { get; set; }

        /// <summary>Makes the account's code for a caller holding the scopes (second argument), as the operator whose account is the third (all zeros for a service token).</summary>
        public Func<Guid, IReadOnlyList<string>, Guid, IssuedResetCode> Issue { get; set; }

        public Func<Guid, IReadOnlyList<string>, AccountChange> Cancel { get; set; }
    }

    /// <summary>
    /// The operator's routes of password reset (ADR 0051 decisions 9 and 14, brief 123 item C3 stage 1), in the user server's <c>users</c> group (a group is one path segment and a server refuses it given twice).
    /// <list type="bullet">
    /// <item><c>POST /v1/users/{id}/password-reset-code</c> (<c>users:write</c>, and every scope the account holds, as taking over an account asks): makes a code for the account and answers it once. A second call replaces the first. Refused
    /// for an account with an in-world god level, as <c>PUT /v1/users/{id}/password</c> is. Not idempotent (an idempotency record would hold the code).</item>
    /// <item><c>DELETE /v1/users/{id}/password-reset-code</c> (the same guards): removes the account's code. It works whether or not a channel is configured: it only removes, and an operator who switched the feature off
    /// because codes leaked must be able to clear what is left (review L2 of item C3).</item>
    /// </list>
    /// With no channel configured the first answers <c>409 password_reset_off</c> and stores nothing. A store that cannot answer is <c>503</c> and says nothing of why. The audit line carries the account's id as <c>subject</c> and nothing of the code.
    /// </summary>
    public static class PasswordResetRoutes
    {
        public static void Map(RouteGroupBuilder group, PasswordResetControl control)
        {
            if (control == null)
                throw new ArgumentNullException(nameof(control));

            group.MapPost("/{id}/password-reset-code", (string id, HttpContext context, AdminOperations ops) => Make(control, id, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("makeAccountPasswordResetCode")
                .WithSummary("Makes a code for a resident who cannot log in and answers it, once: only a hash is kept, and no list, log or audit line holds it. The resident gives it, with the new password, to the grid pages' password reset page. One per account: a second call replaces the first, and the code ends after [PasswordReset] code_hours (a day by default). The caller must hold every scope the account holds (403 forbidden otherwise, nothing stored) and an account with an in-world god level is refused (403). Not idempotent. 404 user_not_found; 409 password_reset_off when no [PasswordReset] channel is configured; 503 when the database cannot be reached.")
                .Produces<PasswordResetCodeResponse>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapDelete("/{id}/password-reset-code", (string id, HttpContext context, AdminOperations ops) => Cancel(control, id, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("cancelAccountPasswordResetCode")
                .WithSummary("Removes an account's password reset code, so that a code the operator gave out can no longer be used. It works whether or not a [PasswordReset] channel is configured (it only removes). The caller must hold every scope the account holds (403 forbidden otherwise). Idempotent: an account with none answers removed false. 404 user_not_found; 503 when the database cannot be reached.")
                .Produces<PasswordResetCancelResponse>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static bool TryUser(string id, out Guid user)
        {
            return Guid.TryParseExact(id ?? String.Empty, "D", out user) && user != Guid.Empty;
        }

        private static OperationOutcome Off()
        {
            return OperationOutcome.Refused(StatusCodes.Status409Conflict, OperationErrors.PasswordResetOff, "Password reset is off: [PasswordReset] channels is empty, so no code is made and none can be used.");
        }

        private static OperationOutcome NotFound()
        {
            return OperationOutcome.Refused(StatusCodes.Status404NotFound, "user_not_found", "No account has that id.");
        }

        private static OperationOutcome Escalation()
        {
            return OperationOutcome.Refused(StatusCodes.Status403Forbidden, ApiError.Forbidden, "The token does not hold every scope this account holds, so nothing was changed.");
        }

        private static OperationOutcome Unavailable(Exception e)
        {
            return OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The password reset code could not be changed (" + e.GetType().Name + "): nothing was stored.");
        }

        private static Task<IResult> Make(PasswordResetControl control, string id, HttpContext context, AdminOperations ops)
        {
            if (!TryUser(id, out Guid user))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of the account is a UUID."));

            // Not idempotent: an idempotency record would keep the answer, and the answer is the code.
            return ops.RunAsync(context, new OperationSpec("user.password-reset-code", "userserver", RateClass.Write, Idempotent: false, Subject: user), null, () =>
            {
                try
                {
                    if (!control.Enabled())
                        return Task.FromResult(Off());

                    IssuedResetCode made = control.Issue(user, AccessRoutes.Held(context.Principal()), context.Principal().UserId);
                    switch (made.Outcome)
                    {
                        case AccountOutcome.Done:
                            return Task.FromResult(OperationOutcome.Ok(new PasswordResetCodeResponse(made.Code, DateTimeOffset.FromUnixTimeSeconds(made.Expires))));
                        case AccountOutcome.NotFound:
                            return Task.FromResult(NotFound());
                        case AccountOutcome.Escalation:
                            return Task.FromResult(Escalation());
                        case AccountOutcome.GodAccount:
                            return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status403Forbidden, ApiError.Forbidden,
                                "This account has an in-world god level, so no password reset code is made for it: its password is managed on the server. Nothing was stored."));
                        default:
                            return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The password reset code could not be made: nothing was stored."));
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    return Task.FromResult(Unavailable(e));
                }
            });
        }

        private static Task<IResult> Cancel(PasswordResetControl control, string id, HttpContext context, AdminOperations ops)
        {
            if (!TryUser(id, out Guid user))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of the account is a UUID."));

            return ops.RunAsync(context, new OperationSpec("user.password-reset-code-cancel", "userserver", RateClass.Write, Subject: user), null, () =>
            {
                try
                {
                    AccountChange change = control.Cancel(user, AccessRoutes.Held(context.Principal()));
                    switch (change.Outcome)
                    {
                        case AccountOutcome.Done:
                            return Task.FromResult(OperationOutcome.Ok(new PasswordResetCancelResponse(change.Changed)));
                        case AccountOutcome.NotFound:
                            return Task.FromResult(NotFound());
                        case AccountOutcome.Escalation:
                            return Task.FromResult(Escalation());
                        default:
                            return Task.FromResult(OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The password reset code could not be removed."));
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    return Task.FromResult(Unavailable(e));
                }
            });
        }
    }
}

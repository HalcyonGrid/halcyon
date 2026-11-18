using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Halcyon.AdminApi.Operations
{
    /// <summary>The answer to a destructive request with no <c>confirm</c>: the usual error, and what the field must be.</summary>
    public sealed record ConfirmationRequiredError(string Error, string Message, string Expected);

    /// <summary>
    /// Confirmation of a destructive operation (ADR 0037 decision 7): a typed field of the one request, never a prompt and never state held on the
    /// server. It guards against the wrong target (the wrong process, region or owner), and is not a secret: the missing-field answer says what it
    /// must be. The comparison is exact (ordinal; no trimming, no case folding), so a trailing space or <c>ALL</c> for <c>all</c> is a mismatch.
    /// </summary>
    public static class Confirmation
    {
        /// <summary>
        /// Null when <paramref name="given"/> is exactly <paramref name="expected"/>; otherwise the refusal: <c>400 confirmation_required</c> for a missing
        /// field (with the expected value in the answer), <c>409 confirmation_mismatch</c> for a wrong one (which does not repeat what was sent).
        /// </summary>
        public static IResult Require(string given, string expected)
        {
            if (String.IsNullOrEmpty(expected))
                throw new ArgumentException("A confirmation has an expected value.", nameof(expected));

            if (String.IsNullOrEmpty(given))
            {
                return TypedResults.Json(new ConfirmationRequiredError(OperationErrors.ConfirmationRequired,
                    "This operation is destructive: send \"confirm\" with the exact value in \"expected\".", expected), statusCode: StatusCodes.Status400BadRequest);
            }

            if (!String.Equals(given, expected, StringComparison.Ordinal))
            {
                return OperationErrors.Error(StatusCodes.Status409Conflict, OperationErrors.ConfirmationMismatch,
                    "\"confirm\" is not the value this operation asks for; the target may be the wrong one. Nothing was done.");
            }

            return null;
        }
    }

    /// <summary>
    /// Endpoint metadata that marks a route destructive (ADR 0037 decision 7). <see cref="AdminOperations.RunAsync"/> refuses a route carrying it that
    /// does not declare a confirmation, and a test enumerates every marked route and tries it with no <c>confirm</c> and a wrong one.
    /// </summary>
    public sealed class DestructiveRoute
    {
        public DestructiveRoute(string confirmWith)
        {
            ConfirmWith = confirmWith ?? throw new ArgumentNullException(nameof(confirmWith));
        }

        /// <summary>What <c>confirm</c> must be, in words ("the process's name"), for the OpenAPI description.</summary>
        public string ConfirmWith { get; }
    }

    public static class DestructiveRouteExtensions
    {
        /// <summary>Marks the route destructive: its body must carry <c>confirm</c>, which must be <paramref name="confirmWith"/> (described in the OpenAPI document).</summary>
        public static RouteHandlerBuilder Destructive(this RouteHandlerBuilder route, string confirmWith)
        {
            return route
                .WithMetadata(new DestructiveRoute(confirmWith))
                .WithDescription("Destructive. The body's \"confirm\" must be " + confirmWith + "; without it the answer is 400 confirmation_required and nothing is done.")
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
        }
    }
}

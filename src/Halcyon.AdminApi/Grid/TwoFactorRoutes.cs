using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.AdminApi.Auth;
using Halcyon.AdminApi.Operations;
using Halcyon.Framework.Communications.Services;
using Halcyon.Security;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Grid
{
    /// <summary>
    /// What an operator reads of an account's second factor: whether it is <c>off</c>, <c>pending</c> (begun, not yet proved with a code: it asks nothing at login) or <c>on</c>, when it was turned on, how many recovery codes are
    /// unused, how many computers are remembered and until when the second factor is locked. Nothing else: never the key, the recovery codes, a hash or a code.
    /// </summary>
    public sealed record TwoFactorModel(string State, DateTimeOffset? Confirmed, int RecoveryCodesLeft, int RememberedComputers, DateTimeOffset? LockedUntil);

    /// <summary>The answer of a reset: whether the account had a second factor to remove, how many browser sessions ended, and what became of its admin API tokens (<c>applied</c>, <c>recorded</c>, <c>no_store</c>, <c>failed</c>, or <c>not_needed</c> when nothing was removed).</summary>
    public sealed record TwoFactorResetResponse(bool Removed, int SessionsEnded, string Revocation, string Note = null);

    /// <summary>
    /// The answer of the reset of every account's second factor: how many accounts were reset, how many were skipped because the caller does not hold every scope the account holds (the rule of the single reset), how many
    /// failed (the database did not answer for them: their second factor stays), and how many browser sessions ended in all. Never which account.
    /// </summary>
    public sealed record TwoFactorResetAllResponse(int Reset, int Skipped, int Failed, int SessionsEnded, string Note = null);

    /// <summary>The answer of forgetting an account's remembered computers: how many were forgotten.</summary>
    public sealed record ForgottenComputersResponse(int Forgotten);

    /// <summary>What the routes need of the user server: the account's state (null: no such account), which scopes the account holds that the caller lacks (null: no such account), and the two removals.</summary>
    public sealed class TwoFactorControl
    {
        public Func<Guid, TwoFactorModel> Read { get; set; }

        /// <summary>The scopes the account holds that a caller holding <c>held</c> lacks (empty: none); null when there is no such account.</summary>
        public Func<Guid, IReadOnlyList<string>, IReadOnlyList<string>> Lacking { get; set; }

        public Func<Guid, bool> Reset { get; set; }

        public Func<Guid, int> ForgetComputers { get; set; }

        /// <summary>Logs the account off the grid, as <c>user log-off</c> does, so that an attacker's logged-in viewer session does not outlive a reset (L4 of the C5 review); best effort; null: not done.</summary>
        public Func<Guid, bool> LogOff { get; set; }

        /// <summary>The accounts that have a confirmed second factor: what the reset of every second factor walks.</summary>
        public Func<IReadOnlyList<Guid>> ConfirmedAccounts { get; set; }
    }

    /// <summary>
    /// The operator's routes of two-factor login (ADR 0051 decisions 12.8 and 14, brief 123 item C5 stage 1), in the user server's <c>users</c> group (a group is one path segment and a server refuses it given twice).
    /// <list type="bullet">
    /// <item><c>GET /v1/users/{id}/two-factor</c> (<c>users:read</c>): the state and the counts of <see cref="TwoFactorModel"/>.</item>
    /// <item><c>DELETE /v1/users/{id}/two-factor</c> (<c>users:write</c>, and every scope the account holds, as taking over an account asks): removes the key, the recovery codes and the remembered computers, ends the account's browser sessions and its admin API tokens. For the resident who lost the authenticator and every recovery code.</item>
    /// <item><c>POST /v1/users/two-factor/reset-all</c> (<c>users:write</c>): the reset above for every account that has a second factor, for the operator who turns the switch off (a grid with the switch off and a second factor in use does not start). An account whose scopes the caller does not all hold is skipped and counted.</item>
    /// <item><c>DELETE /v1/users/{id}/remembered-computers</c> (the same guards): forgets the remembered computers and nothing else.</item>
    /// </list>
    /// A store that cannot answer is <c>503</c> and says nothing of why. The audit line carries the account's id as <c>subject</c> and nothing of a key or a code.
    /// </summary>
    public static class TwoFactorRoutes
    {
        /// <summary>
        /// What a reset says about the order (M2 of the C5 review): the reset removes the second factor, so an account whose password someone else holds is a password-only account from then on. Set the new password first, then reset.
        /// </summary>
        public const string ResetNote = "If the account's password may be known to someone else, set a new password (user passwd) before a reset: once the second factor is gone the password alone logs in. If it has not been set yet, set it now.";

        /// <summary>What a viewer is told when a reset logs it off.</summary>
        public const string LogOffMessage = "Your two-factor login was reset by the grid's operator. Please log in again.";

        /// <summary>The note of the reset of every account, with the same advice for each account.</summary>
        public const string ResetAllNote = "For an account whose password may be known to someone else, set a new password (user passwd) before the reset: once its second factor is gone the password alone logs in.";

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The model of a status of the service.</summary>
        public static TwoFactorModel ModelOf(TwoFactorStatus status)
        {
            string state = status.State == TwoFactorState.On ? "on" : status.State == TwoFactorState.Pending ? "pending" : "off";
            return new TwoFactorModel(state, status.Confirmed > 0 ? DateTimeOffset.FromUnixTimeSeconds(status.Confirmed) : null, status.RecoveryCodesLeft, status.Computers,
                status.LockedUntil > 0 ? DateTimeOffset.FromUnixTimeSeconds(status.LockedUntil) : null);
        }

        public static void Map(RouteGroupBuilder group, TwoFactorControl control)
        {
            if (control == null)
                throw new ArgumentNullException(nameof(control));

            group.MapGet("/{id}/two-factor", (string id, HttpContext context, AdminOperations ops) => Read(control, id, context, ops))
                .RequireScope(Scopes.UsersRead)
                .WithName("getAccountTwoFactor")
                .WithSummary("Whether an account has two-factor login: off, pending (begun, not proved: nothing is asked at login) or on, when it was turned on, the recovery codes left, the remembered computers and until when it is locked. Never a key, a code or a hash. 404 user_not_found.")
                .Produces<TwoFactorModel>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapDelete("/{id}/two-factor", (string id, HttpContext context, AdminOperations ops) => Reset(control, id, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("resetAccountTwoFactor")
                .WithSummary("Removes an account's two-factor login: the key, the recovery codes and the remembered computers, and ends the account's browser sessions and admin API tokens. For a resident who lost the authenticator and every recovery code. The caller must hold every scope the account holds (403 forbidden otherwise, nothing changed). Idempotent: an account with none answers removed false. 404 user_not_found; 503 when the database cannot be reached (nothing ended).")
                .Produces<TwoFactorResetResponse>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapPost("/two-factor/reset-all", (HttpContext context, AdminOperations ops) => ResetAll(control, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("resetAllTwoFactor")
                .WithSummary("Removes the second factor of every account that has one, as the reset of one account does (the key, the recovery codes, the remembered computers; the account's browser sessions and admin API tokens end): for the operator who is switching two-factor login off, which a grid does not start with while any account has one. Each account's rule applies: an account that holds a scope the caller lacks is skipped and counted, never silently. Answers how many were reset, skipped and failed (their second factor stays), and how many browser sessions ended; never which account. 503 when the list cannot be read (nothing changed).")
                .Produces<TwoFactorResetAllResponse>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

            group.MapDelete("/{id}/remembered-computers", (string id, HttpContext context, AdminOperations ops) => Forget(control, id, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("forgetAccountRememberedComputers")
                .WithSummary("Forgets every computer an account asked the grid to remember, so that its next login from each asks for a code again. The second factor stays and no session ends. The caller must hold every scope the account holds (403 forbidden otherwise). 404 user_not_found; 503 when the database cannot be reached.")
                .Produces<ForgottenComputersResponse>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static bool TryUser(string id, out Guid user)
        {
            return Guid.TryParseExact(id ?? String.Empty, "D", out user) && user != Guid.Empty;
        }

        private static Task<IResult> Read(TwoFactorControl control, string id, HttpContext context, AdminOperations ops)
        {
            if (!TryUser(id, out Guid user))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of the account is a UUID."));

            return ops.ReadAsync(context, () =>
            {
                TwoFactorModel model;
                try
                {
                    model = control.Read(user);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    return Task.FromResult<IResult>(OperationErrors.Error(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The second factor could not be read (" + e.GetType().Name + ")."));
                }

                if (model == null)
                    return Task.FromResult<IResult>(OperationErrors.Error(StatusCodes.Status404NotFound, "user_not_found", "No account has that id."));
                return Task.FromResult<IResult>(TypedResults.Ok(model));
            });
        }

        // The checks both removals share: the account is there, and the caller holds every scope it holds (what taking the account over would need). Null when the removal may go on.
        private static OperationOutcome Guard(TwoFactorControl control, Guid user, HttpContext context)
        {
            IReadOnlyList<string> lacking = control.Lacking(user, AccessRoutes.Held(context.Principal()));
            if (lacking == null)
                return OperationOutcome.Refused(StatusCodes.Status404NotFound, "user_not_found", "No account has that id.");
            if (lacking.Count > 0)
                return OperationOutcome.Refused(StatusCodes.Status403Forbidden, ApiError.Forbidden, "The token does not hold every scope this account holds, so nothing was changed.");
            return null;
        }

        private static OperationOutcome Unavailable(Exception e)
        {
            return OperationOutcome.Refused(StatusCodes.Status503ServiceUnavailable, ApiError.Unavailable, "The second factor could not be changed (" + e.GetType().Name + "): nothing was ended.");
        }

        private static Task<IResult> Reset(TwoFactorControl control, string id, HttpContext context, AdminOperations ops)
        {
            if (!TryUser(id, out Guid user))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of the account is a UUID."));

            return ops.RunAsync(context, new OperationSpec("user.two-factor-reset", "userserver", RateClass.Write, Subject: user), null, () =>
            {
                try
                {
                    OperationOutcome refusal = Guard(control, user, context);
                    if (refusal != null)
                        return Task.FromResult(refusal);

                    bool removed = control.Reset(user);
                    if (!removed)
                        return Task.FromResult(OperationOutcome.Ok(new TwoFactorResetResponse(false, 0, "not_needed")));

                    // Everything the account was let in with ends: the second factor was what the resident had, and an operator removing it says the account may be in other hands.
                    int sessions = WebSessionEnding.Account(new UUID(user), "two-factor reset");
                    string revocation = Revocation(PrincipalInvalidation.User(new UUID(user), "two-factor reset"));
                    LogOff(control, user);
                    return Task.FromResult(OperationOutcome.Ok(new TwoFactorResetResponse(true, sessions, revocation, ResetNote)));
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    return Task.FromResult(Unavailable(e));
                }
            });
        }

        private static Task<IResult> ResetAll(TwoFactorControl control, HttpContext context, AdminOperations ops)
        {
            return ops.RunAsync(context, new OperationSpec("user.two-factor-reset-all", "userserver", RateClass.Write), null, () =>
            {
                IReadOnlyList<Guid> accounts;
                try
                {
                    accounts = control.ConfirmedAccounts();
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    return Task.FromResult(Unavailable(e));
                }

                IReadOnlyList<string> held = AccessRoutes.Held(context.Principal());
                int reset = 0;
                int skipped = 0;
                int failed = 0;
                int sessions = 0;
                foreach (Guid user in accounts)
                {
                    try
                    {
                        // The rule of the single reset. A row whose account is gone (null) holds no scope: it is removed, which only helps the operator out of a start-up refusal.
                        IReadOnlyList<string> lacking = control.Lacking(user, held);
                        if (lacking != null && lacking.Count > 0)
                        {
                            skipped++;
                            continue;
                        }

                        if (!control.Reset(user))
                            continue;

                        reset++;
                        try
                        {
                            sessions += WebSessionEnding.Account(new UUID(user), "two-factor reset");
                            PrincipalInvalidation.User(new UUID(user), "two-factor reset");
                            LogOff(control, user);
                        }
                        catch (Exception e) when (!(e is OutOfMemoryException))
                        {
                            // The second factor is gone: the account is reset, and only the ending of what it was let in with did not finish.
                            m_log.WarnFormat("[ADMIN API]: The sessions of one account whose second factor was reset could not all be ended ({0}).", e.GetType().Name);
                        }
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        // One account's failure does not stop the others; it is counted, and the type is all that is said.
                        failed++;
                        m_log.WarnFormat("[ADMIN API]: The second factor of one account could not be reset ({0}).", e.GetType().Name);
                    }
                }

                if (skipped > 0)
                    m_log.InfoFormat("[ADMIN API]: Reset of every second factor: {0} reset, {1} skipped (the caller lacks a scope the account holds), {2} failed.", reset, skipped, failed);
                return Task.FromResult(OperationOutcome.Ok(new TwoFactorResetAllResponse(reset, skipped, failed, sessions, ResetAllNote)));
            });
        }

        // The viewer session of the account ends too, as 'user log-off' ends it: the reset says the account may be in other hands, and a logged-in viewer is one of them. Best effort: the second factor is gone already.
        private static void LogOff(TwoFactorControl control, Guid user)
        {
            if (control.LogOff == null)
                return;

            try
            {
                control.LogOff(user);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                m_log.WarnFormat("[ADMIN API]: An account whose second factor was reset could not be logged off the grid ({0}).", e.GetType().Name);
            }
        }

        private static string Revocation(RevocationOutcome outcome)
        {
            switch (outcome)
            {
                case RevocationOutcome.Applied: return "applied";
                case RevocationOutcome.Recorded: return "recorded";
                case RevocationOutcome.NoStore: return "no_store";
                default: return "failed";
            }
        }

        private static Task<IResult> Forget(TwoFactorControl control, string id, HttpContext context, AdminOperations ops)
        {
            if (!TryUser(id, out Guid user))
                return Task.FromResult<IResult>(OperationErrors.BadRequest("The id of the account is a UUID."));

            return ops.RunAsync(context, new OperationSpec("user.remembered-computers-forget", "userserver", RateClass.Write, Subject: user), null, () =>
            {
                try
                {
                    OperationOutcome refusal = Guard(control, user, context);
                    if (refusal != null)
                        return Task.FromResult(refusal);

                    return Task.FromResult(OperationOutcome.Ok(new ForgottenComputersResponse(control.ForgetComputers(user))));
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    return Task.FromResult(Unavailable(e));
                }
            });
        }
    }
}

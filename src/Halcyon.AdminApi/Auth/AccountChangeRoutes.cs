using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Halcyon.AdminApi.Operations;
using Halcyon.AdminApi.Tokens;
using Halcyon.Data.MySQL;
using Halcyon.Framework.Communications;
using Halcyon.Framework.Names;
using LibreMetaverse;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>The body of <c>PUT /v1/users/{id}/name</c>: the account's names as <c>POST /v1/users</c> takes them (a <c>lastName</c> left out or empty is <c>Resident</c>), and the override of a reserved name pattern.</summary>
    public sealed record RenameAccountRequest(string FirstName, string LastName, bool? AllowReservedName = null);

    /// <summary>The answer of <c>PUT /v1/users/{id}/name</c>: whether the name changed, and the names as stored.</summary>
    public sealed record RenameAccountResult(bool Changed, string FirstName, string LastName, string Name);

    /// <summary>
    /// The routes that change what an account is (ADR 0052 point 5), served by the user server in the <c>users</c> group beside <see cref="AccountRoutes"/>: <c>PUT /v1/users/{id}/name</c> now, and the email, the home, the
    /// preferences and the partner as they come. <b>The shared rules are here and in <see cref="MySQLAdminAccounts"/>'s locked read, so that every such route is made the same way:</b>
    /// <list type="bullet">
    /// <item>Scope <c>users:write</c>, rate class <see cref="RateClass.Write"/>, the audit line of <see cref="AdminOperations"/> (<c>op</c>, the account's id as <c>target</c>, <c>outcome</c>; never a name, an address or a value).</item>
    /// <item>Check order: a malformed id or body is <c>400</c> (nothing counted); then, in the one locked read that <c>PUT /v1/users/{id}/password</c> also takes, the account's existence (<c>404 user_not_found</c>), the takeover rule
    /// (<c>403 forbidden</c>, no scope named) and a soft-deleted account (<c>409 user_deleted</c>).</item>
    /// <item>A blocked account and an account with an in-world god level may be changed. The profile this process holds is dropped after a change (<see cref="UserProfileManager.ForgetProfile"/>). No token or session is ended.</item>
    /// <item>A database that cannot be reached is <c>503 unavailable</c> with nothing changed (<see cref="Run"/>).</item>
    /// <item>A <c>PUT</c> sets a state: repeating it answers <c>changed: false</c>, and an <c>Idempotency-Key</c> is not needed.</item>
    /// </list>
    /// </summary>
    public static class AccountChangeRoutes
    {
        public const string RenameOp = "user.rename";
        public const string RenameOverrideOp = "user.rename.override-reserved-name";

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private const string RenameBodyMessage = "Give firstName and, if wanted, lastName and allowReservedName.";

        /// <param name="users">The process's user data layer: the profile it holds is dropped after a change.</param>
        /// <param name="accounts">The locked read and the writes.</param>
        /// <param name="names">The look-alike policy a new name is checked by and whose keys it claims.</param>
        public static void Map(RouteGroupBuilder group, UserProfileManager users, MySQLAdminAccounts accounts, NameGuard names)
        {
            if (users == null)
                throw new ArgumentNullException(nameof(users));
            if (accounts == null)
                throw new ArgumentNullException(nameof(accounts));
            if (names == null)
                throw new ArgumentNullException(nameof(names));

            group.MapPut("/{id}/name", (string id, RenameAccountRequest body, HttpContext context, AdminOperations ops) => Rename(users, accounts, names, id, body, context, ops))
                .RequireScope(Scopes.UsersWrite)
                .WithName("renameAccount")
                .WithSummary("Renames an account: a first name and an optional last name as POST /v1/users takes them (1 to 32 characters each, NFC; a last name left out or empty is Resident; Resident in other letters is 400). The same name answers changed false; a change of case alone is stored with no look-alike or reserved check. A real rename is checked as a new name is: 409 name_taken (the column's collation), 409 name_unavailable (\"That name cannot be used.\": a look-alike of another account's name or a reserved pattern, one answer for both; allowReservedName lets a reserved pattern through and needs names:override, 403 without it). The old name's skeleton keys stay with the account. 409 user_online while the account is logged in (log it off first); 409 user_deleted for a soft-deleted account; 404 user_not_found; 403 when the account holds a scope the caller lacks. Ends no token. Region name lookups keep a cached copy with no fixed age bound; display names are fresh at once. Rate class write.")
                .Accepts<RenameAccountRequest>("application/json")
                .Produces<RenameAccountResult>(StatusCodes.Status200OK)
                .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict,
                    StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);
        }

        private static Task<IResult> Rename(UserProfileManager users, MySQLAdminAccounts accounts, NameGuard names, string id, RenameAccountRequest body, HttpContext context, AdminOperations ops)
        {
            if (!AccessRoutes.TryUserId(id, out Guid userId))
                return Task.FromResult<IResult>(AccessRoutes.BadUserId());
            if (body == null)
                return Task.FromResult<IResult>(OperationErrors.BadRequest(RenameBodyMessage));

            PrincipalDocument caller = context.Principal();

            // The override of a reserved name needs a scope of its own, and a request that asks for it without holding it is refused whatever the name and whether or not the account is there.
            if (body.AllowReservedName == true && !caller.HasScope(Scopes.NamesOverride))
            {
                AdminAudit.Write(caller, RenameOp, userId.ToString("D"), AuditOutcome.Refused);
                return Task.FromResult<IResult>(OperationErrors.Error(StatusCodes.Status403Forbidden, ApiError.Forbidden, "allowReservedName needs the " + Scopes.NamesOverride + " scope, so nothing was changed."));
            }

            // The names are read as a new account's are, and the answer says which field is wrong and what it must be, never the value.
            switch (AccountCreation.ReadNames(body.FirstName, body.LastName, out string firstName, out string lastName))
            {
                case AccountCreationOutcome.BadFirstName:
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("firstName must be " + AccountRules.MinNameLength + " to " + AccountRules.MaxNameLength + " letters, marks and digits of any script (no space, no dot, no colon)."));
                case AccountCreationOutcome.BadLastName:
                    return Task.FromResult<IResult>(OperationErrors.BadRequest("lastName must be " + AccountRules.MinNameLength + " to " + AccountRules.MaxNameLength + " letters, marks and digits of any script (no space, no colon), or left out for a single-name account."));
            }

            bool allowReserved = body.AllowReservedName == true;
            IReadOnlyList<string> held = AccessRoutes.Held(caller);
            return Run(users, context, ops, userId, RenameOp, () => accounts.Rename(userId, held, firstName, lastName, names, allowReserved), change =>
            {
                if (change.ReservedNameOverridden)
                    AdminAudit.Write(caller, RenameOverrideOp, userId.ToString("D"), AuditOutcome.Ok);
                return new RenameAccountResult(change.Changed, firstName, lastName, firstName + " " + lastName);
            });
        }

        /// <summary>
        /// The one path of an account change: counted in the write rate class and audited as <paramref name="op"/> by <see cref="AdminOperations.RunAsync"/>, <paramref name="change"/> run off the request's thread, every refusal of
        /// <see cref="AccountOutcome"/> one answer (<c>404</c>, <c>403</c> naming no scope, <c>409 user_deleted</c>, and the route's own conflicts), the profile this process holds dropped after a change, and a database that fails
        /// <c>503</c> with the exception's type in the log and nothing in the answer. <paramref name="answer"/> makes the success body from the change (and may write the route's own extra audit line).
        /// </summary>
        internal static async Task<IResult> Run(UserProfileManager users, HttpContext context, AdminOperations ops, Guid userId, string op, Func<AccountChange> change, Func<AccountChange, object> answer)
        {
            try
            {
                return await ops.RunAsync(context, new OperationSpec(op, userId.ToString("D"), RateClass.Write, Idempotent: false), null, async () =>
                {
                    AccountChange result = await Task.Run(change);
                    OperationOutcome refusal = Refusal(result.Outcome);
                    if (refusal != null)
                        return refusal;

                    // A copy of the profile this process keeps (a region's, or a user server with profile_cache_seconds) must not outlive the change.
                    if (result.Changed)
                        users.ForgetProfile(new UUID(userId));
                    return OperationOutcome.Ok(answer(result));
                });
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The type only: a data layer's message can quote its statement or its connection.
                m_log.ErrorFormat("[ADMIN API]: An account change ({0}) failed with {1}; nothing was changed.", op, e.GetType().FullName);
                return AuthRoutes.Unavailable();
            }
        }

        /// <summary>The answer to an outcome that is no success; null for <see cref="AccountOutcome.Done"/>.</summary>
        private static OperationOutcome Refusal(AccountOutcome outcome)
        {
            switch (outcome)
            {
                case AccountOutcome.Done:
                    return null;
                case AccountOutcome.NotFound:
                    return OperationOutcome.Refused(StatusCodes.Status404NotFound, ApiErrors.UserNotFound, "No account has that id.");
                case AccountOutcome.Escalation:
                    return OperationOutcome.Refused(StatusCodes.Status403Forbidden, ApiError.Forbidden, "The token does not hold every scope this account holds, so nothing was changed.");
                case AccountOutcome.Deleted:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.UserDeleted, "The account is deleted, so nothing was changed. Undo the delete first (set a password, then unblock).");
                case AccountOutcome.Online:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.UserOnline, "The account is logged in, so its name was not changed. Log it off first (POST /v1/users/{id}/logoff).");
                case AccountOutcome.NameTaken:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.NameTaken, "An account with that name exists already.");
                case AccountOutcome.NameUnavailable:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.NameUnavailable, "That name cannot be used.");
                default:
                    return OperationOutcome.Refused(StatusCodes.Status409Conflict, ApiErrors.InvalidRequest, "The change was refused, so nothing was changed.");
            }
        }
    }
}

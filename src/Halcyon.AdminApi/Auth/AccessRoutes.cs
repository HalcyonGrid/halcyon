using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using Halcyon.Security;
using LibreMetaverse;
using Halcyon.Framework;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Halcyon.Data.MySQL;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// The routes that say who may do what (ADR 0036 point 9): the role templates, an account's scopes and the
    /// holders of a scope. Three route groups, because the paths are three: <c>role-templates</c>, <c>users</c> (<c>/v1/users/{id}/scopes</c>)
    /// and <c>scopes</c>. Served wherever <c>POST /v1/auth/login</c> is (the accounts are there), by <see cref="Groups"/>.
    ///
    /// <para><b>No escalation, before any write.</b> Every write asks <see cref="AdminScopes.Escalates"/> (through the four rules of the
    /// framework) first and answers <c>403 forbidden</c> with nothing changed when the caller lacks a scope the request would grant or remove.
    /// What a caller <i>holds</i> is its token's scopes, plus <c>auth:login</c> for a login (<see cref="Held"/>). A removal goes through
    /// <see cref="MySQLAdminAccess.RemoveGuarded"/>, the one place that refuses to leave a scope with no holder (<c>409 last_holder</c>), and
    /// revokes the account's tokens once it has taken something away; a grant revokes nothing.</para>
    /// </summary>
    public static class AccessRoutes
    {
        public const string RoleTemplatesTag = "role-templates";
        public const string AccessTag = "access";

        /// <summary>The most holders one page lists.</summary>
        public const int MaxPage = 200;

        public const int DefaultPage = 50;

        private const string GrantNote = "A grant revokes nothing: tokens the account already has keep what they were issued with; it logs in again to use the new scopes.";
        private const string RemovalNote = "The account's tokens were revoked, service tokens it made included; it logs in again and gets what it still holds.";
        private const string RecordedNote = "The token store could not take the revocation just now. It is recorded and applied as soon as the store answers (seconds); until then the account's old tokens still work.";
        private const string FailedNote = "Revoking the account's tokens FAILED (this process's log says why): they are still valid. Revoke them by hand with POST /v1/tokens/revoke-all.";
        private const string NoStoreNote = "This process has no token store, so no token was revoked here: revoke the account's tokens with POST /v1/tokens/revoke-all on a process that has one.";

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>The three groups, for a process that serves <c>auth</c> (the user server).</summary>
        /// <param name="accounts">Looks an account up (<see cref="AdminAccounts.ReadFresh"/>): <c>404 user_not_found</c> when there is none.</param>
        /// <param name="access">The grants and the custom templates, in the core database.</param>
        /// <param name="alsoOnUsers">More routes for the <c>users</c> group, which is one path segment and so can be given to a server only once: the account routes
        /// (<see cref="AccountRoutes"/>) are mapped into this group by passing them here. Null: the access routes alone.</param>
        public static IReadOnlyList<AdminApiRouteGroup> Groups(AdminAccounts accounts, MySQLAdminAccess access, Action<RouteGroupBuilder> alsoOnUsers = null)
        {
            if (accounts == null)
                throw new ArgumentNullException(nameof(accounts));
            if (access == null)
                throw new ArgumentNullException(nameof(access));

            return new[] { TemplatesGroup(access), UsersGroup(accounts, access, alsoOnUsers), ScopesGroup(access) };
        }

        // ---- who holds what: the caller's side of the no-escalation rule ----

        /// <summary>
        /// The scopes the caller holds, for the no-escalation rule: its token's scopes, and <c>auth:login</c> for a login. <c>auth:login</c> is checked at
        /// login and never carried in a token, but a login token exists only because its account held it (removing it revokes the account's tokens), so a
        /// login holds it; a service token does not (no service token can), so it can neither apply a template that lists it nor grant it.
        /// </summary>
        internal static IReadOnlyList<string> Held(PrincipalDocument caller)
        {
            return caller.Kind == PrincipalKind.User ? caller.Scopes.Concat(new[] { Scopes.AuthLogin }).ToList() : caller.Scopes;
        }

        // ---- role templates ----

        private static AdminApiRouteGroup TemplatesGroup(MySQLAdminAccess access)
        {
            return new AdminApiRouteGroup("role-templates", group =>
            {
                group.WithTags(RoleTemplatesTag);

                group.MapGet("", (int? offset, int? limit) => ListTemplates(access, offset, limit))
                    .RequireScope(Scopes.AccessRead)
                    .WithName("listRoleTemplates")
                    .WithSummary("Role templates, a page at a time (limit 1 to 200, default 50; offset from 0): the built-in ones (their scopes as the code has them now), then the custom ones by name. A template is copied onto an account when applied; it is not a group.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/{name}", (string name) => GetTemplate(access, name))
                    .RequireScope(Scopes.AccessRead)
                    .WithName("getRoleTemplate")
                    .WithSummary("One role template.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapPut("/{name}", (string name, PutTemplateRequest body, HttpContext context) => PutTemplate(access, name, body, context))
                    .RequireScope(Scopes.AccessWrite)
                    .WithName("putRoleTemplate")
                    .WithSummary("Creates a custom role template or replaces its description and scopes. Changes no account and revokes no token. The caller must hold every scope of the old list and of the new one (403 otherwise). At most 100 custom templates (409 too_many_templates). No template can hold a scope granted one by one (400 scope_granted_one_by_one).")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status409Conflict,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/{name}", (string name, HttpContext context) => DeleteTemplate(access, name, context))
                    .RequireScope(Scopes.AccessWrite)
                    .WithName("deleteRoleTemplate")
                    .WithSummary("Deletes a custom role template. Changes no account and revokes no token. The caller must hold every scope on its list (403 otherwise). A built-in template cannot be deleted.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static async Task<Results<Ok<TemplateListResult>, JsonHttpResult<ApiError>>> ListTemplates(MySQLAdminAccess access, int? offset, int? limit)
        {
            int skip = offset ?? 0;
            int take = limit ?? DefaultPage;
            if (skip < 0 || take < 1 || take > MaxPage)
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, "offset must be 0 or more and limit from 1 to " + MaxPage + ".");

            // The built-ins come first, then the custom templates by name: one list, paged.
            IReadOnlyList<RoleTemplate> builtIns = AdminScopes.BuiltInTemplates;
            List<TemplateView> views = builtIns.Skip(skip).Take(take).Select(TemplateView.Of).ToList();
            int remaining = take - views.Count;
            IReadOnlyList<StoredRoleTemplate> stored = await Task.Run(() => access.Templates(Math.Max(0, skip - builtIns.Count), Math.Max(remaining, 0) + 1));
            views.AddRange(stored.Take(remaining).Select(t => TemplateView.Of(new RoleTemplate(t.Name, t.Description, t.Scopes, false))));
            return TypedResults.Ok(new TemplateListResult(views, skip, take, stored.Count > Math.Max(remaining, 0) ? skip + take : null));
        }

        private static async Task<Results<Ok<TemplateView>, JsonHttpResult<ApiError>>> GetTemplate(MySQLAdminAccess access, string name)
        {
            if (!AdminScopes.HasTemplateNameShape(name))
                return InvalidTemplateName();

            RoleTemplate template = await Task.Run(() => access.Resolve(name));
            return template == null ? TemplateNotFound() : TypedResults.Ok(TemplateView.Of(template));
        }

        private static async Task<Results<Ok<TemplateView>, Created<TemplateView>, JsonHttpResult<ApiError>>> PutTemplate(MySQLAdminAccess access, string name,
            PutTemplateRequest body, HttpContext context)
        {
            if (AdminScopes.IsBuiltIn(name))
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidTemplateName, "The built-in templates are in the code and cannot be changed.");
            if (!AdminScopes.IsValidCustomTemplateName(name))
                return InvalidTemplateName();

            string description = body?.Description ?? String.Empty;
            if (body == null || body.Scopes == null || description.Length > AdminScopes.MaxDescriptionLength || description.Any(char.IsControl))
            {
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest,
                    "Give scopes (a list) and, if wanted, a description of at most " + AdminScopes.MaxDescriptionLength + " characters with no control characters.");
            }

            string[] scopes = body.Scopes.Where(s => s != null).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray();
            if (body.Scopes.Any(s => s == null) || scopes.Length > AdminScopes.AccountGrantable.Count)
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, "Give each scope once, by name.");
            if (scopes.Any(s => !AdminScopes.CanBeHeld(s)))
                return UnknownScope();

            // A scope granted one by one is given to an account on purpose and is in no template (ADR 0052 point 3): a template that held it would hand it to everyone it is applied to.
            string oneByOne = scopes.FirstOrDefault(AdminScopes.IsGrantedOneByOne);
            if (oneByOne != null)
            {
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.ScopeGrantedOneByOne,
                    "The scope " + oneByOne + " is granted to an account one by one, so no template can hold it: leave it out and grant it to the account itself.");
            }

            PrincipalDocument caller = context.Principal();
            StoredRoleTemplate before = await Task.Run(() => access.Template(name));
            string op = before == null ? "access.template.create" : "access.template.replace";

            // Editing a template changes what the next applier grants, so the editor must hold every scope of the old list and of the new one: a lower-privileged
            // editor cannot steer a higher-privileged applier, nor strip a template it could not use (ADR 0036, second amendment).
            IReadOnlyList<string> lacking = AdminScopes.EscalationByEditingTemplate(Held(caller), before?.Scopes, scopes);
            if (lacking.Count > 0)
                return Refused(caller, op, null, lacking, name, "the template lists scopes the caller does not hold");

            try
            {
                await Task.Run(() => access.PutTemplate(name, description, scopes));
            }
            catch (TooManyTemplatesException)
            {
                return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.TooManyTemplates,
                    "There are already " + MySQLAdminAccess.MaxCustomTemplates + " custom templates: delete one first.");
            }

            // A template's description is not logged (free text); its name and scopes are made of safe characters.
            Audit(caller, op, null, String.Join(",", scopes), name, "stored");
            TemplateView view = new TemplateView(name, description, scopes, false);
            return before == null
                ? TypedResults.Created("/" + AdminApiServer.Version + "/role-templates/" + name, view)
                : TypedResults.Ok(view);
        }

        private static async Task<Results<Ok<TemplateDeletedResult>, JsonHttpResult<ApiError>>> DeleteTemplate(MySQLAdminAccess access, string name, HttpContext context)
        {
            if (AdminScopes.IsBuiltIn(name))
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidTemplateName, "The built-in templates are in the code and cannot be deleted.");
            if (!AdminScopes.HasTemplateNameShape(name))
                return InvalidTemplateName();

            PrincipalDocument caller = context.Principal();
            StoredRoleTemplate before = await Task.Run(() => access.Template(name));
            if (before == null)
                return TemplateNotFound();

            IReadOnlyList<string> lacking = AdminScopes.EscalationByDeletingTemplate(Held(caller), before.Scopes);
            if (lacking.Count > 0)
                return Refused(caller, "access.template.delete", null, lacking, name, "the template lists scopes the caller does not hold");

            if (!await Task.Run(() => access.DeleteTemplate(name)))
                return TemplateNotFound();

            Audit(caller, "access.template.delete", null, null, name, "deleted");
            return TypedResults.Ok(new TemplateDeletedResult(name, true));
        }

        // ---- an account's scopes ----

        private static AdminApiRouteGroup UsersGroup(AdminAccounts accounts, MySQLAdminAccess access, Action<RouteGroupBuilder> alsoOnUsers)
        {
            return new AdminApiRouteGroup("users", users =>
            {
                // The account routes share the path segment but not the tag: each gets a nested group of its own.
                alsoOnUsers?.Invoke(users.MapGroup(String.Empty));

                RouteGroupBuilder group = users.MapGroup(String.Empty);
                group.WithTags(AccessTag);

                group.MapGet("/{id}/scopes", (string id) => AccountScopes(accounts, access, id))
                    .RequireScope(Scopes.AccessRead)
                    .WithName("getAccountScopes")
                    .WithSummary("The scopes an account holds, each with when it was granted, by whom and through which template (for people to read: nothing decides by it).")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/{id}/scopes:apply", (string id, ApplyTemplateRequest body, HttpContext context) => Apply(accounts, access, id, body, context))
                    .RequireScope(Scopes.AccessWrite)
                    .WithName("applyRoleTemplate")
                    .WithSummary("Applies a role template: grants the account each scope on its list that it does not hold. Refused whole (403) when the caller lacks any scope on the template's list. Safe to repeat.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapPut("/{id}/scopes/{scope}", (string id, string scope, HttpContext context) => Grant(accounts, access, id, scope, context))
                    .RequireScope(Scopes.AccessWrite)
                    .WithName("grantScope")
                    .WithSummary("Grants one scope the caller holds. Idempotent. Revokes nothing: the account logs in again to use it.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/{id}/scopes/{scope}", (string id, string scope, HttpContext context) => Remove(accounts, access, id, scope, context))
                    .RequireScope(Scopes.AccessWrite)
                    .WithName("removeScope")
                    .WithSummary("Removes one scope the caller holds, and revokes the account's tokens. 409 last_holder when no other account would hold the scope.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/{id}/scopes", (string id, HttpContext context) => RemoveAll(accounts, access, id, context))
                    .RequireScope(Scopes.AccessWrite)
                    .WithName("removeAllScopes")
                    .WithSummary("Removes every scope of the account, and revokes its tokens; refused whole (403) when the account holds a scope the caller lacks, 409 last_holder when that would leave a scope with no holder.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);
            });
        }

        internal static bool TryUserId(string id, out Guid userId)
        {
            return Guid.TryParse(id, out userId) && userId != Guid.Empty;
        }

        internal static JsonHttpResult<ApiError> BadUserId()
        {
            return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, "The id must be an account's id.");
        }

        /// <summary>The account, as storage has it now, or null.</summary>
        private static async Task<UserProfileData> Account(AdminAccounts accounts, Guid userId)
        {
            return await Task.Run(() => accounts.ReadFresh(new UUID(userId)));
        }

        private static async Task<Results<Ok<AccountScopesResult>, JsonHttpResult<ApiError>>> AccountScopes(AdminAccounts accounts, MySQLAdminAccess access, string id)
        {
            if (!TryUserId(id, out Guid userId))
                return BadUserId();

            UserProfileData account = await Account(accounts, userId);
            if (account == null)
                return UserNotFound();

            IReadOnlyList<ScopeGrant> grants = await Task.Run(() => access.GrantsOf(userId));
            return TypedResults.Ok(new AccountScopesResult(userId, account.Name, grants.Select(GrantView.Of).ToList()));
        }

        private static async Task<Results<Ok<ApplyResult>, JsonHttpResult<ApiError>>> Apply(AdminAccounts accounts, MySQLAdminAccess access, string id,
            ApplyTemplateRequest body, HttpContext context)
        {
            if (!TryUserId(id, out Guid userId))
                return BadUserId();
            if (body == null || !AdminScopes.HasTemplateNameShape(body.Template))
                return InvalidTemplateName();

            PrincipalDocument caller = context.Principal();

            // One read of the template, used for the check and for the grant: a template replaced in between cannot give more than was checked.
            RoleTemplate template = await Task.Run(() => access.Resolve(body.Template));
            if (template == null)
                return TemplateNotFound();

            // Every scope on the template's list, not only the ones the account lacks (what it already holds is no business of the caller's).
            IReadOnlyList<string> lacking = AdminScopes.EscalationByApplying(Held(caller), template);
            if (lacking.Count > 0)
                return Refused(caller, "access.grant", userId, lacking, template.Name, "the template lists scopes the caller does not hold");

            if (await Account(accounts, userId) == null)
                return UserNotFound();

            ApplyPlan plan = AdminScopes.PlanApply(await Task.Run(() => access.GrantsOf(userId).Select(g => g.Scope).ToList()), template);
            (IReadOnlyList<string> granted, IReadOnlyList<string> alreadyHeld) result;
            try
            {
                result = await Task.Run(() => access.Grant(userId, plan.ToGrant, caller.UserId, template.Name));
            }
            catch (NoSuchAccountException)
            {
                return UserNotFound();
            }
            catch (ArgumentException)
            {
                return UnknownScope();
            }

            foreach (string scope in result.granted)
                Audit(caller, "access.grant", userId, scope, template.Name, "granted");
            foreach (string scope in plan.Skipped)
                Audit(caller, "access.grant", userId, scope, template.Name, "skipped: " + AdminScopes.SkipReason(scope));
            return TypedResults.Ok(new ApplyResult(userId, template.Name, result.granted, result.alreadyHeld.Concat(plan.AlreadyHeld).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToList(),
                plan.Skipped, GrantNote));
        }

        private static async Task<Results<Ok<ScopeChangeResult>, JsonHttpResult<ApiError>>> Grant(AdminAccounts accounts, MySQLAdminAccess access, string id, string scope,
            HttpContext context)
        {
            if (!TryUserId(id, out Guid userId))
                return BadUserId();
            if (!AdminScopes.CanBeHeld(scope))
                return UnknownScope();

            PrincipalDocument caller = context.Principal();
            IReadOnlyList<string> lacking = AdminScopes.EscalationByGranting(Held(caller), scope);
            if (lacking.Count > 0)
                return Refused(caller, "access.grant", userId, lacking, null, "the caller does not hold the scope");

            if (await Account(accounts, userId) == null)
                return UserNotFound();

            (IReadOnlyList<string> Granted, IReadOnlyList<string> AlreadyHeld) result;
            try
            {
                result = await Task.Run(() => access.Grant(userId, new[] { scope }, caller.UserId, null));
            }
            catch (NoSuchAccountException)
            {
                return UserNotFound();
            }
            catch (ArgumentException)
            {
                return UnknownScope();
            }

            bool changed = result.Granted.Count > 0;
            if (changed)
                Audit(caller, "access.grant", userId, scope, null, "granted");
            return TypedResults.Ok(new ScopeChangeResult(userId, scope, changed, false, "not_needed", GrantNote));
        }

        private static async Task<Results<Ok<ScopeChangeResult>, JsonHttpResult<ApiError>>> Remove(AdminAccounts accounts, MySQLAdminAccess access, string id, string scope,
            HttpContext context)
        {
            if (!TryUserId(id, out Guid userId))
                return BadUserId();
            if (!AdminScopes.CanBeRemoved(scope))
                return UnknownScope();

            // A removed console scope's name (a stray row an old binary wrote during a rolling upgrade) can be cleared by name: the row grants nothing, so removing it escalates nothing and
            // the caller needs no more than access:write. Every other scope is checked as before.
            PrincipalDocument caller = context.Principal();
            IReadOnlyList<string> lacking = AdminScopes.IsRemoved(scope) ? Array.Empty<string>() : AdminScopes.EscalationByRemoving(Held(caller), scope);
            if (lacking.Count > 0)
                return Refused(caller, "access.remove", userId, lacking, null, "the caller does not hold the scope");

            if (await Account(accounts, userId) == null)
                return UserNotFound();

            GuardedRemoval removal = await GuardedRemove(access, userId, new[] { scope });
            if (removal == null)
                return UnknownScope();
            if (removal.LastHolderOf != null)
                return LastHolder(caller, userId, removal.LastHolderOf);

            bool changed = removal.Removed.Count > 0;
            if (changed)
                Audit(caller, "access.remove", userId, scope, null, "removed");
            (bool revoked, string revocation, string note) = Revoke(userId, removal);
            return TypedResults.Ok(new ScopeChangeResult(userId, scope, changed, revoked, revocation, note));
        }

        private static async Task<Results<Ok<ScopesRemovedResult>, JsonHttpResult<ApiError>>> RemoveAll(AdminAccounts accounts, MySQLAdminAccess access, string id, HttpContext context)
        {
            if (!TryUserId(id, out Guid userId))
                return BadUserId();

            PrincipalDocument caller = context.Principal();
            if (await Account(accounts, userId) == null)
                return UserNotFound();

            // What the account holds, read once: the scopes checked are exactly the scopes removed (a scope granted in between stays, and is not a
            // scope the caller was shown). A stored name an account may not hold and that was never a scope (a stray row) grants nothing and is left for hc-database; the name of a removed
            // console scope goes with the rest (it grants nothing either, and needs no scope of the caller's: only the scopes an account may hold are checked against the caller).
            string[] stored = await Task.Run(() => access.GrantsOf(userId).Select(g => g.Scope).Where(AdminScopes.CanBeRemoved).ToArray());
            string[] held = stored.Where(AdminScopes.CanBeHeld).ToArray();
            IReadOnlyList<string> lacking = AdminScopes.EscalationByRemovingAll(Held(caller), held);
            if (lacking.Count > 0)
                return Refused(caller, "access.remove", userId, lacking, null, "the account holds scopes the caller does not");

            GuardedRemoval removal = await GuardedRemove(access, userId, stored);
            if (removal == null)
                return UnknownScope();
            if (removal.LastHolderOf != null)
                return LastHolder(caller, userId, removal.LastHolderOf);

            foreach (string scope in removal.Removed)
                Audit(caller, "access.remove", userId, scope, null, "removed");
            (bool revoked, string revocation, string note) = Revoke(userId, removal);
            return TypedResults.Ok(new ScopesRemovedResult(userId, removal.Removed, revoked, revocation, note));
        }

        /// <summary>The guarded removal, or null when a scope was refused for its spelling (never for these callers: they check <see cref="AdminScopes.CanBeHeld"/> first).</summary>
        private static async Task<GuardedRemoval> GuardedRemove(MySQLAdminAccess access, Guid userId, string[] scopes)
        {
            try
            {
                return await Task.Run(() => access.RemoveGuarded(userId, scopes));
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary>Removing access ends the account's tokens (the service tokens it made included), in every process, through the permission-change hook; never by patching a token.</summary>
        /// <summary>
        /// Revokes after a removal that took something away, and says only what is true: <c>revoked</c> is true when the marker is in the token store;
        /// <c>recorded</c> when the store was away (applied by retry within seconds); <c>failed</c> when the invalidator itself failed (the log says why);
        /// <c>no_store</c> when this process has none; <c>not_needed</c> when nothing was removed.
        /// </summary>
        private static (bool Revoked, string Revocation, string Note) Revoke(Guid userId, GuardedRemoval removal)
        {
            if (removal.Removed.Count == 0)
                return (false, "not_needed", null);

            switch (PrincipalInvalidation.User(new UUID(userId), "access removed"))
            {
                case RevocationOutcome.Applied: return (true, "applied", RemovalNote);
                case RevocationOutcome.Recorded: return (false, "recorded", RecordedNote);
                case RevocationOutcome.NoStore: return (false, "no_store", NoStoreNote);
                default: return (false, "failed", FailedNote);
            }
        }

        // ---- who holds a scope ----

        private static AdminApiRouteGroup ScopesGroup(MySQLAdminAccess access)
        {
            return new AdminApiRouteGroup("scopes", group =>
            {
                group.WithTags(AccessTag);

                group.MapGet("/{scope}/holders", (string scope, int? offset, int? limit) => Holders(access, scope, offset, limit))
                    .RequireScope(Scopes.AccessRead)
                    .WithName("getScopeHolders")
                    .WithSummary("The accounts that hold a scope, by account id, one page (limit 1 to 200, default 50; offset from 0). counts is false for a blocked or missing account, which is not a holder for last_holder.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static async Task<Results<Ok<HoldersResult>, JsonHttpResult<ApiError>>> Holders(MySQLAdminAccess access, string scope, int? offset, int? limit)
        {
            if (!AdminScopes.CanBeHeld(scope))
                return UnknownScope();

            int skip = offset ?? 0;
            int take = limit ?? DefaultPage;
            if (skip < 0 || take < 1 || take > MaxPage)
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, "offset must be 0 or more and limit from 1 to " + MaxPage + ".");

            // One more than the page, to know whether there is a next one.
            IReadOnlyList<ScopeHolder> rows = await Task.Run(() => access.HoldersOf(scope, skip, take + 1));
            return TypedResults.Ok(new HoldersResult(scope, skip, take, rows.Take(take).Select(HolderView.Of).ToList(), rows.Count > take ? skip + take : null));
        }

        // ---- answers and the audit line ----

        private static JsonHttpResult<ApiError> InvalidTemplateName()
        {
            return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidTemplateName,
                "A template's name is 2 to 32 lower-case letters, digits and dashes, and not the name of a built-in template.");
        }

        private static JsonHttpResult<ApiError> TemplateNotFound()
        {
            return AuthRoutes.Error(StatusCodes.Status404NotFound, ApiErrors.TemplateNotFound, "There is no role template with that name.");
        }

        private static JsonHttpResult<ApiError> UnknownScope()
        {
            return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.UnknownScope,
                "That is not a scope an account may hold, or it is not spelled exactly: " + String.Join(", ", AdminScopes.AccountGrantable) + ".");
        }

        internal static JsonHttpResult<ApiError> UserNotFound()
        {
            return AuthRoutes.Error(StatusCodes.Status404NotFound, ApiErrors.UserNotFound, "There is no account with that id.");
        }

        /// <summary>The caller lacks a scope the request would grant or remove: <c>403 forbidden</c>, nothing changed, and none of the scopes named in the answer.</summary>
        private static JsonHttpResult<ApiError> Refused(PrincipalDocument caller, string op, Guid? target, IReadOnlyList<string> lacking, string via, string why)
        {
            // The scopes are the caller's own business and safe to log (a fixed character set); the answer does not repeat them.
            Audit(caller, op, target, String.Join(",", lacking), via, "refused: " + why);
            return AuthRoutes.Error(StatusCodes.Status403Forbidden, ApiError.Forbidden,
                "The token does not hold every scope this would grant or remove (or, for a template, every scope it lists now or would list), so nothing was changed.");
        }

        private static JsonHttpResult<ApiError> LastHolder(PrincipalDocument caller, Guid target, string scope)
        {
            Audit(caller, "access.remove", target, scope, null, "refused: last holder");
            return AuthRoutes.Error(StatusCodes.Status409Conflict, ApiErrors.LastHolder,
                "No other account that can log in holds " + scope + ", and a scope must keep a holder, so nothing was removed. Grant it to another account first.");
        }

        /// <summary>
        /// One line per change, in the form ADR 0019 fixed and the server-side tool writes (<c>user database token - kind database op ...</c>): who
        /// (the token's user, its identifier and kind, never the token), what, to whom, which scope, through which template. A scope, a template's name
        /// and an id are safe to log; a template's description and an account's name are not written.
        /// </summary>
        private static void Audit(PrincipalDocument caller, string op, Guid? target, string scope, string via, string outcome)
        {
            m_log.Info(AuditLine(caller, op, target, scope, via, outcome));
        }

        /// <summary>
        /// The audit line. A scope or template name that came from stored data (a template row, a grant row) is written only if it has the shape of one
        /// (<see cref="AdminScopes.LooksLikeAScope"/>, <see cref="AdminScopes.HasTemplateNameShape"/>), as the login does: a row can hold anything, a newline included,
        /// and must not forge a line. <paramref name="scope"/> may be a comma-separated list.
        /// </summary>
        internal static string AuditLine(PrincipalDocument caller, string op, Guid? target, string scope, string via, string outcome)
        {
            string scopes = String.IsNullOrEmpty(scope) ? "-" : String.Join(",", scope.Split(',').Select(s => AdminScopes.LooksLikeAScope(s) ? s : "(not a scope name)"));
            string template = String.IsNullOrEmpty(via) ? "-" : AdminScopes.HasTemplateNameShape(via) ? via : "(not a template name)";
            return String.Format("[ADMIN API]: user {0} token {1} kind {2} op {3} target {4} scope {5} via {6} outcome {7}",
                caller.UserId.ToString("D"), caller.TokenId, caller.Kind.ToString().ToLowerInvariant(), op,
                target == null ? "-" : target.Value.ToString("D"), scopes, template, outcome);
        }
    }
}

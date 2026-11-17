using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Security;
using OpenSim.Data.MySQL;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>The body of <c>PUT /v1/role-templates/{name}</c>: what the template is for, and the scopes it copies onto an account when applied.</summary>
    public sealed record PutTemplateRequest(string Description, IReadOnlyList<string> Scopes);

    /// <summary>The body of <c>POST /v1/users/{id}/scopes:apply</c>: the name of the template to apply.</summary>
    public sealed record ApplyTemplateRequest(string Template);

    /// <summary>A role template as the API shows it. A built-in's scopes are the code's now; a custom one's are as stored (a scope the code no longer knows is shown, and skipped when applied).</summary>
    public sealed record TemplateView(string Name, string Description, IReadOnlyList<string> Scopes, bool BuiltIn)
    {
        public static TemplateView Of(RoleTemplate template)
        {
            return new TemplateView(template.Name, template.Description, template.Scopes.OrderBy(s => s, StringComparer.Ordinal).ToList(), template.BuiltIn);
        }
    }

    /// <summary>The answer of <c>GET /v1/role-templates</c>, one page: the built-in templates, then the custom ones by name. <see cref="Next"/> is the next offset, or null at the end.</summary>
    public sealed record TemplateListResult(IReadOnlyList<TemplateView> Templates, int Offset, int Limit, int? Next);

    /// <summary>The answer of <c>DELETE /v1/role-templates/{name}</c>. Deleting a template changes no account.</summary>
    public sealed record TemplateDeletedResult(string Name, bool Deleted);

    /// <summary>One scope an account was granted. <see cref="Via"/> names the template it came from, for people to read; nothing decides by it.</summary>
    public sealed record GrantView(string Scope, DateTimeOffset Granted, Guid GrantedBy, string Via)
    {
        public static GrantView Of(ScopeGrant grant)
        {
            return new GrantView(grant.Scope, new DateTimeOffset(DateTime.SpecifyKind(grant.GrantedUtc, DateTimeKind.Utc)), grant.GrantedBy, grant.Via);
        }
    }

    /// <summary>The answer of <c>GET /v1/users/{id}/scopes</c>: what the account holds now, by scope (a stored name the code does not know is shown as it is).</summary>
    public sealed record AccountScopesResult(Guid UserId, string UserName, IReadOnlyList<GrantView> Scopes);

    /// <summary>
    /// The answer of <c>POST /v1/users/{id}/scopes:apply</c>: what was granted, what the account already held, and what the template lists that an account may
    /// not hold (skipped). <see cref="Note"/> says what a grant does to tokens: nothing.
    /// </summary>
    public sealed record ApplyResult(Guid UserId, string Template, IReadOnlyList<string> Granted, IReadOnlyList<string> AlreadyHeld, IReadOnlyList<string> Skipped, string Note);

    /// <summary>
    /// The answer of a grant or removal of one scope: <see cref="Changed"/> is false when the account already held it (a grant) or did not hold it (a removal).
    /// <see cref="Revoked"/> is true only when the account's tokens were really revoked (the marker is in the token store); <see cref="Revocation"/> says what
    /// happened: <c>applied</c>, <c>recorded</c> (the store was away; retried within seconds, the old tokens work until then), <c>failed</c>, <c>no_store</c> or <c>not_needed</c>.
    /// </summary>
    public sealed record ScopeChangeResult(Guid UserId, string Scope, bool Changed, bool Revoked, string Revocation, string Note);

    /// <summary>The answer of <c>DELETE /v1/users/{id}/scopes</c>: the scopes removed (none: nothing was held that could be removed).</summary>
    public sealed record ScopesRemovedResult(Guid UserId, IReadOnlyList<string> Removed, bool Revoked, string Revocation, string Note);

    /// <summary>One holder of a scope. <see cref="Counts"/> is false for an account that is blocked, no longer exists or cannot log in (does not hold <c>auth:login</c>): it holds the row but is not a holder for <c>last_holder</c>.</summary>
    public sealed record HolderView(Guid UserId, DateTimeOffset Granted, Guid GrantedBy, string Via, bool Counts)
    {
        public static HolderView Of(ScopeHolder holder)
        {
            return new HolderView(holder.UserId, new DateTimeOffset(DateTime.SpecifyKind(holder.GrantedUtc, DateTimeKind.Utc)), holder.GrantedBy, holder.Via, holder.Counts);
        }
    }

    /// <summary>The answer of <c>GET /v1/scopes/{scope}/holders</c>, one page, by account id. <see cref="Next"/> is the offset of the next page, or null at the end.</summary>
    public sealed record HoldersResult(string Scope, int Offset, int Limit, IReadOnlyList<HolderView> Holders, int? Next);
}

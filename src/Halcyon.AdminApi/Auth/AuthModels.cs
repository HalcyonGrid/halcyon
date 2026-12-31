using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.AdminApi.Tokens;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// The body of <c>POST /v1/auth/login</c>: an avatar's name (<c>First Last</c>) and password, and, for an account with a second factor, <c>code</c> (a code from the authenticator app, or a recovery code). The code is
    /// optional: an account without a second factor ignores it.
    /// </summary>
    public sealed record LoginRequest(string Name, string Password, string Code = null);

    /// <summary>The body of <c>POST /v1/tokens</c>: what the service token is for, what it may do, and when it ends (none: when revoked).</summary>
    public sealed record CreateTokenRequest(string Label, IReadOnlyList<string> Scopes, DateTimeOffset? ExpiresAt);

    /// <summary>A token as the API shows it: everything its principal holds, and never the token or its hash.</summary>
    public sealed record TokenView(
        string TokenId,
        string Kind,
        Guid UserId,
        string UserName,
        IReadOnlyList<string> Scopes,
        IReadOnlyList<EstateRole> EstateRoles,
        DateTimeOffset IssuedAt,
        DateTimeOffset? ExpiresAt,
        int? IdleTimeoutSeconds,
        string Label,
        string Origin,
        DateTimeOffset? LastUsedAt)
    {
        public static TokenView Of(PrincipalDocument principal, DateTimeOffset? lastUsedAt = null)
        {
            return new TokenView(
                principal.TokenId,
                principal.Kind.ToString().ToLowerInvariant(),
                principal.UserId,
                principal.UserName,
                principal.Scopes,
                principal.EstateRoles,
                principal.IssuedAt,
                principal.ExpiresAt,
                principal.IdleTimeout == null ? null : (int)principal.IdleTimeout.Value.TotalSeconds,
                principal.Label,
                principal.Origin,
                lastUsedAt);
        }
    }

    /// <summary>
    /// What <c>GET /v1/auth/whoami</c> shows: for a login or a service token everything <see cref="TokenView"/> shows (a member that is null is left out); for a <b>region token</b> only what it is and
    /// what it may read, <b>and nothing of the administrator who made it</b> (no user id, no name, no label, no origin, no estate roles): its identifier (not a credential), kind, scope, port, and times.
    /// </summary>
    public sealed record WhoAmIView(
        string TokenId,
        string Kind,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? UserId,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string UserName,
        IReadOnlyList<string> Scopes,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<EstateRole> EstateRoles,
        DateTimeOffset IssuedAt,
        DateTimeOffset? ExpiresAt,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? IdleTimeoutSeconds,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Label,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string Origin,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? RegionPort)
    {
        public static WhoAmIView Of(PrincipalDocument principal)
        {
            string kind = principal.Kind.ToString().ToLowerInvariant();
            if (principal.Kind == PrincipalKind.Region)
                return new WhoAmIView(principal.TokenId, kind, null, null, principal.Scopes, null, principal.IssuedAt, principal.ExpiresAt, null, null, null, principal.RegionPort);

            return new WhoAmIView(principal.TokenId, kind, principal.UserId, principal.UserName, principal.Scopes, principal.EstateRoles, principal.IssuedAt, principal.ExpiresAt,
                principal.IdleTimeout == null ? null : (int)principal.IdleTimeout.Value.TotalSeconds, principal.Label, principal.Origin, null);
        }
    }

    /// <summary>A token just issued (login, or a new service token): the token itself, shown this once, and what it holds.</summary>
    public sealed record NewTokenResult(string Token, string TokenType, TokenView Details)
    {
        public static NewTokenResult Of(IssuedToken issued)
        {
            return new NewTokenResult(issued.Token, BearerHandler.SchemeName, TokenView.Of(issued.Principal));
        }

        /// <summary>Leaves the token out, so logging this does not leak it.</summary>
        public override string ToString()
        {
            return "NewTokenResult(" + Details.TokenId + ")";
        }
    }

    /// <summary>The answer of <c>GET /v1/tokens</c>: a user's live tokens, oldest first, best effort.</summary>
    public sealed record TokenListResult(Guid UserId, IReadOnlyList<TokenView> Tokens);

    /// <summary>The answer of a revocation of one token (<c>DELETE /v1/tokens/{id}</c>, <c>POST /v1/auth/logout</c>).</summary>
    public sealed record RevokeResult(string TokenId, bool Revoked);

    /// <summary>The answer of <c>POST /v1/tokens/revoke-all</c>: every token of the user issued before this moment is refused.</summary>
    public sealed record RevokeAllResult(Guid UserId, DateTimeOffset NotValidBefore);

    internal static class ApiErrors
    {
        public const string InvalidCredentials = "invalid_credentials";

        /// <summary>The password was right and the account has a second factor, and <c>code</c> was missing or wrong (<c>POST /v1/auth/login</c>, ADR 0051 decision 14).</summary>
        public const string SecondFactorRequired = "second_factor_required";
        public const string InvalidRequest = "invalid_request";
        public const string ScopeNotHeld = "scope_not_held";

        // Access routes (ADR 0036).
        public const string TemplateNotFound = "template_not_found";
        public const string InvalidTemplateName = "invalid_template_name";
        public const string UnknownScope = "unknown_scope";

        /// <summary>A role template that lists a scope granted one by one (<c>400</c>, ADR 0052 point 3): no template can hold it.</summary>
        public const string ScopeGrantedOneByOne = "scope_granted_one_by_one";
        public const string LastHolder = "last_holder";
        public const string UserNotFound = "user_not_found";
        public const string TooManyTemplates = "too_many_templates";

        // Account routes.
        public const string NameTaken = "name_taken";

        /// <summary>The name looks like another of its set or matches a reserved pattern: one code and one message for both, that names neither the rule, the pattern nor the name that matched.</summary>
        public const string NameUnavailable = "name_unavailable";

        /// <summary>An account change on a soft-deleted account (<c>409</c>, ADR 0052 point 5): undo the delete first.</summary>
        public const string UserDeleted = "user_deleted";

        /// <summary>A partnership of an account that has a partner other than the one asked for (<c>409</c>, ADR 0052 point 5): the answer names neither account.</summary>
        public const string PartnerTaken = "partner_taken";

        /// <summary>An email change that cannot carry a website's block, on an account whose only password is a legacy hash (<c>409</c>, ADR 0052 point 5): the change would lose the password.</summary>
        public const string PasswordWouldBeLost = "password_would_be_lost";

        /// <summary>A rename of an account that is logged in (<c>409</c>, ADR 0052 point 5): log it off first.</summary>
        public const string UserOnline = "user_online";

        // The names routes.
        public const string PatternExists = "pattern_exists";
        public const string PatternListFull = "pattern_list_full";
        public const string PatternNotFound = "pattern_not_found";
        public const string KeyNotFound = "key_not_found";
        public const string PasswordRequired = "password_required";

        // The sign-up invitation codes.
        public const string InviteNotFound = "invite_not_found";
        public const string InviteEnded = "invite_ended";
        public const string InviteUsable = "invite_usable";
        public const string ApplicationNotFound = "application_not_found";
        public const string ApplicationDecided = "application_decided";

        // Region definition routes. name_taken is shared with the account routes.
        public const string RegionNotFound = "region_not_found";
        public const string RegionExists = "region_exists";
        public const string LocationTaken = "location_taken";
        public const string PortTaken = "port_taken";
        public const string OwnerRequired = "owner_required";
        public const string DefinitionInvalid = "definition_invalid";
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// What a route of a group allows (ADR 0019; brief 10 stage 3 item 3): one named scope, any valid token, or no token.
    /// Every route of a group must declare one; <see cref="AdminApiServer"/> refuses to start otherwise, so a route that
    /// forgets cannot be reached by anyone with a token of any kind (deny by default).
    /// </summary>
    public sealed class AccessRule
    {
        private AccessRule(string scope, bool anonymous, IReadOnlyList<string> anyOf = null)
        {
            Scope = scope;
            Anonymous = anonymous;
            AnyOf = anyOf ?? (scope == null ? Array.Empty<string>() : new[] { scope });
        }

        /// <summary>The scope the route needs; null for any valid token, for none, or when any of several will do (<see cref="AnyOf"/>).</summary>
        public string Scope { get; }

        /// <summary>The scopes of which a token needs one: just <see cref="Scope"/> for most routes, empty for a route that takes any token or none.</summary>
        public IReadOnlyList<string> AnyOf { get; }

        /// <summary>No token needed (logging in).</summary>
        public bool Anonymous { get; }

        internal static AccessRule ForScope(string scope)
        {
            return new AccessRule(scope, false);
        }

        internal static AccessRule ForAnyScope(IReadOnlyList<string> scopes)
        {
            return new AccessRule(null, false, scopes);
        }

        internal static readonly AccessRule AnyToken = new AccessRule(null, false);

        internal static readonly AccessRule NoToken = new AccessRule(null, true);

        public override string ToString()
        {
            return Anonymous ? "no token" : AnyOf.Count > 1 ? "scope " + String.Join(" or ", AnyOf) : Scope == null ? "any token" : "scope " + Scope;
        }
    }

    /// <summary>The access rules a route declares, and the policies behind them.</summary>
    public static class AccessRules
    {
        /// <summary>The policy every route of a group carries at least: a valid token.</summary>
        public const string AnyTokenPolicy = "token";

        public static string PolicyFor(string scope)
        {
            return "scope:" + scope;
        }

        /// <summary>The route needs a valid token that holds <paramref name="scope"/>.</summary>
        public static TBuilder RequireScope<TBuilder>(this TBuilder route, string scope) where TBuilder : IEndpointConventionBuilder
        {
            if (!Scopes.IsKnown(scope))
                throw new ArgumentException("\"" + scope + "\" is not a scope of ADR 0019.", nameof(scope));
            return route.RequireAuthorization(PolicyFor(scope)).WithMetadata(AccessRule.ForScope(scope));
        }

        /// <summary>
        /// The route needs a valid token that holds <b>at least one</b> of <paramref name="scopes"/> (two or more): a reader of every region's definition, and a region process
        /// reading its own. The route itself must then decide what each of them may see (the one scope a route names is not enough here).
        /// </summary>
        public static TBuilder RequireAnyScope<TBuilder>(this TBuilder route, params string[] scopes) where TBuilder : IEndpointConventionBuilder
        {
            if (scopes == null || scopes.Length < 2)
                throw new ArgumentException("Name two or more scopes; for one, use RequireScope.", nameof(scopes));
            foreach (string scope in scopes)
            {
                if (!Scopes.IsKnown(scope))
                    throw new ArgumentException("\"" + scope + "\" is not a scope of ADR 0019.", nameof(scopes));
            }

            string[] copy = (string[])scopes.Clone();
            AuthorizationPolicy policy = new AuthorizationPolicyBuilder(BearerHandler.SchemeName)
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.User.Claims.Any(c => c.Type == BearerHandler.ScopeClaim && copy.Contains(c.Value, StringComparer.Ordinal)))
                .Build();
            return route.RequireAuthorization(policy).WithMetadata(AccessRule.ForAnyScope(copy));
        }

        /// <summary>The route needs a valid token of any scope (who am I, log out).</summary>
        public static TBuilder RequireToken<TBuilder>(this TBuilder route) where TBuilder : IEndpointConventionBuilder
        {
            return route.RequireAuthorization(AnyTokenPolicy).WithMetadata(AccessRule.AnyToken);
        }

        /// <summary>The route takes no token (logging in).</summary>
        public static TBuilder AllowWithoutToken<TBuilder>(this TBuilder route) where TBuilder : IEndpointConventionBuilder
        {
            return route.AllowAnonymous().WithMetadata(AccessRule.NoToken);
        }

        internal static void AddPolicies(AuthorizationOptions options)
        {
            options.AddPolicy(AnyTokenPolicy, policy => policy.AddAuthenticationSchemes(BearerHandler.SchemeName).RequireAuthenticatedUser());
            foreach (string scope in Scopes.All)
            {
                options.AddPolicy(PolicyFor(scope), policy => policy
                    .AddAuthenticationSchemes(BearerHandler.SchemeName)
                    .RequireAuthenticatedUser()
                    .RequireClaim(BearerHandler.ScopeClaim, scope));
            }
        }

        /// <summary>The principal of the token the request was authenticated with; null on a route that takes no token.</summary>
        public static PrincipalDocument Principal(this HttpContext context)
        {
            return context.Items.TryGetValue(BearerHandler.PrincipalItem, out object principal) ? principal as PrincipalDocument : null;
        }
    }

    /// <summary>
    /// Authenticates a request by its <c>Authorization: Bearer</c> header against the token store, and nothing else: a token
    /// anywhere else is refused before this runs (<see cref="QueryTokenGuard"/>). Every refusal (no header, a header that is not
    /// one bearer token, a malformed, unknown, revoked or expired token) gets the same 401 and the same body; the reason is
    /// logged, at debug level, as the store's <see cref="TokenRefusal"/> and nothing else. A store that cannot be reached
    /// gets 503 whatever the token (fail closed, ADR 0019 point 5).
    /// </summary>
    internal sealed class BearerHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        public const string SchemeName = "Bearer";
        public const string ScopeClaim = "scope";
        internal const string PrincipalItem = "halcyon.admin-api.principal";
        private const string StoreDownItem = "halcyon.admin-api.store-down";

        private readonly ITokenStore m_store;

        public BearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, ITokenStore store)
            : base(options, logger, encoder)
        {
            m_store = store;
        }

        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            Microsoft.Extensions.Primitives.StringValues headers = Request.Headers.Authorization;
            if (headers.Count == 0)
                return AuthenticateResult.NoResult();

            string token = headers.Count == 1 ? BearerValue(headers[0]) : null;
            TokenCheck check;
            try
            {
                // A header that is not one bearer token is judged as a malformed token: the same refusal as every other.
                check = await m_store.ValidateAsync(token ?? String.Empty);
            }
            catch (TokenStoreUnavailableException)
            {
                Context.Items[StoreDownItem] = true;
                return AuthenticateResult.Fail("unavailable");
            }

            if (!check.IsValid)
            {
                if (m_log.IsDebugEnabled)
                    m_log.DebugFormat("[ADMIN API]: Refused a bearer token on {0} {1}: {2}.", Request.Method, Request.Path, check.Refusal);
                return AuthenticateResult.Fail("refused");
            }

            PrincipalDocument principal = check.Principal;
            List<Claim> claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, principal.UserId.ToString("D")),
                new Claim("token_id", principal.TokenId),
            };
            claims.AddRange(principal.Scopes.Select(scope => new Claim(ScopeClaim, scope)));
            Context.Items[PrincipalItem] = principal;
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName));
        }

        /// <summary>The token of a <c>Bearer</c> header (the scheme in any case, RFC 9110), or null.</summary>
        internal static string BearerValue(string header)
        {
            if (header == null || header.Length <= SchemeName.Length + 1 || !header.StartsWith(SchemeName + " ", StringComparison.OrdinalIgnoreCase))
                return null;
            return header.Substring(SchemeName.Length + 1).Trim(' ');
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            if (Context.Items.ContainsKey(StoreDownItem))
                return Write(StatusCodes.Status503ServiceUnavailable, ApiError.ForStatus(StatusCodes.Status503ServiceUnavailable));

            Response.Headers.WWWAuthenticate = SchemeName;
            return Write(StatusCodes.Status401Unauthorized, ApiError.ForStatus(StatusCodes.Status401Unauthorized));
        }

        protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
        {
            return Write(StatusCodes.Status403Forbidden, ApiError.ForStatus(StatusCodes.Status403Forbidden));
        }

        private Task Write(int status, ApiError error)
        {
            Response.StatusCode = status;
            return Response.WriteAsJsonAsync(error);
        }

        internal static void Register(IServiceCollection services)
        {
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, BearerHandler>(SchemeName, null);
            services.AddAuthorization(AccessRules.AddPolicies);
        }
    }

    /// <summary>
    /// Refuses a request that carries a token in its URL, in the query string or a path segment (brief 10 stage 3 item 5): tokens go in the
    /// <c>Authorization</c> header only, because a URL ends up in proxy and browser logs. A value that is a valid token is
    /// revoked as well, since it may now be in such a log. The answer is the same whether or not it was valid.
    /// </summary>
    internal static class QueryTokenGuard
    {
        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>Query parameter names that mean a credential, whatever their value.</summary>
        private static readonly string[] s_names = { "access_token", "token", "bearer", "bearer_token", "auth", "authorization", "api_key", "apikey" };

        public const string Error = "token_in_query";

        /// <summary>The most token-shaped values in one URL that are looked up (and revoked if valid); one token per URL is the realistic case.</summary>
        public const int MaxValuesChecked = 4;

        public static async Task<bool> RefuseAsync(HttpContext context, ITokenStore store)
        {
            // A token may be in the query or, by a client's mistake, in the path (DELETE /v1/tokens/<token> instead of the identifier):
            // both end up in proxy and browser logs. At most MaxValuesChecked token-shaped values are looked up per request, so one
            // unauthenticated request cannot cost a few hundred store round trips (the rest are refused with it, not looked up).
            IQueryCollection query = context.Request.Query;
            bool named = query.Count > 0 && query.Keys.Any(key => s_names.Contains(key, StringComparer.OrdinalIgnoreCase));
            List<string> tokens = query.SelectMany(pair => pair.Value)
                .Concat((context.Request.Path.Value ?? String.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries))
                .Select(TokenIn).Where(t => t != null).Distinct(StringComparer.Ordinal).Take(MaxValuesChecked).ToList();
            if (!named && tokens.Count == 0)
                return false;

            foreach (string token in tokens)
            {
                try
                {
                    TokenCheck check = await store.ValidateAsync(token);
                    if (check.IsValid && await store.RevokeAsync(check.Principal.TokenId))
                        m_log.WarnFormat("[ADMIN API]: Revoked token {0}: it was sent in a URL on a {1} request (the path is not logged: it may hold the token).", check.Principal.TokenId, context.Request.Method);
                }
                catch (TokenStoreUnavailableException)
                {
                    // Refused all the same; it could not be revoked.
                }
            }

            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new ApiError(Error,
                "A token is accepted only in the Authorization header, never in the URL. If this was a valid token it has been revoked."));
            return true;
        }

        /// <summary>The token a query value carries (alone, or after "Bearer "), or null when it is not in the token format.</summary>
        private static string TokenIn(string value)
        {
            if (value == null)
                return null;
            string candidate = (value.StartsWith(BearerHandler.SchemeName + " ", StringComparison.OrdinalIgnoreCase) ? value.Substring(BearerHandler.SchemeName.Length + 1) : value).Trim();
            bool format = candidate.Length == TokenRules.TokenLength
                && candidate.All(c => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_');
            return format ? candidate : null;
        }
    }
}

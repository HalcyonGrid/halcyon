using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Halcyon.AdminApi.Tokens;
using Halcyon.Framework;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.AdminApi.Auth
{
    /// <summary>
    /// The <c>auth</c> route group (brief 10 stage 3 items 1 and 2): <c>POST /v1/auth/login</c>, <c>POST /v1/auth/logout</c>,
    /// <c>GET /v1/auth/whoami</c>. Served where accounts live: the user server (ADR 0040: a region serves no accounts).
    /// </summary>
    public static class AuthRoutes
    {
        public const string Tag = "auth";

        public static AdminApiRouteGroup Group(AdminLogin login)
        {
            if (login == null)
                throw new ArgumentNullException(nameof(login));

            return new AdminApiRouteGroup("auth", group =>
            {
                group.WithTags(Tag);

                group.MapPost("/login", (LoginRequest body, HttpContext context, ITokenStore store) => Login(login, body, context, store))
                    .AllowWithoutToken()
                    .WithName("login")
                    .WithSummary("Logs in with an avatar's name and password (and, for an account with a second factor, code: a code from the authenticator app or a recovery code); the token in the answer is shown this once. Throttled by name and address; wrong codes are limited too.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status429TooManyRequests,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/logout", Logout)
                    .RequireToken()
                    .WithName("logout")
                    .WithSummary("Revokes the token the request carries.")
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status503ServiceUnavailable);

                group.MapGet("/whoami", WhoAmI)
                    .RequireToken()
                    .WithName("whoami")
                    .WithSummary("What the request's token holds: its user, scopes (an account's granted scopes), estate roles and lifetimes. Never the token.")
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static async Task<Results<Ok<NewTokenResult>, JsonHttpResult<ApiError>>> Login(AdminLogin login, LoginRequest body, HttpContext context, ITokenStore store)
        {
            // Review F8: every way a login can fail, not only refused credentials (a body it cannot use, a throttled caller, a store
            // that is down), is answered no sooner than the floor after the request began. A path that already waited that long
            // (a refused password, with the slowing of the name's failures) is not made to wait again.
            Stopwatch started = Stopwatch.StartNew();
            Results<Ok<NewTokenResult>, JsonHttpResult<ApiError>> result = await LoginCore(login, body, context, store);
            if (!(result.Result is Ok<NewTokenResult>))
                await login.HoldToFloorAsync(started);
            return result;
        }

        private static async Task<Results<Ok<NewTokenResult>, JsonHttpResult<ApiError>>> LoginCore(AdminLogin login, LoginRequest body, HttpContext context, ITokenStore store)
        {
            if (body == null || String.IsNullOrWhiteSpace(body.Name) || String.IsNullOrEmpty(body.Password)
                || body.Name.Length > AdminLogin.MaxNameLength || body.Password.Length > AdminLogin.MaxPasswordLength)
            {
                return Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest,
                    "Give name (\"First Last\", at most " + AdminLogin.MaxNameLength + " characters) and password (at most " + AdminLogin.MaxPasswordLength + ").");
            }

            AdminLogin.Outcome outcome;
            try
            {
                outcome = await login.LoginAsync(body.Name, body.Password, ClientAddress(context, login.TrustedProxies), store, body.Code);
            }
            catch (TokenStoreUnavailableException)
            {
                return Unavailable();
            }

            if (outcome.Throttled)
            {
                context.Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling(outcome.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return Error(StatusCodes.Status429TooManyRequests, ApiError.TooManyRequests, "Too many login attempts for this name or from this address; try again later.");
            }

            if (outcome.SecondFactorRequired)
                return Error(StatusCodes.Status401Unauthorized, ApiErrors.SecondFactorRequired, "The account has a second factor: give code, from the authenticator app or one of the recovery codes.");

            if (outcome.SecondFactorLocked)
            {
                context.Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling(outcome.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                return Error(StatusCodes.Status429TooManyRequests, ApiError.TooManyRequests, "Too many wrong codes for this account or from this address; try again later.");
            }

            if (outcome.SecondFactorUnavailable)
                return Unavailable();

            if (outcome.Busy || outcome.Raced)
            {
                context.Response.Headers.RetryAfter = "1";
                return Unavailable();
            }

            if (outcome.Issued == null)
                return Error(StatusCodes.Status401Unauthorized, ApiErrors.InvalidCredentials, "The name or password is wrong, or the account may not use the admin API.");

            return TypedResults.Ok(NewTokenResult.Of(outcome.Issued));
        }

        /// <summary>
        /// The address the login's throttle counts: the connection's, or, from a peer in <paramref name="proxies"/>, the client its
        /// forwarded-for header names (<see cref="ForwardedAddress.Resolve"/>, the same rule as the user server's handlers; a trusted proxy that
        /// names no client gives the unknown address, one bucket for all of them).
        /// </summary>
        internal static IPAddress ClientAddress(HttpContext context, TrustedProxies proxies)
        {
            IPAddress peer = context.Connection.RemoteIpAddress;
            if (peer == null || proxies == null || proxies.Count == 0)
                return peer;

            return ForwardedAddress.Resolve(new IPEndPoint(peer, context.Connection.RemotePort), context.Request.Headers[ForwardedAddress.HeaderName].ToArray(), proxies).Endpoint.Address;
        }

        private static async Task<Results<Ok<RevokeResult>, JsonHttpResult<ApiError>>> Logout(HttpContext context, ITokenStore store)
        {
            PrincipalDocument principal = context.Principal();
            try
            {
                bool revoked = await store.RevokeAsync(principal.TokenId);
                return TypedResults.Ok(new RevokeResult(principal.TokenId, revoked));
            }
            catch (TokenStoreUnavailableException)
            {
                return Unavailable();
            }
        }

        private static Ok<WhoAmIView> WhoAmI(HttpContext context)
        {
            // A region process's token is not its maker: its answer names neither the administrator nor how the token was made (WhoAmIView).
            return TypedResults.Ok(WhoAmIView.Of(context.Principal()));
        }

        internal static JsonHttpResult<ApiError> Error(int status, string code, string message)
        {
            return TypedResults.Json(new ApiError(code, message), statusCode: status);
        }

        internal static JsonHttpResult<ApiError> Unavailable()
        {
            return TypedResults.Json(ApiError.ForStatus(StatusCodes.Status503ServiceUnavailable), statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>
    /// The <c>tokens</c> route group (brief 10 stage 3 item 3), every route with scope <c>tokens:admin</c>: service tokens
    /// (created with chosen scopes, never more than the creator holds), listing, revoking one, and revoking all of a user's.
    /// Served by every process that hosts the API.
    /// </summary>
    public static class TokenRoutes
    {
        public const string Tag = "tokens";

        public const int MaxScopesPerToken = 32;

        /// <summary>The soonest a service token's chosen expiry may be.</summary>
        public static readonly TimeSpan MinServiceLifetime = TimeSpan.FromMinutes(1);

        public static AdminApiRouteGroup Group()
        {
            return new AdminApiRouteGroup("tokens", group =>
            {
                group.WithTags(Tag);

                group.MapPost("", Create)
                    .RequireScope(Scopes.TokensAdmin)
                    .WithName("createToken")
                    .WithSummary("Creates a service token with a label, chosen scopes (only ones the caller holds) and an optional absolute expiry; the token is shown this once.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapGet("", List)
                    .RequireScope(Scopes.TokensAdmin)
                    .WithName("listTokens")
                    .WithSummary("A user's live tokens (the caller's own unless user is given), for display: labels, scopes, expiry, last use. Never a token.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapDelete("/{id}", Revoke)
                    .RequireScope(Scopes.TokensAdmin)
                    .WithName("revokeToken")
                    .WithSummary("Revokes one token by its identifier.")
                    .ProducesApiErrors(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden, StatusCodes.Status404NotFound,
                        StatusCodes.Status503ServiceUnavailable);

                group.MapPost("/revoke-all", RevokeAll)
                    .RequireScope(Scopes.TokensAdmin)
                    .WithName("revokeAllTokens")
                    .WithSummary("Revokes every token of a user issued until now (the not-valid-before marker), service tokens they made included.")
                    .ProducesApiErrors(StatusCodes.Status400BadRequest, StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden,
                        StatusCodes.Status503ServiceUnavailable);
            });
        }

        private static async Task<Results<Created<NewTokenResult>, JsonHttpResult<ApiError>>> Create(CreateTokenRequest body, HttpContext context, ITokenStore store)
        {
            PrincipalDocument caller = context.Principal();

            string label = (body?.Label ?? String.Empty).Trim();
            if (label.Length == 0 || label.Length > NewPrincipal.MaxLabelLength)
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, "A label of 1 to " + NewPrincipal.MaxLabelLength + " characters is required.");

            string[] scopes = (body.Scopes ?? Array.Empty<string>()).Where(s => s != null).Distinct(StringComparer.Ordinal).ToArray();
            if (scopes.Length == 0 || scopes.Length > MaxScopesPerToken)
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, "Give 1 to " + MaxScopesPerToken + " scopes.");

            string unknown = scopes.FirstOrDefault(s => !Scopes.Grantable.Contains(s, StringComparer.Ordinal));
            if (unknown != null)
            {
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest,
                    "A service token can have these scopes: " + String.Join(", ", Scopes.Grantable) + ".");
            }

            // No escalation: a token can give only what it holds itself.
            if (scopes.Any(s => !caller.HasScope(s)))
                return AuthRoutes.Error(StatusCodes.Status403Forbidden, ApiErrors.ScopeNotHeld, "A token can be given only scopes its creator holds.");

            try
            {
                DateTimeOffset now = await store.NowAsync();
                TimeSpan? lifetime = null;
                if (body.ExpiresAt != null)
                {
                    lifetime = body.ExpiresAt.Value - now;
                    if (lifetime < MinServiceLifetime || lifetime > NewPrincipal.MaxLifetime)
                    {
                        return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest,
                            "expiresAt must be at least a minute and at most " + (int)NewPrincipal.MaxLifetime.TotalDays + " days from now, or left out for none.");
                    }
                }

                IssuedToken issued = await store.CreateAsync(new NewPrincipal
                {
                    Kind = PrincipalKind.Service,

                    // The creator's id (ADR 0019 implementation note): revoking everything of that administrator, or a change
                    // to their permissions, revokes the service tokens they made too.
                    UserId = caller.UserId,
                    UserName = caller.UserName,
                    Scopes = scopes,
                    Label = label,
                    Origin = "created by " + caller.UserName + " with token " + caller.TokenId,
                    Lifetime = lifetime,
                });

                // The caller's token was checked before this; if it was revoked since (a permission change of the creator), the new
                // token must not outlive it. A revocation after this point refuses the new token by its marker anyway.
                string presented = BearerHandler.BearerValue(context.Request.Headers.Authorization.ToString());
                if (!(await store.ValidateAsync(presented ?? String.Empty)).IsValid)
                {
                    await store.RevokeAsync(issued.Principal.TokenId);
                    return TypedResults.Json(ApiError.ForStatus(StatusCodes.Status401Unauthorized), statusCode: StatusCodes.Status401Unauthorized);
                }

                return TypedResults.Created("/" + AdminApiServer.Version + "/tokens/" + issued.Principal.TokenId, NewTokenResult.Of(issued));
            }
            catch (TokenStoreUnavailableException)
            {
                return AuthRoutes.Unavailable();
            }
        }

        private static async Task<Results<Ok<TokenListResult>, JsonHttpResult<ApiError>>> List(HttpContext context, ITokenStore store, string user)
        {
            Guid userId;
            if (String.IsNullOrEmpty(user))
                userId = context.Principal().UserId;
            else if (!Guid.TryParse(user, out userId) || userId == Guid.Empty)
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, "user must be an account's id.");

            try
            {
                IReadOnlyList<TokenSummary> tokens = await store.ListAsync(userId);
                return TypedResults.Ok(new TokenListResult(userId, tokens.Select(t => TokenView.Of(t.Principal, t.LastUsedAt)).ToList()));
            }
            catch (TokenStoreUnavailableException)
            {
                return AuthRoutes.Unavailable();
            }
        }

        private static async Task<Results<Ok<RevokeResult>, JsonHttpResult<ApiError>>> Revoke(string id, ITokenStore store)
        {
            try
            {
                if (!TokenRules.IsTokenId(id) || !await store.RevokeAsync(id))
                    return AuthRoutes.Error(StatusCodes.Status404NotFound, ApiError.NotFound, "No live token has that identifier.");
                return TypedResults.Ok(new RevokeResult(id, true));
            }
            catch (TokenStoreUnavailableException)
            {
                return AuthRoutes.Unavailable();
            }
        }

        private static async Task<Results<Ok<RevokeAllResult>, JsonHttpResult<ApiError>>> RevokeAll(HttpContext context, ITokenStore store, string user)
        {
            if (String.IsNullOrEmpty(user) || !Guid.TryParse(user, out Guid userId) || userId == Guid.Empty)
                return AuthRoutes.Error(StatusCodes.Status400BadRequest, ApiErrors.InvalidRequest, "user must be an account's id.");

            try
            {
                DateTimeOffset marker = await store.RevokeAllAsync(userId);
                return TypedResults.Ok(new RevokeAllResult(userId, marker));
            }
            catch (TokenStoreUnavailableException)
            {
                return AuthRoutes.Unavailable();
            }
        }
    }
}

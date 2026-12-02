/*
 * Copyright (c) InWorldz Halcyon Developers
 * All rights reserved.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the owner nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace Halcyon.AdminApi.Tokens
{
    /// <summary>What a token stands for (ADR 0019 point 2).</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<PrincipalKind>))]
    public enum PrincipalKind
    {
        /// <summary>An avatar who logged in with a password.</summary>
        User,

        /// <summary>Automation (a grid website, a script) holding a token an administrator created.</summary>
        Service,

        /// <summary>A region process reading its own definition (ADR 0020).</summary>
        Region,
    }

    /// <summary>One estate role of the principal: <c>owner</c> or <c>manager</c> of an estate.</summary>
    public sealed record EstateRole(uint EstateId, string Role);

    /// <summary>
    /// The principal document a token's hash keys in the store (ADR 0019 point 2): denormalized and fully hydrated when the
    /// token is issued, so validating a request is one read. Never patched in place: a permission change writes the user's
    /// not-valid-before marker instead, and the next login hydrates a new one.
    ///
    /// Holds neither the token nor its hash. Only the store creates one; a client can never supply it.
    /// </summary>
    public sealed class PrincipalDocument
    {
        /// <summary>The token's public identifier: what listings show and <c>DELETE /v1/tokens/{id}</c> takes. Not a secret, and not the hash.</summary>
        public string TokenId { get; init; }

        public PrincipalKind Kind { get; init; }

        /// <summary>The account the token belongs to, whose not-valid-before marker it obeys.</summary>
        public Guid UserId { get; init; }

        public string UserName { get; init; }

        /// <summary>The flat set of scopes (ADR 0019 point 7), sorted.</summary>
        public IReadOnlyList<string> Scopes { get; init; } = Array.Empty<string>();

        // No god level (ADR 0036): a token's scopes are the account's granted scopes. A token issued before this change that still holds a
        // "godLevel" member is read all the same: the serializer skips members it does not know.

        public IReadOnlyList<EstateRole> EstateRoles { get; init; } = Array.Empty<EstateRole>();

        /// <summary>When the store issued it, to the millisecond, by the store's clock.</summary>
        public DateTimeOffset IssuedAt { get; init; }

        /// <summary>The absolute cap: the token is refused from this moment, used or not. Null: no cap (a service token).</summary>
        public DateTimeOffset? ExpiresAt { get; init; }

        /// <summary>The sliding lifetime: the token lapses after this long unused. Null: it does not lapse by idling (a service token).</summary>
        public TimeSpan? IdleTimeout { get; init; }

        /// <summary>
        /// For a <see cref="PrincipalKind.Region"/> token: the HTTP listener port of the one region process it speaks for, which is the only definition it may read
        /// (<c>region:self</c>, ADR 0020). Null for every other kind.
        /// </summary>
        public int? RegionPort { get; init; }

        /// <summary>For a <see cref="PrincipalKind.Region"/> token: the external host of the definition it was made for. With <see cref="RegionPort"/> it is the process the token speaks for: it reads the definitions of that host and port and no others.</summary>
        public string RegionHost { get; init; }

        /// <summary>A name for people, such as the service a token was made for.</summary>
        public string Label { get; init; }

        /// <summary>Where it came from, such as "login" or "created by an administrator". Never a credential.</summary>
        public string Origin { get; init; }

        /// <summary>The same document with other scopes (a stored token that named a removed scope, read back without it).</summary>
        internal PrincipalDocument WithScopes(IReadOnlyList<string> scopes)
        {
            return new PrincipalDocument
            {
                TokenId = TokenId, Kind = Kind, UserId = UserId, UserName = UserName, Scopes = scopes, EstateRoles = EstateRoles, IssuedAt = IssuedAt, ExpiresAt = ExpiresAt,
                IdleTimeout = IdleTimeout, RegionPort = RegionPort, RegionHost = RegionHost, Label = Label, Origin = Origin,
            };
        }

        public bool HasScope(string scope)
        {
            return Scopes.Contains(scope, StringComparer.Ordinal);
        }

        public override string ToString()
        {
            return "PrincipalDocument(" + Kind.ToString().ToLowerInvariant() + " " + UserId + ", token " + TokenId + ")";
        }
    }

    /// <summary>What to issue a token for. The store adds the identifier, the issue time and the expiry.</summary>
    public sealed class NewPrincipal
    {
        public const int MaxLabelLength = 200;
        public const int MaxOriginLength = 200;
        public const int MaxScopes = 64;
        public const int MaxScopeLength = 64;
        public const int MaxUserNameLength = 256;
        public const int MaxEstateRoles = 1000;
        public const int MaxRoleLength = 32;

        /// <summary>The longest a token may live, by idle timeout or by cap: ten years (review L2).</summary>
        public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(3650);

        public PrincipalKind Kind { get; init; }

        public Guid UserId { get; init; }

        public string UserName { get; init; } = String.Empty;

        public IReadOnlyCollection<string> Scopes { get; init; } = Array.Empty<string>();

        public IReadOnlyCollection<EstateRole> EstateRoles { get; init; } = Array.Empty<EstateRole>();

        public string Label { get; init; } = String.Empty;

        public string Origin { get; init; } = String.Empty;

        /// <summary>For a <see cref="PrincipalKind.Region"/> token: the HTTP listener port of the region process it is for (<see cref="PrincipalDocument.RegionPort"/>).</summary>
        public int? RegionPort { get; init; }

        /// <summary>For a <see cref="PrincipalKind.Region"/> token: the external host of the definition it is made for (<see cref="PrincipalDocument.RegionHost"/>).</summary>
        public string RegionHost { get; init; }

        /// <summary>The sliding lifetime (<c>session_idle_minutes</c> for a login). Null: no idle expiry. Needs <see cref="Lifetime"/>.</summary>
        public TimeSpan? IdleTimeout { get; init; }

        /// <summary>The absolute cap from the moment of issue (<c>session_absolute_hours</c> for a login). Null: none.</summary>
        public TimeSpan? Lifetime { get; init; }

        /// <summary>
        /// When the caller began reading what this principal holds (its god level, estate roles), from
        /// <see cref="ITokenStore.NowAsync"/>; it becomes the token's issue time, so a not-valid-before marker written after it
        /// (a permission change while the account was read) refuses the token. Null: the moment of issue, for a principal that
        /// copies nothing from the database. At most <see cref="TokenRules.MaxHydrationAge"/> old and never in the future.
        /// </summary>
        public DateTimeOffset? HydratedAt { get; init; }
    }

    /// <summary>A token as listings show it: its document and when it was last used. Never the token or its hash.</summary>
    public sealed record TokenSummary(PrincipalDocument Principal, DateTimeOffset? LastUsedAt);

    /// <summary>
    /// A token just issued. <see cref="Token"/> is the only copy there will ever be: hand it to the caller once and drop it.
    /// <see cref="ToString"/> leaves it out, so logging this object does not leak it.
    /// </summary>
    public sealed class IssuedToken
    {
        public IssuedToken(string token, PrincipalDocument principal)
        {
            Token = token;
            Principal = principal;
        }

        /// <summary>The raw bearer token. A secret: never log it, store it or put it in an exception.</summary>
        public string Token { get; }

        public PrincipalDocument Principal { get; }

        public override string ToString()
        {
            return "IssuedToken(" + Principal.TokenId + ")";
        }
    }

    /// <summary>Why a token was refused. Safe to log; a client always gets the same answer for every reason.</summary>
    public enum TokenRefusal
    {
        None,

        /// <summary>Not in the token format at all (empty, wrong length, wrong alphabet).</summary>
        Malformed,

        /// <summary>Well formed, but the store has no such token: never issued, revoked one by one, or lapsed.</summary>
        Unknown,

        /// <summary>Issued before its user's not-valid-before marker.</summary>
        Revoked,

        /// <summary>Past its absolute cap.</summary>
        Expired,
    }

    /// <summary>The outcome of checking a token: its principal, or why it was refused.</summary>
    public sealed class TokenCheck
    {
        private TokenCheck(PrincipalDocument principal, TokenRefusal refusal)
        {
            Principal = principal;
            Refusal = refusal;
        }

        /// <summary>The principal, read from the store; null when refused.</summary>
        public PrincipalDocument Principal { get; }

        public TokenRefusal Refusal { get; }

        public bool IsValid
        {
            get { return Principal != null; }
        }

        internal static TokenCheck Valid(PrincipalDocument principal)
        {
            return new TokenCheck(principal, TokenRefusal.None);
        }

        internal static TokenCheck Refused(TokenRefusal refusal)
        {
            return new TokenCheck(null, refusal);
        }

        public override string ToString()
        {
            return IsValid ? "TokenCheck(valid, " + Principal.TokenId + ")" : "TokenCheck(refused, " + Refusal + ")";
        }
    }

    /// <summary>A throttle counter after one more attempt: how many in the current window, and when the window ends.</summary>
    public readonly record struct ThrottleCount(long Count, TimeSpan RetryAfter);
}

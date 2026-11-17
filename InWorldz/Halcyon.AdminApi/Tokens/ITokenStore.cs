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
using System.Threading.Tasks;

namespace Halcyon.AdminApi.Tokens
{
    /// <summary>
    /// Where the admin API's opaque tokens live (ADR 0019 points 2 to 5). Two implementations with the same semantics:
    /// <see cref="MemoryTokenStore"/> for one process and <see cref="RespTokenStore"/> for a grid (Valkey, Garnet, Redis).
    /// Every implementation passes the shared contract tests.
    ///
    /// A token is 64 base64url characters: the 16 bytes of its user's id followed by 32 random bytes. The store keeps
    /// only its SHA-256 hash, as the key of the principal document; the user id in the token lets validation read that
    /// document and the user's not-valid-before marker in one request. Nothing here logs or throws a token or a hash.
    ///
    /// Every method throws <see cref="TokenStoreUnavailableException"/> when the store cannot be reached, so the API
    /// fails closed: a caller refuses the request.
    /// </summary>
    public interface ITokenStore : IDisposable
    {
        /// <summary>Whether the store can be reached as far as this process knows, without a round trip. What <c>/v1/health</c> reports.</summary>
        bool IsAvailable { get; }

        /// <summary>
        /// The store's clock, whole milliseconds: what issue times and not-valid-before markers are measured by. Whoever hydrates
        /// a principal reads it <b>before</b> reading the account and passes it as <see cref="NewPrincipal.HydratedAt"/>, so a
        /// revoke-all written while the account was being read refuses the token (ADR 0019 point 3).
        /// </summary>
        Task<DateTimeOffset> NowAsync();

        /// <summary>Issues a token for a principal and returns it, the only time it is ever available.</summary>
        /// <exception cref="ArgumentException">The principal is not one a token can be issued for, or its hydration time is in the future or too old.</exception>
        Task<IssuedToken> CreateAsync(NewPrincipal principal);

        /// <summary>
        /// Checks a raw token from a request: its document must exist, belong to the user the token names, be issued at or
        /// after the user's not-valid-before marker and be inside its absolute cap. A valid token's sliding lifetime is
        /// refreshed (at most once every <see cref="TokenRules.RefreshInterval"/>), never past the cap.
        /// </summary>
        Task<TokenCheck> ValidateAsync(string token);

        /// <summary>
        /// Judges a raw token exactly as <see cref="ValidateAsync"/> does (document, user, marker, cap, idle lapse: a revoked,
        /// expired or unknown token is refused the same way) but <b>never refreshes</b> its sliding lifetime: looking is not using.
        /// For a check that is not a request of the token's holder, such as an open stream that re-checks its token at each
        /// heartbeat, which must not keep a login from idling out.
        /// </summary>
        Task<TokenCheck> PeekAsync(string token);

        /// <summary>Revokes one token by its identifier. True when it was live.</summary>
        Task<bool> RevokeAsync(string tokenId);

        /// <summary>
        /// Revokes every token of a user issued until now, by writing the user's not-valid-before marker (ADR 0019 point 3).
        /// Tokens issued afterwards are valid. Returns the marker.
        /// </summary>
        Task<DateTimeOffset> RevokeAllAsync(Guid userId);

        /// <summary>
        /// Revokes every token of a user issued before <paramref name="at"/> (a time the caller recorded, by this process's clock,
        /// when the permission changed), by writing the not-valid-before marker <paramref name="at"/> plus a millisecond. The marker
        /// only ever moves forward, so it is safe to apply late: a revocation recorded while the store was away, applied when it
        /// is back, refuses what was issued before the change and leaves a login made after the change (but before the retry)
        /// valid. Returns the marker in force.
        /// </summary>
        /// <exception cref="ArgumentException"><paramref name="at"/> is more than <see cref="TokenRules.MaxRevokeAhead"/> ahead of the store's clock (this process's clock is wrong, and a marker that far ahead would refuse tokens not yet issued).</exception>
        Task<DateTimeOffset> RevokeAllAtAsync(Guid userId, DateTimeOffset at);

        /// <summary>One token by its identifier, for display; null when it is not live.</summary>
        Task<TokenSummary> FindAsync(string tokenId);

        /// <summary>A user's live tokens, oldest first, <b>best effort</b> and for display only: never use it to decide access.</summary>
        Task<IReadOnlyList<TokenSummary>> ListAsync(Guid userId);

        /// <summary>Counts one attempt against a throttle key; the count lapses <paramref name="window"/> after the first attempt.</summary>
        Task<ThrottleCount> IncrementThrottleAsync(string key, TimeSpan window);

        /// <summary>The attempts counted against a throttle key in its current window; 0 when none.</summary>
        Task<long> GetThrottleAsync(string key);

        /// <summary>Forgets a throttle key's count.</summary>
        Task ResetThrottleAsync(string key);
    }

    /// <summary>
    /// The token store cannot be reached or answered with an error. The message is fixed: it never carries the connection,
    /// a key, a token or a hash, and the store's own exception is not attached, because its text can name keys.
    /// </summary>
    public sealed class TokenStoreUnavailableException : Exception
    {
        public TokenStoreUnavailableException()
            : base("The token store cannot be reached; admin requests are refused until it can.")
        {
        }
    }
}

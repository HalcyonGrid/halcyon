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
using System.Buffers.Text;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Halcyon.Security;

namespace Halcyon.AdminApi.Tokens
{
    /// <summary>
    /// The rules both token stores share: the token format, what makes a token valid, how its lifetimes are computed, and
    /// the stored forms. Kept in one place so <see cref="MemoryTokenStore"/> and <see cref="RespTokenStore"/> cannot drift.
    /// </summary>
    public static class TokenRules
    {
        /// <summary>A token's length: base64url, no padding, of <see cref="UserIdBytes"/> + <see cref="SecretBytes"/> bytes.</summary>
        public const int TokenLength = 64;

        /// <summary>The random part of a token: 256 bits (ADR 0019 point 2).</summary>
        public const int SecretBytes = 32;

        /// <summary>The user id at the start of a token, so validation knows which not-valid-before marker to read with the document.</summary>
        public const int UserIdBytes = 16;

        /// <summary>A token identifier's length: 32 lower-case hex characters.</summary>
        public const int TokenIdLength = 32;

        public const int MaxThrottleKeyLength = 256;

        /// <summary>The longest a throttle counter lasts (review L2).</summary>
        public static readonly TimeSpan MaxThrottleWindow = TimeSpan.FromHours(24);

        /// <summary>The most tokens a listing returns.</summary>
        public const int MaxListed = 1000;

        /// <summary>The longest a valid token goes without its sliding lifetime or last use being written back.</summary>
        public static readonly TimeSpan MaxRefreshInterval = TimeSpan.FromSeconds(60);

        private static readonly byte[] s_tokenIdDomain = Encoding.ASCII.GetBytes("halcyon-admin-api-token-id\0");

        private static readonly JsonSerializerOptions s_json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        private static readonly log4net.ILog m_log = log4net.LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);

        private static readonly HashSet<string> s_namedRemoved = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>
        /// How often a valid token's sliding lifetime and last use are written back: a sixtieth of its idle timeout, at most
        /// <see cref="MaxRefreshInterval"/> (a minute for the default hour). A token therefore lapses up to this much before
        /// a full idle timeout after its last use; that is the price of not writing on every request.
        /// </summary>
        public static TimeSpan RefreshInterval(TimeSpan? idleTimeout)
        {
            if (idleTimeout == null)
                return MaxRefreshInterval;
            TimeSpan interval = TimeSpan.FromTicks(idleTimeout.Value.Ticks / 60);
            return interval > MaxRefreshInterval ? MaxRefreshInterval : interval;
        }

        internal static string NewToken(Guid userId)
        {
            Span<byte> raw = stackalloc byte[UserIdBytes + SecretBytes];
            try
            {
                if (!userId.TryWriteBytes(raw.Slice(0, UserIdBytes)))
                    throw new InvalidOperationException("A user id is not 16 bytes.");
                RandomNumberGenerator.Fill(raw.Slice(UserIdBytes));
                return Base64Url.EncodeToString(raw);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(raw);
            }
        }

        /// <summary>
        /// Splits a raw token into the user id it names, the hash that keys its document and its public identifier. False for
        /// anything not in the token format; nothing is hashed then, so an oversized value costs nothing.
        /// </summary>
        internal static bool TryParse(string token, out Guid userId, out string hash, out string tokenId)
        {
            userId = Guid.Empty;
            hash = null;
            tokenId = null;

            if (token == null || token.Length != TokenLength)
                return false;

            foreach (char c in token)
            {
                bool base64Url = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!base64Url)
                    return false;
            }

            Span<byte> raw = stackalloc byte[UserIdBytes + SecretBytes];
            try
            {
                int written;
                if (!Base64Url.TryDecodeFromChars(token, raw, out written) || written != raw.Length)
                    return false;

                userId = new Guid(raw.Slice(0, UserIdBytes));
                if (userId == Guid.Empty)
                    return false;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(raw);
            }

            byte[] text = Encoding.ASCII.GetBytes(token);
            try
            {
                hash = Convert.ToHexStringLower(SHA256.HashData(text));
                tokenId = TokenIdOf(text);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(text);
            }
            return true;
        }

        /// <summary>
        /// A token's public identifier: the first 16 bytes of SHA-256 over a fixed prefix and the token, as hex. Derived from
        /// the token so validation can read the token's record in the same request, and with its own prefix so it is not
        /// the hash that keys the document and does not lead to it.
        /// </summary>
        private static string TokenIdOf(byte[] token)
        {
            byte[] input = new byte[s_tokenIdDomain.Length + token.Length];
            try
            {
                s_tokenIdDomain.CopyTo(input, 0);
                token.CopyTo(input, s_tokenIdDomain.Length);
                return Convert.ToHexStringLower(SHA256.HashData(input), 0, TokenIdLength / 2);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(input);
            }
        }

        /// <summary>Whether a value can be a token identifier (32 lower-case hex characters).</summary>
        public static bool IsTokenId(string tokenId)
        {
            return tokenId != null && tokenId.Length == TokenIdLength && tokenId.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'));
        }

        /// <exception cref="ArgumentException">The principal cannot have a token.</exception>
        internal static void Check(NewPrincipal principal)
        {
            if (principal == null)
                throw new ArgumentNullException(nameof(principal));
            if (principal.UserId == Guid.Empty)
                throw new ArgumentException("A token needs a user id.", nameof(principal));
            if (!Enum.IsDefined(principal.Kind))
                throw new ArgumentException("Unknown principal kind.", nameof(principal));

            // A region token is the one thing that holds region:self, holds nothing else, and says which process it speaks for (ADR 0020): a token of any other kind never holds it,
            // and one without a port and a host could be read as a token for every region.
            IReadOnlyCollection<string> held = principal.Scopes ?? Array.Empty<string>();
            if (principal.Kind == PrincipalKind.Region)
            {
                if (held.Count != 1 || !held.Contains("region:self", StringComparer.Ordinal))
                    throw new ArgumentException("A region token holds exactly the scope region:self.", nameof(principal));
                if (principal.RegionPort == null || principal.RegionPort < 1 || principal.RegionPort > 65535 || String.IsNullOrEmpty(principal.RegionHost))
                    throw new ArgumentException("A region token is made for a port and an external host.", nameof(principal));
            }
            else
            {
                if (held.Contains("region:self", StringComparer.Ordinal))
                    throw new ArgumentException("Only a region token holds region:self.", nameof(principal));
                if (principal.RegionPort != null || principal.RegionHost != null)
                    throw new ArgumentException("Only a region token has a port and a host.", nameof(principal));
            }

            if (principal.IdleTimeout != null && principal.IdleTimeout.Value <= TimeSpan.Zero)
                throw new ArgumentException("The idle timeout must be positive.", nameof(principal));
            if (principal.Lifetime != null && principal.Lifetime.Value <= TimeSpan.Zero)
                throw new ArgumentException("The lifetime must be positive.", nameof(principal));
            if (principal.IdleTimeout > NewPrincipal.MaxLifetime || principal.Lifetime > NewPrincipal.MaxLifetime)
                throw new ArgumentException("A token lives at most " + NewPrincipal.MaxLifetime.TotalDays + " days.", nameof(principal));
            if (principal.IdleTimeout != null && principal.Lifetime == null)
                throw new ArgumentException("A token with an idle timeout needs an absolute lifetime as well (ADR 0019 point 3).", nameof(principal));

            IReadOnlyCollection<string> scopes = principal.Scopes ?? Array.Empty<string>();
            if (scopes.Count > NewPrincipal.MaxScopes)
                throw new ArgumentException("Too many scopes.", nameof(principal));
            foreach (string scope in scopes)
            {
                if (String.IsNullOrEmpty(scope) || scope.Length > NewPrincipal.MaxScopeLength || scope.Any(c => c <= ' ' || c > '~'))
                    throw new ArgumentException("A scope must be 1 to " + NewPrincipal.MaxScopeLength + " printable ASCII characters without spaces.", nameof(principal));
            }

            if ((principal.Label ?? String.Empty).Length > NewPrincipal.MaxLabelLength)
                throw new ArgumentException("The label is longer than " + NewPrincipal.MaxLabelLength + " characters.", nameof(principal));
            if ((principal.Origin ?? String.Empty).Length > NewPrincipal.MaxOriginLength)
                throw new ArgumentException("The origin is longer than " + NewPrincipal.MaxOriginLength + " characters.", nameof(principal));
            if ((principal.UserName ?? String.Empty).Length > NewPrincipal.MaxUserNameLength)
                throw new ArgumentException("The user name is longer than " + NewPrincipal.MaxUserNameLength + " characters.", nameof(principal));

            IReadOnlyCollection<EstateRole> roles = principal.EstateRoles ?? Array.Empty<EstateRole>();
            if (roles.Count > NewPrincipal.MaxEstateRoles)
                throw new ArgumentException("More than " + NewPrincipal.MaxEstateRoles + " estate roles.", nameof(principal));
            foreach (EstateRole role in roles)
            {
                if (role == null || String.IsNullOrEmpty(role.Role) || role.Role.Length > NewPrincipal.MaxRoleLength)
                    throw new ArgumentException("An estate role is 1 to " + NewPrincipal.MaxRoleLength + " characters.", nameof(principal));
            }
        }

        /// <summary>The oldest a <see cref="NewPrincipal.HydratedAt"/> may be when the token is issued.</summary>
        public static readonly TimeSpan MaxHydrationAge = TimeSpan.FromMinutes(5);

        /// <summary>The token's issue time: the hydration's when given (checked against the store's clock), else now.</summary>
        /// <exception cref="ArgumentException">The hydration time is in the future or older than <see cref="MaxHydrationAge"/>.</exception>
        internal static DateTimeOffset IssueTime(NewPrincipal principal, DateTimeOffset now)
        {
            if (principal.HydratedAt == null)
                return now;

            DateTimeOffset hydrated = Truncate(principal.HydratedAt.Value);
            if (hydrated > now)
                throw new ArgumentException("The hydration time is after the store's clock; take it from NowAsync.", nameof(principal));
            if (now - hydrated > MaxHydrationAge)
                throw new ArgumentException("The hydration time is more than " + MaxHydrationAge.TotalMinutes + " minutes old.", nameof(principal));
            return hydrated;
        }

        /// <param name="issuedAt">The issue time from <see cref="IssueTime"/>, on the store's clock, whole milliseconds.</param>
        internal static PrincipalDocument Build(NewPrincipal principal, string tokenId, DateTimeOffset issuedAt)
        {
            return new PrincipalDocument
            {
                TokenId = tokenId,
                Kind = principal.Kind,
                UserId = principal.UserId,
                UserName = principal.UserName ?? String.Empty,
                Scopes = (principal.Scopes ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal).ToArray(),
                EstateRoles = (principal.EstateRoles ?? Array.Empty<EstateRole>()).ToArray(),
                RegionPort = principal.RegionPort,
                RegionHost = principal.RegionHost,
                IssuedAt = issuedAt,
                ExpiresAt = principal.Lifetime == null ? null : issuedAt + principal.Lifetime.Value,
                IdleTimeout = principal.IdleTimeout,
                Label = principal.Label ?? String.Empty,
                Origin = principal.Origin ?? String.Empty,
            };
        }

        /// <summary>Whole milliseconds, the resolution of issue times and markers.</summary>
        internal static DateTimeOffset Truncate(DateTimeOffset time)
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(time.ToUnixTimeMilliseconds());
        }

        /// <summary>
        /// The not-valid-before marker that revokes everything issued until <paramref name="now"/>: one millisecond later, so a
        /// token issued in the same millisecond as the revocation is refused too. A login after that is valid.
        /// </summary>
        /// <summary>The furthest ahead of the store's clock a revocation time recorded by a process may be (<see cref="ITokenStore.RevokeAllAtAsync"/>).</summary>
        public static readonly TimeSpan MaxRevokeAhead = TimeSpan.FromMinutes(1);

        /// <summary>Throws <see cref="ArgumentException"/> when <paramref name="at"/> is too far ahead of <paramref name="storeNow"/>.</summary>
        internal static void CheckRevokeTime(DateTimeOffset at, DateTimeOffset storeNow)
        {
            if (at > storeNow + MaxRevokeAhead)
                throw new ArgumentException("A revocation time is more than " + (int)MaxRevokeAhead.TotalSeconds + " seconds ahead of the store's clock.", nameof(at));
        }

        internal static long NotBeforeFor(DateTimeOffset now)
        {
            return now.ToUnixTimeMilliseconds() + 1;
        }

        /// <summary>Why a document read for a token is refused, or <see cref="TokenRefusal.None"/>.</summary>
        internal static TokenRefusal Judge(PrincipalDocument document, Guid userId, string tokenId, long? notBefore, DateTimeOffset now)
        {
            if (document == null)
                return TokenRefusal.Unknown;

            // The key is the hash of the whole token, so a document under it always names the same user and identifier;
            // anything else is a store written by something other than this code, and is refused.
            if (document.UserId != userId || !String.Equals(document.TokenId, tokenId, StringComparison.Ordinal))
                return TokenRefusal.Unknown;

            if (notBefore != null && document.IssuedAt.ToUnixTimeMilliseconds() < notBefore.Value)
                return TokenRefusal.Revoked;

            if (document.ExpiresAt != null && document.ExpiresAt.Value <= now)
                return TokenRefusal.Expired;

            return TokenRefusal.None;
        }

        /// <summary>Whether a valid token's lifetime and last use are due to be written back.</summary>
        internal static bool RefreshDue(DateTimeOffset? lastUsedAt, TimeSpan? idleTimeout, DateTimeOffset now)
        {
            return lastUsedAt == null || now - lastUsedAt.Value >= RefreshInterval(idleTimeout);
        }

        /// <summary>How long the document stays in the store from <paramref name="now"/>: the idle timeout, never past the cap. Null: no expiry.</summary>
        internal static TimeSpan? DocumentLifetime(PrincipalDocument document, DateTimeOffset now)
        {
            TimeSpan? untilCap = RecordLifetime(document, now);
            if (document.IdleTimeout == null)
                return untilCap;
            if (untilCap == null || document.IdleTimeout.Value < untilCap.Value)
                return document.IdleTimeout.Value;
            return untilCap;
        }

        /// <summary>How long the token's record (identifier to hash, last use) stays: until the cap, so it outlives the document. Null: no expiry.</summary>
        internal static TimeSpan? RecordLifetime(PrincipalDocument document, DateTimeOffset now)
        {
            if (document.ExpiresAt == null)
                return null;
            TimeSpan left = document.ExpiresAt.Value - now;
            return left > TimeSpan.FromMilliseconds(1) ? left : TimeSpan.FromMilliseconds(1);
        }

        /// <summary>The score of a token in its user's list: its absolute cap in Unix milliseconds, or +infinity.</summary>
        internal static double ListScore(PrincipalDocument document)
        {
            return document.ExpiresAt == null ? Double.PositiveInfinity : document.ExpiresAt.Value.ToUnixTimeMilliseconds();
        }

        /// <exception cref="ArgumentException">The key or window cannot be used.</exception>
        internal static void CheckThrottle(string key, TimeSpan? window)
        {
            if (String.IsNullOrEmpty(key))
                throw new ArgumentException("A throttle key is required.", nameof(key));
            if (key.Length > MaxThrottleKeyLength)
                throw new ArgumentException("A throttle key is at most " + MaxThrottleKeyLength + " characters.", nameof(key));
            if (window != null && window.Value < TimeSpan.FromMilliseconds(1))
                throw new ArgumentException("A throttle window is at least a millisecond.", nameof(window));
            if (window != null && window.Value > MaxThrottleWindow)
                throw new ArgumentException("A throttle window is at most " + MaxThrottleWindow.TotalHours + " hours.", nameof(window));
        }

        internal static string Serialize(PrincipalDocument document)
        {
            return JsonSerializer.Serialize(document, s_json);
        }

        /// <summary>The document stored under a key, or null when it is not one this code wrote.</summary>
        internal static PrincipalDocument DeserializeDocument(string json)
        {
            if (String.IsNullOrEmpty(json))
                return null;
            try
            {
                PrincipalDocument document = JsonSerializer.Deserialize<PrincipalDocument>(json, s_json);
                if (document == null || !IsTokenId(document.TokenId) || document.UserId == Guid.Empty)
                    return null;

                // A document stored with "scopes": null (not one this code wrote) is read as holding nothing, so it fails closed instead of throwing an ArgumentNullException that no
                // caller catches (the catch below is for JSON that does not parse).
                if (document.Scopes == null)
                    return document.WithScopes(Array.Empty<string>());

                // A token issued before the remote console was removed may still name its two scopes (ADR 0037 decision 14): it is read back without them, and works for the rest.
                return document.Scopes.Any(AdminScopes.IsRemoved) ? document.WithScopes(NameRemoved(document.Scopes)) : document;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static IReadOnlyList<string> NameRemoved(IReadOnlyList<string> scopes)
        {
            foreach (string removed in scopes.Where(AdminScopes.IsRemoved))
            {
                bool first;
                lock (s_namedRemoved)
                    first = s_namedRemoved.Add(removed);
                if (first)
                    m_log.WarnFormat("[ADMIN API]: A token names the scope {0}, which was removed with the remote console (ADR 0037): ignored. The token works for the scopes it has left; make a new one with the typed routes' scopes (docs/website-toolkit/admin-api.md).", removed);
            }

            return AdminScopes.WithoutRemoved(scopes);
        }

        /// <summary>Forgets which removed scopes were named, so the next token that names one logs it again (for tests: the log is once per process).</summary>
        internal static void ForgetNamedRemovedScopes()
        {
            lock (s_namedRemoved)
                s_namedRemoved.Clear();
        }

        internal static string Serialize(TokenRecord record)
        {
            return JsonSerializer.Serialize(record, s_json);
        }

        internal static TokenRecord DeserializeRecord(string json)
        {
            if (String.IsNullOrEmpty(json))
                return null;
            try
            {
                TokenRecord record = JsonSerializer.Deserialize<TokenRecord>(json, s_json);
                return record != null && record.Hash != null && record.Hash.Length == 64 && record.UserId != Guid.Empty ? record : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// What the store keeps under a token's identifier: the hash that keys its document (so it can be revoked by
    /// identifier), its user (to take it off their list) and when it was last used. Never leaves the store's code.
    /// </summary>
    internal sealed class TokenRecord
    {
        public string Hash { get; init; }

        public Guid UserId { get; init; }

        public DateTimeOffset? LastUsedAt { get; init; }

        public override string ToString()
        {
            return "TokenRecord(" + UserId + ")";
        }
    }
}

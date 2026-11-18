using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace Halcyon.ServiceHost
{
    /// <summary>
    /// The region token (ADR 0033 point 4): one secret per service, so that the leak of one opens one. Carried as
    /// <c>Authorization: Bearer &lt;token&gt;</c> and never in a URL, where it would reach every proxy's access log. Compared by the
    /// SHA-256 digest of each side with <see cref="CryptographicOperations.FixedTimeEquals"/>: both digests are 32 bytes whatever the
    /// lengths of the values, so neither the comparison's time nor an early return on a length mismatch says how close a guess was.
    /// </summary>
    public static class TokenGuard
    {
        private const string Scheme = "Bearer ";

        /// <summary>
        /// For a self-authenticated route's own credential (<see cref="TokenExemptionMode.SelfAuthenticated"/>): true when <paramref name="supplied"/> is exactly
        /// <paramref name="expected"/>. Compared by the SHA-256 digest of each side with <see cref="CryptographicOperations.FixedTimeEquals"/>, as the token is, so the
        /// time says nothing about how much of a guess was right or how long the secret is. A null or empty expected secret matches nothing (a route whose secret was
        /// never set must not be open to the caller who sends none). Call it before anything else the handler does, and refuse with
        /// <see cref="ServiceResponses.WriteUnauthorizedAsync"/>.
        /// </summary>
        public static bool SecretMatches(string supplied, string expected)
        {
            byte[] suppliedDigest = Digest(supplied);
            byte[] expectedDigest = Digest(expected);

            // Always compared, so a missing secret costs what a wrong one costs.
            bool equal = CryptographicOperations.FixedTimeEquals(expectedDigest, suppliedDigest);
            return equal && !String.IsNullOrEmpty(expected);
        }

        /// <summary>The SHA-256 digest of the value's UTF-8 bytes: 32 bytes, whatever the value.</summary>
        public static byte[] Digest(string value)
        {
            return SHA256.HashData(Encoding.UTF8.GetBytes(value ?? String.Empty));
        }

        /// <param name="expected">The service's token.</param>
        /// <param name="authorizationHeader">The one <c>Authorization</c> header value of the request, or null when there was none.</param>
        public static bool Matches(string expected, string authorizationHeader)
        {
            return String.IsNullOrEmpty(expected) ? false : Matches(Digest(expected), authorizationHeader);
        }

        /// <summary>As <see cref="Matches(string,string)"/> with the digest of the token worked out once.</summary>
        internal static bool Matches(byte[] expectedDigest, string authorizationHeader)
        {
            return Matches(new[] { expectedDigest }, authorizationHeader);
        }

        /// <summary>
        /// As above for a token that is being rotated: true when the header carries any one of the accepted tokens (the main one and the previous
        /// one). The presented value is compared with every digest, whichever matched first, so the time does not say which token was close.
        /// </summary>
        internal static bool Matches(IReadOnlyList<byte[]> expectedDigests, string authorizationHeader)
        {
            bool wellFormed = authorizationHeader != null && authorizationHeader.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);
            string presented = wellFormed ? authorizationHeader.Substring(Scheme.Length) : String.Empty;
            byte[] presentedDigest = Digest(presented);

            // Always compared, whatever the header was, so a missing or malformed header costs what a wrong token costs.
            bool equal = false;
            foreach (byte[] expected in expectedDigests)
                equal |= CryptographicOperations.FixedTimeEquals(expected, presentedDigest);
            return wellFormed && presented.Length > 0 && equal;
        }
    }
}

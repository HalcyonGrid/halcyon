using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Halcyon.Data.MySQL;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>What making a password reset code came to: the code itself (shown once, never stored; null unless <see cref="Outcome"/> is <see cref="AccountOutcome.Done"/>), when it ends (seconds since the epoch, by the database's clock) and the scopes the caller lacked.</summary>
    public sealed record IssuedResetCode(AccountOutcome Outcome, string Code, long Expires, IReadOnlyList<string> Lacking);

    /// <summary>
    /// The password reset code an operator makes for a resident who cannot log in (ADR 0051 decision 9, brief 123 item C3 stage 1). It has the shape of an invitation code (<see cref="InviteCodes"/>: 20 characters of Crockford's
    /// base 32 from a cryptographic source, shown in four groups of five, taken back in any letter case with spaces or dashes anywhere) and is kept only as its SHA-256. One per account: a second replaces the first. It lasts
    /// <c>[PasswordReset] code_hours</c> hours (one to a week, a day unless the grid says otherwise). The rules of who may be given one are those of taking an account over, checked in the transaction that stores it
    /// (<see cref="PasswordResetStore.Issue"/>).
    /// </summary>
    public sealed class PasswordResetCodes
    {
        public const int DefaultHours = 24;

        public const int MaxHours = 168;

        private readonly PasswordResetStore m_store;
        private readonly int m_lifetimeSeconds;

        /// <param name="hours">How long a code lasts: 1 to <see cref="MaxHours"/>.</param>
        public PasswordResetCodes(PasswordResetStore store, int hours)
        {
            m_store = store ?? throw new ArgumentNullException(nameof(store));
            if (hours < 1 || hours > MaxHours)
                throw new ArgumentOutOfRangeException(nameof(hours), "The lifetime of a password reset code is 1 to " + MaxHours + " hours.");
            m_lifetimeSeconds = hours * 3600;
        }

        /// <summary>Makes the account's code (replacing any) for a caller who holds <paramref name="held"/>; <paramref name="createdBy"/> is the operator's account, or <see cref="Guid.Empty"/> for a service token. Throws when the database cannot answer.</summary>
        public IssuedResetCode Issue(Guid user, IReadOnlyList<string> held, Guid createdBy)
        {
            string code = InviteCodes.Generate();
            InviteCodes.TryNormalise(code, out string normalised);
            ResetIssue issued = m_store.Issue(user, held ?? Array.Empty<string>(), InviteCodes.Hash(normalised), m_lifetimeSeconds, createdBy);
            return issued.Outcome == AccountOutcome.Done
                ? new IssuedResetCode(AccountOutcome.Done, code, issued.Expires, Array.Empty<string>())
                : new IssuedResetCode(issued.Outcome, null, 0, issued.Lacking ?? Array.Empty<string>());
        }

        /// <summary>Removes the account's code: <see cref="AccountChange.Changed"/> says whether there was one.</summary>
        public AccountChange Cancel(Guid user, IReadOnlyList<string> held)
        {
            return m_store.Cancel(user, held ?? Array.Empty<string>());
        }

        /// <summary>
        /// True when <paramref name="typed"/> is the code whose hash is <paramref name="storedHash"/>. The typed text is normalised as a code (anything that is not one cannot match) and the two hashes are compared in fixed time.
        /// </summary>
        public static bool Matches(string storedHash, string typed)
        {
            if (String.IsNullOrEmpty(storedHash) || !InviteCodes.TryNormalise(typed, out string normalised))
                return false;

            return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(storedHash), Encoding.ASCII.GetBytes(InviteCodes.Hash(normalised)));
        }
    }
}

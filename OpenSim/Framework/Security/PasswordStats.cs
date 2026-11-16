namespace Halcyon.Security
{
    /// <summary>
    /// How many accounts are in each state of the password migration (ADR 0021 point 7). The four counts are disjoint and add up to
    /// <see cref="Total"/>; <see cref="UnsaltedLegacy"/> is part of <see cref="LegacyOnly"/>.
    /// </summary>
    public sealed class PasswordStats
    {
        /// <summary>Accounts whose password is an Argon2id hash (and has not been reset by a website since).</summary>
        public long Argon2id { get; set; }

        /// <summary>Accounts that still have only the legacy MD5 hash and are not blocked: they upgrade at their next login.</summary>
        public long LegacyOnly { get; set; }

        /// <summary>Of <see cref="LegacyOnly"/>, those with an empty salt: the accounts a website toolkit registered (it writes an empty salt today); a toolkit that salts moves its accounts out of this count.</summary>
        public long UnsaltedLegacy { get; set; }

        /// <summary>Accounts that cannot log in: <c>passwordHash</c> is <c>NoPass</c>, or the salt is the email.</summary>
        public long Blocked { get; set; }

        public long Total
        {
            get { return Argon2id + LegacyOnly + Blocked; }
        }

        public override string ToString()
        {
            return string.Format("{0} accounts: {1} with Argon2id, {2} with only the legacy hash ({3} of them unsalted), {4} blocked",
                Total, Argon2id, LegacyOnly, UnsaltedLegacy, Blocked);
        }
    }
}

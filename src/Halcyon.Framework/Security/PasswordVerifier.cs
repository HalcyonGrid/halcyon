using System;
using System.Security.Cryptography;
using System.Text;
using Halcyon.Framework;

namespace Halcyon.Security
{
    /// <summary>What a password check decided.</summary>
    public enum PasswordOutcome
    {
        /// <summary>The password is right.</summary>
        Accepted,

        /// <summary>The password is wrong, or what was sent cannot be a password, or the stored hash is unusable.</summary>
        Rejected,

        /// <summary>The account cannot log in: <c>passwordHash</c> is <c>NoPass</c>, or <c>passwordSalt</c> equals the email (the website toolkit's two markers).</summary>
        Blocked,

        /// <summary>The password matches the legacy hash, but the account has no Argon2id hash and <c>legacy_password_hashes = deny</c>: it must be reset.</summary>
        LegacyDenied,
    }

    /// <summary>The write a successful check asks the caller to make, if any.</summary>
    public enum PasswordStorageAction
    {
        None,

        /// <summary>First login with the legacy hash: store Argon2id and a placeholder (ADR 0021 point 5).</summary>
        UpgradeLegacy,

        /// <summary>The stored Argon2id parameters are below the configured ones: store a stronger hash.</summary>
        Rehash,
    }

    /// <summary>The result of <see cref="PasswordVerifier.Check"/>. Carries hashes in its storage fields; it is never logged.</summary>
    public sealed class PasswordCheck
    {
        public PasswordOutcome Outcome { get; internal set; }
        public PasswordStorageAction Action { get; internal set; }

        /// <summary>For <see cref="PasswordStorageAction.UpgradeLegacy"/>: the legacy <c>passwordHash</c> that was verified, which the write must still find.</summary>
        public string ExpectedLegacyHash { get; internal set; }

        /// <summary>For <see cref="PasswordStorageAction.Rehash"/>: the PHC string that was verified, which the write must still find.</summary>
        public string ExpectedPhc { get; internal set; }

        /// <summary>The new PHC string to store.</summary>
        public string NewPhc { get; internal set; }

        /// <summary>For <see cref="PasswordStorageAction.UpgradeLegacy"/>: the new random 32-hex placeholder for <c>passwordHash</c> and <c>passwordMarker</c>.</summary>
        public string Placeholder { get; internal set; }

        public bool Accepted
        {
            get { return Outcome == PasswordOutcome.Accepted; }
        }

        internal static PasswordCheck Of(PasswordOutcome outcome)
        {
            return new PasswordCheck { Outcome = outcome };
        }
    }

    /// <summary>
    /// Decides whether a password is right for an account, in the order of ADR 0021 points 5 and 6, and says what to store afterwards.
    /// It reads and writes nothing itself (the caller makes the write, so that it can be one conditional SQL statement) and
    /// logs nothing: no password, secret, hash, salt or placeholder leaves it except in the <see cref="PasswordCheck"/> it returns.
    ///
    ///  (a) blocked markers win over a correct password;
    ///  (b) a row with an Argon2id hash whose <c>passwordHash</c> still equals its marker is verified with Argon2id only;
    ///  (c) anything else is a legacy row, whatever a website has written since: the salted formula
    ///      <c>md5(secret + ":" + salt)</c>, and the unsalted <c>md5(password)</c> form only when the salt is empty. There is no clause
    ///      that accepts the stored hash itself as the credential for a salted row.
    /// </summary>
    public sealed class PasswordVerifier
    {
        /// <summary><c>passwordHash</c> of an account that cannot log in.</summary>
        public const string NoPassMarker = "NoPass";

        public Argon2idHasher Hasher { get; }

        public PasswordVerifier(Argon2idHasher hasher)
        {
            Hasher = hasher;
        }

        /// <summary>The configuration this process was given, or the defaults: see <see cref="Configure"/>.</summary>
        public static PasswordVerifier Default
        {
            get { return s_default; }
        }

        private static volatile PasswordVerifier s_default = new PasswordVerifier(new Argon2idHasher());

        /// <summary>Replaces <see cref="Default"/>; called once at start-up with the <c>[Security]</c> settings.</summary>
        public static void Configure(Argon2Settings settings)
        {
            s_default = new PasswordVerifier(new Argon2idHasher(settings));
        }

        /// <summary>The value to write to <c>passwordHash</c> and <c>passwordMarker</c> of an upgraded account: random, not derived from anything.</summary>
        public static string NewPlaceholder()
        {
            return Convert.ToHexString(RandomNumberGenerator.GetBytes(LoginSecret.HexLength / 2)).ToLowerInvariant();
        }

        /// <summary>The Argon2id hash and placeholder to store for a new password, given in plain text.</summary>
        public void HashNewPassword(string plainPassword, out string phc, out string placeholder)
        {
            phc = Hasher.Hash(LoginSecret.Md5Hex(plainPassword));
            placeholder = NewPlaceholder();
        }

        /// <summary>The website toolkit's two markers for an account that cannot log in: <c>NoPass</c>, and a non-empty salt equal to the email.</summary>
        public static bool IsBlocked(UserProfileData profile)
        {
            return IsBlocked(profile.PasswordHash, profile.PasswordSalt, profile.Email);
        }

        /// <summary><see cref="IsBlocked(UserProfileData)"/> for the three stored columns, for a caller that read them without making a profile.</summary>
        public static bool IsBlocked(string passwordHash, string passwordSalt, string email)
        {
            return passwordHash == NoPassMarker
                || (!string.IsNullOrEmpty(passwordSalt) && string.Equals(passwordSalt, email, StringComparison.Ordinal));
        }

        /// <summary>Checks what a client sent (a password in plain text, or <c>$1$</c> and the md5 of it) against the account.</summary>
        public PasswordCheck Check(UserProfileData profile, string supplied)
        {
            if (profile == null || profile.PasswordHash == null)
                return Spend(PasswordOutcome.Rejected);

            // (a) Blocked accounts. The website blocks an account by setting the salt to its email, which stopped a login only
            // because the hash then stopped matching; an upgraded account is not checked against the salt, so it is stated here.
            if (IsBlocked(profile))
                return Spend(PasswordOutcome.Blocked);

            // A malformed secret costs the same as a wrong one: otherwise "$1$zz" would time which names exist.
            if (!LoginSecret.TryFrom(supplied, out string secret))
                return Spend(PasswordOutcome.Rejected);

            // (b) Argon2id.
            if (!string.IsNullOrEmpty(profile.PasswordHash2) && !string.IsNullOrEmpty(profile.PasswordMarker)
                && string.Equals(profile.PasswordHash, profile.PasswordMarker, StringComparison.Ordinal))
            {
                if (profile.PasswordScheme != 1 || !Hasher.Verify(secret, profile.PasswordHash2))
                    return PasswordCheck.Of(PasswordOutcome.Rejected);

                PasswordCheck accepted = PasswordCheck.Of(PasswordOutcome.Accepted);
                if (Hasher.NeedsRehash(profile.PasswordHash2))
                {
                    accepted.Action = PasswordStorageAction.Rehash;
                    accepted.ExpectedPhc = profile.PasswordHash2;
                    accepted.NewPhc = Hasher.Hash(secret);
                }
                return accepted;
            }

            // (c) The legacy hash.
            // A wrong password for a legacy account costs an Argon2id verification too, as it does for an upgraded one and for an unknown name.
            if (!LegacyMatches(profile, secret))
                return Spend(PasswordOutcome.Rejected);

            // With legacy hashes denied the password is still checked, but only to decide what to say: "reset your password" is shown to
            // someone who knows the old one, and a wrong password gets the same answer as for any other account.
            // It costs one Argon2id computation like every other refusal, so a right password for such an account does not answer a hash sooner than a wrong one does (review L7 of item C6).
            if (!Hasher.Settings.AllowLegacyHashes)
                return Spend(PasswordOutcome.LegacyDenied);

            PasswordCheck upgrade = PasswordCheck.Of(PasswordOutcome.Accepted);
            upgrade.Action = PasswordStorageAction.UpgradeLegacy;
            upgrade.ExpectedLegacyHash = profile.PasswordHash;
            upgrade.NewPhc = Hasher.Hash(secret);
            upgrade.Placeholder = NewPlaceholder();
            return upgrade;
        }

        /// <summary>
        /// A login for a name that does not exist: does the work of a verification so the response takes as long as one for a name that does
        /// (ADR 0021 point 8). Returns <see cref="PasswordOutcome.Rejected"/>.
        /// </summary>
        public PasswordCheck CheckUnknownAccount()
        {
            return Spend(PasswordOutcome.Rejected);
        }

        private PasswordCheck Spend(PasswordOutcome outcome)
        {
            Hasher.RunDummyVerification();
            return PasswordCheck.Of(outcome);
        }

        private static bool LegacyMatches(UserProfileData profile, string secret)
        {
            string stored = profile.PasswordHash.ToLowerInvariant();
            string salt = profile.PasswordSalt ?? string.Empty;

            // md5(md5(password) + ":" + salt), which is the website's formula too, with an empty salt.
            bool salted = FixedTimeEquals(LoginSecret.Md5Hex(secret + ":" + salt), stored);

            // The oldest accounts store md5(password) itself, which is the secret. Only an account without a salt can be one of those.
            bool unsalted = string.IsNullOrEmpty(salt) && FixedTimeEquals(secret, stored);

            return salted | unsalted;
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
        }
    }
}

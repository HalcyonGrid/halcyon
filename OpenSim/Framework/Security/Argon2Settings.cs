using System;
using Halcyon.Configuration;

namespace Halcyon.Security
{
    /// <summary>
    /// How passwords are stored and checked: the Argon2id cost parameters, how many hashes may run at once, and
    /// whether accounts that still have only the legacy hash may log in (ADR 0021). Read from the
    /// <c>[Security]</c> section; every key has a default.
    /// </summary>
    public sealed class Argon2Settings
    {
        /// <summary>OWASP's minimum recommendation: 19 MiB, 2 iterations, one lane (about 100 ms on a development machine).</summary>
        public const int DefaultMemoryKib = 19456;
        public const int DefaultIterations = 2;
        public const int DefaultParallelism = 1;

        /// <summary>Memory in KiB (<c>argon2_memory_kib</c>).</summary>
        public int MemoryKib { get; set; } = DefaultMemoryKib;

        /// <summary>Passes over the memory (<c>argon2_iterations</c>).</summary>
        public int Iterations { get; set; } = DefaultIterations;

        /// <summary>Lanes (<c>argon2_parallelism</c>).</summary>
        public int Parallelism { get; set; } = DefaultParallelism;

        /// <summary>Hashes that may run at once; each holds <see cref="MemoryKib"/> while it does (<c>argon2_max_concurrent</c>, default the processor count).</summary>
        public int MaxConcurrent { get; set; } = Math.Max(1, Environment.ProcessorCount);

        /// <summary>
        /// <c>legacy_password_hashes</c>: <c>allow</c> (default) lets an account that has only the MD5 hash log in
        /// and upgrades it; <c>deny</c> refuses it until the password is reset.
        /// </summary>
        public bool AllowLegacyHashes { get; set; } = true;

        /// <summary>Reads the <c>[Security]</c> section. A missing section or key gives the default; a value that is not usable throws.</summary>
        public static Argon2Settings From(IConfig security)
        {
            Argon2Settings settings = new Argon2Settings();
            if (security == null)
                return settings;

            settings.MemoryKib = security.GetInt("argon2_memory_kib", settings.MemoryKib);
            settings.Iterations = security.GetInt("argon2_iterations", settings.Iterations);
            settings.Parallelism = security.GetInt("argon2_parallelism", settings.Parallelism);
            settings.MaxConcurrent = security.GetInt("argon2_max_concurrent", settings.MaxConcurrent);

            string legacy = security.GetString("legacy_password_hashes", "allow").Trim().ToLowerInvariant();
            if (legacy == "allow")
                settings.AllowLegacyHashes = true;
            else if (legacy == "deny")
                settings.AllowLegacyHashes = false;
            else
                throw new ArgumentException("[Security] legacy_password_hashes must be 'allow' or 'deny'.");

            settings.Validate();
            return settings;
        }

        /// <summary>Throws when a value is outside what <see cref="PhcString"/> would accept back.</summary>
        public void Validate()
        {
            if (Parallelism < 1 || Parallelism > PhcString.MaxParallelism)
                throw new ArgumentException("[Security] argon2_parallelism must be 1 to " + PhcString.MaxParallelism + ".");
            if (Iterations < 1 || Iterations > PhcString.MaxIterations)
                throw new ArgumentException("[Security] argon2_iterations must be 1 to " + PhcString.MaxIterations + ".");
            if (MemoryKib < 8 * Parallelism || MemoryKib > PhcString.MaxMemoryKib)
                throw new ArgumentException("[Security] argon2_memory_kib must be " + (8 * Parallelism) + " to " + PhcString.MaxMemoryKib + ".");
            if (MaxConcurrent < 1)
                throw new ArgumentException("[Security] argon2_max_concurrent must be at least 1.");
        }
    }
}

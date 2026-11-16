using System;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;

namespace Halcyon.Security
{
    /// <summary>
    /// Argon2id (RFC 9106) over the login secret, as PHC strings, on BouncyCastle's managed implementation (ADR 0021).
    /// <see cref="Hash"/> makes a string with a random 16-byte salt and the configured cost; <see cref="Verify"/> reads
    /// the cost from the string it is given; <see cref="NeedsRehash"/> says whether a stored string is below what is configured now.
    ///
    /// Each computation holds <see cref="Argon2Settings.MemoryKib"/> while it runs, so at most
    /// <see cref="Argon2Settings.MaxConcurrent"/> run at once and the rest wait. The synchronous methods block the calling thread
    /// while they wait; the <c>Async</c> ones do not.
    ///
    /// Nothing here logs or throws a secret, a salt or a hash.
    /// </summary>
    public sealed class Argon2idHasher
    {
        public const int SaltLength = 16;
        public const int HashLength = 32;

        private readonly SemaphoreSlim m_slots;
        private volatile PhcString m_dummy;
        private long m_computations;
        private int m_running;
        private int m_peak;

        public Argon2Settings Settings { get; }

        public Argon2idHasher() : this(new Argon2Settings())
        {
        }

        public Argon2idHasher(Argon2Settings settings)
        {
            settings.Validate();
            Settings = settings;
            m_slots = new SemaphoreSlim(settings.MaxConcurrent, settings.MaxConcurrent);
        }

        /// <summary>How many Argon2id computations have run (hashes, verifications and dummy runs).</summary>
        public long Computations
        {
            get { return Interlocked.Read(ref m_computations); }
        }

        /// <summary>The most computations that have been running at the same moment.</summary>
        public int PeakConcurrency
        {
            get { return Volatile.Read(ref m_peak); }
        }

        /// <summary>The PHC string for the secret, with a new random salt and the configured parameters.</summary>
        public string Hash(string secret)
        {
            m_slots.Wait();
            try
            {
                return HashCore(secret);
            }
            finally
            {
                m_slots.Release();
            }
        }

        public async Task<string> HashAsync(string secret)
        {
            await m_slots.WaitAsync().ConfigureAwait(false);
            try
            {
                return HashCore(secret);
            }
            finally
            {
                m_slots.Release();
            }
        }

        /// <summary>
        /// True when the secret is the one the PHC string was made from. False for a wrong secret and for a string
        /// that is malformed: a damaged row is a failed login, not an exception.
        /// </summary>
        public bool Verify(string secret, string phc)
        {
            if (secret == null || !PhcString.TryParse(phc, out PhcString parsed))
                return false;

            m_slots.Wait();
            try
            {
                return VerifyCore(secret, parsed);
            }
            finally
            {
                m_slots.Release();
            }
        }

        public async Task<bool> VerifyAsync(string secret, string phc)
        {
            if (secret == null || !PhcString.TryParse(phc, out PhcString parsed))
                return false;

            await m_slots.WaitAsync().ConfigureAwait(false);
            try
            {
                return VerifyCore(secret, parsed);
            }
            finally
            {
                m_slots.Release();
            }
        }

        /// <summary>
        /// True when the stored string should be replaced after a successful login: any parameter is below the configured
        /// one, or the salt or hash is shorter than this hasher makes, or the string cannot be read at all.
        /// </summary>
        public bool NeedsRehash(string phc)
        {
            if (!PhcString.TryParse(phc, out PhcString parsed))
                return true;

            return parsed.MemoryKib < Settings.MemoryKib
                || parsed.Iterations < Settings.Iterations
                || parsed.Parallelism < Settings.Parallelism
                || parsed.Salt.Length < SaltLength
                || parsed.Hash.Length < HashLength;
        }

        /// <summary>
        /// Does the work of a verification that is not needed, at the configured cost, so that a login for a name that does
        /// not exist takes as long as one that does (ADR 0021 point 8).
        /// </summary>
        public void RunDummyVerification()
        {
            m_slots.Wait();
            try
            {
                // Made on first use, at the configured cost; the secret is never the one it was made from, so the
                // verification is always false. It is the time that matters.
                PhcString dummy = m_dummy;
                if (dummy == null)
                {
                    byte[] random = RandomNumberGenerator.GetBytes(HashLength);
                    dummy = HashToPhc(Convert.ToHexString(random).ToLowerInvariant());
                    m_dummy = dummy;
                }

                VerifyCore(new string('0', LoginSecret.HexLength), dummy);
            }
            finally
            {
                m_slots.Release();
            }
        }

        private string HashCore(string secret)
        {
            return HashToPhc(secret).ToString();
        }

        private PhcString HashToPhc(string secret)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(SaltLength);
            byte[] tag = Compute(secret, salt, Settings.MemoryKib, Settings.Iterations, Settings.Parallelism, HashLength);
            return new PhcString(Settings.MemoryKib, Settings.Iterations, Settings.Parallelism, salt, tag);
        }

        private bool VerifyCore(string secret, PhcString stored)
        {
            byte[] tag = Compute(secret, stored.Salt, stored.MemoryKib, stored.Iterations, stored.Parallelism, stored.Hash.Length);
            return CryptographicOperations.FixedTimeEquals(tag, stored.Hash);
        }

        private byte[] Compute(string secret, byte[] salt, int memoryKib, int iterations, int parallelism, int length)
        {
            return Compute(Encoding.UTF8.GetBytes(secret), salt, null, null, memoryKib, iterations, parallelism, length);
        }

        /// <summary>The RFC 9106 construction with the optional secret and associated data, for the test vector.</summary>
        internal byte[] Compute(byte[] password, byte[] salt, byte[] secret, byte[] additional, int memoryKib, int iterations, int parallelism, int length)
        {
            int running = Interlocked.Increment(ref m_running);
            Interlocked.Increment(ref m_computations);
            int peak;
            while (running > (peak = Volatile.Read(ref m_peak)) && Interlocked.CompareExchange(ref m_peak, running, peak) != peak)
            {
            }

            try
            {
                Argon2Parameters.Builder builder = new Argon2Parameters.Builder(Argon2Parameters.Argon2id)
                    .WithVersion(Argon2Parameters.Version13)
                    .WithMemoryAsKB(memoryKib)
                    .WithIterations(iterations)
                    .WithParallelism(parallelism)
                    .WithSalt(salt);
                if (secret != null)
                    builder = builder.WithSecret(secret);
                if (additional != null)
                    builder = builder.WithAdditional(additional);

                Argon2BytesGenerator generator = new Argon2BytesGenerator();
                generator.Init(builder.Build());

                byte[] tag = new byte[length];
                generator.GenerateBytes(password, tag);
                return tag;
            }
            finally
            {
                Interlocked.Decrement(ref m_running);
            }
        }
    }
}

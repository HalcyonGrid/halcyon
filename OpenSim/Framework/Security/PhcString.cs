using System;
using System.Globalization;
using System.Text;

namespace Halcyon.Security
{
    /// <summary>
    /// The PHC string format for Argon2id: <c>$argon2id$v=19$m=19456,t=2,p=1$salt$hash</c>, with the salt and the hash in
    /// base64 without padding, as the PHC string format specification says. Written by hand (ADR 0021) so that the
    /// parameters travel with each hash. Decoding is strict: anything that is not exactly this shape, an unknown version,
    /// or a cost no operator would choose (a hostile or corrupt row must not make the server allocate gigabytes) is refused.
    /// </summary>
    public sealed class PhcString
    {
        public const int Version = 19;          // 0x13, the only version of Argon2 that is current (RFC 9106)
        public const int MaxMemoryKib = 1048576; // 1 GiB
        public const int MaxIterations = 64;
        public const int MaxParallelism = 16;
        public const int MinSaltLength = 8;
        public const int MaxSaltLength = 64;
        public const int MinHashLength = 16;
        public const int MaxHashLength = 128;

        public int MemoryKib { get; }
        public int Iterations { get; }
        public int Parallelism { get; }
        public byte[] Salt { get; }
        public byte[] Hash { get; }

        public PhcString(int memoryKib, int iterations, int parallelism, byte[] salt, byte[] hash)
        {
            MemoryKib = memoryKib;
            Iterations = iterations;
            Parallelism = parallelism;
            Salt = salt;
            Hash = hash;
        }

        public override string ToString()
        {
            return "$argon2id$v=" + Version.ToString(CultureInfo.InvariantCulture)
                + "$m=" + MemoryKib.ToString(CultureInfo.InvariantCulture)
                + ",t=" + Iterations.ToString(CultureInfo.InvariantCulture)
                + ",p=" + Parallelism.ToString(CultureInfo.InvariantCulture)
                + "$" + ToBase64(Salt) + "$" + ToBase64(Hash);
        }

        /// <summary>Parses a PHC string; false, and no exception, for anything malformed or out of range.</summary>
        public static bool TryParse(string text, out PhcString result)
        {
            result = null;
            if (string.IsNullOrEmpty(text) || text.Length > 512)
                return false;

            // A leading '$' gives an empty first field.
            string[] fields = text.Split('$');
            if (fields.Length != 6 || fields[0].Length != 0 || fields[1] != "argon2id")
                return false;

            if (fields[2] != "v=" + Version.ToString(CultureInfo.InvariantCulture))
                return false;

            string[] parameters = fields[3].Split(',');
            if (parameters.Length != 3)
                return false;

            if (!TryParseNumber(parameters[0], "m=", out int memory)
                || !TryParseNumber(parameters[1], "t=", out int iterations)
                || !TryParseNumber(parameters[2], "p=", out int parallelism))
                return false;

            if (parallelism < 1 || parallelism > MaxParallelism
                || iterations < 1 || iterations > MaxIterations
                || memory < 8 * parallelism || memory > MaxMemoryKib)
                return false;

            if (!TryFromBase64(fields[4], out byte[] salt) || salt.Length < MinSaltLength || salt.Length > MaxSaltLength)
                return false;
            if (!TryFromBase64(fields[5], out byte[] hash) || hash.Length < MinHashLength || hash.Length > MaxHashLength)
                return false;

            result = new PhcString(memory, iterations, parallelism, salt, hash);
            return true;
        }

        private static bool TryParseNumber(string field, string prefix, out int value)
        {
            value = 0;
            if (!field.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            string digits = field.Substring(prefix.Length);

            // Canonical decimal only: no sign, no spaces, no leading zero, at most nine digits.
            if (digits.Length == 0 || digits.Length > 9 || (digits.Length > 1 && digits[0] == '0'))
                return false;
            foreach (char c in digits)
            {
                if (c < '0' || c > '9')
                    return false;
            }

            value = int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
            return true;
        }

        private static string ToBase64(byte[] data)
        {
            return Convert.ToBase64String(data).TrimEnd('=');
        }

        private static bool TryFromBase64(string text, out byte[] data)
        {
            data = null;
            if (text.Length == 0 || text.Length % 4 == 1)
                return false;

            foreach (char c in text)
            {
                bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '+' || c == '/';
                if (!ok)
                    return false;
            }

            string padded = text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=');
            byte[] decoded;
            try
            {
                decoded = Convert.FromBase64String(padded);
            }
            catch (FormatException)
            {
                return false;
            }

            // One string for one value: refuse a tail whose unused bits are not zero.
            if (ToBase64(decoded) != text)
                return false;

            data = decoded;
            return true;
        }
    }
}

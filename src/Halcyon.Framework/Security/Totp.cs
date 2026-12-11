using System;
using System.Security.Cryptography;
using System.Text;

namespace Halcyon.Security
{
    /// <summary>
    /// The code function of two-factor login (ADR 0051 decision 12.2, brief 123 item C5 stage 1): RFC 4226's HOTP and RFC 6238's time-based codes with HMAC-SHA-1, six digits, a 30 second step and a 160-bit key, which are
    /// the defaults of the <c>otpauth</c> key format, so that an authenticator app needs no setting changed. Written here, on <see cref="HMACSHA1"/>, because it is forty lines and no package is worth carrying for it.
    /// SHA-1 is the algorithm every authenticator app supports; used as an HMAC, its known weakness against collisions does not matter.
    /// </summary>
    public static class Totp
    {
        /// <summary>The digits of a code.</summary>
        public const int Digits = 6;

        /// <summary>How long a code lasts, in seconds.</summary>
        public const int PeriodSeconds = 30;

        /// <summary>The size of a key, in bytes (160 bits).</summary>
        public const int KeyBytes = 20;

        private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        /// <summary>A new random key.</summary>
        public static byte[] NewKey()
        {
            return RandomNumberGenerator.GetBytes(KeyBytes);
        }

        /// <summary>The step of a time (seconds since the epoch): the counter of RFC 6238.</summary>
        public static long StepAt(long unixSeconds)
        {
            return unixSeconds / PeriodSeconds;
        }

        /// <summary>The code of a key at a time.</summary>
        public static string Code(byte[] key, long unixSeconds, int digits = Digits)
        {
            return Hotp(key, StepAt(unixSeconds), digits);
        }

        /// <summary>RFC 4226's HOTP: the code of a key for a counter, with its leading zeros.</summary>
        public static string Hotp(byte[] key, long counter, int digits = Digits)
        {
            if (key == null)
                throw new ArgumentNullException(nameof(key));
            if (digits < 6 || digits > 9)
                throw new ArgumentOutOfRangeException(nameof(digits));

            Span<byte> message = stackalloc byte[8];
            for (int i = 7; i >= 0; i--)
            {
                message[i] = (byte)(counter & 0xff);
                counter >>= 8;
            }

            Span<byte> mac = stackalloc byte[20];
            HMACSHA1.HashData(key, message, mac);
            long modulus = 1;
            for (int i = 0; i < digits; i++)
                modulus *= 10;
            return (Truncate(mac) % modulus).ToString().PadLeft(digits, '0');
        }

        /// <summary>RFC 4226's dynamic truncation: the four bytes at the offset the last nibble gives, with the top bit dropped.</summary>
        public static int Truncate(ReadOnlySpan<byte> hmac)
        {
            if (hmac.Length < 20)
                throw new ArgumentException("An HMAC-SHA-1 is 20 bytes.", nameof(hmac));
            int offset = hmac[hmac.Length - 1] & 0x0f;
            return ((hmac[offset] & 0x7f) << 24) | (hmac[offset + 1] << 16) | (hmac[offset + 2] << 8) | hmac[offset + 3];
        }

        /// <summary>
        /// Whether <paramref name="presented"/> is the code of a step the window accepts: the step of <paramref name="unixSeconds"/> and the one either side, but only a step above <paramref name="afterStep"/>
        /// (the last step the account accepted: a step is accepted once). The three codes are always compared, in fixed time. <paramref name="step"/> is the step that matched.
        /// </summary>
        public static bool TryMatch(byte[] key, string presented, long unixSeconds, long afterStep, out long step)
        {
            step = 0;
            if (key == null || presented == null || presented.Length != Digits)
                return false;
            foreach (char c in presented)
            {
                if (c < '0' || c > '9')
                    return false;
            }

            byte[] typed = Encoding.ASCII.GetBytes(presented);
            long now = StepAt(unixSeconds);
            long matched = 0;
            bool found = false;
            for (long candidate = now - 1; candidate <= now + 1; candidate++)
            {
                bool equal = CryptographicOperations.FixedTimeEquals(typed, Encoding.ASCII.GetBytes(Hotp(key, candidate)));
                if (equal && candidate > afterStep && !found)
                {
                    found = true;
                    matched = candidate;
                }
            }

            step = matched;
            return found;
        }

        /// <summary>RFC 4648 base 32, upper case, no padding: what an authenticator app reads and a resident types.</summary>
        public static string Base32(byte[] data)
        {
            if (data == null)
                throw new ArgumentNullException(nameof(data));

            StringBuilder text = new StringBuilder((data.Length * 8 + 4) / 5);
            int buffer = 0;
            int bits = 0;
            foreach (byte b in data)
            {
                buffer = (buffer << 8) | b;
                bits += 8;
                while (bits >= 5)
                {
                    text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                    bits -= 5;
                }
                buffer &= (1 << bits) - 1;
            }
            if (bits > 0)
                text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
            return text.ToString();
        }

        /// <summary>Reads base 32 in either letter case, with spaces, dashes and padding left out. False for any other character.</summary>
        public static bool TryDecodeBase32(string text, out byte[] bytes)
        {
            bytes = null;
            if (text == null)
                return false;

            System.IO.MemoryStream result = new System.IO.MemoryStream();
            int buffer = 0;
            int bits = 0;
            foreach (char c in text)
            {
                if (c == ' ' || c == '-' || c == '=')
                    continue;
                int value = c >= 'A' && c <= 'Z' ? c - 'A' : c >= 'a' && c <= 'z' ? c - 'a' : c >= '2' && c <= '7' ? c - '2' + 26 : -1;
                if (value < 0)
                    return false;
                buffer = (buffer << 5) | value;
                bits += 5;
                if (bits >= 8)
                {
                    result.WriteByte((byte)((buffer >> (bits - 8)) & 0xff));
                    bits -= 8;
                    buffer &= (1 << bits) - 1;
                }
            }

            bytes = result.ToArray();
            return true;
        }
    }
}

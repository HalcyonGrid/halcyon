using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Halcyon.Framework.Communications.Services
{
    /// <summary>
    /// An invitation code (ADR 0051 decision 5.1): 20 characters of Crockford's base 32 (100 random bits), shown in four groups of five, shown once when it is made and stored only as its SHA-256. A resident
    /// types or pastes it in any letter case, with spaces or dashes anywhere (the owner's rule: input is forgiven, output is strict).
    /// </summary>
    public static class InviteCodes
    {
        public const int Length = 20;

        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        /// <summary>Longer than this is no code however it is spelled, and is refused before any work is done on it.</summary>
        private const int LongestTyped = 256;

        /// <summary>A new code in its display form, <c>XXXXX-XXXXX-XXXXX-XXXXX</c>, from a cryptographic random source.</summary>
        public static string Generate()
        {
            StringBuilder code = new StringBuilder(Length + 3);
            for (int i = 0; i < Length; i++)
            {
                if (i > 0 && i % 5 == 0)
                    code.Append('-');
                code.Append(Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]);
            }

            return code.ToString();
        }

        /// <summary>
        /// The code as the store knows it (20 upper-case characters of the alphabet), or false when what was typed cannot be a code. Any letter case; white space and dashes of any kind anywhere are ignored; full-width
        /// characters count as their plain forms; O is read as 0, I and L as 1 (Crockford), so a misread character does not make a right code wrong.
        /// </summary>
        public static bool TryNormalise(string typed, out string normalised)
        {
            normalised = null;
            if (String.IsNullOrWhiteSpace(typed) || typed.Length > LongestTyped)
                return false;

            string text;
            try
            {
                text = typed.Normalize(NormalizationForm.FormKC);
            }
            catch (ArgumentException)
            {
                // An unpaired surrogate is not text.
                return false;
            }

            StringBuilder code = new StringBuilder(Length);
            foreach (char c in text)
            {
                if (Char.IsWhiteSpace(c) || c == '-' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.DashPunctuation)
                    continue;

                char u = c >= 'a' && c <= 'z' ? (char)(c - 32) : c;
                switch (u)
                {
                    case 'O':
                        u = '0';
                        break;
                    case 'I':
                    case 'L':
                        u = '1';
                        break;
                }

                if (Alphabet.IndexOf(u) < 0 || code.Length >= Length)
                    return false;
                code.Append(u);
            }

            if (code.Length != Length)
                return false;

            normalised = code.ToString();
            return true;
        }

        /// <summary>The SHA-256 of a normalised code, as 64 lower-case hexadecimal characters: all the store keeps.</summary>
        public static string Hash(string normalised)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalised ?? String.Empty))).ToLowerInvariant();
        }
    }
}

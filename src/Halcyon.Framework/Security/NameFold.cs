using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Halcyon.Security
{
    /// <summary>
    /// A name as the user table's collation reads it, folded in this process: the key the login throttle counts a name by when no database is there to compute the real one (a store with no
    /// <c>WEIGHT_STRING</c>, a call that failed, a test's stand-in store). The user table's name columns (<c>users.username</c>, <c>users.lastname</c>) are <c>utf8mb4_unicode_520_ci</c>: case and
    /// accent blind, trailing spaces ignored, compared one column at a time. The database's own answer (<c>MySQLUserData.ReadNameKey</c>, a <c>WEIGHT_STRING</c> of each column's text) is the
    /// preferred key and is exact; this fold matches the collation as closely as .NET's Unicode tables allow, and not further:
    /// <list type="bullet">
    /// <item>Done: trailing spaces cut (the collation pads), compatibility decomposition (full-width and half-width forms, ligatures such as the fi one), combining marks dropped (accents), case folded by
    /// upper-casing and lower-casing (so the final sigma and the sigma are one), control and format characters dropped (the collation ignores them), katakana read as hiragana, and the sharp s, the
    /// ae and oe ligatures and the letters with a stroke (o, l, d, h, t) read as the collation reads them.</item>
    /// <item>Not done: a collation's other primary-weight equivalences that .NET has no table for (for example Latin letters that the collation sorts under another letter, such as the Icelandic eth and thorn
    /// when it does so, and the many historic and rare letters), contractions and expansions of scripts outside Latin, Greek, Cyrillic and kana, and any character the .NET release's Unicode data does not know that the
    /// database's does. Two names this fold keeps apart may be one account's to the database; the throttle then counts them under two keys, which is the shortfall this fold has and the database route does not.</item>
    /// </list>
    /// </summary>
    public static class NameFold
    {
        /// <summary>The most characters of a name part the key reads: a name part is at most 32 characters, so a longer one is no account's, and an unbounded one must not cost unbounded work.</summary>
        public const int MaxCodePoints = 256;

        private static readonly Dictionary<int, string> s_expansions = new Dictionary<int, string>
        {
            [0x00DF] = "ss",    // sharp s
            [0x00E6] = "ae",    // ae ligature
            [0x0153] = "oe",    // oe ligature
            [0x00F8] = "o",     // o with a stroke
            [0x0142] = "l",     // l with a stroke
            [0x0111] = "d",     // d with a stroke
            [0x00F0] = "d",     // eth
            [0x0127] = "h",     // h with a stroke
            // The Cyrillic letters the collation reads as their accent-free letter (it keeps the others, such as the i with a breve, apart): e with a grave or a diaeresis, i with a grave or a macron,
            // ghe with an upturn, zhe with a breve, u with a macron.
            [0x0450] = "\u0435", [0x0451] = "\u0435", [0x045D] = "\u0438", [0x04E3] = "\u0438", [0x0491] = "\u0433", [0x04C2] = "\u0436", [0x04EF] = "\u0443",
        };

        // The small kana, read as the full-size ones (the collation does), after the katakana have been read as hiragana.
        private const string SmallKana = "\u3041\u3043\u3045\u3047\u3049\u3063\u3083\u3085\u3087\u308E\u3095\u3096";
        private const string FullKana = "\u3042\u3044\u3046\u3048\u304A\u3064\u3084\u3086\u3088\u308F\u304B\u3051";

        /// <summary>One name part (the first or the last name) as the collation reads it: see the class summary. Null reads as empty.</summary>
        public static string Fold(string part)
        {
            if (String.IsNullOrEmpty(part))
                return String.Empty;

            StringBuilder folded = new StringBuilder(part.Length);
            int taken = 0;
            foreach (Rune letter in TrimPad(part).EnumerateRunes())
            {
                if (++taken > MaxCodePoints)
                    break;

                foreach (Rune rune in Decompose(letter))
                {
                    UnicodeCategory category = Rune.GetUnicodeCategory(rune);
                    if (category == UnicodeCategory.NonSpacingMark || category == UnicodeCategory.EnclosingMark || (category == UnicodeCategory.Format && rune.Value != 0x00AD))
                        continue;
                    if (category == UnicodeCategory.Control && !(rune.Value >= 0x09 && rune.Value <= 0x0D))
                        continue;

                    Rune lower = Rune.ToLowerInvariant(Rune.ToUpperInvariant(rune));
                    if (lower.Value >= 0x30A1 && lower.Value <= 0x30F6)
                        lower = new Rune(lower.Value - 0x60);   // katakana to hiragana
                    int small = lower.Value < 0x10000 ? SmallKana.IndexOf((char)lower.Value) : -1;
                    if (small >= 0)
                        lower = new Rune(FullKana[small]);
                    if (s_expansions.TryGetValue(lower.Value, out string expansion))
                        folded.Append(expansion);
                    else
                        folded.Append(lower.ToString());
                }
            }

            return TrimPad(folded.ToString());
        }

        /// <summary>
        /// A character as the letter and the marks it is made of (compatibility decomposition), except a Cyrillic or Greek-extended letter, which the collation keeps as its own letter (a Cyrillic i with a breve is not an i)
        /// and which stays whole. A character that cannot be decomposed (a lone surrogate, a non-character) is itself.
        /// </summary>
        private static IEnumerable<Rune> Decompose(Rune letter)
        {
            if (letter.Value >= 0x0400 && letter.Value <= 0x052F)
                return new[] { letter };
            if (letter.Value == 0x013F || letter.Value == 0x0140)
                return new[] { new Rune('l') };         // l with a middle dot is an l
            if (letter.Value == 0x037A)
                return new[] { new Rune(0x03B9) };      // Greek ypogegrammeni is an iota

            try
            {
                string decomposed = letter.ToString().Normalize(NormalizationForm.FormKD);
                // A spacing mark (the diaeresis, the macron, the kana voicing marks) decomposes to a space and a combining mark: the collation keeps it a character of its own.
                return decomposed.Length > 1 && decomposed[0] == ' ' ? new[] { letter } : decomposed.EnumerateRunes();
            }
            catch (ArgumentException)
            {
                return new[] { letter };
            }
        }

        /// <summary>The key of an account's name as the user table compares it: the first and last names, each folded, kept apart (the table compares the two columns one at a time).</summary>
        public static string Key(string first, string last)
        {
            return "fold:" + Fold(first) + "\u001f" + Fold(last);
        }

        /// <summary>The name part without the trailing spaces the collation ignores (it pads the shorter text with spaces); leading spaces are significant and stay.</summary>
        public static string TrimPad(string part)
        {
            return part == null ? String.Empty : part.TrimEnd(' ');
        }
    }
}

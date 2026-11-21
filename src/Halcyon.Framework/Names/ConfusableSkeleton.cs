using System;
using System.Globalization;
using System.Text;

namespace Halcyon.Framework.Names
{
    /// <summary>
    /// The confusable skeleton of a name (handoff brief 62, part B; Unicode Technical Standard 39, section 4): two names whose skeletons are equal look alike. The text is decomposed (NFD), the characters
    /// that draw nothing (<c>Default_Ignorable_Code_Point</c>: zero width and direction characters, variation selectors, soft hyphen) are dropped, every character that has a prototype in confusables.txt is replaced by it
    /// ("0" and "1" and "I" are the prototypes of the capital O and of l; Cyrillic "а" is Latin "a"; the mathematical and fullwidth letters are the plain ones; "m" is "rn"), the result is decomposed again and
    /// case folded. The data is generated from the Unicode Consortium's own files (<see cref="UnicodeNameData"/>, tools/Halcyon.UnicodeData); nothing is read at run time.
    ///
    /// <para><b>Two keys, because the table is for any case and a name's case does not matter.</b> The table maps the capital I to l (so "BilI" looks like "Bill") but the small m to "rn" and the Cyrillic small
    /// "н" to a small-capital h, where the capital "Н" is H: lowering first loses the first, lowering last loses the others ("Admin" is "adrnin" and "ADMIN" is "admln"). So a text has the key of its skeleton
    /// lowered last (<see cref="Of"/>) and the key of its lowered text's skeleton (<see cref="OfFolded"/>), and two names look alike when either key is equal (<see cref="AreAlike"/>, <see cref="Keys"/>).</para>
    ///
    /// <para>The cost is bounded: the input is at most <see cref="MaxInputLength"/> UTF-16 units (a name is at most a few dozen), the tables are static spans searched in place (13 comparisons a character)
    /// and a call allocates a few strings the size of the input, no table.</para>
    /// </summary>
    public static class ConfusableSkeleton
    {
        /// <summary>The longest text the skeleton is taken of, in UTF-16 units. A name is 32 characters, a user name 65, a pattern 64; a longer text is refused, never worked on.</summary>
        public const int MaxInputLength = 256;

        /// <summary>
        /// The skeleton of <paramref name="text"/> as it is written, then lower-cased: the first of a name's two keys. An unpaired surrogate is the replacement character. Null and empty are empty.
        /// </summary>
        /// <exception cref="ArgumentException">The text is longer than <see cref="MaxInputLength"/>.</exception>
        public static string Of(string text)
        {
            return Skeleton(text, false);
        }

        /// <summary>The skeleton of the text lower-cased first: the second of a name's two keys (see the class remarks).</summary>
        /// <exception cref="ArgumentException">The text is longer than <see cref="MaxInputLength"/>.</exception>
        public static string OfFolded(string text)
        {
            return Skeleton(text, true);
        }

        /// <summary>The distinct keys of a name: one or two strings. A name is a look-alike of another when they share a key.</summary>
        public static string[] Keys(string text)
        {
            string first = Of(text);
            string second = OfFolded(text);
            return string.Equals(first, second, StringComparison.Ordinal) ? new[] { first } : new[] { first, second };
        }

        /// <summary>
        /// Whether the two names look alike: <b>exactly when the sets of their keys (<see cref="Keys"/>) intersect</b>, in whichever position the shared key stands in each (the unfolded key of one may be the folded key
        /// of the other: "Il" and "iI" share "il"). It is symmetric, and it is the rule the <c>name_skeletons</c> table applies (the keys of a name are recorded and a new name is refused when another owner holds one of its
        /// keys), so accounts, groups, regions, estates, the display-name search and the Resident check are all as strict as one another.
        /// </summary>
        public static bool AreAlike(string a, string b)
        {
            return AreAlike(Keys(a), Keys(b));
        }

        /// <summary>The same test over keys already taken (<see cref="Keys"/>), for a caller that compares one name with many.</summary>
        public static bool AreAlike(string[] keysOfA, string[] keysOfB)
        {
            foreach (string key in keysOfA)
            {
                if (Array.IndexOf(keysOfB, key) >= 0)
                    return true;
            }

            return false;
        }

        /// <summary>The prototype confusables.txt replaces the character with (one step, as the skeleton does), or null when it has none.</summary>
        public static string PrototypeOf(Rune rune)
        {
            int index = IndexOfSource(rune.Value);
            if (index < 0)
                return null;

            ReadOnlySpan<int> offsets = UnicodeNameData.ConfusableOffsets;
            return UnicodeNameData.ConfusableTargets.Substring(offsets[index], offsets[index + 1] - offsets[index]);
        }

        private static string Skeleton(string text, bool foldFirst)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;
            if (text.Length > MaxInputLength)
                throw new ArgumentException("A name is at most " + MaxInputLength + " UTF-16 units long.", nameof(text));

            StringBuilder mapped = new StringBuilder(text.Length + 8);
            foreach (Rune rune in Decomposed(foldFirst ? text.ToLowerInvariant() : text).EnumerateRunes())
            {
                if (NameCharacters.IsDefaultIgnorable(rune))
                    continue;

                int index = IndexOfSource(rune.Value);
                if (index < 0)
                {
                    mapped.Append(rune.ToString());
                }
                else
                {
                    ReadOnlySpan<int> offsets = UnicodeNameData.ConfusableOffsets;
                    mapped.Append(UnicodeNameData.ConfusableTargets, offsets[index], offsets[index + 1] - offsets[index]);
                }
            }

            return Decomposed(mapped.ToString().ToLowerInvariant());
        }

        /// <summary>
        /// The key a reserved name pattern is compared by: <see cref="Of"/> with the combining marks removed. That is wider than the uniqueness key on purpose: confusables.txt maps the O with a stroke to O and a
        /// combining stroke, so without this step <c>*halcyon*</c> would let "HALCØN" and "Hälcyon" through.
        /// </summary>
        public static string ForPatterns(string text, bool foldFirst = false)
        {
            string skeleton = Skeleton(text, foldFirst);
            if (skeleton.Length == 0)
                return skeleton;

            StringBuilder without = new StringBuilder(skeleton.Length);
            foreach (Rune rune in skeleton.EnumerateRunes())
            {
                switch (Rune.GetUnicodeCategory(rune))
                {
                    case UnicodeCategory.NonSpacingMark:
                    case UnicodeCategory.SpacingCombiningMark:
                    case UnicodeCategory.EnclosingMark:
                        break;
                    default:
                        without.Append(rune.ToString());
                        break;
                }
            }

            return without.ToString();
        }

        /// <summary>NFD, after any unpaired surrogate is made the replacement character (the normaliser refuses one).</summary>
        private static string Decomposed(string text)
        {
            bool unpaired = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsSurrogate(text[i]))
                {
                    if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                        i++;
                    else
                    {
                        unpaired = true;
                        break;
                    }
                }
            }

            if (unpaired)
            {
                StringBuilder clean = new StringBuilder(text.Length);
                for (int i = 0; i < text.Length; i++)
                {
                    if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    {
                        clean.Append(text[i]).Append(text[i + 1]);
                        i++;
                    }
                    else
                    {
                        clean.Append(char.IsSurrogate(text[i]) ? '�' : text[i]);
                    }
                }

                text = clean.ToString();
            }

            try
            {
                return text.Normalize(NormalizationForm.FormD);
            }
            catch (ArgumentException)
            {
                // A non-character (U+FFFE, U+FFFF, U+FDD0 to U+FDEF) cannot be normalised: it is the replacement character, as an unpaired surrogate is.
                StringBuilder clean = new StringBuilder(text.Length);
                foreach (Rune rune in text.EnumerateRunes())
                {
                    int v = rune.Value;
                    clean.Append(((v >= 0xFDD0 && v <= 0xFDEF) || (v & 0xFFFE) == 0xFFFE) ? "\uFFFD" : rune.ToString());
                }

                return clean.ToString().Normalize(NormalizationForm.FormD);
            }
        }

        private static int IndexOfSource(int value)
        {
            ReadOnlySpan<int> sources = UnicodeNameData.ConfusableSources;
            int low = 0;
            int high = sources.Length - 1;
            while (low <= high)
            {
                int middle = (low + high) >> 1;
                if (value < sources[middle])
                    high = middle - 1;
                else if (value > sources[middle])
                    low = middle + 1;
                else
                    return middle;
            }

            return -1;
        }
    }
}

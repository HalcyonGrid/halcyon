using System;
using System.Text;

namespace Halcyon.Framework.Names
{
    /// <summary>
    /// Which characters a name may hold or is blind to (handoff brief 62, part B), from the data generated out of the Unicode Consortium's files (<see cref="UnicodeNameData"/>): the UTS 39 identifier
    /// profile for an account name, and the default ignorable characters the confusable skeleton drops. Static tables, searched in place: nothing is allocated.
    /// </summary>
    public static class NameCharacters
    {
        /// <summary>
        /// Whether the profile allows the character in an account name: <c>Identifier_Status=Allowed</c> of UTS 39, plus the additions of ADR 0044 decision 1 as amended on 2026-11-22 (every <c>Unified_Ideograph</c>,
        /// and the letters of the small and historic kana blocks: <c>tools/Halcyon.UnicodeData/identifier-additions.txt</c>). That keeps the letters, marks and digits of the living scripts, the apostrophe, the hyphen-minus
        /// and a few more (U+002E, U+005F, U+00B7, U+2010, U+2019), and refuses whitespace of every kind, controls, format and invisible characters (direction marks, zero width joiners), symbols and emoji.
        /// The additions change what can be typed, never what is the same name: the skeleton is the one of confusables.txt, so 𠮷田 (U+20BB7) is the name 吉田 (U+5409) to the grid.
        /// </summary>
        public static bool IsAllowedInAccountName(Rune rune)
        {
            return InRanges(UnicodeNameData.IdentifierRanges, rune.Value) || InRanges(UnicodeNameData.ProfileAdditionRanges, rune.Value);
        }

        /// <summary>
        /// Whether the character is one the widening added (a Unified_Ideograph or a letter of the small and historic kana blocks): always a letter, though the runtime's own Unicode tables may be older than the
        /// generated data and call the newest of them unassigned. A name made of them alone is a name, and the people search keeps them.
        /// </summary>
        public static bool IsAddedLetter(Rune rune)
        {
            return InRanges(UnicodeNameData.ProfileAdditionRanges, rune.Value);
        }

        /// <summary>Whether the character has the Unicode property Default_Ignorable_Code_Point: it draws nothing, so a name with it looks like the name without it.</summary>
        public static bool IsDefaultIgnorable(Rune rune)
        {
            return InRanges(UnicodeNameData.DefaultIgnorableRanges, rune.Value);
        }

        /// <summary>
        /// Whether the character is not the full stop but is replaced, in the confusable skeleton, by something that is or holds a full stop, white space or a separator (the Arabic-Indic digit zero is "."). The user name
        /// of an account is <c>first.last</c>, so such a character in a name would let "Joe" + it + "Smith" pass for "Joe.Smith": an account name may not hold one. The full stop itself is the server's own rule
        /// (a first name has none), not this one.
        /// </summary>
        public static bool LooksLikeASeparator(Rune rune)
        {
            if (rune.Value == '.')
                return false;

            string prototype = ConfusableSkeleton.PrototypeOf(rune);
            if (prototype == null)
                return false;

            foreach (Rune r in prototype.EnumerateRunes())
            {
                if (r.Value == '.' || Rune.IsWhiteSpace(r) || Rune.GetUnicodeCategory(r) == System.Globalization.UnicodeCategory.SpaceSeparator)
                    return true;
            }

            return false;
        }

        /// <summary>Binary search in ranges stored as first, last, first, last, ... in increasing order.</summary>
        private static bool InRanges(ReadOnlySpan<int> ranges, int value)
        {
            int low = 0;
            int high = ranges.Length / 2 - 1;
            while (low <= high)
            {
                int middle = (low + high) >> 1;
                if (value < ranges[2 * middle])
                    high = middle - 1;
                else if (value > ranges[2 * middle + 1])
                    low = middle + 1;
                else
                    return true;
            }

            return false;
        }
    }
}

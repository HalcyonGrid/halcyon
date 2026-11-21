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
        /// Whether the profile (<c>Identifier_Status=Allowed</c>) allows the character in an account name. That keeps the letters, marks and digits of the living scripts, the apostrophe, the hyphen-minus and a few
        /// more (U+002E, U+005F, U+00B7, U+2010, U+2019), and refuses whitespace of every kind, controls, format and invisible characters (direction marks, zero width joiners), symbols and emoji.
        /// </summary>
        public static bool IsAllowedInAccountName(Rune rune)
        {
            return InRanges(UnicodeNameData.IdentifierRanges, rune.Value);
        }

        /// <summary>Whether the character has the Unicode property Default_Ignorable_Code_Point: it draws nothing, so a name with it looks like the name without it.</summary>
        public static bool IsDefaultIgnorable(Rune rune)
        {
            return InRanges(UnicodeNameData.DefaultIgnorableRanges, rune.Value);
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

using System;
using System.Globalization;
using System.Text;

namespace OpenSim.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// The text a resident types, as it is stored: no control (Cc), format (Cf: bidi overrides, zero width), surrogate (Cs, the unpaired ones: a pair is one
    /// character and is kept), private-use (Co) or unassigned (Cn) characters, and no line or paragraph separator. A notice's body and a charter keep their
    /// newlines. Names, role titles and descriptions, notice subjects and group names are one line. The one format character kept is U+200D, the zero
    /// width joiner, and only (1) between two ordinary characters (not control, format, unpaired surrogate, private-use, unassigned or a separator) of which (2) at
    /// least one is a pictograph (an emoji, a regional indicator, an emoji modifier), a variation selector or a combining mark (an Indic conjunct): that is what holds
    /// an emoji sequence (a family, a heart on fire) or a conjunct together. Between two letters or digits a joiner is invisible and would make "Adm" + joiner +
    /// "ins" read as "Admins", so it is dropped, as it is at an end, beside a format character or another joiner, and past the tenth in one string.
    /// </summary>
    internal static class GroupText
    {
        public static string Name(string text)
        {
            return Clean(text, false);
        }

        public static string Body(string text)
        {
            return Clean(text, true);
        }

        private static string Clean(string text, bool keepNewlines)
        {
            if (text == null)
                return String.Empty;

            StringBuilder kept = new StringBuilder(text.Length);
            int joiners = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    UnicodeCategory pair = CharUnicodeInfo.GetUnicodeCategory(text, i);
                    if (Allowed(pair))
                        kept.Append(c).Append(text[i + 1]);
                    i++;
                    continue;
                }

                if (c == ZeroWidthJoiner && joiners < MaxJoiners && JoinsAnEmojiOrAConjunct(text, i))
                {
                    kept.Append(c);
                    joiners++;
                    continue;
                }

                if (keepNewlines && (c == '\n' || c == '\r'))
                {
                    kept.Append(c);
                    continue;
                }

                if (char.IsSurrogate(c))
                    continue;   // unpaired

                if (Allowed(CharUnicodeInfo.GetUnicodeCategory(c)))
                    kept.Append(c);
            }

            return kept.ToString();
        }

        private const char ZeroWidthJoiner = '\u200D';

        private const int MaxJoiners = 10;

        /// <summary>
        /// Whether the joiner at <paramref name="at"/> has an ordinary character on each side, and at least one of them is a pictograph, a variation selector or a
        /// combining mark.
        /// </summary>
        private static bool JoinsAnEmojiOrAConjunct(string text, int at)
        {
            if (at == 0 || at + 1 >= text.Length)
                return false;

            int before = at - 1;
            if (char.IsLowSurrogate(text[before]) && before > 0 && char.IsHighSurrogate(text[before - 1]))
                before--;
            int after = at + 1;

            if (!Allowed(CharUnicodeInfo.GetUnicodeCategory(text, before)) || !Allowed(CharUnicodeInfo.GetUnicodeCategory(text, after)))
                return false;

            return JoinsWithAJoiner(text, before) || JoinsWithAJoiner(text, after);
        }

        private static bool JoinsWithAJoiner(string text, int index)
        {
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(text, index);
            if (category == UnicodeCategory.NonSpacingMark || category == UnicodeCategory.SpacingCombiningMark)
                return true;   // includes the variation selectors and the Indic viramas

            int codePoint = char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1])
                ? char.ConvertToUtf32(text[index], text[index + 1])
                : text[index];
            return IsPictographic(codePoint);
        }

        /// <summary>
        /// Extended_Pictographic (UTS 51), the regional indicators and the emoji modifiers, as ranges: the characters an emoji sequence is built from. Unassigned
        /// code points the property reserves for future emoji are included on purpose; the text keeps only assigned ones anyway.
        /// </summary>
        private static bool IsPictographic(int c)
        {
            switch (c)
            {
                case 0x00A9: case 0x00AE: case 0x203C: case 0x2049: case 0x2122: case 0x2139:
                case 0x2328: case 0x2388: case 0x23CF: case 0x24C2: case 0x25B6: case 0x25C0:
                case 0x2B50: case 0x2B55: case 0x3030: case 0x303D: case 0x3297: case 0x3299:
                case 0x1F12F: case 0x1F17E: case 0x1F17F: case 0x1F18E: case 0x1F21A: case 0x1F22F:
                    return true;
            }

            return InRange(c, 0x2194, 0x2199) || InRange(c, 0x21A9, 0x21AA) || InRange(c, 0x231A, 0x231B) || InRange(c, 0x23E9, 0x23F3)
                || InRange(c, 0x23F8, 0x23FA) || InRange(c, 0x25AA, 0x25AB) || InRange(c, 0x25FB, 0x25FE) || InRange(c, 0x2600, 0x27BF)
                || InRange(c, 0x2934, 0x2935) || InRange(c, 0x2B05, 0x2B07) || InRange(c, 0x2B1B, 0x2B1C)
                || InRange(c, 0x1F000, 0x1F0FF) || InRange(c, 0x1F10D, 0x1F10F) || InRange(c, 0x1F16C, 0x1F171) || InRange(c, 0x1F191, 0x1F19A)
                || InRange(c, 0x1F1AD, 0x1F1FF) /* with the regional indicators */ || InRange(c, 0x1F201, 0x1F20F) || InRange(c, 0x1F232, 0x1F23A)
                || InRange(c, 0x1F23C, 0x1F23F) || InRange(c, 0x1F249, 0x1F3FF) /* with the modifiers */ || InRange(c, 0x1F400, 0x1F53D)
                || InRange(c, 0x1F546, 0x1F64F) || InRange(c, 0x1F680, 0x1F6FF) || InRange(c, 0x1F774, 0x1F77F) || InRange(c, 0x1F7D5, 0x1F7FF)
                || InRange(c, 0x1F80C, 0x1F80F) || InRange(c, 0x1F848, 0x1F84F) || InRange(c, 0x1F85A, 0x1F85F) || InRange(c, 0x1F888, 0x1F88F)
                || InRange(c, 0x1F8AE, 0x1F8FF) || InRange(c, 0x1F90C, 0x1F93A) || InRange(c, 0x1F93C, 0x1F945) || InRange(c, 0x1F947, 0x1FAFF)
                || InRange(c, 0x1FC00, 0x1FFFD);
        }

        private static bool InRange(int c, int low, int high)
        {
            return c >= low && c <= high;
        }

        private static bool Allowed(UnicodeCategory category)
        {
            switch (category)
            {
                case UnicodeCategory.Control:
                case UnicodeCategory.Format:
                case UnicodeCategory.Surrogate:
                case UnicodeCategory.PrivateUse:
                case UnicodeCategory.OtherNotAssigned:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                    return false;
                default:
                    return true;
            }
        }
    }
}

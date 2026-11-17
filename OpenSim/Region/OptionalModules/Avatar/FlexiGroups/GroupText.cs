using System;
using System.Globalization;
using System.Text;

namespace OpenSim.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// The text a resident types, as it is stored: no control (Cc), format (Cf: bidi overrides, zero width), surrogate (Cs, the unpaired ones: a pair is one
    /// character and is kept), private-use (Co) or unassigned (Cn) characters, and no line or paragraph separator. A notice's body and a charter keep their
    /// newlines. Names, role titles and descriptions, notice subjects and group names are one line. The one format character kept is U+200D, the zero
    /// width joiner, and only between two ordinary characters (not control, format, unpaired surrogate, private-use, unassigned or a separator): that is what
    /// holds an emoji sequence (a family, a heart on fire) together, and a joiner with a format character beside it, or at an end, is dropped like the rest.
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

                if (c == ZeroWidthJoiner && JoinsTwoOrdinaryCharacters(text, i))
                {
                    kept.Append(c);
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

        /// <summary>Whether the code point before and the one after the joiner at <paramref name="at"/> are both characters the text would keep.</summary>
        private static bool JoinsTwoOrdinaryCharacters(string text, int at)
        {
            if (at == 0 || at + 1 >= text.Length)
                return false;

            int before = at - 1;
            if (char.IsLowSurrogate(text[before]) && before > 0 && char.IsHighSurrogate(text[before - 1]))
                before--;
            int after = at + 1;

            return Allowed(CharUnicodeInfo.GetUnicodeCategory(text, before)) && Allowed(CharUnicodeInfo.GetUnicodeCategory(text, after));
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

using System;
using System.Globalization;
using System.Text;

namespace OpenSim.Region.OptionalModules.Avatar.FlexiGroups
{
    /// <summary>
    /// The text a resident types, as it is stored: no control (Cc), format (Cf: bidi overrides, zero width), surrogate (Cs, the unpaired ones: a pair is one
    /// character and is kept), private-use (Co) or unassigned (Cn) characters, and no line or paragraph separator. A notice's body and a charter keep their
    /// newlines. Names, role titles and descriptions, notice subjects and group names are one line.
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

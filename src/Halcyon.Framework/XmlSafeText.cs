using System;
using System.Text;

namespace Halcyon.Framework
{
    /// <summary>
    /// Text that an XML writer can always write. U+FFFE and U+FFFF end an XML writer (one message that held either made a whole <c>ReadOfflineMsgs</c> answer invalid), a lone surrogate
    /// throws, and most control characters are not XML characters at all. The Unicode non-characters U+FDD0 to U+FDEF are legal XML but are never text, so they go with the others.
    /// </summary>
    public static class XmlSafeText
    {
        /// <summary>The Unicode non-characters of the Basic Multilingual Plane: U+FDD0 to U+FDEF, U+FFFE and U+FFFF.</summary>
        public static bool IsNonCharacter(char c)
        {
            return (c >= '﷐' && c <= '﷯') || c == '￾' || c == '￿';
        }

        /// <summary>
        /// The text with what an XML writer cannot write taken out: the control characters XML 1.0 does not allow (everything below U+0020 except tab, line feed and carriage return) and the
        /// non-characters are removed, a surrogate with no partner becomes U+FFFD. Nothing else changes. The same string is returned when there was nothing to do.
        /// </summary>
        public static string Clean(string text)
        {
            if (String.IsNullOrEmpty(text))
                return text ?? String.Empty;

            StringBuilder cleaned = null;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (Char.IsHighSurrogate(c) && i + 1 < text.Length && Char.IsLowSurrogate(text[i + 1]))
                {
                    cleaned?.Append(c).Append(text[i + 1]);
                    i++;
                    continue;
                }

                bool remove = (c < ' ' && c != '\t' && c != '\n' && c != '\r') || IsNonCharacter(c);
                bool replace = Char.IsSurrogate(c);
                if (!remove && !replace)
                {
                    cleaned?.Append(c);
                    continue;
                }

                if (cleaned == null)
                    cleaned = new StringBuilder(text, 0, i, text.Length);
                if (replace)
                    cleaned.Append('�');
            }

            return cleaned == null ? text : cleaned.ToString();
        }
    }
}

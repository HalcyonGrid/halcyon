using System;
using System.Text;

namespace Halcyon.Framework
{
    /// <summary>
    /// Cutting a person's text to a limit without cutting a character (handoff brief 62, <c>docs/unicode.md</c>). A .NET string counts UTF-16 units, and a character outside the Basic
    /// Multilingual Plane (an emoji, many CJK and historic characters) is two of them, a surrogate pair; <c>Substring</c> and <c>Remove</c> at a limit can leave half of one, which no encoder
    /// can write and which becomes a replacement character or a <c>?</c> on its way to a viewer or a database. A packet field's limit is in UTF-8 bytes, where a cut can fall inside a
    /// two-, three- or four-byte character. These cut at the last whole character that fits.
    /// </summary>
    public static class TextLimits
    {
        /// <summary>The text cut to at most this many UTF-16 units, never between the two halves of a surrogate pair.</summary>
        public static string TruncateUtf16(string text, int maxUnits)
        {
            if (text == null || text.Length <= maxUnits)
                return text;

            if (maxUnits <= 0)
                return string.Empty;

            // A cut after a high surrogate would leave it without its partner.
            if (char.IsHighSurrogate(text[maxUnits - 1]) && char.IsLowSurrogate(text[maxUnits]))
                maxUnits--;

            return text.Substring(0, maxUnits);
        }

        /// <summary>The longest an object's name is, in code points (brief 70, decision 3). Second Life's is 63 UTF-8 bytes; Halcyon counts what a person counts, so a name of 63 emoji or 63 accented letters fits.</summary>
        public const int ObjectNameCodePoints = 63;

        /// <summary>The longest an object's description is, in code points (Second Life's is 127 UTF-8 bytes).</summary>
        public const int ObjectDescriptionCodePoints = 127;

        /// <summary>
        /// The text cut to at most this many code points: after the last whole one that fits, so never between the two halves of a surrogate pair (an emoji is one code point, not two). A lone
        /// surrogate counts as one, as in <see cref="CodePointCount"/>. Text that fits is returned as it is.
        /// </summary>
        public static string TruncateCodePoints(string text, int maxCodePoints)
        {
            if (text == null || text.Length <= maxCodePoints)
                return text;

            if (maxCodePoints <= 0)
                return string.Empty;

            int count = 0;
            int i = 0;
            while (i < text.Length && count < maxCodePoints)
            {
                i += char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 1;
                count++;
            }

            return i >= text.Length ? text : text.Substring(0, i);
        }

        /// <summary>The text cut to as many whole characters as fit in this many UTF-8 bytes.</summary>
        public static string TruncateUtf8(string text, int maxBytes)
        {
            if (text == null || text.Length * 3 <= maxBytes || Encoding.UTF8.GetByteCount(text) <= maxBytes)
                return text;

            int size = 0;
            int end = 0;
            foreach (Rune rune in text.EnumerateRunes())
            {
                int width = rune.Utf8SequenceLength;
                if (size + width > maxBytes)
                    break;

                size += width;
                end += rune.Utf16SequenceLength;
            }

            return text.Substring(0, end);
        }

        /// <summary>The number of code points (what a database column's length and a person's count of characters mean), a lone surrogate counting as one.</summary>
        public static int CodePointCount(string text)
        {
            if (string.IsNullOrEmpty(text))
                return 0;

            int count = 0;
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    i++;

                count++;
            }

            return count;
        }
    }
}

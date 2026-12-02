using System;
using System.Globalization;
using System.Text;

namespace Halcyon.Admin
{
    /// <summary>Text made safe to print. Anything that came from the server or the command line is cleaned before it reaches a terminal.</summary>
    internal static class Text
    {
        /// <summary>
        /// <paramref name="text"/> with every control character (terminal escape sequences, line breaks, tabs), every format character (the bidirectional overrides, embeddings
        /// and isolates that make a line read other than it is, and the invisible fillers), line and paragraph separator, private-use and unassigned code point and every
        /// unpaired surrogate replaced by a question mark, and cut to <paramref name="max"/> characters (0 for no limit) with an ellipsis. The four harmless format characters
        /// pass: the zero-width joiner (an emoji family, a script's conjuncts) and non-joiner (Persian and Indic words) and the left-to-right and right-to-left marks (an Arabic or
        /// Hebrew line with a number in it); none of them hides text, and none reorders more than the mark's own neighbours. The server's messages are written by Halcyon, but a
        /// client does not trust what a network gives it to be printable.
        /// </summary>
        public static string Clean(string text, int max = 0, bool keepLineBreaks = false)
        {
            if (text == null)
                return string.Empty;

            StringBuilder clean = new StringBuilder(text.Length);
            int index = 0;
            bool cut = false;
            while (index < text.Length)
            {
                if (max > 0 && clean.Length >= max)
                {
                    cut = true;
                    break;
                }

                if (!Rune.TryGetRuneAt(text, index, out Rune rune))
                {
                    clean.Append('?');
                    index++;
                    continue;
                }

                index += rune.Utf16SequenceLength;
                if (keepLineBreaks && (rune.Value == 10 || rune.Value == 9))
                {
                    clean.Append(rune.ToString());
                    continue;
                }

                // A carriage return is dropped, not kept: alone it moves the cursor back and lets what follows overwrite what a person already read (a CRLF is a newline).
                if (keepLineBreaks && rune.Value == 13)
                    continue;

                // ZWNJ, ZWJ, LRM and RLM: format characters that real text needs. The overrides, embeddings and isolates (U+202A to U+202E, U+2066 to U+2069) and every other
                // invisible character are still replaced below.
                if (rune.Value >= 0x200C && rune.Value <= 0x200F)
                {
                    clean.Append(rune.ToString());
                    continue;
                }

                switch (Rune.GetUnicodeCategory(rune))
                {
                    case UnicodeCategory.Control:
                    case UnicodeCategory.Format:
                    case UnicodeCategory.LineSeparator:
                    case UnicodeCategory.ParagraphSeparator:
                    case UnicodeCategory.PrivateUse:
                    case UnicodeCategory.OtherNotAssigned:
                    case UnicodeCategory.Surrogate:
                        clean.Append('?');
                        break;
                    default:
                        clean.Append(rune.ToString());
                        break;
                }
            }

            if (cut)
                clean.Append("...");
            return clean.ToString();
        }
    }
}

using System;
using System.Globalization;
using System.Text;

namespace Halcyon.AdminApi.Operations
{
    /// <summary>
    /// The rules for the text of an alert (ADR 0037, review of brief 43 stage 1): at most <see cref="MaxLength"/> characters (what a viewer shows without cutting), and made of
    /// text only. A format character (the bidirectional overrides and isolates, zero-width space and joiners, the soft hyphen), a control character (a line break and a tab
    /// too), a line or paragraph separator, an unpaired surrogate, a private-use or an unassigned code point would let an alert read other than it is, or hide what it says,
    /// and is refused. A countdown puts the time left <b>first</b> and the operator's text after it (<see cref="CountdownMessageLength"/>), so no alert is cut where it matters.
    /// </summary>
    public static class AlertText
    {
        public const int MaxLength = 230;

        /// <summary>The most an operator's text may be in a countdown: the time left ("In 1440 minutes: ") is put before it and the whole stays within <see cref="MaxLength"/>.</summary>
        public const int CountdownMessageLength = 200;

        /// <summary>Why the text is not acceptable, in words for the caller; null when it is.</summary>
        public static string Problem(string text, int max = MaxLength)
        {
            if (String.IsNullOrWhiteSpace(text))
                return "Give the text of the alert: 1 to " + max + " characters.";
            if (text.Length > max)
                return "The text is " + text.Length + " characters and at most " + max + " are allowed (a viewer cuts a longer alert).";

            int index = 0;
            while (index < text.Length)
            {
                if (!Rune.TryGetRuneAt(text, index, out Rune rune))
                    return "The text has an unpaired surrogate; it must be valid Unicode text.";
                index += rune.Utf16SequenceLength;

                switch (Rune.GetUnicodeCategory(rune))
                {
                    case UnicodeCategory.Control:
                    case UnicodeCategory.Format:
                    case UnicodeCategory.LineSeparator:
                    case UnicodeCategory.ParagraphSeparator:
                    case UnicodeCategory.PrivateUse:
                    case UnicodeCategory.OtherNotAssigned:
                    case UnicodeCategory.Surrogate:
                        return "The text has a character that is not text (a control, format, bidirectional, zero-width, separator, private-use or unassigned character, a line break or a tab); an alert is one line of plain text.";
                }
            }

            return null;
        }
    }
}

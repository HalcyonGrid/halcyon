// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System;
using System.Globalization;
using System.Text;
using Halcyon.Region.OptionalModules.Avatar.FlexiGroups;

namespace Halcyon.Region.CoreModules.Avatar.DisplayNames
{
    /// <summary>
    /// What a display name may be, and how the legacy name and the user name (<c>first.last</c>) a viewer shows beside it are made (handoff brief 20 item 1, <c>docs/display-names.md</c>).
    /// A display name is text a resident writes and every viewer in the region draws, so it is checked before it is stored, and what is wrong with it is refused, never silently mended: a name
    /// with a control, bidirectional override or isolate, zero-width or unassigned character (the characters <see cref="GroupText"/> drops from a group's name: that sanitiser is the general one,
    /// as the environment names use) is <see cref="Verdict.InvalidCharacters"/>, so that nobody ends up with a name they did not type. Whitespace outside the name is trimmed and every run of
    /// space-like characters inside it is one space.
    /// </summary>
    public static class DisplayNameRules
    {
        public enum Verdict
        {
            /// <summary>A name to store.</summary>
            Ok,
            /// <summary>Empty: the request is a reset to the legacy name.</summary>
            Reset,
            /// <summary>More characters than <c>MaxLength</c>.</summary>
            TooLong,
            /// <summary>Contains a character that is not allowed (see the class text).</summary>
            InvalidCharacters,
            /// <summary>Has no letter or digit in it (only punctuation, symbols and spaces: an emoji alone is a symbol).</summary>
            OnlyPunctuation,
        }

        /// <summary>The longest text looked at; a longer one is <see cref="Verdict.TooLong"/> without being scanned (a request body is bounded, but a name needs no more).</summary>
        private const int LookedAt = 512;

        /// <summary>
        /// Checks what a resident asked for. <paramref name="name"/> is the name to store when the verdict is <see cref="Verdict.Ok"/>, empty otherwise.
        /// </summary>
        public static Verdict Check(string requested, int maxLength, out string name)
        {
            name = string.Empty;
            if (requested == null)
                return Verdict.Reset;

            if (requested.Length > LookedAt)
                return Verdict.TooLong;

            string trimmed = requested.Trim();
            if (trimmed.Length == 0)
                return Verdict.Reset;

            // The sanitiser keeps what a viewer shows; a name it would change has something in it nobody should be given (this also finds an unpaired surrogate, which normalising would throw on).
            if (GroupText.Name(trimmed) != trimmed)
                return Verdict.InvalidCharacters;

            // One name has one spelling: the composed form (NFC, not the compatibility forms, which change what a resident typed). The length is counted on this.
            string composed = trimmed.Normalize(NormalizationForm.FormC);

            StringBuilder single = new StringBuilder(composed.Length);
            bool previousSpace = false;
            bool letterOrDigit = false;
            int characters = 0;
            foreach (Rune rune in composed.EnumerateRunes())
            {
                UnicodeCategory category = Rune.GetUnicodeCategory(rune);
                if (IsBlankLooking(rune.Value))
                    return Verdict.InvalidCharacters;

                if (category == UnicodeCategory.SpaceSeparator)
                {
                    if (!previousSpace)
                    {
                        single.Append(' ');
                        characters++;
                    }
                    previousSpace = true;
                    continue;
                }

                previousSpace = false;
                single.Append(rune.ToString());
                characters++;
                if (Rune.IsLetterOrDigit(rune) || category == UnicodeCategory.LetterNumber || category == UnicodeCategory.OtherNumber)
                    letterOrDigit = true;
            }

            if (HasMarkStack(composed))
                return Verdict.InvalidCharacters;
            if (characters > maxLength)
                return Verdict.TooLong;
            if (!letterOrDigit)
                return Verdict.OnlyPunctuation;

            name = single.ToString();
            return Verdict.Ok;
        }

        /// <summary>
        /// Whether the name has a run of more than <see cref="MaxCombiningMarks"/> combining marks (Mn, Mc, Me), counted in the decomposed form so that an accent that composes into its letter is still an accent:
        /// a stack of them draws over the lines above and below the name. A zero-width joiner that holds marks together is not a base: it neither adds to the run nor ends it.
        /// </summary>
        private static bool HasMarkStack(string composed)
        {
            int marks = 0;
            foreach (Rune rune in composed.Normalize(NormalizationForm.FormD).EnumerateRunes())
            {
                UnicodeCategory category = Rune.GetUnicodeCategory(rune);
                if (category == UnicodeCategory.NonSpacingMark || category == UnicodeCategory.SpacingCombiningMark || category == UnicodeCategory.EnclosingMark)
                {
                    if (++marks > MaxCombiningMarks)
                        return true;
                }
                else if (rune.Value != 0x200D)
                {
                    marks = 0;
                }
            }

            return false;
        }

        /// <summary>The longest run of combining marks (Mn, Mc, Me) a name may have: an accent stack a language needs is three or fewer.</summary>
        private const int MaxCombiningMarks = 3;

        /// <summary>
        /// The characters that draw nothing but are letters or marks, so they pass for "a letter" and make a name that shows as blank: the Hangul fillers U+115F, U+1160, U+3164 and U+FFA0 (category Lo), the braille
        /// blank U+2800 (So), the Khmer inherent vowels U+17B4 and U+17B5 (Mn) and the Mongolian vowel separator U+180E (Cf in current Unicode; named here so that it stays refused if a table calls it something else).
        /// They are refused wherever they are, not only when a name is made of nothing else: at the end of a name they pad it.
        /// </summary>
        private static bool IsBlankLooking(int codePoint)
        {
            switch (codePoint)
            {
                case 0x115F:
                case 0x1160:
                case 0x3164:
                case 0xFFA0:
                case 0x2800:
                case 0x17B4:
                case 0x17B5:
                case 0x180E:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The legacy name a viewer shows for an account that has no display name: "First Last", or "First" alone when the last name is the placeholder "Resident" that very old names carry
        /// (<c>LLAvatarName::fromString</c> hides it the same way).
        /// </summary>
        public static string LegacyName(string first, string last)
        {
            if (string.IsNullOrEmpty(last) || string.Equals(last, "Resident", StringComparison.OrdinalIgnoreCase))
                return first ?? string.Empty;
            return first + " " + last;
        }

        /// <summary>The user name: lower case <c>first.last</c>, or <c>first</c> when the last name is "Resident" or empty (<c>LLAvatarName::fromString</c>).</summary>
        public static string UserName(string first, string last)
        {
            if (string.IsNullOrEmpty(last) || string.Equals(last, "Resident", StringComparison.OrdinalIgnoreCase))
                return (first ?? string.Empty).ToLowerInvariant();
            return (first + "." + last).ToLowerInvariant();
        }

        /// <summary>
        /// Whether <paramref name="name"/> is the account's own legacy name or user name, compared without regard to case: the viewer sends the user name to reset a display name
        /// (<c>LLFloaterDisplayName::onSave</c>), and a display name that is the legacy name is no display name.
        /// </summary>
        public static bool IsTheLegacyName(string name, string first, string last)
        {
            return string.Equals(name, LegacyName(first, last), StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, UserName(first, last), StringComparison.OrdinalIgnoreCase);
        }
    }
}

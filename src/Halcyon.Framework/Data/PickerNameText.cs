// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Globalization;
using System.Text;
using Halcyon.Framework.Names;

namespace Halcyon.Data
{
    /// <summary>
    /// The text a search by account name is made from (the <c>AvatarPickerRequest</c> message and the <c>AvatarPickerSearch</c> capability, <c>docs/display-names.md</c>). The user service's search keeps the letters, marks and digits of any
    /// script (and the apostrophe and hyphen-minus an account name may hold) and the one space between a first and a last name and drops everything else, so that is what a search is made of, and <b>a text that has none of them finds nothing</b>: it used to become the pattern
    /// <c>LIKE '%'</c> and list the first hundred accounts. The region, the user server's data layer and the capability all use these functions, so they cannot disagree.
    ///
    /// <para><b>The display-name half is searched with the text as typed</b> (<see cref="Typed"/>, handoff brief 62): a display name is any Unicode text, so the user's text is not cut down to ASCII for it
    /// (a text beginning with an accented letter finds a display name that begins with it). The legacy half is cleaned to what an account name may hold (account names are Unicode since brief 62, part B).</para>
    /// </summary>
    public static class PickerNameText
    {
        /// <summary>A search for fewer characters than this (after cleaning) finds nothing in the capability: one character would list a slice of the grid's accounts.</summary>
        public const int MinCharacters = 2;

        /// <summary>
        /// The text with every character that cannot be in an account name removed: what is kept is the letters, marks and digits of any script (account names are Unicode since handoff brief 62, part B), the
        /// apostrophe and the hyphen-minus ("O'Brien", "Mary-Jane"), and the space between a first and a last name; each run of spaces is one space and there is none at either end. The underscore is dropped
        /// as well (it is the <c>LIKE</c> wildcard) and so is every other character. Removed characters do not separate words ("jo!hn" is "john"), as the user service's own search has always done.
        /// </summary>
        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            StringBuilder cleaned = new StringBuilder(text.Length);
            bool space = false;
            foreach (Rune rune in text.EnumerateRunes())
            {
                if (rune.Value == ' ')
                {
                    space = cleaned.Length > 0;
                }
                else if (Rune.IsLetterOrDigit(rune) || rune.Value == '\'' || rune.Value == '-' || IsMark(rune) || NameCharacters.IsAddedLetter(rune))
                {
                    if (space)
                        cleaned.Append(' ');
                    space = false;
                    cleaned.Append(rune.ToString());
                }
            }
            return cleaned.ToString();
        }

        private static bool IsMark(Rune rune)
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            return category == UnicodeCategory.NonSpacingMark || category == UnicodeCategory.SpacingCombiningMark || category == UnicodeCategory.EnclosingMark;
        }

        /// <summary>
        /// The text as the user typed it, for the search of display names: each period (the viewer turns the space between a first and a last name into one) a space, every run of white space of any kind one space,
        /// no space at either end, and the text composed (NFC, the form display names are stored in). Every other character is kept: a <c>%</c> or <c>_</c> is escaped by the store that searches with it.
        /// </summary>
        public static string Typed(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            StringBuilder typed = new StringBuilder(text.Length);
            bool space = false;
            foreach (char c in text)
            {
                if (c == '.' || char.IsWhiteSpace(c))
                {
                    space = typed.Length > 0;
                }
                else
                {
                    if (space)
                        typed.Append(' ');
                    space = false;
                    typed.Append(c);
                }
            }

            string result = typed.ToString();
            try
            {
                return result.Normalize(NormalizationForm.FormC);
            }
            catch (System.ArgumentException)
            {
                // An unpaired surrogate cannot be normalised; it is kept as it is and finds nothing.
                return result;
            }
        }

        /// <summary>
        /// How many letters and digits of any script a typed text holds, a character outside the Basic Multilingual Plane counting once and a combining mark not at all. A search of fewer than
        /// <see cref="MinCharacters"/> of them finds nothing, for the reason <see cref="MinCharacters"/> gives; "!!", "%%", "__" and a pair of emoji have none.
        /// </summary>
        public static int SearchableCharacters(string typed)
        {
            if (string.IsNullOrEmpty(typed))
                return 0;

            int count = 0;
            foreach (Rune rune in typed.EnumerateRunes())
            {
                if (Rune.IsLetterOrDigit(rune) || NameCharacters.IsAddedLetter(rune))
                    count++;
            }

            return count;
        }

        /// <summary>How many characters of a cleaned text are not the space between the names.</summary>
        public static int Characters(string cleaned)
        {
            int count = 0;
            if (cleaned != null)
                foreach (char c in cleaned)
                    if (c != ' ')
                        count++;
            return count;
        }
    }
}

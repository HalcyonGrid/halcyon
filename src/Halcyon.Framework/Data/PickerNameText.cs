// Copyright (c) InWorldz Halcyon Developers. All rights reserved. Licensed under the BSD 3-clause licence in the repository's LICENSE file.

using System.Text;

namespace Halcyon.Data
{
    /// <summary>
    /// The text a search by account name is made from (the <c>AvatarPickerRequest</c> message and the <c>AvatarPickerSearch</c> capability, <c>docs/display-names.md</c>). The user service's search keeps ASCII letters and
    /// digits and the one space between a first and a last name and drops everything else, so that is what a search is made of, and <b>a text that has none of them finds nothing</b>: it used to become the pattern
    /// <c>LIKE '%'</c> and list the first hundred accounts. The region, the user server's data layer and the capability all use these two functions, so they cannot disagree.
    /// </summary>
    public static class PickerNameText
    {
        /// <summary>A search for fewer characters than this (after cleaning) finds nothing in the capability: one character would list a slice of the grid's accounts.</summary>
        public const int MinCharacters = 2;

        /// <summary>
        /// The text with every character that is not an ASCII letter, an ASCII digit or a space removed, each run of spaces one space and no space at either end. Removed characters do not separate words
        /// ("jo-hn" is "john"), as the user service's own search has always done.
        /// </summary>
        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            StringBuilder cleaned = new StringBuilder(text.Length);
            bool space = false;
            foreach (char c in text)
            {
                if (c == ' ')
                {
                    space = cleaned.Length > 0;
                }
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
                {
                    if (space)
                        cleaned.Append(' ');
                    space = false;
                    cleaned.Append(c);
                }
            }
            return cleaned.ToString();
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

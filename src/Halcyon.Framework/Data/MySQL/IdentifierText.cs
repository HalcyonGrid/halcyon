using System;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// The identifier columns that are still three-byte utf8 (utf8mb3), on purpose: the account's email address, the keys, urls and hashes. A session that says utf8mb4 comparing such
    /// a column with a string that holds a four-byte character (an emoji, any character outside the Basic Multilingual Plane) is refused by the server with error 1267 (illegal mix of
    /// collations); no such value can be stored, so a lookup for one can only find nothing: the lookups ask this first and answer "not found" without sending the query, which keeps
    /// the error out of the log. <b>Account names and region names are no longer among them</b>: core upgrade 19 (handoff brief 62) made them utf8mb4, so a name may hold any
    /// character; for a name only <see cref="HasUnpairedSurrogate"/> still means "cannot be stored".
    /// </summary>
    public static class IdentifierText
    {
        /// <summary>Whether the text holds half of a surrogate pair with no partner: not a character, so no stored name equals it, and the connection cannot encode it.</summary>
        public static bool HasUnpairedSurrogate(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    i++;
                else if (char.IsSurrogate(text[i]))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Whether the text holds a character that a three-byte identifier column cannot (a surrogate, that is a character outside the
        /// Basic Multilingual Plane), so that no stored value can equal or start with it.
        /// </summary>
        public static bool CannotMatchAnIdentifier(string text)
        {
            if (string.IsNullOrEmpty(text))
                return false;

            foreach (char c in text)
            {
                if (char.IsSurrogate(c))
                    return true;
            }

            return false;
        }
    }
}

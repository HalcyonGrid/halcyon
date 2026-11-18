using System;

namespace Halcyon.Data.MySQL
{
    /// <summary>
    /// Account names, region names and the other identifier columns are three-byte utf8 (utf8mb3), on purpose: the login lookup and
    /// the unique key on the name columns depend on their collation. A session that says utf8mb4 comparing such a column with a
    /// string that holds a four-byte character (an emoji, any character outside the Basic Multilingual Plane) is refused by the
    /// server with error 1267 (illegal mix of collations). No such name can be stored, so a lookup for one can only find nothing:
    /// the lookups ask this first and answer "not found" without sending the query, which keeps the error out of the log.
    /// </summary>
    public static class IdentifierText
    {
        /// <summary>
        /// Whether the text holds a character that an identifier column cannot (a surrogate, that is a character outside the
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

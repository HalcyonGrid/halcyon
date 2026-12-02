using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Halcyon.Framework.Names
{
    /// <summary>
    /// The reserved name patterns (handoff brief 62, part B item 4): an operator's list that keeps whole families of names ("everything with halcyon in it") from being taken. A pattern is plain text with
    /// <c>*</c> for any run of characters, <b>not a regular expression</b>: there is no backtracking and nothing for an operator to get wrong. The pattern and the name are both case folded, skeletonised and
    /// stripped of combining marks (<see cref="ConfusableSkeleton.ForPatterns"/>) before they are compared, so <c>*halcyon*</c> stops "Halcyon Help", "HALCØN", "Hälcyon", "Ηalcyon" (Greek Eta) and "Ha1cyon".
    /// A pattern without a star at an end must match at that end (<c>admin</c> matches "Admin" and "Аdmin" with a Cyrillic A, not "Admiral"). Matching takes the leftmost place for each part in turn, so it is
    /// linear in the name's length and the list's size, whatever the stars. The list is compiled once and shared; a list longer than <see cref="MaxPatterns"/> is cut.
    /// </summary>
    public sealed class ReservedNamePatterns
    {
        /// <summary>The longest pattern, in UTF-16 units.</summary>
        public const int MaxPatternLength = 64;

        /// <summary>The most patterns a list holds (the rest of a longer stored list is ignored, and the store refuses to grow past it).</summary>
        public const int MaxPatterns = 200;

        // Each pattern is compiled twice, as a name has two keys (ConfusableSkeleton): the parts of its skeleton as written, and of its lower-cased text's skeleton.
        private sealed class Compiled
        {
            public string[][] Parts;
            public bool StartsWithStar;
            public bool EndsWithStar;
        }

        private readonly Compiled[] m_patterns;

        private ReservedNamePatterns(Compiled[] patterns)
        {
            m_patterns = patterns;
        }

        /// <summary>The list that matches nothing.</summary>
        public static ReservedNamePatterns None { get; } = new ReservedNamePatterns(Array.Empty<Compiled>());

        /// <summary>
        /// A pattern an operator may store: 1 to <see cref="MaxPatternLength"/> characters, no white space at either end, no control, format or invisible character (a space inside is fine), and at least one
        /// character that is not a star (a lone <c>*</c> would reserve every name).
        /// </summary>
        public static bool IsValidPattern(string pattern)
        {
            if (string.IsNullOrEmpty(pattern) || pattern.Length > MaxPatternLength || char.IsWhiteSpace(pattern[0]) || char.IsWhiteSpace(pattern[pattern.Length - 1]))
                return false;

            bool literal = false;
            for (int i = 0; i < pattern.Length;)
            {
                if (Rune.DecodeFromUtf16(pattern.AsSpan(i), out Rune rune, out int consumed) != System.Buffers.OperationStatus.Done)
                    return false;
                i += consumed;

                UnicodeCategory category = Rune.GetUnicodeCategory(rune);
                if (category == UnicodeCategory.Control || category == UnicodeCategory.Format || category == UnicodeCategory.OtherNotAssigned || category == UnicodeCategory.PrivateUse
                    || category == UnicodeCategory.LineSeparator || category == UnicodeCategory.ParagraphSeparator || NameCharacters.IsDefaultIgnorable(rune)
                    || (category == UnicodeCategory.SpaceSeparator && rune.Value != ' '))
                    return false;

                if (rune.Value != '*')
                    literal = true;
            }

            return literal;
        }

        /// <summary>Compiles a stored list. A pattern that is not valid, or that is nothing once skeletonised, is left out; a list of more than <see cref="MaxPatterns"/> is cut.</summary>
        public static ReservedNamePatterns Compile(IEnumerable<string> patterns)
        {
            List<Compiled> compiled = new List<Compiled>();
            foreach (string pattern in patterns ?? Enumerable.Empty<string>())
            {
                if (compiled.Count >= MaxPatterns)
                    break;
                if (!IsValidPattern(pattern))
                    continue;

                string[] literals = pattern.Split('*');
                string[][] parts =
                {
                    literals.Select(p => ConfusableSkeleton.ForPatterns(p, false)).Where(p => p.Length > 0).ToArray(),
                    literals.Select(p => ConfusableSkeleton.ForPatterns(p, true)).Where(p => p.Length > 0).ToArray(),
                };
                if (parts[0].Length == 0 && parts[1].Length == 0)
                    continue;

                compiled.Add(new Compiled { Parts = parts, StartsWithStar = pattern[0] == '*', EndsWithStar = pattern[pattern.Length - 1] == '*' });
            }

            return new ReservedNamePatterns(compiled.ToArray());
        }

        /// <summary>How many patterns the list holds.</summary>
        public int Count
        {
            get { return m_patterns.Length; }
        }

        /// <summary>Whether the name matches a pattern of the list. A name too long to take the skeleton of is not one a rule would have let through: it counts as matching.</summary>
        public bool Matches(string name)
        {
            if (m_patterns.Length == 0 || string.IsNullOrEmpty(name))
                return false;
            if (name.Length > ConfusableSkeleton.MaxInputLength)
                return true;

            string[] keys = { ConfusableSkeleton.ForPatterns(name, false), ConfusableSkeleton.ForPatterns(name, true) };
            foreach (Compiled pattern in m_patterns)
            {
                for (int variant = 0; variant < 2; variant++)
                {
                    if (pattern.Parts[variant].Length > 0 && Matches(pattern, pattern.Parts[variant], keys[variant]))
                        return true;
                }
            }

            return false;
        }

        private static bool Matches(Compiled pattern, string[] parts, string key)
        {
            int position = 0;

            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];

                if (i == 0 && !pattern.StartsWithStar)
                {
                    if (!key.StartsWith(part, StringComparison.Ordinal))
                        return false;
                    position = part.Length;
                    if (parts.Length == 1 && !pattern.EndsWithStar)
                        return position == key.Length;
                    continue;
                }

                if (i == parts.Length - 1 && !pattern.EndsWithStar)
                    return key.Length - part.Length >= position && key.EndsWith(part, StringComparison.Ordinal);

                int found = key.IndexOf(part, position, StringComparison.Ordinal);
                if (found < 0)
                    return false;
                position = found + part.Length;
            }

            return true;
        }
    }
}

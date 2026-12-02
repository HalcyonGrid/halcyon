using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Halcyon.UnicodeData
{
    /// <summary>One line of confusables.txt: a character and the prototype it is replaced by.</summary>
    public sealed record ConfusableEntry(int Source, int[] Target);

    /// <summary>The parsed confusables.txt.</summary>
    public sealed record ParsedConfusables(string Version, string Date, IReadOnlyList<ConfusableEntry> Entries);

    /// <summary>The ranges of a property, merged and sorted, with the file's version and date.</summary>
    public sealed record ParsedRanges(string Version, string Date, IReadOnlyList<(int First, int Last)> Ranges);

    /// <summary>One rule of the additions list, resolved: its kind (<c>Property</c> or <c>Letters</c>), its argument and how many characters it names.</summary>
    public sealed record AdditionResult(string Kind, string Argument, int Characters);

    /// <summary>
    /// What the additions list (<c>identifier-additions.txt</c>) adds to the account-name profile, resolved against PropList.txt and DerivedCoreProperties.txt of one release: the rules with their counts, the merged
    /// ranges, and the PropList's version and date. <see cref="None"/> adds nothing and needs no PropList.
    /// </summary>
    public sealed record ProfileAdditions(string PropListVersion, string PropListDate, IReadOnlyList<AdditionResult> Rules, IReadOnlyList<(int First, int Last)> Ranges)
    {
        public static readonly ProfileAdditions None = new ProfileAdditions(null, null, new AdditionResult[0], new (int, int)[0]);
    }

    /// <summary>
    /// Reads the Unicode Consortium's files as text and writes <c>UnicodeNameData.g.cs</c> (handoff brief 62, part B). Nothing in a file is run; a line that does not have the shape the file's
    /// format documents stops the generator with its number, so a changed format is noticed and never half read. The files (the three, and PropList.txt for the additions) must be of one Unicode version.
    /// </summary>
    public static class UnicodeDataGenerator
    {
        private static readonly Regex s_version = new Regex(@"^#\s*Version:\s*(\d+\.\d+\.\d+)\s*$", RegexOptions.CultureInvariant | RegexOptions.Multiline);
        private static readonly Regex s_date = new Regex(@"^#\s*Date:\s*(\d{4}-\d{2}-\d{2})", RegexOptions.CultureInvariant | RegexOptions.Multiline);
        private static readonly Regex s_derivedName = new Regex(@"^#\s*DerivedCoreProperties-(\d+\.\d+\.\d+)\.txt\s*$", RegexOptions.CultureInvariant | RegexOptions.Multiline);
        private static readonly Regex s_propListName = new Regex(@"^#\s*PropList-(\d+\.\d+\.\d+)\.txt\s*$", RegexOptions.CultureInvariant | RegexOptions.Multiline);

        public static ParsedConfusables ParseConfusables(string text)
        {
            (string version, string date) = Header(text, s_version);
            List<ConfusableEntry> entries = new List<ConfusableEntry>();
            HashSet<int> seen = new HashSet<int>();

            foreach ((int number, string[] fields) in Lines(text))
            {
                if (fields.Length != 3 || fields[2] != "MA")
                    throw new FormatException("confusables.txt line " + number + ": expected 'source ; target ; MA'.");

                int[] source = CodePoints(fields[0], number);
                int[] target = CodePoints(fields[1], number);
                if (source.Length != 1 || target.Length == 0)
                    throw new FormatException("confusables.txt line " + number + ": a source is one code point and a target at least one.");
                if (!seen.Add(source[0]))
                    throw new FormatException("confusables.txt line " + number + ": a source appears twice.");

                entries.Add(new ConfusableEntry(source[0], target));
            }

            if (entries.Count == 0)
                throw new FormatException("confusables.txt holds no entry.");

            return new ParsedConfusables(version, date, entries.OrderBy(e => e.Source).ToList());
        }

        public static ParsedRanges ParseIdentifierStatus(string text)
        {
            (string version, string date) = Header(text, s_version);
            return new ParsedRanges(version, date, Ranges(text, "IdentifierStatus.txt", property => property == "Allowed"));
        }

        public static ParsedRanges ParseDefaultIgnorable(string text)
        {
            (string version, string date) = Header(text, s_derivedName);
            return new ParsedRanges(version, date, Ranges(text, "DerivedCoreProperties.txt", property => property == "Default_Ignorable_Code_Point"));
        }

        /// <summary>
        /// Resolves the additions list: lines of <c>kind ; argument ; why</c>. <c>Property ; Name ; why</c> adds every range PropList.txt lists for the property; <c>Letters ; FIRST..LAST ; why</c> adds the characters of the range that
        /// DerivedCoreProperties.txt lists as <c>ID_Start</c> (the assigned letters: no unassigned code point of the block comes in, whatever the release). The reason is required, and is for the reader of the list.
        /// An empty list, a rule twice, a property the file does not hold and a range with no letter in it stop the generator with the line's number.
        /// </summary>
        public static ProfileAdditions ResolveAdditions(string additionsText, string propListText, string derivedCorePropertiesText)
        {
            (string version, string date) = Header(propListText, s_propListName);
            (string derivedVersion, _) = Header(derivedCorePropertiesText, s_derivedName);
            if (version != derivedVersion)
                throw new FormatException("PropList.txt and DerivedCoreProperties.txt are not of one Unicode version (" + version + ", " + derivedVersion + "): download them again from one release.");

            List<AdditionResult> results = new List<AdditionResult>();
            List<(int First, int Last)> all = new List<(int, int)>();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            ParsedRanges idStart = null;

            foreach ((int number, string[] fields) in Lines(additionsText))
            {
                if (fields.Length != 3 || fields[2].Length == 0)
                    throw new FormatException("identifier-additions.txt line " + number + ": expected 'kind ; argument ; why' with a reason.");
                if (!seen.Add(fields[0] + " " + fields[1]))
                    throw new FormatException("identifier-additions.txt line " + number + ": '" + fields[0] + " " + fields[1] + "' is listed twice.");

                IReadOnlyList<(int First, int Last)> found;
                try
                {
                    if (fields[0] == "Property")
                    {
                        found = Ranges(propListText, "PropList.txt", property => property == fields[1]);
                    }
                    else if (fields[0] == "Letters")
                    {
                        string[] ends = fields[1].Split("..", StringSplitOptions.None);
                        if (ends.Length != 2)
                            throw new FormatException("a Letters rule is a range, FIRST..LAST.");
                        int first = Hex(ends[0].Trim(), number);
                        int last = Hex(ends[1].Trim(), number);
                        if (last < first)
                            throw new FormatException("a range ends before it starts.");

                        idStart ??= new ParsedRanges(derivedVersion, null, Ranges(derivedCorePropertiesText, "DerivedCoreProperties.txt", property => property == "ID_Start"));
                        found = idStart.Ranges.Where(r => r.Last >= first && r.First <= last).Select(r => (Math.Max(r.First, first), Math.Min(r.Last, last))).ToList();
                        if (found.Count == 0)
                            throw new FormatException("no character of " + fields[1] + " is a letter (ID_Start) in this release.");
                    }
                    else
                    {
                        throw new FormatException("the kind '" + fields[0] + "' is not Property or Letters.");
                    }
                }
                catch (FormatException e)
                {
                    throw new FormatException("identifier-additions.txt line " + number + ": " + e.Message);
                }

                results.Add(new AdditionResult(fields[0], fields[1], found.Sum(r => r.Last - r.First + 1)));
                all.AddRange(found);
            }

            if (results.Count == 0)
                throw new FormatException("identifier-additions.txt holds no rule: an empty list would drop the widening in silence.");

            return new ProfileAdditions(version, date, results, Merge(all));
        }

        private static (string Version, string Date) Header(string text, Regex versionLine)
        {
            Match version = versionLine.Match(text);
            Match date = s_date.Match(text);
            if (!version.Success || !date.Success)
                throw new FormatException("The file does not say its Unicode version and date in its header.");
            return (version.Groups[1].Value, date.Groups[1].Value);
        }

        /// <summary>The data lines of a file: their number (from 1) and their fields split at semicolons, with the comment cut off.</summary>
        private static IEnumerable<(int Number, string[] Fields)> Lines(string text)
        {
            int number = 0;
            foreach (string raw in text.Split('\n'))
            {
                number++;
                string line = raw;
                int hash = line.IndexOf('#', StringComparison.Ordinal);
                if (hash >= 0)
                    line = line.Substring(0, hash);
                line = line.Trim();
                if (line.Length == 0)
                    continue;
                yield return (number, line.Split(';').Select(f => f.Trim()).ToArray());
            }
        }

        private static int[] CodePoints(string hex, int number)
        {
            List<int> points = new List<int>();
            foreach (string part in hex.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                points.Add(Hex(part, number));
            }

            return points.ToArray();
        }

        private static int Hex(string part, int number)
        {
            if (part.Length < 4 || part.Length > 6 || !int.TryParse(part, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value)
                || value > 0x10FFFF || (value >= 0xD800 && value <= 0xDFFF))
                throw new FormatException("line " + number + ": '" + part + "' is not a Unicode scalar value in hexadecimal.");
            return value;
        }

        private static IReadOnlyList<(int First, int Last)> Ranges(string text, string file, Func<string, bool> wanted)
        {
            List<(int First, int Last)> found = new List<(int, int)>();
            foreach ((int number, string[] fields) in Lines(text))
            {
                if (fields.Length < 2)
                    throw new FormatException(file + " line " + number + ": expected 'range ; property'.");
                if (!wanted(fields[1]))
                    continue;

                string[] ends = fields[0].Split("..", StringSplitOptions.None);
                if (ends.Length > 2)
                    throw new FormatException(file + " line " + number + ": a range has two ends at most.");
                int first = Hex(ends[0].Trim(), number);
                int last = ends.Length == 2 ? Hex(ends[1].Trim(), number) : first;
                if (last < first)
                    throw new FormatException(file + " line " + number + ": a range ends before it starts.");
                found.Add((first, last));
            }

            if (found.Count == 0)
                throw new FormatException(file + " holds no range of the property.");

            return Merge(found);
        }

        /// <summary>Sorted, with overlapping ranges merged; ranges that merely touch stay as written, so the output reads like the files.</summary>
        private static IReadOnlyList<(int First, int Last)> Merge(List<(int First, int Last)> found)
        {
            found = found.ToList();
            found.Sort();
            List<(int First, int Last)> merged = new List<(int, int)>();
            foreach ((int first, int last) in found)
            {
                if (merged.Count > 0 && first <= merged[merged.Count - 1].Last)
                    merged[merged.Count - 1] = (merged[merged.Count - 1].First, Math.Max(merged[merged.Count - 1].Last, last));
                else
                    merged.Add((first, last));
            }

            return merged;
        }

        public static string Render(ParsedConfusables confusables, ParsedRanges identifier, ParsedRanges defaultIgnorable, ProfileAdditions additions)
        {
            if (confusables.Version != identifier.Version || confusables.Version != defaultIgnorable.Version || (additions.PropListVersion != null && additions.PropListVersion != confusables.Version))
                throw new FormatException("The files are not of one Unicode version (" + confusables.Version + ", " + identifier.Version + ", " + defaultIgnorable.Version + (additions.PropListVersion == null ? string.Empty : ", " + additions.PropListVersion) + "): download them again from one release.");

            StringBuilder o = new StringBuilder();
            o.Append("// <auto-generated>\n");
            o.Append("// Generated by tools/Halcyon.UnicodeData from files of the Unicode Consortium; do not edit it, regenerate it (docs/unicode.md, \"Look-alike names\").\n");
            o.Append("//   Unicode version:                 ").Append(confusables.Version).Append('\n');
            o.Append("//   confusables.txt (UTS 39):        dated ").Append(confusables.Date).Append(", ").Append(confusables.Entries.Count.ToString(CultureInfo.InvariantCulture)).Append(" entries\n");
            o.Append("//   IdentifierStatus.txt (UTS 39):   dated ").Append(identifier.Date).Append(", Identifier_Status=Allowed, ").Append(identifier.Ranges.Count.ToString(CultureInfo.InvariantCulture)).Append(" ranges\n");
            o.Append("//   DerivedCoreProperties.txt (UCD): dated ").Append(defaultIgnorable.Date).Append(", Default_Ignorable_Code_Point, ").Append(defaultIgnorable.Ranges.Count.ToString(CultureInfo.InvariantCulture)).Append(" ranges\n");
            if (additions.PropListVersion != null)
            {
                o.Append("//   PropList.txt (UCD):              dated ").Append(additions.PropListDate).Append(", read for the additions below\n");
                o.Append("//   Additions to the account-name profile (tools/Halcyon.UnicodeData/identifier-additions.txt; ADR 0044 decision 1, as amended): ")
                    .Append(additions.Ranges.Count.ToString(CultureInfo.InvariantCulture)).Append(" ranges\n");
                foreach (AdditionResult rule in additions.Rules)
                {
                    o.Append("//     ").Append(rule.Kind).Append(' ').Append(rule.Argument).Append(": ").Append(rule.Characters.ToString(CultureInfo.InvariantCulture)).Append(" characters\n");
                }
            }

            o.Append("// The files are copyright Unicode, Inc. and are published under the Unicode Terms of Use (https://www.unicode.org/terms_of_use.html), which allow them to be copied and\n");
            o.Append("// redistributed, with the notice, in data and software; this file carries the data and the notice.\n");
            o.Append("// </auto-generated>\n\n");
            o.Append("using System;\n\nnamespace Halcyon.Framework.Names\n{\n");
            o.Append("    /// <summary>The look-alike data of one Unicode release: see the header of this file. Read by <see cref=\"ConfusableSkeleton\"/> and <see cref=\"NameCharacters\"/>.</summary>\n");
            o.Append("    internal static class UnicodeNameData\n    {\n");
            o.Append("        public const string UnicodeVersion = \"").Append(confusables.Version).Append("\";\n");
            o.Append("        public const string ConfusablesDate = \"").Append(confusables.Date).Append("\";\n");
            o.Append("        public const string IdentifierStatusDate = \"").Append(identifier.Date).Append("\";\n");
            o.Append("        public const string DerivedCorePropertiesDate = \"").Append(defaultIgnorable.Date).Append("\";\n");
            if (additions.PropListVersion != null)
                o.Append("        public const string PropListDate = \"").Append(additions.PropListDate).Append("\";\n");
            o.Append('\n');

            // The sources, sorted, and for each the offset of its prototype in Targets (in UTF-16 units; the last offset is the end).
            StringBuilder targets = new StringBuilder();
            List<int> offsets = new List<int>();
            int units = 0;
            foreach (ConfusableEntry entry in confusables.Entries)
            {
                offsets.Add(units);
                foreach (int point in entry.Target)
                {
                    AppendEscaped(targets, point);
                    units += point > 0xFFFF ? 2 : 1;
                }
            }

            offsets.Add(units);

            o.Append("        /// <summary>The characters that have a prototype, in increasing order.</summary>\n");
            AppendArray(o, "ConfusableSources", confusables.Entries.Select(e => e.Source).ToList());
            o.Append("\n        /// <summary>For the source at an index, where its prototype starts in <see cref=\"ConfusableTargets\"/> (UTF-16 units); the next entry's start is where it ends.</summary>\n");
            AppendArray(o, "ConfusableOffsets", offsets, hex: false);
            o.Append("\n        /// <summary>Every prototype, one after the other (escapes only: no invisible character is in this file).</summary>\n");
            o.Append("        public const string ConfusableTargets = \"").Append(targets).Append("\";\n\n");

            o.Append("        /// <summary>Identifier_Status=Allowed, as first, last, first, last, ... in increasing order.</summary>\n");
            AppendArray(o, "IdentifierRanges", identifier.Ranges.SelectMany(r => new[] { r.First, r.Last }).ToList());
            o.Append("\n        /// <summary>What the additions list adds to the profile (every Unified_Ideograph and the small and historic kana), as first, last, first, last, ... in increasing order. A character is allowed in an account name when it is in either table.</summary>\n");
            AppendArray(o, "ProfileAdditionRanges", additions.Ranges.SelectMany(r => new[] { r.First, r.Last }).ToList());
            o.Append("\n        /// <summary>Default_Ignorable_Code_Point, as first, last, first, last, ... in increasing order.</summary>\n");
            AppendArray(o, "DefaultIgnorableRanges", defaultIgnorable.Ranges.SelectMany(r => new[] { r.First, r.Last }).ToList());
            o.Append("    }\n}\n");
            return o.ToString();
        }

        private static void AppendArray(StringBuilder o, string name, IReadOnlyList<int> values, bool hex = true)
        {
            o.Append("        public static ReadOnlySpan<int> ").Append(name).Append(" => new int[]\n        {\n");
            for (int i = 0; i < values.Count; i += 12)
            {
                o.Append("            ");
                for (int j = i; j < Math.Min(values.Count, i + 12); j++)
                {
                    o.Append(hex ? "0x" + values[j].ToString("X", CultureInfo.InvariantCulture) : values[j].ToString(CultureInfo.InvariantCulture)).Append(',');
                    if (j < Math.Min(values.Count, i + 12) - 1)
                        o.Append(' ');
                }

                o.Append('\n');
            }

            o.Append("        };\n");
        }

        private static void AppendEscaped(StringBuilder o, int point)
        {
            if (point > 0xFFFF)
            {
                int v = point - 0x10000;
                o.Append("\\u").Append((0xD800 + (v >> 10)).ToString("X4", CultureInfo.InvariantCulture));
                o.Append("\\u").Append((0xDC00 + (v & 0x3FF)).ToString("X4", CultureInfo.InvariantCulture));
            }
            else
            {
                o.Append("\\u").Append(point.ToString("X4", CultureInfo.InvariantCulture));
            }
        }
    }
}

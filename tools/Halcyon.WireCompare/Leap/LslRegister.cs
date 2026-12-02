using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>One data row of the register's table.</summary>
    internal sealed class RegisterRow
    {
        /// <summary>The Request cell, trimmed and without the backticks around it.</summary>
        public string Request { get; init; }

        /// <summary>The Status cell, trimmed.</summary>
        public string Status { get; init; }

        /// <summary>The Results cell, trimmed.</summary>
        public string Results { get; init; }

        /// <summary>The first words of the Check cell (for a row with no check description: what to tell the owner is by hand).</summary>
        public string Check { get; init; }

        internal int LineIndex { get; init; }

        internal (int start, int end) StatusSpan { get; init; }

        internal (int start, int end) ResultsSpan { get; init; }

        /// <summary>True when the status begins with <c>**Requested**</c>.</summary>
        public bool IsRequested => Status.StartsWith("**Requested**", StringComparison.Ordinal);
    }

    /// <summary>
    /// The register (<c>README.md</c> of the results folder): a Markdown table, one row per check. The tool reads it to know which checks are Requested, and **changes two cells of one row and nothing else**: the Status cell gets the new text in
    /// front and keeps the old after <c>; before: </c>, and the Results cell gets the file names appended. Every other byte of the file stays as it was (the lines are cut and joined at their own line ends, and only the two cells' spans are replaced).
    /// A cell is split at a <c>|</c> that is not inside a code span (a backtick pair) and not escaped, so a <c>U|</c> in a code span does not make a cell.
    /// </summary>
    internal static class LslRegister
    {
        private static readonly string[] Header = { "Check", "Brief", "Kind", "Suite", "Request", "Status", "Results", "Decision" };

        /// <summary>The rows of the table, or null with a fixed sentence when the file holds no table in the register's form.</summary>
        public static IReadOnlyList<RegisterRow> Rows(string text, out string problem)
        {
            problem = null;
            string[] lines = (text ?? string.Empty).Split('\n');
            int header = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                List<(int start, int end)> cells = Cells(lines[i]);
                if (cells != null && cells.Count == Header.Length && cells.Select((c, k) => Trim(lines[i], c) == Header[k]).All(x => x))
                {
                    header = i;
                    break;
                }
            }

            if (header < 0 || header + 1 >= lines.Length || !IsSeparator(lines[header + 1]))
            {
                problem = "The register has no table of the form Check, Brief, Kind, Suite, Request, Status, Results, Decision.";
                return null;
            }

            List<RegisterRow> rows = new List<RegisterRow>();
            for (int i = header + 2; i < lines.Length && IsTableLine(lines[i]); i++)
            {
                List<(int start, int end)> cells = Cells(lines[i]);
                if (cells == null || cells.Count != Header.Length)
                {
                    problem = "A row of the register's table does not have its eight cells (line " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ").";
                    return null;
                }

                string request = Trim(lines[i], cells[4]);
                if (request.Length >= 2 && request[0] == '`' && request[^1] == '`')
                    request = request.Substring(1, request.Length - 2);
                string check = Trim(lines[i], cells[0]);
                rows.Add(new RegisterRow
                {
                    Request = request,
                    Status = Trim(lines[i], cells[5]),
                    Results = Trim(lines[i], cells[6]),
                    Check = check.Length > 100 ? check.Substring(0, 100) : check,
                    LineIndex = i,
                    StatusSpan = cells[5],
                    ResultsSpan = cells[6],
                });
            }

            return rows;
        }

        /// <summary>
        /// The register with one row's Status and Results cells changed, or null with a fixed sentence (the row is not found, two rows match, the table does not parse): then nothing is to be written.
        /// </summary>
        public static string Mark(string text, string request, string status, IReadOnlyList<string> resultFiles, out string problem)
        {
            return Mark(text, request, status, resultFiles, Clean, out problem);
        }

        /// <summary>Mark with the cleaning of the new words replaceable, so that a test can hand the read-back text that <see cref="Clean"/> would never let through.</summary>
        internal static string Mark(string text, string request, string status, IReadOnlyList<string> resultFiles, Func<string, string> clean, out string problem)
        {
            IReadOnlyList<RegisterRow> rows = Rows(text, out problem);
            if (rows == null)
                return null;
            List<RegisterRow> matches = rows.Where(r => r.Request == request).ToList();
            if (matches.Count == 0)
            {
                problem = "No row of the register has that Request cell.";
                return null;
            }

            if (matches.Count > 1)
            {
                problem = "More than one row of the register has that Request cell.";
                return null;
            }

            RegisterRow row = matches[0];
            string[] lines = text.Split('\n');
            string line = lines[row.LineIndex];
            string newStatus = clean(status) + (row.Status.Length > 0 ? "; before: " + row.Status : string.Empty);
            string names = string.Join(", ", resultFiles.Select(f => "`" + clean(f) + "`"));
            string newResults = row.Results.Length > 0 ? row.Results + ", " + names : names;
            // The later cell first, so that the earlier span still holds.
            line = Replace(line, row.ResultsSpan, newResults);
            line = Replace(line, row.StatusSpan, newStatus);
            lines[row.LineIndex] = line;
            string result = string.Join("\n", lines);

            // The register is never written in a form this tool cannot read again: the new text is read back, the same rows must come out and the two cells must say what was meant.
            IReadOnlyList<RegisterRow> back = Rows(result, out _);
            int at = rows.ToList().IndexOf(row);
            if (back == null || back.Count != rows.Count || back[at].Request != request || back[at].Status != newStatus.Trim() || back[at].Results != newResults.Trim())
            {
                problem = "The new text would not read back as the register's table, so nothing is written.";
                return null;
            }

            problem = null;
            return result;
        }

        /// <summary>The words that go in a cell: a bar or a line break would make another cell or row, a backtick would open a code span that hides the next bar, and a backslash would escape it.</summary>
        internal static string Clean(string text)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in text ?? string.Empty)
                b.Append(c == '|' || c == '\\' ? '/' : c == '`' ? '\'' : (c < 0x20 ? ' ' : c));
            return b.ToString();
        }

        private static string Replace(string line, (int start, int end) span, string content)
        {
            // Keep the cell's own padding: one space each side, as the table is written.
            return line.Substring(0, span.start) + " " + content + " " + line.Substring(span.end);
        }

        private static string Trim(string line, (int start, int end) span)
        {
            return line.Substring(span.start, span.end - span.start).Trim();
        }

        private static bool IsTableLine(string line)
        {
            string t = line.TrimEnd('\r').TrimEnd();
            return t.StartsWith("|", StringComparison.Ordinal) && t.EndsWith("|", StringComparison.Ordinal) && t.Length > 1;
        }

        private static bool IsSeparator(string line)
        {
            if (!IsTableLine(line))
                return false;
            string t = line.Trim().Trim('|');
            return t.Length > 0 && t.All(c => c is '-' or ' ' or '|' or ':');
        }

        /// <summary>The spans between the cell bars of a table line (the part between two bars, the bars excluded), or null when the line is not one.</summary>
        private static List<(int start, int end)> Cells(string line)
        {
            if (!IsTableLine(line))
                return null;
            int last = line.TrimEnd('\r').TrimEnd().Length - 1;
            List<(int start, int end)> cells = new List<(int start, int end)>();
            bool code = false;
            int start = 1;
            for (int i = 1; i <= last; i++)
            {
                char c = line[i];
                if (c == '`')
                {
                    code = !code;
                }
                else if (c == '|' && !code && line[i - 1] != '\\')
                {
                    cells.Add((start, i));
                    start = i + 1;
                }
            }

            // An open code span at the end of the line is not a table row of this form.
            return code ? null : cells;
        }
    }
}

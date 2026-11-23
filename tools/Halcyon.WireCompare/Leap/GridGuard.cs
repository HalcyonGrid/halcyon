using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>
    /// The rule of the attended-only decision (owner, 2026-11-22; brief 51): <b>no unattended Second Life login, by any tool in this repository</b>. An unattended run (the tool launches the viewer and the viewer logs in with a
    /// saved account) is for Halcyon test accounts only, so the grid it names is checked **three times** in code: by <c>run</c> before anything starts (the label and the viewer's grid name), by <c>viewer</c> (which has no
    /// unattended mode at all), and by the driver itself once the viewer says which grid it is on (a viewer started by an unattended run that turns out to be on Second Life is asked to quit before a step is taken).
    /// The test is by name and it is deliberately wide: anything that reads as Second Life, its main grid <c>agni</c>, its beta grid <c>aditi</c> or the short label <c>sl</c> is refused, and **an unknown grid is refused as well**
    /// (unattended runs are for grids the owner has named as Halcyon in the grid-label file, and nothing else).
    /// </summary>
    internal static class GridGuard
    {
        private static readonly string[] SecondLifeNames = { "agni", "aditi", "sl" };

        /// <summary>True when the name (a label, a viewer grid id or a viewer grid name) reads as Second Life, in any case and spelling: letters and digits are compared, anything else is ignored.</summary>
        public static bool IsSecondLife(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            StringBuilder b = new StringBuilder();
            foreach (char c in name)
            {
                if (char.IsLetterOrDigit(c))
                    b.Append(char.ToLowerInvariant(c));
            }

            string normal = b.ToString();
            return normal.Contains("secondlife", StringComparison.Ordinal) || normal.Contains("lindenlab", StringComparison.Ordinal) || normal.Contains("agni", StringComparison.Ordinal)
                || normal.Contains("aditi", StringComparison.Ordinal) || Array.IndexOf(SecondLifeNames, normal) >= 0;
        }

        /// <summary>A refusal of an unattended run for the grid label alone (the first check, before a viewer is started), or null.</summary>
        public static string RefuseLabel(string label)
        {
            if (IsSecondLife(label))
                return "Unattended runs are for Halcyon test accounts only and never log in to Second Life (the owner's decision: attended runs only on Second Life). Log in by hand and use `halcyon-wire viewer`, then `/wire`.";
            return null;
        }

        /// <summary>
        /// A refusal for the viewer's own report of the grid (the driver's check): the label asked for, the id the viewer's grid manager gives, and the label the grid-label file makes of that id. Unattended runs go on only when the id
        /// is not Second Life's and the file maps it to exactly the label that was asked for (so an id the file does not know is refused).
        /// </summary>
        public static string RefuseReported(string requestedLabel, string viewerGridId, string mappedLabel)
        {
            string byLabel = RefuseLabel(requestedLabel);
            if (byLabel != null)
                return byLabel;
            if (IsSecondLife(viewerGridId) || IsSecondLife(mappedLabel))
                return "The viewer says it is on Second Life. An unattended run never goes on there.";
            if (mappedLabel != requestedLabel)
                return "The viewer's grid is not one the grid-label file names as '" + requestedLabel + "'. An unattended run goes on only for a grid the owner has named.";
            return null;
        }
    }

    /// <summary>
    /// The grid-label file: which grid id the viewer's grid manager reports (<c>FSTest</c> <c>status</c>, <c>grid</c>) is which label (<c>sl</c>, <c>halcyon</c>, ...). One line a grid, <c>id = label</c>; blank lines and lines starting
    /// with <c>#</c> are ignored. Second Life's own id, <c>agni</c>, is <c>sl</c> without a line. A grid the file does not name is the label <c>other</c>. The file is small and read as input: bounded lines, and every id and label is
    /// checked against its alphabet.
    /// </summary>
    internal sealed class GridLabels
    {
        public const string Other = "other";
        public const int MaxLines = 200;

        private static readonly Regex IdPattern = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);

        private readonly Dictionary<string, string> _labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string DefaultPath()
        {
            string home = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            if (string.IsNullOrEmpty(home))
                home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(home, "halcyon-wire", "grids");
        }

        /// <summary>The labels in <paramref name="text"/>; a line outside the form is an error, named by its number and never repeated.</summary>
        public static GridLabels Parse(string text, out List<string> problems)
        {
            GridLabels labels = new GridLabels();
            problems = new List<string>();
            labels._labels["agni"] = "sl";
            string[] lines = (text ?? string.Empty).Split('\n');
            if (lines.Length > MaxLines)
            {
                problems.Add("The grid-label file has more than " + MaxLines.ToString(System.Globalization.CultureInfo.InvariantCulture) + " lines.");
                return labels;
            }

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#')
                    continue;
                int eq = line.IndexOf('=');
                string id = eq > 0 ? line.Substring(0, eq).Trim() : null;
                string label = eq > 0 ? line.Substring(eq + 1).Trim() : null;
                if (id == null || !IdPattern.IsMatch(id) || !SignatureWriter.IsLabel(label))
                {
                    problems.Add("Line " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " of the grid-label file is not 'viewer-grid-id = label'.");
                    continue;
                }

                if (GridGuard.IsSecondLife(id) && label != "sl")
                {
                    // A line cannot make Second Life's grid anything else: the unattended-run rule reads the label, and this keeps a mistaken or planted line from turning Second Life into a Halcyon grid.
                    problems.Add("Line " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " of the grid-label file names Second Life's grid as another label and is ignored.");
                    continue;
                }

                labels._labels[id] = label;
            }

            return labels;
        }

        /// <summary>Reads the file; a missing file is the built-in labels only. Problems are fixed sentences.</summary>
        public static GridLabels Load(string path, out List<string> problems)
        {
            problems = new List<string>();
            try
            {
                if (path == null || !File.Exists(path))
                    return Parse(string.Empty, out problems);
                FileInfo info = new FileInfo(path);
                if (info.Length > 64 * 1024)
                {
                    problems.Add("The grid-label file is larger than 64 KiB.");
                    return Parse(string.Empty, out _);
                }

                return Parse(File.ReadAllText(path), out problems);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problems.Add("The grid-label file cannot be read.");
                return Parse(string.Empty, out _);
            }
        }

        /// <summary>The label of the viewer's grid id, or <see cref="Other"/>.</summary>
        public string LabelOf(string viewerGridId)
        {
            return viewerGridId != null && _labels.TryGetValue(viewerGridId, out string label) ? label : Other;
        }

        /// <summary>The viewer's grid id for a label (the first line in the file that names it), or null: what an unattended run starts the viewer on (<c>--grid</c>).</summary>
        public string GridIdOf(string label)
        {
            return _labels.Where(p => p.Value == label && !string.Equals(p.Key, "agni", StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
        }
    }
}

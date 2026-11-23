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
    /// The rule of the attended-only decision (owner, 2026-11-22; brief 51): <b>no unattended Second Life login, by any tool in this repository</b>. **The tool never starts a login of any kind**: no <c>--autologin</c>, no <c>--login</c>, no
    /// password and no login setting is ever on a viewer's command line, in any mode. The owner logs in themself, and the driver only attaches to the viewer's LEAP child. An unattended run (Halcyon test accounts only) means only that the owner
    /// is not asked to type <c>/wire</c>; it goes on only when the viewer, once it is logged in, reports a grid that the grid-label file maps to the label asked for, and that label is a Halcyon label. The checks:
    /// <list type="number">
    /// <item><description>an explicit <b>allow-list</b>: the label is of the <c>halcyon</c> family (<c>halcyon</c>, <c>halcyon-…</c>, <c>halcyon.…</c>), is named by a line of the grid-label file, and the viewer's own id maps to exactly that label (an unknown grid is the label <c>other</c> and is never allowed, an empty or missing id neither);</description></item>
    /// <item><description>a lexical <b>second lock</b> over every name that is read (label, id, name): anything that reads as Second Life (<c>agni</c>, <c>aditi</c>, <c>secondlife</c>, <c>lindenlab</c>, <c>linden</c>, <c>sl</c> as a word or at the start of the name), after Unicode compatibility normalisation, in any case.</description></item>
    /// </list>
    /// </summary>
    internal static class GridGuard
    {
        private static readonly string[] SecondLifeWords = { "agni", "aditi", "secondlife", "lindenlab", "linden" };

        private static readonly Regex SlWord = new Regex(@"(?<![a-z0-9])sl(?![a-z])", RegexOptions.CultureInvariant);

        /// <summary>True when the name (a label, a viewer grid id or a viewer grid name) reads as Second Life, in any case and spelling: compatibility-normalised (full-width letters are plain), letters and digits compared.</summary>
        public static bool IsSecondLife(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;
            string folded;
            try
            {
                folded = name.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            }
            catch (ArgumentException)
            {
                // Not valid Unicode: a name that is not text is refused as if it were Second Life's.
                return true;
            }

            StringBuilder b = new StringBuilder();
            foreach (char c in folded)
            {
                if (char.IsLetterOrDigit(c))
                    b.Append(c);
            }

            string normal = b.ToString();
            foreach (string word in SecondLifeWords)
            {
                if (normal.Contains(word, StringComparison.Ordinal))
                    return true;
            }

            // "sl" at the start of the name (sl, sl2, slmain, sl-main) or as a word anywhere in it (my-sl-grid, the-sl.net).
            return normal.StartsWith("sl", StringComparison.Ordinal) || SlWord.IsMatch(folded);
        }

        /// <summary>True for a label of the Halcyon family, the only labels an unattended run may be for: <c>halcyon</c>, <c>halcyon-…</c>, <c>halcyon.…</c>.</summary>
        public static bool IsHalcyonLabel(string label)
        {
            return label != null && (label == "halcyon" || label.StartsWith("halcyon-", StringComparison.Ordinal) || label.StartsWith("halcyon.", StringComparison.Ordinal));
        }

        /// <summary>A refusal of an unattended run for the grid label alone (the first check, before anything starts), or null: not Second Life by name, not <c>other</c>, and of the Halcyon family.</summary>
        public static string RefuseLabel(string label)
        {
            if (IsSecondLife(label))
                return "Unattended runs are for Halcyon test accounts only and never log in to Second Life (the owner's decision: attended runs only on Second Life). Log in by hand and use `halcyon-wire viewer`, then `/wire`.";
            if (!IsHalcyonLabel(label))
                return "An unattended run is for a grid the grid-label file names with a Halcyon label (halcyon, halcyon-...); that is not one. Attended runs are for every other grid.";
            return null;
        }

        /// <summary>The label check and the grid-label file's own: the file must name the label (a line maps an id to it). Before anything is started.</summary>
        public static string RefuseLabel(string label, GridLabels labels)
        {
            string refusal = RefuseLabel(label);
            if (refusal != null)
                return refusal;
            if (labels == null || labels.GridIdOf(label) == null)
                return "The grid-label file names no grid with that label. An unattended run goes on only for a grid the owner has named: add a line 'viewer-grid-id = LABEL' to the file.";
            return null;
        }

        /// <summary>
        /// A refusal for the viewer's own report of the grid (the driver's check, once the viewer is logged in): the label asked for, the id the viewer's grid manager gives, and the label the grid-label file makes of that id. Unattended runs go
        /// on only when the id is given, is not Second Life's, and the file maps it to exactly the label that was asked for (an id the file does not know is the label <c>other</c> and is refused, an empty one too).
        /// </summary>
        public static string RefuseReported(string requestedLabel, string viewerGridId, string mappedLabel)
        {
            string byLabel = RefuseLabel(requestedLabel);
            if (byLabel != null)
                return byLabel;
            if (string.IsNullOrEmpty(viewerGridId))
                return "The viewer did not say which grid it is on. An unattended run goes on only for a grid the viewer names and the owner has named.";
            if (IsSecondLife(viewerGridId) || IsSecondLife(mappedLabel))
                return "The viewer says it is on Second Life. An unattended run never goes on there.";
            if (mappedLabel != requestedLabel || mappedLabel == GridLabels.Other)
                return "The viewer's grid is not one the grid-label file names with the label asked for. An unattended run goes on only for a grid the owner has named.";
            return null;
        }

        /// <summary>
        /// A refusal of the viewer's grid id given on the command line (<c>--viewer-grid</c>): never free text. It must be an id the grid-label file maps to exactly the label asked for, and must not read as Second Life. Before anything starts.
        /// </summary>
        public static string RefuseViewerGrid(string label, string viewerGridId, GridLabels labels)
        {
            string refusal = RefuseLabel(label, labels);
            if (refusal != null)
                return refusal;
            if (string.IsNullOrEmpty(viewerGridId) || IsSecondLife(viewerGridId) || labels.LabelOf(viewerGridId) != label || !labels.Names(viewerGridId))
                return "--viewer-grid must be an id the grid-label file maps to the label asked for; it is not free text.";
            return null;
        }
    }

    /// <summary>
    /// The grid-label file: which grid id the viewer's grid manager reports (<c>FSTest</c> <c>status</c>, <c>grid</c>) is which label (<c>sl</c>, <c>halcyon</c>, ...). One line a grid, <c>id = label</c>; blank lines and lines starting
    /// with <c>#</c> are ignored. Second Life's own id, <c>agni</c>, is <c>sl</c> without a line, and its beta grid's, <c>aditi</c>, is <c>sl-beta</c>. A grid the file does not name is the label <c>other</c>. The file is small and read as input: bounded lines, and every id and label is
    /// checked against its alphabet. **The file decides which grids an unattended run may use, so it is read only when it is the owner's own and nobody else can write to it**: a link, a file or a directory open to the group or to others is not read
    /// (the grids then are the built-in ones and no unattended run goes on).
    /// </summary>
    internal sealed class GridLabels
    {
        public const string Other = "other";

        /// <summary>The label of Second Life's beta grid (its id is <c>aditi</c>). It is Second Life for every rule (the lexical lock reads it as such: it starts with <c>sl</c>): attended only, never logged in by the tool, never an unattended label.</summary>
        public const string SecondLifeBeta = "sl-beta";
        public const int MaxLines = 200;

        private static readonly Regex IdPattern = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z", RegexOptions.CultureInvariant);

        private readonly Dictionary<string, string> _labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The only label a grid id that reads as Second Life may have: <c>sl-beta</c> for the beta grid's ids (they say aditi), <c>sl</c> for every other.</summary>
        internal static string SecondLifeLabelOf(string id)
        {
            return id.IndexOf("aditi", StringComparison.OrdinalIgnoreCase) >= 0 ? SecondLifeBeta : "sl";
        }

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
            labels._labels["aditi"] = SecondLifeBeta;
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

                if (GridGuard.IsSecondLife(id) && label != SecondLifeLabelOf(id))
                {
                    // A line cannot make Second Life's grid anything else (its labels are sl, and sl-beta for the beta grid): the unattended-run rule reads the label, and this keeps a mistaken or planted line from turning Second Life into a Halcyon grid.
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
                string unsafePath = PrivateInput.Problem(path);
                if (unsafePath != null)
                {
                    problems.Add("The grid-label file is not read: " + unsafePath);
                    return Parse(string.Empty, out _);
                }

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

        /// <summary>True when the file (or the built-in labels) has a line for this id: an id that was named, as opposed to one that merely maps to <see cref="Other"/>.</summary>
        public bool Names(string viewerGridId)
        {
            return viewerGridId != null && _labels.ContainsKey(viewerGridId);
        }

        /// <summary>The viewer's grid id for a label (the first line in the file that names it), or null: what an unattended run checks the owner's viewer against.</summary>
        public string GridIdOf(string label)
        {
            return _labels.Where(p => p.Value == label && !string.Equals(p.Key, "agni", StringComparison.OrdinalIgnoreCase) && !string.Equals(p.Key, "aditi", StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).FirstOrDefault();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Halcyon.Repository.Tests
{
    /// <summary>One entry of eng/legacy-names.allow: <c>path glob | line regex | category | reason</c>.</summary>
    public sealed class AllowEntry
    {
        public int SourceLine;
        public string Glob;
        public string Pattern;
        public string Category;
        public string Reason;
        public Regex PathRegex;
        public Regex LineRegex;

        /// <summary>How many lines (or paths) this entry covered in the last scan; an entry that covers none is stale.</summary>
        public int Uses;

        /// <summary>A pattern of ".*" covers every line of the files the glob names, and (alone) a path that names an old product.</summary>
        public bool CoversWholePath { get { return Pattern == ".*"; } }

        public override string ToString()
        {
            return Glob + " | " + Pattern + " | " + Category;
        }
    }

    /// <summary>The allow-list: where the old product names may stay (ADR 0039).</summary>
    public sealed class AllowList
    {
        public static readonly string[] Categories = { "K1", "K2", "K3", "K4", "K5" };

        public readonly List<AllowEntry> Entries = new List<AllowEntry>();

        /// <summary>Parses the file's text. Every malformed entry is an error string; a well-formed file returns none.</summary>
        public static AllowList Parse(string text, List<string> errors)
        {
            AllowList list = new AllowList();
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i].TrimEnd('\r');
                if (raw.Trim().Length == 0 || raw.TrimStart().StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                string[] parts = raw.Split(new[] { " | " }, StringSplitOptions.None).Select(p => p.Trim()).ToArray();
                if (parts.Length != 4)
                {
                    errors.Add("line " + (i + 1) + ": expected 4 fields separated by ' | ', found " + parts.Length);
                    continue;
                }

                AllowEntry entry = new AllowEntry { SourceLine = i + 1, Glob = parts[0], Pattern = parts[1], Category = parts[2], Reason = parts[3] };
                if (entry.Glob.Length == 0 || entry.Pattern.Length == 0)
                {
                    errors.Add("line " + (i + 1) + ": the path glob and the pattern may not be empty");
                    continue;
                }

                if (Array.IndexOf(Categories, entry.Category) < 0)
                {
                    errors.Add("line " + (i + 1) + ": category '" + entry.Category + "' is not one of K1 to K5");
                    continue;
                }

                if (entry.Reason.Length < 8)
                {
                    errors.Add("line " + (i + 1) + ": every entry needs a reason");
                    continue;
                }

                try
                {
                    entry.PathRegex = new Regex(GlobToRegex(entry.Glob), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
                    entry.LineRegex = new Regex(entry.Pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
                }
                catch (ArgumentException e)
                {
                    errors.Add("line " + (i + 1) + ": not a regular expression: " + e.Message);
                    continue;
                }

                list.Entries.Add(entry);
            }

            return list;
        }

        /// <summary>"**" matches anything, slashes included; "*" matches anything except a slash; the rest is literal.</summary>
        public static string GlobToRegex(string glob)
        {
            StringBuilder sb = new StringBuilder("^");
            for (int i = 0; i < glob.Length; i++)
            {
                char c = glob[i];
                if (c == '*')
                {
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        sb.Append(".*");
                        i++;
                    }
                    else
                    {
                        sb.Append("[^/]*");
                    }
                }
                else
                {
                    sb.Append(Regex.Escape(c.ToString()));
                }
            }

            return sb.Append('$').ToString();
        }

        /// <summary>True when some entry's glob matches the path and its pattern is found in the line. Counts the use.</summary>
        public bool CoversLine(string path, string line)
        {
            foreach (AllowEntry entry in Entries)
            {
                if (entry.PathRegex.IsMatch(path) && entry.LineRegex.IsMatch(line))
                {
                    entry.Uses++;
                    return true;
                }
            }

            return false;
        }

        /// <summary>True when a whole-path entry (pattern ".*") covers the path. Only those cover a path that names an old product.</summary>
        public bool CoversPath(string path)
        {
            foreach (AllowEntry entry in Entries)
            {
                if (entry.CoversWholePath && entry.PathRegex.IsMatch(path))
                {
                    entry.Uses++;
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>One tracked file as the guard reads it: a path and its text (null for a binary file).</summary>
    public sealed class SourceFile
    {
        public string Path;
        public string Text;
    }

    /// <summary>A line (or a path, with Line 0) that names an old product and is not covered.</summary>
    public sealed class Hit
    {
        public string Path;
        public int Line;
        public string Text;

        public override string ToString()
        {
            return Path + ":" + Line + ": " + Text;
        }
    }

    /// <summary>The rule of ADR 0039: "InWorldz" and "OpenSim", in any case, survive only where the allow-list says so.</summary>
    public static class LegacyNames
    {
        public static readonly Regex Names = new Regex("inworldz|opensim", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

        /// <summary>The lines of the files that name an old product and that no entry covers.</summary>
        public static List<Hit> UncoveredLines(IEnumerable<SourceFile> files, AllowList allow)
        {
            List<Hit> hits = new List<Hit>();
            foreach (SourceFile file in files)
            {
                if (file.Text == null)
                {
                    continue;
                }

                string[] lines = file.Text.Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].TrimEnd('\r');
                    if (Names.IsMatch(line) && !allow.CoversLine(file.Path, line))
                    {
                        hits.Add(new Hit { Path = file.Path, Line = i + 1, Text = line });
                    }
                }
            }

            return hits;
        }

        /// <summary>The tracked paths that name an old product and that no whole-path entry covers.</summary>
        public static List<Hit> UncoveredPaths(IEnumerable<string> paths, AllowList allow)
        {
            List<Hit> hits = new List<Hit>();
            foreach (string path in paths)
            {
                if (Names.IsMatch(path) && !allow.CoversPath(path))
                {
                    hits.Add(new Hit { Path = path, Line = 0, Text = "(the path)" });
                }
            }

            return hits;
        }

        /// <summary>The repository root: the nearest folder above the start that holds Halcyon.slnx.</summary>
        public static string FindRoot(string start)
        {
            string directory = start;
            while (directory != null && !File.Exists(System.IO.Path.Combine(directory, "Halcyon.slnx")))
            {
                directory = System.IO.Path.GetDirectoryName(directory);
            }

            if (directory == null)
            {
                throw new InvalidOperationException("Halcyon.slnx not found above " + start);
            }

            return directory;
        }

        /// <summary>The paths git tracks under the root (so build output and an agent's scratch files are never read), or null when git cannot be run.</summary>
        public static List<string> TrackedPaths(string root)
        {
            ProcessStartInfo info = new ProcessStartInfo("git", "ls-files -z")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                StandardOutputEncoding = new UTF8Encoding(false),
            };
            try
            {
                using (Process process = Process.Start(info))
                {
                    string output = process.StandardOutput.ReadToEnd();
                    process.StandardError.ReadToEnd();
                    process.WaitForExit();
                    if (process.ExitCode != 0)
                    {
                        return null;
                    }

                    return output.Split('\0').Where(p => p.Length > 0).ToList();
                }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return null;
            }
        }

        /// <summary>Reads the tracked files; a file with a NUL in its first 8000 bytes is binary (Text null), and a tracked file that is gone is skipped.</summary>
        public static IEnumerable<SourceFile> ReadFiles(string root, IEnumerable<string> paths)
        {
            foreach (string path in paths)
            {
                byte[] data;
                try
                {
                    data = File.ReadAllBytes(System.IO.Path.Combine(root, path));
                }
                catch (IOException)
                {
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    continue;
                }

                int probe = Math.Min(data.Length, 8000);
                bool binary = false;
                for (int i = 0; i < probe; i++)
                {
                    if (data[i] == 0)
                    {
                        binary = true;
                        break;
                    }
                }

                yield return new SourceFile { Path = path, Text = binary ? null : Encoding.UTF8.GetString(data) };
            }
        }
    }
}

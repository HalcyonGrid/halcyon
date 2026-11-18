using System;
using System.IO;
using System.Linq;

namespace Halcyon.AdminApi.Content
{
    /// <summary>
    /// What <c>[AdminApi] content_directory</c> may not be (review of brief 43 stage 3): the folder is where an administrator puts archives and where the API writes saves and temporary files, and a save can
    /// replace a file with <c>overwrite</c>, so it must not be, or hold, what a process owns: the configuration directory, the data directory (the blacklist, script states, the database's files), a directory
    /// that contains either, or one that holds a configuration file (<c>*.ini</c>) or the blacklist (<c>blacklist.txt</c>). The folder is per process: it is not shared with another process's.
    /// A problem is a sentence for the log naming the setting and the reason, never a file's content.
    /// </summary>
    public static class ContentDirectoryRules
    {
        public static string Problem(string directory, string configDirectory, string dataDirectory)
        {
            string full = Normalize(directory);

            foreach ((string path, string what) in new[] { (configDirectory, "the configuration directory"), (dataDirectory, "the data directory") })
            {
                if (String.IsNullOrWhiteSpace(path))
                    continue;
                string other = Normalize(path);
                if (IsSameOrAncestor(full, other))
                {
                    return "[AdminApi] content_directory is, or contains, " + what + ": give it a folder of its own (a save may replace a file there, and archives are put there by hand). "
                        + "It is per process: it is not shared with another process's.";
                }
            }

            if (Directory.Exists(full))
            {
                foreach (string file in Directory.EnumerateFiles(full, "*", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(file);
                    if (name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) || name.Equals("blacklist.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        return "[AdminApi] content_directory holds a configuration file or the blacklist (a *.ini file or blacklist.txt): it is not a folder for archives. Give it a folder of its own.";
                    }
                }
            }

            return null;
        }

        private static string Normalize(string path)
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>True when <paramref name="ancestor"/> is <paramref name="path"/> or a directory above it.</summary>
        private static bool IsSameOrAncestor(string ancestor, string path)
        {
            StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (path.Equals(ancestor, comparison))
                return true;
            string prefix = ancestor.Length == 0 || ancestor[ancestor.Length - 1] == Path.DirectorySeparatorChar ? ancestor : ancestor + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, comparison);
        }
    }
}

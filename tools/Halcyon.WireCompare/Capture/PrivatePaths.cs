using System;
using System.IO;

namespace Halcyon.WireCompare.Capture
{
    /// <summary>
    /// Where a path really leads and whether a git work tree holds it: the one check <c>capture --dir</c> and <c>reduce -o</c> share, so a raw capture and a signature are both kept out of a repository by the
    /// same rule (a link is judged by where it leads).
    /// </summary>
    internal static class PrivatePaths
    {
        /// <summary>The sentence every refusal of a work tree ends with: what counts as one and what to do.</summary>
        public const string OutsideAnyWorkTree = "A .git anywhere above the folder makes it a work tree, your home directory included (a dotfiles repository makes ~/wire-reports one): use a folder outside any git work tree.";

        /// <summary>The path with every symbolic link in it followed as far as it exists, so a link into a work tree is judged by where it leads.</summary>
        public static string RealPath(string full)
        {
            string[] parts = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            string current = Path.DirectorySeparatorChar.ToString();
            for (int i = 0; i < parts.Length; i++)
            {
                string next = Path.Combine(current, parts[i]);
                FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                if (info.Exists || info.LinkTarget != null)
                {
                    FileSystemInfo target = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (target != null)
                        next = target.FullName;
                }

                current = next;
            }

            return current;
        }

        /// <summary>The nearest enclosing directory that has a <c>.git</c> (a directory, or the file a linked work tree has), or null.</summary>
        public static string WorkTreeContaining(string directory)
        {
            string current = directory;
            while (!string.IsNullOrEmpty(current))
            {
                string git = Path.Combine(current, ".git");
                if (Directory.Exists(git) || File.Exists(git))
                    return current;
                current = Path.GetDirectoryName(current);
            }

            return null;
        }
    }
}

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

        /// <summary>
        /// The nearest enclosing directory that has a <c>.git</c> git itself would accept (a file, as a linked work tree has, or a directory with a <c>HEAD</c>), or null. A stray <c>.git</c> directory that is not a repository
        /// (an old template folder, say) is not a work tree: git ignores it, so nothing there can be committed.
        /// </summary>
        public static string WorkTreeContaining(string directory)
        {
            string current = directory;
            while (!string.IsNullOrEmpty(current))
            {
                string git = Path.Combine(current, ".git");
                if (File.Exists(git) || (Directory.Exists(git) && File.Exists(Path.Combine(git, "HEAD"))))
                    return current;
                current = Path.GetDirectoryName(current);
            }

            return null;
        }
    }
}

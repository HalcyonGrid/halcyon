using System;

namespace Halcyon.AdminApi.Content
{
    /// <summary>
    /// The rules for the name of a content file (ADR 0037 decision 8): a request names a file in the content folder, <b>never a path</b>. A name is one segment of ASCII letters, digits, <c>-</c>,
    /// <c>_</c> and <c>.</c>; it does not start with a dot (so no name is one of the temporary files a save writes, and none is a hidden file), contains no <c>..</c>, no separator of either kind, no drive
    /// letter or alternate data stream (a colon is not in the set), does not end with a dot, is not a Windows device name (<c>CON</c>, <c>PRN</c>, <c>AUX</c>, <c>NUL</c>, <c>COM0</c> to <c>COM9</c>,
    /// <c>LPT0</c> to <c>LPT9</c>, alone or before an extension: Windows opens <c>NUL.txt</c> as the device) and is at most 255 characters. The rules are the same on every platform and are checked before
    /// the folder is touched. A space is not in the set, so no name ends with one. ASCII only: another script's letters, a full-width dot or a zero-width character would make two names that look alike.
    /// </summary>
    public static class ContentFileName
    {
        /// <summary>
        /// 200, not 255: a save writes a temporary file named <c>.partial-</c>, 32 hex digits, a dash and the name (42 characters more), and a file system refuses a name over 255 (<c>ENAMETOOLONG</c>), so
        /// a name of 215 to 255 characters would pass validation and then fail to save.
        /// </summary>
        public const int MaxLength = 200;

        /// <summary>Why a name is not acceptable, in words for the caller (never quoting the name: it is the caller's text); null when it is.</summary>
        public static string Problem(string name)
        {
            if (String.IsNullOrEmpty(name))
                return "file is the name of a file in the content folder: 1 to " + MaxLength + " characters.";
            if (name.Length > MaxLength)
                return "file is at most " + MaxLength + " characters.";

            foreach (char c in name)
            {
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.';
                if (!ok)
                    return "file is a name, not a path: ASCII letters, digits, '-', '_' and '.' only (no space, separator, drive letter or other character).";
            }

            if (name[0] == '.')
                return "file does not start with a dot.";
            if (name[name.Length - 1] == '.')
                return "file does not end with a dot.";
            if (name.Contains("..", StringComparison.Ordinal))
                return "file has no \"..\".";
            if (IsDeviceName(name))
                return "file is not a reserved device name.";
            return null;
        }

        /// <summary>True for the Windows device names, as a whole name or before an extension, in any case.</summary>
        internal static bool IsDeviceName(string name)
        {
            int dot = name.IndexOf('.');
            string stem = dot < 0 ? name : name.Substring(0, dot);
            if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase))
                return true;
            if (stem.Length == 4 && stem[3] >= '0' && stem[3] <= '9'
                && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
                return true;
            return false;
        }

        /// <summary>True for the name of one of a save's temporary files (<see cref="ContentFolder.TemporaryPrefix"/>): never listed, never a valid request, removed at start-up.</summary>
        public static bool IsTemporary(string fileName)
        {
            return fileName != null && fileName.StartsWith(ContentFolder.TemporaryPrefix, StringComparison.Ordinal);
        }
    }
}

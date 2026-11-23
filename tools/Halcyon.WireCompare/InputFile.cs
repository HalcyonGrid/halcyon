using System;
using System.IO;
using System.Runtime.InteropServices;

namespace Halcyon.WireCompare
{
    /// <summary>
    /// What a path an input is read from may be: a regular file, and nothing else. A named pipe blocks the open until something writes to it, a device (<c>/dev/zero</c>) never ends, a directory is no signature:
    /// the path is looked at with <c>stat</c> before it is opened (a link is followed, so a link to a pipe is refused as well), and a name that does not exist is left to the open to report.
    /// <c>-</c> is no standard input: it is a file name like any other and reported as one that is missing.
    /// On Linux the kind is read with <c>statx</c>; elsewhere only a directory is told apart (a platform whose <c>stat</c> layout this tool does not carry), and the open does the rest.
    /// </summary>
    internal static class InputFile
    {
        private const int AtFdCwd = -100;
        private const uint StatxType = 0x1;
        private const int ModeType = 0xF000;
        private const int ModeRegular = 0x8000;
        private const int ModeOffset = 28;

        [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
        private static extern int StatX(int directoryFd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags, uint mask, byte[] buffer);

        /// <summary>
        /// A fixed sentence saying why the path cannot be read as a signature or a capture, or null when it may be opened (a regular file, or a name the open will report on its own).
        /// </summary>
        public static string Refusal(string path)
        {
            if (Directory.Exists(path))
                return "A directory is not a file to read.";
            if (!OperatingSystem.IsLinux())
                return null;
            try
            {
                byte[] buffer = new byte[256];
                if (StatX(AtFdCwd, path, 0, StatxType, buffer) != 0)
                    return null;
                int mode = BitConverter.ToUInt16(buffer, ModeOffset);
                return (mode & ModeType) == ModeRegular ? null : "Only a regular file is read: a named pipe, a device or a socket is refused (it could block for ever or never end).";
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
        }
    }
}

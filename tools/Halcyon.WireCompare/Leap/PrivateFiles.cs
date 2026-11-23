using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Halcyon.WireCompare.Capture;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>A private place was refused: the message says why and what to do. Fixed sentences, never a value of a file.</summary>
    internal sealed class PrivatePathException : Exception
    {
        public PrivatePathException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// The directories the driver, <c>run</c> and the trigger write to: the results directory (the driver log and the status file beside the capture) and the directory of the trigger pipe. The same rule as the capture's: never inside a git work tree,
    /// created mode 0700, and an existing one that is open to anyone else, a link, or not the owner's is refused (the owner is checked by asking the system to set the mode the directory already has, which only its owner may do).
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    internal static class PrivateDirectory
    {
        private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        private const UnixFileMode OthersMask = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        /// <summary>Makes sure the directory is there, 0700 and the owner's, outside every work tree, and returns its real path.</summary>
        public static string Prepare(string directory, bool allowInsideWorkTree = false)
        {
            if (string.IsNullOrEmpty(directory))
                throw new PrivatePathException("A directory is required.");
            string full = Path.GetFullPath(directory);
            string real = PrivatePaths.RealPath(full);
            if (!allowInsideWorkTree)
            {
                string tree = PrivatePaths.WorkTreeContaining(real);
                if (tree != null)
                    throw new PrivatePathException("The directory is inside a git work tree. The driver's files and the captures hold a live session's data and stay out of repositories: choose a directory outside every work tree, such as ~/wire-captures.");
            }

            if (Directory.Exists(real))
            {
                if (new DirectoryInfo(full).LinkTarget != null)
                    throw new PrivatePathException("The directory is a symbolic link. Use the real directory.");
                if ((File.GetUnixFileMode(real) & OthersMask) != 0)
                    throw new PrivatePathException("The directory exists and is open to other users. Make it private first: chmod 700 on it.");
                try
                {
                    // Only the owner (or root) may change a directory's mode, and the mode it already has is changed to itself: a directory that belongs to someone else fails here.
                    File.SetUnixFileMode(real, File.GetUnixFileMode(real) & ~OthersMask);
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException)
                {
                    throw new PrivatePathException("The directory is not yours.");
                }

                return real;
            }

            Stack<string> missing = new Stack<string>();
            string current = real;
            while (!string.IsNullOrEmpty(current) && !Directory.Exists(current))
            {
                missing.Push(current);
                current = Path.GetDirectoryName(current);
            }

            while (missing.Count > 0)
            {
                string level = missing.Pop();
                Directory.CreateDirectory(level, Private);
                File.SetUnixFileMode(level, Private);
            }

            return real;
        }
    }

    /// <summary>
    /// A file the tool reads as a decision (the grid-label file): it must be the owner's and nobody else's to change. A link is not followed, a file open to the group or to others for writing is not read, and neither is one in a directory
    /// that is: a planted line there would name a grid the owner never named.
    /// </summary>
    internal static class PrivateInput
    {
        private const UnixFileMode Writable = UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;

        /// <summary>A fixed sentence saying why the file may not be read, or null when it may.</summary>
        public static string Problem(string path)
        {
            if (OperatingSystem.IsWindows())
                return null;
            try
            {
                FileInfo file = new FileInfo(path);
                if (file.LinkTarget != null)
                    return "it is a symbolic link.";
                if ((File.GetUnixFileMode(path) & Writable) != 0)
                    return "it can be written by the group or others (chmod go-w on it).";
                string directory = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(directory))
                {
                    if (new DirectoryInfo(directory).LinkTarget != null)
                        return "its directory is a symbolic link.";
                    if ((File.GetUnixFileMode(directory) & Writable) != 0)
                        return "its directory can be written by the group or others (chmod go-w on it).";
                }

                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "its permissions cannot be read.";
            }
        }
    }

    /// <summary>
    /// What <c>run</c> may know of a running driver, from a small file beside the driver log: the viewer build and the contract version the driver found, the grid label it maps the viewer's grid to, and whether the avatar is in the world. A closed
    /// schema of labels, numbers and booleans; written to a part file and renamed, mode 0600; read as input (a size limit and the alphabets).
    /// </summary>
    internal sealed class DriverStatus
    {
        public const string FileName = "driver.status.json";

        public const int Schema = 2;

        /// <summary>How old a status may be and still be the word of a driver that is running: the driver rewrites it every ten seconds and removes it when it ends.</summary>
        public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(45);

        private static readonly System.Text.RegularExpressions.Regex InstancePattern = new System.Text.RegularExpressions.Regex("^[0-9a-f]{16}\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        public string Viewer { get; set; } = "unknown";

        /// <summary>The <c>FSTest</c> contract version the driver found, 0 when the viewer has none.</summary>
        public int FsTest { get; set; }

        public string Grid { get; set; } = GridLabels.Other;

        public bool InWorld { get; set; }

        public bool Attended { get; set; } = true;

        /// <summary>A random name for this driver process (16 hex digits), so that a status file is the word of one driver and a file left behind by another is told apart.</summary>
        public string Instance { get; set; } = "0000000000000000";

        /// <summary>When the driver wrote it (UTC, whole seconds).</summary>
        public DateTime Updated { get; set; } = DateTime.UnixEpoch;

        /// <summary>A new random instance name: 8 bytes from the system's random source.</summary>
        public static string NewInstance()
        {
            return Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        }

        public bool IsFresh(DateTime now, TimeSpan maxAge)
        {
            TimeSpan age = now - Updated;
            return age <= maxAge && age >= -TimeSpan.FromSeconds(5);
        }

        public string ToJson()
        {
            if (!SignatureWriter.IsViewerBuild(Viewer) || !SignatureWriter.IsLabel(Grid) || FsTest < 0 || FsTest > 99 || Instance == null || !InstancePattern.IsMatch(Instance))
                throw new InvalidOperationException("The driver status is not in the closed schema (its value is not shown).");
            return "{\"schema\":" + Schema + ",\"viewer\":\"" + Viewer + "\",\"fstest\":" + FsTest + ",\"grid\":\"" + Grid + "\",\"in_world\":" + (InWorld ? "true" : "false") + ",\"mode\":\"" + (Attended ? "attended" : "unattended") + "\",\"instance\":\"" + Instance
                + "\",\"updated\":" + new DateTimeOffset(Updated, TimeSpan.Zero).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
        }

        [UnsupportedOSPlatform("windows")]
        public static void Write(string directory, DriverStatus status)
        {
            string path = Path.Combine(directory, FileName);
            string part = path + ".part";
            FileStreamOptions options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite };
            if (new FileInfo(part).LinkTarget != null || new FileInfo(path).LinkTarget != null)
                throw new PrivatePathException("The status file is a link and is not followed.");
            using (FileStream f = new FileStream(part, options))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(status.ToJson() + "\n");
                f.Write(bytes, 0, bytes.Length);
            }

            File.Move(part, path, overwrite: true);
        }

        /// <summary>Removes the status file when it is this driver's (the instance matches): a status left behind would say a viewer is in the world long after it is gone.</summary>
        public static void Remove(string directory, string instance)
        {
            try
            {
                DriverStatus current = Read(directory);
                if (current != null && current.Instance == instance)
                    File.Delete(Path.Combine(directory, FileName));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        /// <summary>The status, or null when there is none or it is not the closed schema.</summary>
        public static DriverStatus Read(string directory)
        {
            try
            {
                string path = Path.Combine(directory, FileName);
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length > 1024 || info.LinkTarget != null)
                    return null;
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out JsonElement schema) || !schema.TryGetInt32(out int s) || s != Schema)
                    return null;
                DriverStatus status = new DriverStatus
                {
                    Viewer = root.GetProperty("viewer").GetString(),
                    FsTest = root.GetProperty("fstest").GetInt32(),
                    Grid = root.GetProperty("grid").GetString(),
                    InWorld = root.GetProperty("in_world").GetBoolean(),
                    Attended = root.GetProperty("mode").GetString() != "unattended",
                    Instance = root.GetProperty("instance").GetString(),
                    Updated = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("updated").GetInt64()).UtcDateTime,
                };
                return SignatureWriter.IsViewerBuild(status.Viewer) && SignatureWriter.IsLabel(status.Grid) && status.FsTest >= 0 && status.FsTest <= 99 && status.Instance != null && InstancePattern.IsMatch(status.Instance) ? status : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentOutOfRangeException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Files the check runner reads and writes in the results directory (brief 66): the bundle it is given, and the chat file and the check log it makes. **Every file is created new, mode 0600 from its first byte**, by a plain name (no separator, no
    /// <c>..</c>), so that nothing is overwritten or followed; **a file is read only when it is a regular file that is the owner's, mode 0600, not a link, and within a size bound**, in a directory that is not open to others. All the writing
    /// of the check runner happens here, so the source guard can hold the runner itself to no file operation of its own.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    internal static class ResultFiles
    {
        private static readonly System.Text.RegularExpressions.Regex NamePattern = new System.Text.RegularExpressions.Regex("^[A-Za-z0-9][A-Za-z0-9._-]{0,127}\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        private const UnixFileMode OthersMask = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        public static bool IsPlainName(string name)
        {
            return name != null && NamePattern.IsMatch(name) && !name.Contains("..", StringComparison.Ordinal);
        }

        /// <summary>A new file of this name in the directory, written as UTF-8 with no byte order mark. Throws <see cref="IOException"/> when the name is taken (a link planted there included) and <see cref="PrivatePathException"/> for a name that is not plain.</summary>
        public static TextWriter CreateWriter(string directory, string name)
        {
            if (!IsPlainName(name))
                throw new PrivatePathException("The file name is not a plain name.");
            FileStreamOptions options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read, BufferSize = 1 << 14, UnixCreateMode = Private };
            return new StreamWriter(new FileStream(Path.Combine(directory, name), options), new UTF8Encoding(false)) { NewLine = "\n" };
        }

        /// <summary>Whether a file (or a link, or anything) of this plain name is in the directory.</summary>
        public static bool Exists(string directory, string name)
        {
            return IsPlainName(name) && (File.Exists(Path.Combine(directory, name)) || new FileInfo(Path.Combine(directory, name)).LinkTarget != null);
        }

        /// <summary>The plain names of the files in the directory that end with <paramref name="suffix"/> (a fixed ending such as <c>.bundle.json</c>).</summary>
        public static IReadOnlyList<string> NamesEndingWith(string directory, string suffix)
        {
            List<string> names = new List<string>();
            foreach (string file in Directory.GetFiles(directory, "*" + suffix))
            {
                string name = Path.GetFileName(file);
                if (IsPlainName(name))
                    names.Add(name);
            }

            return names;
        }

        /// <summary>The bytes of a file of the directory, or null with a fixed sentence saying why it is not read.</summary>
        public static byte[] ReadBounded(string directory, string name, long maxBytes, out string refusal)
        {
            refusal = null;
            if (!IsPlainName(name))
            {
                refusal = "the file name is not a plain name.";
                return null;
            }

            try
            {
                if (new DirectoryInfo(directory).LinkTarget != null)
                {
                    refusal = "the directory is a symbolic link.";
                    return null;
                }

                if ((File.GetUnixFileMode(directory) & OthersMask) != 0)
                {
                    refusal = "the directory is open to other users (chmod 700 on it).";
                    return null;
                }

                string path = Path.Combine(directory, name);
                FileInfo info = new FileInfo(path);
                if (info.LinkTarget != null)
                {
                    refusal = "the file is a symbolic link and is not followed.";
                    return null;
                }

                if (!info.Exists)
                {
                    refusal = "there is no such file.";
                    return null;
                }

                if (info.Length > maxBytes)
                {
                    refusal = "the file is larger than the limit.";
                    return null;
                }

                // The open runs on its own task with a limit: a pipe planted under the name would otherwise wait for a writer for ever.
                Task<(byte[] bytes, string refusal)> read = Task.Run(() => ReadOpened(path, maxBytes));
                if (!read.Wait(TimeSpan.FromSeconds(5)))
                {
                    refusal = "the file did not open (it is not a regular file).";
                    return null;
                }

                refusal = read.Result.refusal;
                return read.Result.bytes;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                refusal = "the file cannot be read.";
                return null;
            }
        }

        private static (byte[] bytes, string refusal) ReadOpened(string path, long maxBytes)
        {
            try
            {
                using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None);
                if (!stream.CanSeek)
                    return (null, "the file is not a regular file.");
                UnixFileMode mode = File.GetUnixFileMode(stream.SafeFileHandle);
                if (mode != Private)
                    return (null, "the file is open to other users or is not read-write for its owner (it must be mode 0600).");
                try
                {
                    // Only the owner (or root) may change a file's mode, and it is changed to the mode it has.
                    File.SetUnixFileMode(stream.SafeFileHandle, mode);
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException)
                {
                    return (null, "the file is not yours.");
                }

                byte[] buffer = new byte[maxBytes + 1];
                int total = 0;
                int n;
                while (total < buffer.Length && (n = stream.Read(buffer, total, buffer.Length - total)) > 0)
                    total += n;
                if (total > maxBytes)
                    return (null, "the file is larger than the limit.");
                return (buffer.AsSpan(0, total).ToArray(), null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (null, "the file cannot be read.");
            }
        }
    }

    /// <summary>A line of the trigger pipe or of <c>/wire</c>: the first word and the rest, bounded and printable ASCII, never echoed back.</summary>
    internal sealed class WireCommand
    {
        public const int MaxWords = 8;
        public const int MaxWordLength = 32;

        public string Command { get; init; }

        public IReadOnlyList<string> Args { get; init; }

        /// <summary>A command from the words the viewer posted (<c>{command, args[]}</c>), or null when it is not made of at most <see cref="MaxWords"/> words of printable ASCII up to <see cref="MaxWordLength"/> long.</summary>
        public static WireCommand From(string command, IReadOnlyList<string> args)
        {
            if (!Word(command) || args == null || args.Count > MaxWords)
                return null;
            foreach (string a in args)
            {
                if (!Word(a))
                    return null;
            }

            return new WireCommand { Command = command, Args = args };
        }

        public static WireCommand FromLine(string line)
        {
            if (line == null || line.Length > 256)
                return null;
            string[] words = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            return words.Length == 0 ? null : From(words[0], words[1..]);
        }

        private static bool Word(string w)
        {
            if (string.IsNullOrEmpty(w) || w.Length > MaxWordLength)
                return false;
            foreach (char c in w)
            {
                if (c < 0x21 || c > 0x7E)
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// The trigger pipe (brief 51 decision 11): a FIFO the stock fallback uses when the viewer has no patch, so there is no <c>/wire</c>. <c>$XDG_RUNTIME_DIR/halcyon-wire/control</c>, the directory 0700 and the pipe 0600, **refusing to start** if the
    /// directory exists with wider permissions, as a link or as another user's, or if the path is not a pipe. One line is one command, the same set as <c>/wire</c>. It is the one input the driver takes besides the viewer's pipe.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    internal sealed class TriggerPipe : IDisposable
    {
        public const string DirectoryName = "halcyon-wire";
        public const string PipeName = "control";

        private readonly FileStream _stream;
        private readonly Channel<WireCommand> _commands = Channel.CreateBounded<WireCommand>(new BoundedChannelOptions(32) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true, SingleWriter = true });

        private TriggerPipe(FileStream stream)
        {
            _stream = stream;
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int mkfifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);

        /// <summary>The default path under <c>$XDG_RUNTIME_DIR</c>, or null when that is not set.</summary>
        public static string DefaultPath()
        {
            string runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            return string.IsNullOrEmpty(runtime) ? null : Path.Combine(runtime, DirectoryName, PipeName);
        }

        /// <summary>Makes the directory and the pipe (or checks the ones there) and starts reading. Lines that are not a command are dropped; at most 32 wait, and more are dropped.</summary>
        public static TriggerPipe Open(string path)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            PrivateDirectory.Prepare(directory, allowInsideWorkTree: true);
            if (new FileInfo(path).LinkTarget != null)
                throw new PrivatePathException("The trigger pipe is a symbolic link and is not followed.");
            if (!File.Exists(path) && mkfifo(path, 0x180 /* 0600 */) != 0)
                throw new PrivatePathException("The trigger pipe cannot be made.");
            CheckPipe(path);
            FileStream stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, 1, FileOptions.None);
            if (stream.CanSeek)
            {
                stream.Dispose();
                throw new PrivatePathException("The trigger path is not a pipe.");
            }

            TriggerPipe pipe = new TriggerPipe(stream);
            Thread reader = new Thread(pipe.ReadLoop) { IsBackground = true, Name = "halcyon-wire-trigger" };
            reader.Start();
            return pipe;
        }

        private static void CheckPipe(string path)
        {
            UnixFileMode mode = File.GetUnixFileMode(path);
            if ((mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
                throw new PrivatePathException("The trigger pipe is open to other users. Delete it and let the driver make it.");
        }

        public ChannelReader<WireCommand> Commands => _commands.Reader;

        private void ReadLoop()
        {
            try
            {
                // The pipe is held open for writing as well, so a reader never sees the end of the file: a line is waited for as long as the driver lives.
                using StreamReader reader = new StreamReader(_stream, new UTF8Encoding(false), false, 512, leaveOpen: true);
                char[] buffer = new char[1];
                StringBuilder line = new StringBuilder();
                int c;
                bool tooLong = false;
                while ((c = reader.Read()) >= 0)
                {
                    if (c == '\n')
                    {
                        WireCommand command = tooLong ? null : WireCommand.FromLine(line.ToString());
                        if (command != null)
                            _commands.Writer.TryWrite(command);
                        line.Clear();
                        tooLong = false;
                    }
                    else if (line.Length < 256)
                    {
                        line.Append((char)c);
                    }
                    else
                    {
                        tooLong = true;
                    }
                }

                _ = buffer;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or ArgumentException)
            {
                // The pipe was closed under the reader (the driver is ending).
            }
            finally
            {
                _commands.Writer.TryComplete();
            }
        }

        /// <summary>The <c>trigger</c> command's side: one line to the pipe the driver made. Refuses a directory or a pipe that is not private, and gives up after two seconds when no driver reads.</summary>
        public static string Send(string path, string line)
        {
            if (WireCommand.FromLine(line) == null)
                return "That is not a command: it is at most eight words of printable ASCII, each up to 32 characters.";
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!Directory.Exists(directory) || !File.Exists(path))
                return "No driver is attached: there is no trigger pipe. Start the viewer with `halcyon-wire viewer` (the pipe exists only when the viewer has no patch: with the patch, type /wire in the chat bar).";
            if (new DirectoryInfo(directory).LinkTarget != null || new FileInfo(path).LinkTarget != null)
                return "The trigger pipe or its directory is a symbolic link and is not used.";
            const UnixFileMode Others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
            if ((File.GetUnixFileMode(directory) & Others) != 0 || (File.GetUnixFileMode(path) & Others) != 0)
                return "The trigger pipe or its directory is open to other users and is not used.";
            Task<string> write = Task.Run(() =>
            {
                try
                {
                    using FileStream f = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1, FileOptions.None);
                    if (f.CanSeek)
                        return "The trigger path is not a pipe.";
                    byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
                    f.Write(bytes, 0, bytes.Length);
                    f.Flush();
                    return null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    return "The trigger pipe cannot be written.";
                }
            });
            return write.Wait(TimeSpan.FromSeconds(2)) ? write.Result : "No driver reads the trigger pipe (it did not answer in two seconds).";
        }

        public void Dispose()
        {
            try
            {
                _stream.Dispose();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
            }
        }
    }
}

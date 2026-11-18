using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text;

namespace Halcyon.GridInit
{
    public enum FileOutcome
    {
        /// <summary>Did not exist; written.</summary>
        Created,

        /// <summary>Exists with exactly what this run would write; left alone.</summary>
        Unchanged,

        /// <summary>Exists and differs; left alone because <c>--force</c> was not given (the report says so).</summary>
        Kept,

        /// <summary>Existed and differed; replaced because of <c>--force</c>, the old one kept as <c>.bak</c>.</summary>
        Replaced,

        /// <summary>An existing secret environment file that lacked variables a later run needs (a new option): the missing ones were appended and no existing value was touched.</summary>
        Merged,

        /// <summary>Dry run: would be created.</summary>
        WouldCreate,

        /// <summary>Dry run: exists (kept unless it differs and <c>--force</c> is given).</summary>
        Exists,
    }

    public sealed class FileResult
    {
        public string Path { get; init; }

        public FileOutcome Outcome { get; init; }

        /// <summary>The backup's path when the old file was kept as one.</summary>
        public string Backup { get; init; }

        /// <summary>A mode that was corrected, or a platform note; never a value.</summary>
        public string Note { get; init; }

        public bool Secret { get; init; }
    }

    /// <summary>
    /// Writes a plan to the output directory with the rules of ADR 0020 point 5: <b>nothing is overwritten without <c>--force</c></b> (and then the old file is kept as <c>.bak</c>), a second
    /// run with the same inputs changes nothing, a dry run writes nothing (not even the directory), and a secret file is created with mode 0600 in a directory of mode 0700 (the file is created with
    /// that mode, never written first and restricted after, so there is no moment when it is readable). Each file is written to a name of its own beside it and moved into place, so a reader never sees half a file.
    /// </summary>
    public sealed class OutputWriter
    {
        private readonly string m_root;
        private readonly bool m_force;
        private readonly bool m_dryRun;
        private readonly bool m_unixModes;

        public OutputWriter(string root, bool force, bool dryRun)
        {
            m_root = System.IO.Path.GetFullPath(root);
            m_force = force;
            m_dryRun = dryRun;
            m_unixModes = !OperatingSystem.IsWindows();
        }

        /// <summary>Whether this platform keeps file modes (so that a secret file's mode means something).</summary>
        public bool HasModes => m_unixModes;

        /// <summary>
        /// What would stop the writing: an output path that is a file, or a directory that cannot be created or written to. Nothing is created to find out except, when the directory exists, one
        /// temporary file in it that is removed at once. Run before anything else is done, so a run that cannot write fails with nothing half-made.
        /// </summary>
        public IReadOnlyList<string> Preflight(IEnumerable<PlannedFile> files)
        {
            List<string> problems = new List<string>();
            if (File.Exists(m_root))
            {
                problems.Add("The output path " + m_root + " is a file, not a directory.");
                return problems;
            }

            foreach (PlannedFile file in files)
            {
                try
                {
                    Resolve(file.Path);
                }
                catch (ArgumentException e)
                {
                    problems.Add(e.Message);
                }
            }

            if (problems.Count > 0)
                return problems;

            // Secrets go under this directory: it is ours alone, and nothing below it is a link that sends them somewhere else.
            problems.AddRange(CheckDirectories(files));
            if (problems.Count > 0 || m_dryRun)
                return problems;

            // The nearest directory that exists must take a new file.
            string probe = m_root;
            while (!Directory.Exists(probe) && System.IO.Path.GetDirectoryName(probe) != null)
                probe = System.IO.Path.GetDirectoryName(probe);
            try
            {
                string temp = System.IO.Path.Combine(probe, ".halcyon-init-" + Guid.NewGuid().ToString("N"));
                using (new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                problems.Add("Nothing can be written under " + probe + ": " + e.GetType().Name + ".");
            }
            return problems;
        }

        private IEnumerable<string> CheckDirectories(IEnumerable<PlannedFile> files)
        {
            if (!Directory.Exists(m_root) || OperatingSystem.IsWindows())
                yield break;

            UnixFileMode mode = GetMode(m_root);
            if ((mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
                yield return "The output directory " + m_root + " can be written to by its group or by everyone (mode " + Convert.ToString((int)mode, 8) + "): secrets would go into a directory others can change. Make it yours alone (chmod 750 or 700).";
            long owner = OwnerOf(m_root);
            if (owner >= 0 && owner != GetEffectiveUserId())
                yield return "The output directory " + m_root + " is not owned by you (user id " + owner.ToString(CultureInfo.InvariantCulture) + " owns it): another user could replace what is written to it.";

            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (PlannedFile file in files)
            {
                string current = m_root;
                string[] parts = file.Path.Split('/');
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    current = System.IO.Path.Combine(current, parts[i]);
                    if (!seen.Add(current))
                        continue;
                    if (new DirectoryInfo(current).LinkTarget != null || new FileInfo(current).LinkTarget != null)
                        yield return "The output subdirectory " + current + " is a symbolic link: a file written through it would land somewhere else. Remove the link or choose another --output.";
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "geteuid")]
        private static extern uint GeteuidNative();

        [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "stat", SetLastError = true)]
        private static extern int StatNative(string path, byte[] buffer);

        private static long GetEffectiveUserId() => OperatingSystem.IsLinux() ? GeteuidNative() : -1;

        /// <summary>The owner's user id of a path on Linux (x86-64 and arm64 layouts of struct stat); -1 when it cannot be read, which skips the check.</summary>
        private static long OwnerOf(string path)
        {
            if (!OperatingSystem.IsLinux())
                return -1;
            try
            {
                System.Runtime.InteropServices.Architecture arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture;
                int offset = arch == System.Runtime.InteropServices.Architecture.X64 ? 28 : arch == System.Runtime.InteropServices.Architecture.Arm64 ? 24 : -1;
                if (offset < 0)
                    return -1;
                byte[] buffer = new byte[256];
                return StatNative(path, buffer) == 0 ? BitConverter.ToUInt32(buffer, offset) : -1;
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                return -1;
            }
        }

        private string Resolve(string relative)
        {
            if (string.IsNullOrEmpty(relative) || relative.Contains('\\') || relative.StartsWith('/') || relative.Split('/').Any(p => p == ".." || p == "." || p.Length == 0))
                throw new ArgumentException("The path \"" + relative + "\" is not a path inside the output directory.");
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(m_root, relative));
            if (!full.StartsWith(m_root + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new ArgumentException("The path \"" + relative + "\" is not a path inside the output directory.");
            return full;
        }

        public IReadOnlyList<FileResult> Write(IEnumerable<PlannedFile> files)
        {
            List<FileResult> results = new List<FileResult>();
            foreach (PlannedFile file in files)
                results.Add(WriteOne(file));
            return results;
        }

        private FileResult WriteOne(PlannedFile file)
        {
            string target = Resolve(file.Path);
            bool exists = File.Exists(target) || Directory.Exists(target) || new FileInfo(target).LinkTarget != null;

            if (m_dryRun)
                return new FileResult { Path = file.Path, Secret = file.Secret, Outcome = exists ? FileOutcome.Exists : FileOutcome.WouldCreate };

            if (exists)
            {
                if (SameContent(target, file.Content))
                {
                    string note = FixMode(target, file.Secret);
                    return new FileResult { Path = file.Path, Secret = file.Secret, Outcome = FileOutcome.Unchanged, Note = note };
                }

                // A secret file gains the variables a new option needs, and never changes one it has: appended, in place of a refusal that would leave the directory half old and half new.
                if (!m_force && file.Secret && file.Path.EndsWith(".env", StringComparison.Ordinal))
                {
                    List<string> added = MergeMissing(target, file);
                    if (added.Count > 0)
                        return new FileResult { Path = file.Path, Secret = true, Outcome = FileOutcome.Merged, Note = "added " + string.Join(", ", added) };
                }

                if (!m_force || file.CreateOnly)
                    return new FileResult { Path = file.Path, Secret = file.Secret, Outcome = FileOutcome.Kept };

                string backup = Backup(target);
                WriteNew(target, file);
                return new FileResult { Path = file.Path, Secret = file.Secret, Outcome = FileOutcome.Replaced, Backup = System.IO.Path.GetRelativePath(m_root, backup).Replace('\\', '/') };
            }

            WriteNew(target, file);
            return new FileResult { Path = file.Path, Secret = file.Secret, Outcome = FileOutcome.Created };
        }

        private List<string> MergeMissing(string target, PlannedFile file)
        {
            FileInfo info = new FileInfo(target);
            if (!info.Exists || info.LinkTarget != null)
                return new List<string>();

            string existing = File.ReadAllText(target, Encoding.UTF8);
            Dictionary<string, string> have = EnvFile.Parse(existing);
            List<KeyValuePair<string, string>> missing = EnvFile.Parse(file.Content).Where(p => !have.ContainsKey(p.Key)).ToList();
            if (missing.Count == 0)
                return new List<string>();

            StringBuilder text = new StringBuilder(existing);
            if (!existing.EndsWith("\n", StringComparison.Ordinal))
                text.Append('\n');
            text.Append("# added by a later halcyon-admin grid init (a new option); no value above this line was changed\n");
            foreach (KeyValuePair<string, string> pair in missing)
                text.Append(pair.Key).Append('=').Append(pair.Value).Append('\n');
            WriteNew(target, new PlannedFile { Path = file.Path, Content = text.ToString(), Secret = true }, overwrite: true);
            return missing.Select(p => p.Key).ToList();
        }

        private static bool SameContent(string target, string content)
        {
            FileInfo info = new FileInfo(target);
            if (!info.Exists || info.LinkTarget != null)
                return false;
            return File.ReadAllText(target, Encoding.UTF8) == content;
        }

        // File modes exist only where the system keeps them; on Windows these do nothing and the summary says so.
        private static UnixFileMode GetMode(string path) => OperatingSystem.IsWindows() ? 0 : File.GetUnixFileMode(path);

        private static void SetMode(string path, UnixFileMode mode)
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, mode);
        }

        private string FixMode(string target, bool secret)
        {
            if (!m_unixModes)
                return null;
            UnixFileMode want = secret ? UnixFileMode.UserRead | UnixFileMode.UserWrite : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
            UnixFileMode have = GetMode(target);
            if (secret && (have & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) != 0)
            {
                SetMode(target, want);
                return "mode corrected to 0600";
            }
            return null;
        }

        private string Backup(string target)
        {
            string backup = target + ".bak";
            for (int n = 1; File.Exists(backup) || Directory.Exists(backup) || new FileInfo(backup).LinkTarget != null; n++)
                backup = target + ".bak." + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
            // A move keeps the mode: a secret's backup is as private as the secret.
            File.Move(target, backup);
            return backup;
        }

        private void EnsureDirectory(string directory, bool secret)
        {
            if (Directory.Exists(directory))
            {
                if (m_unixModes && secret && (GetMode(directory) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) != 0)
                    SetMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                return;
            }

            string parent = System.IO.Path.GetDirectoryName(directory);
            if (parent != null && parent.Length >= m_root.Length)
                EnsureDirectory(parent, secret && parent.Length > m_root.Length);
            else if (!Directory.Exists(m_root))
            {
                if (!OperatingSystem.IsWindows())
                    Directory.CreateDirectory(m_root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                else
                    Directory.CreateDirectory(m_root);
            }

            if (!OperatingSystem.IsWindows())
                Directory.CreateDirectory(directory, secret ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            else
                Directory.CreateDirectory(directory);
        }

        private void WriteNew(string target, PlannedFile file, bool overwrite = false)
        {
            string directory = System.IO.Path.GetDirectoryName(target);
            EnsureDirectory(directory, file.Secret);

            string temp = System.IO.Path.Combine(directory, "." + System.IO.Path.GetFileName(target) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            FileStreamOptions options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = file.Secret ? UnixFileMode.UserRead | UnixFileMode.UserWrite : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

            try
            {
                using (FileStream stream = new FileStream(temp, options))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(file.Content);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                // The creation mode is cut by the umask: set the mode that was meant.
                if (m_unixModes)
                    SetMode(temp, file.Secret ? UnixFileMode.UserRead | UnixFileMode.UserWrite : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                File.Move(temp, target, overwrite);
            }
            catch
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }
    }
}

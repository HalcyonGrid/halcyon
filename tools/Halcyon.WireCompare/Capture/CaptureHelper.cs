using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Threading;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Capture
{
    internal sealed class CaptureRequest
    {
        public string Scenario { get; init; }

        public string Grid { get; init; }

        public int Run { get; init; }

        public string Directory { get; init; }

        public int Port { get; init; } = 13000;

        public string Interface { get; init; } = "any";
    }

    /// <summary>What the helper will run and where it writes.</summary>
    internal sealed class CapturePlan
    {
        public string Program { get; init; }

        public string[] Arguments { get; init; }

        public string FilePath { get; init; }

        public bool IsDumpcap { get; init; }
    }

    /// <summary>The helper refused: the message says why and what to do.</summary>
    internal sealed class CaptureRefusedException : Exception
    {
        public CaptureRefusedException(string message)
            : base(message)
        {
        }
    }

    /// <summary>
    /// <c>halcyon-wire capture</c>: runs <c>dumpcap</c>, or <c>tcpdump</c> when there is none, with the filter <c>udp port &lt;port&gt;</c> and writes the capture where only the owner can read it
    /// (ADR 0041, "Security and privacy" point 1). A raw capture is a live credential while the session lasts, so the helper refuses a directory inside a git work tree, makes the directory
    /// 0700 and the file 0600 before the capture program is started, never runs as root, and on stop prints the reduce command and the reminder to delete the capture.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    internal static class CaptureHelper
    {
        private static readonly Regex InterfacePattern = new Regex(@"^[A-Za-z0-9][A-Za-z0-9._:-]{0,31}\z", RegexOptions.CultureInvariant);

        private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        private const UnixFileMode OthersMask = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

        /// <summary>Checks the request, finds the capture program, and makes the private directory and file. Nothing is created until the capture is known to be able to run.</summary>
        public static CapturePlan Prepare(CaptureRequest request, string pathVariable, bool isPrivileged, DateTime utcNow)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (!SignatureWriter.IsLabel(request.Scenario))
                throw new CaptureRefusedException("The scenario name must be lower-case letters, digits, '.', '_' or '-' (at most 32 characters).");
            if (!SignatureWriter.IsLabel(request.Grid))
                throw new CaptureRefusedException("The grid label must be lower-case letters, digits, '.', '_' or '-' (at most 32 characters).");
            if (request.Run < 1)
                throw new CaptureRefusedException("The run number must be 1 or more.");
            if (request.Port < 1 || request.Port > 65535)
                throw new CaptureRefusedException("The port must be between 1 and 65535.");
            if (request.Interface == null || !InterfacePattern.IsMatch(request.Interface))
                throw new CaptureRefusedException("The interface name is not a plain interface name (letters, digits, '.', '_', ':' and '-', not starting with '-').");
            if (string.IsNullOrEmpty(request.Directory))
                throw new CaptureRefusedException("A directory is required (--dir).");

            if (isPrivileged)
            {
                throw new CaptureRefusedException("halcyon-wire does not run as root: a capture made by root is owned by root and the tool would hold more power than it needs. Run it as yourself, and give the "
                    + "capture program permission instead: for dumpcap, join the group that may run it (sudo usermod -aG wireshark \"$USER\", then log in again); for tcpdump, "
                    + "sudo setcap cap_net_raw,cap_net_admin=eip \"$(command -v tcpdump)\".");
            }

            (string program, bool dumpcap) = FindProgram(pathVariable);
            if (program == null)
            {
                throw new CaptureRefusedException("Neither dumpcap nor tcpdump is on the PATH. Install one (the wireshark-common or tcpdump package) and run again.");
            }

            string directory = RealPath(Path.GetFullPath(request.Directory));
            string tree = WorkTreeContaining(directory);
            if (tree != null)
            {
                throw new CaptureRefusedException("The capture directory is inside a git work tree (" + tree + "). A raw capture holds a live session's credentials and must never be near a repository: "
                    + "choose a directory outside every work tree, such as ~/wire-captures.");
            }

            if (System.IO.Directory.Exists(directory))
            {
                UnixFileMode mode = File.GetUnixFileMode(directory);
                if ((mode & OthersMask) != 0)
                {
                    throw new CaptureRefusedException("The capture directory exists and is open to other users. Make it private first: chmod 700 \"" + directory + "\".");
                }
            }
            else
            {
                CreatePrivateDirectories(directory);
            }

            string extension = dumpcap ? ".pcapng" : ".pcap";
            string name = request.Scenario + "-" + request.Grid + "-" + request.Run.ToString(CultureInfo.InvariantCulture) + "-" + utcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + extension;
            string path = Path.Combine(directory, name);

            // The file exists, mode 0600, before the capture program opens it: a program that creates files with the umask's mode never gets the chance to make it readable by others.
            try
            {
                using (new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = PrivateFile }))
                {
                }

                File.SetUnixFileMode(path, PrivateFile);
            }
            catch (IOException)
            {
                // The name is made of the run and the UTC second: a second capture of the same run within the same second (or a file left in the directory) finds it taken.
                throw new CaptureRefusedException("A capture file of that name already exists (the same scenario, grid and run within the same second). Wait a second, or give the next run a new --run number.");
            }
            catch (UnauthorizedAccessException)
            {
                throw new CaptureRefusedException("The capture file cannot be created in that directory (permission denied).");
            }

            string filter = "udp port " + request.Port.ToString(CultureInfo.InvariantCulture);
            string[] arguments = dumpcap
                ? new[] { "-i", request.Interface, "-f", filter, "-w", path, "-q" }
                : new[] { "-i", request.Interface, "-n", "-U", "-w", path, filter };
            return new CapturePlan { Program = program, Arguments = arguments, FilePath = path, IsDumpcap = dumpcap };
        }

        /// <summary>
        /// Creates the directory and every missing level above it, each one 0700 (set after it is made, so the umask cannot leave it open). A level that was there is not touched: only what the helper
        /// created is made private.
        /// </summary>
        private static void CreatePrivateDirectories(string directory)
        {
            Stack<string> missing = new Stack<string>();
            string current = directory;
            while (!string.IsNullOrEmpty(current) && !System.IO.Directory.Exists(current))
            {
                missing.Push(current);
                current = Path.GetDirectoryName(current);
            }

            while (missing.Count > 0)
            {
                string level = missing.Pop();
                System.IO.Directory.CreateDirectory(level, PrivateDirectory);
                File.SetUnixFileMode(level, PrivateDirectory);
            }
        }

        private static (string program, bool dumpcap) FindProgram(string pathVariable)
        {
            foreach (string wanted in new[] { "dumpcap", "tcpdump" })
            {
                foreach (string entry in (pathVariable ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    string candidate = Path.Combine(entry, wanted);
                    if (!File.Exists(candidate))
                        continue;
                    UnixFileMode mode = File.GetUnixFileMode(candidate);
                    if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                        return (candidate, wanted == "dumpcap");
                }
            }

            return (null, false);
        }

        /// <summary>The path with every symbolic link in it followed as far as it exists, so a link into a work tree is judged by where it leads.</summary>
        private static string RealPath(string full)
        {
            string[] parts = full.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            string current = Path.DirectorySeparatorChar.ToString();
            for (int i = 0; i < parts.Length; i++)
            {
                string next = Path.Combine(current, parts[i]);
                FileSystemInfo info = System.IO.Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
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
        private static string WorkTreeContaining(string directory)
        {
            string current = directory;
            while (!string.IsNullOrEmpty(current))
            {
                string git = Path.Combine(current, ".git");
                if (System.IO.Directory.Exists(git) || File.Exists(git))
                    return current;
                current = Path.GetDirectoryName(current);
            }

            return null;
        }

        [DllImport("libc", SetLastError = true)]
        private static extern int kill(int pid, int signal);

        private const int SigInt = 2;

        public static int Run(CaptureRequest request, TextWriter output, TextWriter error)
        {
            CapturePlan plan;
            try
            {
                plan = Prepare(request, Environment.GetEnvironmentVariable("PATH"), Environment.IsPrivilegedProcess, DateTime.UtcNow);
            }
            catch (CaptureRefusedException e)
            {
                error.WriteLine(e.Message);
                return 1;
            }

            ProcessStartInfo start = new ProcessStartInfo(plan.Program) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
            foreach (string argument in plan.Arguments)
                start.ArgumentList.Add(argument);

            List<string> diagnostics = new List<string>();
            Process process;
            try
            {
                process = Process.Start(start);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                error.WriteLine("Could not start " + plan.Program + ": " + e.Message);
                return 1;
            }

            using (process)
            {
                process.ErrorDataReceived += (_, a) =>
                {
                    if (a.Data != null)
                    {
                        lock (diagnostics)
                            diagnostics.Add(a.Data);
                    }
                };
                process.OutputDataReceived += (_, a) =>
                {
                    if (a.Data != null)
                    {
                        lock (diagnostics)
                            diagnostics.Add(a.Data);
                    }
                };
                process.BeginErrorReadLine();
                process.BeginOutputReadLine();

                output.WriteLine("Capturing UDP port " + request.Port.ToString(CultureInfo.InvariantCulture) + " on " + request.Interface + " with " + Path.GetFileName(plan.Program) + ". Press Ctrl+C to stop.");

                int pid = process.Id;
                ConsoleCancelEventHandler cancel = (_, e) =>
                {
                    // The capture program flushes and exits on SIGINT; the tool then goes on to say what to do next.
                    e.Cancel = true;
                    SafeSignal(pid);
                };
                Console.CancelKeyPress += cancel;
                using PosixSignalRegistration term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; SafeSignal(pid); });
                using PosixSignalRegistration hup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => { c.Cancel = true; SafeSignal(pid); });
                try
                {
                    process.WaitForExit();
                }
                finally
                {
                    Console.CancelKeyPress -= cancel;
                }

                process.WaitForExit();
                int code = process.ExitCode;
                try
                {
                    File.SetUnixFileMode(plan.FilePath, PrivateFile);
                }
                catch (IOException)
                {
                }

                string[] lines;
                lock (diagnostics)
                    lines = diagnostics.ToArray();

                if (code != 0)
                {
                    // A failed start leaves the empty file this helper made: it is removed, so no stray file is left in the private directory.
                    try
                    {
                        if (new FileInfo(plan.FilePath).Length == 0)
                            File.Delete(plan.FilePath);
                    }
                    catch (IOException)
                    {
                    }

                    foreach (string line in lines)
                        error.WriteLine(line);
                    if (LooksLikePermission(lines))
                    {
                        error.WriteLine();
                        error.WriteLine("The capture program was not allowed to capture. Give it permission rather than running this tool as root:");
                        error.WriteLine("  dumpcap: join the wireshark group (sudo usermod -aG wireshark \"$USER\"), log in again, and run again;");
                        error.WriteLine("  tcpdump: sudo setcap cap_net_raw,cap_net_admin=eip \"$(command -v tcpdump)\", or run it once with sudo to check the filter.");
                    }
                    else
                    {
                        error.WriteLine(Path.GetFileName(plan.Program) + " exited with code " + code.ToString(CultureInfo.InvariantCulture) + ".");
                    }

                    return 1;
                }

                string signature = request.Scenario + "-" + request.Grid + "-" + request.Run.ToString(CultureInfo.InvariantCulture) + ".jsonl";
                output.WriteLine();
                output.WriteLine("Capture written: " + plan.FilePath);
                output.WriteLine("Reduce it next (mise run wire -- reduce ...; the signature goes outside the work tree, which is where the task runs from):");
                output.WriteLine("  halcyon-wire reduce \"" + plan.FilePath + "\" --scenario " + request.Scenario + " --grid " + request.Grid + " --run " + request.Run.ToString(CultureInfo.InvariantCulture)
                    + " --port " + request.Port.ToString(CultureInfo.InvariantCulture) + " -o ~/wire-signatures/" + signature);
                output.WriteLine();
                output.WriteLine("The capture is a live credential while the session lasts: with it someone can act as your avatar, so delete it as soon as it is reduced, and never put it in a repository, an issue or a session.");
                return 0;
            }
        }

        private static bool LooksLikePermission(string[] lines)
        {
            foreach (string line in lines)
            {
                if (line.Contains("ermission", StringComparison.Ordinal) || line.Contains("not permitted", StringComparison.Ordinal) || line.Contains("You don't have", StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private static void SafeSignal(int pid)
        {
            try
            {
                kill(pid, SigInt);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
            }
        }
    }
}

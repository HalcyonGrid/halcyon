using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Halcyon.WireCompare.Capture;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>What one run of the checks helper (<c>sl_checks.py</c>) did: how it ended and what it printed (bounded).</summary>
    internal sealed class PythonResult
    {
        public bool Started { get; init; } = true;

        public bool TimedOut { get; init; }

        public int ExitCode { get; init; }

        public string Output { get; init; } = string.Empty;
    }

    /// <summary>Everything <c>lsl-check</c> does to the outside world, replaceable so that the orchestration is tested without a helper process, a clock or a driver.</summary>
    [UnsupportedOSPlatform("windows")]
    internal sealed class LslCheckDependencies
    {
        public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

        /// <summary>The owner's local date and time: the date in a results file's name.</summary>
        public Func<DateTime> LocalNow { get; init; } = () => DateTime.Now;

        /// <summary>Waits (or stops waiting when the token is cancelled).</summary>
        public Action<TimeSpan> Sleep { get; init; }

        /// <summary>Runs the helper: the interpreter, its arguments (an argument list, no shell) and the folder to run in.</summary>
        public Func<string, IReadOnlyList<string>, string, PythonResult> RunPython { get; init; } = LslCheckCommand.StartPython;

        public Func<byte[]> Random { get; init; } = () => RandomNumberGenerator.GetBytes(8);

        /// <summary>The Halcyon work tree the recorded fixtures are read from, or null.</summary>
        public string RepositoryRoot { get; init; }

        public Func<string, string> GetEnvironment { get; init; } = Environment.GetEnvironmentVariable;

        public string Home { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        /// <summary>How long to wait for the owner to start the run in the viewer.</summary>
        public TimeSpan StartTimeout { get; init; } = TimeSpan.FromMinutes(10);

        public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

        public CancellationToken Cancellation { get; init; }

        public static LslCheckDependencies Production()
        {
            CancellationTokenSource shared = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                shared.Cancel();
            };
            string root = PrivatePaths.WorkTreeContaining(Program.ToolDirectory) ?? PrivatePaths.WorkTreeContaining(Directory.GetCurrentDirectory());
            return new LslCheckDependencies { RepositoryRoot = root, Cancellation = shared.Token, Sleep = t => shared.Token.WaitHandle.WaitOne(t) };
        }
    }

    /// <summary>
    /// <c>halcyon-wire lsl-check</c> (brief 66): prepares the Second Life LSL checks, waits while the owner starts them in the viewer, and reads what came back. It never starts a viewer, never logs in, never types into the viewer and has no unattended mode:
    /// **the only start of a check is the owner typing <c>/wire check</c> in the viewer.** It writes the bundle the driver reads; afterwards it turns each run's chat file into a results file with the checks helper, compares the answers with the recorded fixture,
    /// marks the register and prints the summary. Exit codes: 0 every run complete and its self-test passed, 1 otherwise, 2 a bad command line or description, 3 refused (the attended rules), 4 nothing started.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    internal static class LslCheckCommand
    {
        public const string ChecksEnvironment = "HALCYON_SL_CHECKS";
        public const string StateName = "lsl-check.state.json";

        private const string Usage = "lsl-check list [--checks-dir DIR]\n"
            + "lsl-check <id ...|all|new> --grid sl|sl-beta|halcyon[-...] [--checks-dir DIR] [--results-dir DIR] [--dir DIR] [--resume] [--no-register] [--no-compare] [--bundle-only] [--python PATH]\n"
            + "lsl-check --resume --grid LABEL [...]\n";

        private static readonly string[] Flags = { "--resume", "--no-register", "--no-compare", "--bundle-only" };
        private static readonly string[] Known = { "--grid", "--checks-dir", "--results-dir", "--dir", "--python" };

        /// <summary>The outcomes of a run whose chat is worth parsing: the harness said at least something and the helper can read what there is.</summary>
        private static readonly HashSet<string> Parseable = new HashSet<string>(StringComparer.Ordinal) { "complete", "timeout", "stalled", "stopped", "log-limit", "incomplete" };

        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            return Execute(args, output, error, LslCheckDependencies.Production());
        }

        // ---- the one place a process is started ----

        /// <summary>
        /// Runs the checks helper: the interpreter as the owner named it, an argument list (no shell, so nothing in an argument is read as a command), the folder given as the working folder, and a limit of 60 seconds after which the process is killed.
        /// The output read is bounded. This is the only place in the tool that starts a process for <c>lsl-check</c>.
        /// </summary>
        internal static PythonResult StartPython(string python, IReadOnlyList<string> arguments, string workingDirectory)
        {
            // Every call of the helper begins with the isolated mode: nothing in the folder it runs in, or in the owner's environment, is imported.
            if (arguments == null || arguments.Count == 0 || arguments[0] != "-I")
                throw new ArgumentException("The helper is always started in isolated mode (-I first).", nameof(arguments));
            // The path the process is started by is absolute: .NET looks for a bare name in the program's folder and the current directory before PATH, so a planted python3 there would run.
            string executable = ResolveInterpreter(python, Environment.GetEnvironmentVariable(PathVariable));
            if (executable == null)
                return new PythonResult { Started = false, ExitCode = -1 };
            ProcessStartInfo start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = workingDirectory };
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            try
            {
                using Process process = Process.Start(start);
                process.StandardInput.Close();
                StringBuilder text = new StringBuilder();
                object gate = new object();
                void Take(string line)
                {
                    lock (gate)
                    {
                        if (line != null && text.Length < 16_384)
                            text.AppendLine(line);
                    }
                }

                process.OutputDataReceived += (_, a) => Take(a.Data);
                process.ErrorDataReceived += (_, a) => Take(a.Data);
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(60_000))
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException)
                    {
                    }

                    return new PythonResult { TimedOut = true, ExitCode = -1 };
                }

                process.WaitForExit();
                lock (gate)
                    return new PythonResult { ExitCode = process.ExitCode, Output = text.ToString() };
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                return new PythonResult { Started = false, ExitCode = -1 };
            }
        }

        /// <summary>The variable the interpreter's bare name is looked up in; the only one this file reads.</summary>
        private const string PathVariable = "PATH";

        /// <summary>
        /// The absolute path of the interpreter to start. A name with a separator is the owner's own choice (<c>--python</c>) and is made absolute as it is. A bare name is searched for only in the <b>absolute</b> directories of <paramref name="pathVariable"/>
        /// (an empty entry or a relative one, which both mean the current directory, is skipped), and only an executable regular file counts. Null when there is none.
        /// </summary>
        internal static string ResolveInterpreter(string name, string pathVariable)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            if (name.Contains('/', StringComparison.Ordinal))
                return Path.GetFullPath(name);
            foreach (string entry in (pathVariable ?? string.Empty).Split(':'))
            {
                if (entry.Length == 0 || !Path.IsPathRooted(entry))
                    continue;
                string candidate = Path.Combine(entry, name);
                try
                {
                    if (File.Exists(candidate) && (File.GetUnixFileMode(candidate) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)
                        return candidate;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }

            return null;
        }

        // ---- the command ----

        internal static int Execute(string[] args, TextWriter output, TextWriter error, LslCheckDependencies deps)
        {
            if (args.Contains("--unattended", StringComparer.Ordinal))
            {
                error.WriteLine("lsl-check has no --unattended. A check is started by you, typing /wire check in the viewer you logged in to by hand; the tool never logs in and never types into the viewer.");
                return 3;
            }

            Program.Arguments a = Program.Arguments.Parse(args, Flags, Known);
            if (a.Error != null)
            {
                error.WriteLine(a.Error);
                error.Write(Usage);
                return 2;
            }

            string checksDirectory = a.Get("--checks-dir") ?? deps.GetEnvironment(ChecksEnvironment);
            if (string.IsNullOrEmpty(checksDirectory))
            {
                error.WriteLine("Name the checks folder: --checks-dir DIR, or set " + ChecksEnvironment + ".");
                return 2;
            }

            LslCatalogue catalogue = LslCatalogue.Load(checksDirectory, out IReadOnlyList<string> problems);
            if (catalogue == null)
            {
                foreach (string problem in problems)
                    error.WriteLine(problem);
                if (!Directory.Exists(checksDirectory))
                    error.WriteLine("Looked for: " + Printable(Path.GetFullPath(checksDirectory)) + " (--checks-dir). Check the spelling of the path.");
                else
                    error.WriteLine("Nothing was prepared: one description that is not in the closed form refuses the whole catalogue.");
                return 2;
            }

            string resultsDirectory = Path.GetFullPath(a.Get("--results-dir") ?? Path.Combine(catalogue.Directory, "..", "sl-results"));
            if (a.Positional.Count == 1 && a.Positional[0] == "list" && a.Get("--grid") == null)
                return List(catalogue, resultsDirectory, output);

            return Prepare(a, catalogue, resultsDirectory, output, error, deps);
        }

        private static string ReadRegister(string resultsDirectory, out string problem)
        {
            problem = null;
            string path = Path.Combine(resultsDirectory, "README.md");
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.LinkTarget != null || info.Length > 4 << 20)
                {
                    problem = "The results folder holds no register (README.md).";
                    return null;
                }

                return new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                problem = "The register cannot be read.";
                return null;
            }
        }

        private static string Minutes(long seconds)
        {
            return ((seconds + 59) / 60).ToString(CultureInfo.InvariantCulture) + " min";
        }

        private static int List(LslCatalogue catalogue, string resultsDirectory, TextWriter output)
        {
            string register = ReadRegister(resultsDirectory, out string registerProblem);
            IReadOnlyList<RegisterRow> rows = register == null ? null : LslRegister.Rows(register, out registerProblem);
            output.WriteLine("Automatic checks (halcyon-wire lsl-check <id>):");
            foreach (LslCheckSpec spec in catalogue.Checks)
            {
                RegisterRow row = rows?.FirstOrDefault(r => r.Request == spec.Register);
                string status = row == null ? "not in the register" : row.IsRequested ? "Requested" : FirstWords(row.Status);
                long seconds = spec.Seconds * (long)spec.Runs.Count;
                output.WriteLine("  " + spec.Id + "  " + spec.Title + "  [" + spec.Kind + ", " + spec.Runs.Count.ToString(CultureInfo.InvariantCulture) + (spec.Runs.Count == 1 ? " run" : " runs") + ", up to " + Minutes(seconds) + "]  register: " + status);
                output.WriteLine("      needs: " + spec.Needs);
                if (!spec.Manual.StartsWith("none", StringComparison.Ordinal))
                    output.WriteLine("      by hand: " + spec.Manual);
            }

            if (rows == null)
            {
                output.WriteLine(registerProblem + " (the register's Requested rows are not shown.)");
            }
            else
            {
                List<string> byHand = ByHandRows(catalogue, rows);
                if (byHand.Count > 0)
                    output.WriteLine("By hand (no check description): " + string.Join("; ", byHand));
            }

            return 0;
        }

        private static string FirstWords(string status)
        {
            string text = status.Replace("**", string.Empty);
            int end = text.IndexOfAny(new[] { ' ', '(' });
            return end > 0 ? text.Substring(0, end) : text;
        }

        private static List<string> ByHandRows(LslCatalogue catalogue, IReadOnlyList<RegisterRow> rows)
        {
            return rows.Where(r => r.IsRequested && catalogue.Checks.All(c => c.Register != r.Request)).Select(r => FolderOf(r.Request) ?? (r.Check.Length > 60 ? r.Check.Substring(0, 60) + "..." : r.Check)).ToList();
        }

        /// <summary>The request folder's name of a register row (the last part of its Request cell), or null when the cell is not a path.</summary>
        private static string FolderOf(string request)
        {
            string trimmed = request.TrimEnd('/');
            int slash = trimmed.LastIndexOf('/');
            string name = slash >= 0 ? trimmed.Substring(slash + 1) : trimmed;
            return CheckBundle.IsCheckId(name) ? name : null;
        }

        private static string Printable(string s)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in s.Length > 100 ? s.Substring(0, 100) : s)
                b.Append(c >= 0x20 && c < 0x7F ? c : '?');
            return b.ToString();
        }

        // ---- preparing ----

        private sealed class StateEntry
        {
            public string Id { get; set; }

            public string Outcome { get; set; }
        }

        private static int Prepare(Program.Arguments a, LslCatalogue catalogue, string resultsDirectory, TextWriter output, TextWriter error, LslCheckDependencies deps)
        {
            string grid = a.Get("--grid");
            if (grid == null)
            {
                error.WriteLine("lsl-check needs --grid: sl for Second Life, sl-beta for its beta grid, halcyon (or halcyon-...) for a Halcyon grid.");
                error.Write(Usage);
                return 2;
            }

            if (!SignatureWriter.IsLabel(grid))
            {
                error.WriteLine("The grid is a label: lower-case letters, digits, '.', '_' or '-'.");
                return 2;
            }

            bool secondLife = GridGuard.IsSecondLife(grid);
            if (secondLife && grid != "sl" && grid != GridLabels.SecondLifeBeta)
            {
                error.WriteLine("That label reads as Second Life, whose labels are sl and sl-beta (its beta grid). Refused.");
                return 3;
            }

            if (!secondLife && !GridGuard.IsHalcyonLabel(grid))
            {
                error.WriteLine("The grid is sl, sl-beta or a Halcyon label (halcyon, halcyon-...).");
                return 2;
            }

            bool resume = a.Get("--resume") != null;
            if (resume ? a.Positional.Count != 0 : a.Positional.Count == 0)
            {
                error.WriteLine(resume ? "--resume takes no check ids: it runs again what the last run did not finish." : "Name the checks: ids, all, or new.");
                error.Write(Usage);
                return 2;
            }

            string python = a.Get("--python") ?? "python3";
            string helper = LslCatalogue.ResolveFile(catalogue.Directory, "sl_checks.py");
            if (helper == null)
            {
                error.WriteLine("The checks folder has no sl_checks.py (a regular file).");
                return 2;
            }

            if (!Directory.Exists(resultsDirectory))
            {
                error.WriteLine("The results folder does not exist: " + Printable(resultsDirectory) + " (--results-dir).");
                return 2;
            }

            // The results files hold what the chat files hold (a region's name among it): like --dir, the results folder is never inside a git work tree, a link into one included.
            if (PrivatePaths.WorkTreeContaining(PrivatePaths.RealPath(resultsDirectory)) != null)
            {
                error.WriteLine("The results folder is inside a git work tree. The results files hold a live session's data and stay out of repositories: choose a --results-dir outside every work tree. " + PrivatePaths.OutsideAnyWorkTree);
                return 1;
            }

            string directory;
            try
            {
                directory = PrivateDirectory.Prepare(a.Get("--dir") ?? Path.Combine(deps.Home, "wire-captures"));
            }
            catch (PrivatePathException e)
            {
                error.WriteLine(e.Message);
                return 1;
            }

            bool register = a.Get("--no-register") == null && a.Get("--bundle-only") == null;
            string registerText = null;
            IReadOnlyList<RegisterRow> rows = null;
            bool needsRegister = a.Positional.Contains("new");
            if (needsRegister || register)
            {
                registerText = ReadRegister(resultsDirectory, out string problem);
                if (registerText != null)
                    rows = LslRegister.Rows(registerText, out problem);
                if (rows == null && needsRegister)
                {
                    error.WriteLine(problem);
                    return 2;
                }

                if (rows == null)
                {
                    output.WriteLine(problem + " The register will not be marked.");
                    register = false;
                }
            }

            // Which checks.
            List<LslCheckSpec> chosen;
            if (resume)
            {
                List<StateEntry> state = ReadState(directory, grid, out string stateProblem);
                if (state == null)
                {
                    error.WriteLine(stateProblem);
                    return 2;
                }

                List<StateEntry> unfinished = state.Where(s => s.Outcome != "complete").ToList();
                chosen = catalogue.Checks.Where(c => unfinished.Any(u => u.Id == c.Id)).ToList();
                if (chosen.Count == 0)
                {
                    output.WriteLine("The last run finished every check; nothing to resume.");
                    return 0;
                }

                output.WriteLine("Resuming: " + string.Join(", ", chosen.Select(c => c.Id + " (" + unfinished.First(u => u.Id == c.Id).Outcome + ")")) + ".");
            }
            else if (a.Positional.Count == 1 && a.Positional[0] == "all")
            {
                chosen = catalogue.Checks.ToList();
            }
            else if (a.Positional.Count == 1 && a.Positional[0] == "new")
            {
                chosen = catalogue.Checks.Where(c => rows.Any(r => r.IsRequested && r.Request == c.Register)).ToList();
                if (chosen.Count == 0)
                {
                    output.WriteLine("No automatic check is Requested in the register.");
                    return 0;
                }
            }
            else
            {
                List<string> unknown = a.Positional.Where(id => catalogue.Checks.All(c => c.Id != id)).ToList();
                if (unknown.Count > 0)
                {
                    error.WriteLine("No automatic check of that name: " + string.Join(", ", unknown.Select(Printable)) + " (lsl-check list).");
                    return 2;
                }

                chosen = catalogue.Checks.Where(c => a.Positional.Contains(c.Id)).ToList();
            }

            // The run: an id that starts with the time, and the bundle written new (a name that exists is a new id).
            string run = null;
            byte[] bundle = null;
            DateTime now = deps.UtcNow();
            string bundlePath = null;
            for (int attempt = 0; attempt < 5 && run == null; attempt++)
            {
                string candidate = LslBundleWriter.RunId(now, deps.Random());
                if (!ResultFiles.Exists(directory, CheckBundle.FileName(candidate)) && !ResultFiles.Exists(directory, candidate + ".check.jsonl"))
                    run = candidate;
            }

            if (run == null)
            {
                error.WriteLine("No free run id.");
                return 1;
            }

            List<PreparedCheck> prepared = new List<PreparedCheck>();
            foreach (LslCheckSpec spec in chosen)
            {
                PreparedCheck check = PrepareCheck(spec, catalogue, helper, python, directory, run, deps, error);
                if (check == null)
                    return 1;
                prepared.Add(check);
            }

            bundle = LslBundleWriter.Build(run, grid, now, prepared, out string bundleProblem);
            if (bundle == null)
            {
                error.WriteLine(bundleProblem);
                return 1;
            }

            try
            {
                using TextWriter writer = ResultFiles.CreateWriter(directory, CheckBundle.FileName(run));
                writer.Write(Encoding.UTF8.GetString(bundle));
                bundlePath = Path.Combine(directory, CheckBundle.FileName(run));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivatePathException)
            {
                error.WriteLine("The bundle cannot be written in the results directory.");
                return 1;
            }

            if (a.Get("--bundle-only") != null)
            {
                output.WriteLine("Bundle " + run + ": " + bundlePath + " (" + bundle.Length.ToString(CultureInfo.InvariantCulture) + " bytes, " + chosen.Count.ToString(CultureInfo.InvariantCulture) + " checks). Nothing is started.");
                return 0;
            }

            if (!WriteState(directory, run, grid, chosen.Select(c => new StateEntry { Id = c.Id, Outcome = "not-run" }).ToList()))
                output.WriteLine("The state file cannot be written, so --resume will not find this run.");

            Session s = new Session { Command = a, Catalogue = catalogue, Specs = chosen, Prepared = prepared, Directory = directory, ResultsDirectory = resultsDirectory, Helper = helper, Python = python, Run = run, Grid = grid, Deps = deps, Output = output, RegisterOn = register, CompareOn = a.Get("--no-compare") == null, RegisterRows = rows };
            return Execute(s);
        }

        private static string ObjectName(LslCheckSpec spec)
        {
            return "halcyon-check " + spec.Label;
        }

        private static PreparedCheck PrepareCheck(LslCheckSpec spec, LslCatalogue catalogue, string helper, string python, string directory, string run, LslCheckDependencies deps, TextWriter error)
        {
            string scriptName;
            string scriptText;
            List<BundleNotecard> notecards = new List<BundleNotecard>();
            if (spec.Kind == "harness")
            {
                // The suite is looked up again here, before anything is made: a file that vanished or became a link since the catalogue was read is a refusal, never a null in an argument list.
                string suite = LslCatalogue.ResolveFile(catalogue.Directory, spec.Suite);
                if (suite == null)
                {
                    error.WriteLine(spec.Id + ": the suite file cannot be found any more (a regular file inside the checks folder).");
                    return null;
                }

                string built = run + "-" + spec.Id + ".lsl";
                try
                {
                    using TextWriter placeholder = ResultFiles.CreateWriter(directory, built);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivatePathException)
                {
                    error.WriteLine(spec.Id + ": the harness file cannot be made in the results directory.");
                    return null;
                }

                string builtPath = Path.Combine(directory, built);
                PythonResult result = deps.RunPython(python, new[] { "-I", helper, "harness", suite, builtPath }, catalogue.Directory);
                byte[] bytes = result.ExitCode == 0 && !result.TimedOut ? ResultFiles.ReadBounded(directory, built, 256 * 1024, out _) : null;
                try
                {
                    File.Delete(builtPath);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }

                if (bytes == null)
                {
                    error.WriteLine(spec.Id + ": the helper did not build the harness (" + (!result.Started ? "it did not start: check --python" : result.TimedOut ? "it took more than 60 seconds" : "exit " + result.ExitCode.ToString(CultureInfo.InvariantCulture)) + ").");
                    return null;
                }

                scriptText = DecodeStrict(bytes);
                scriptName = "harness";
                string selfTest = LslCatalogue.ReadText(catalogue.Directory, LslCatalogue.SelfTestCases, LslCatalogue.MaxCaseFileBytes);
                if (selfTest == null)
                {
                    error.WriteLine(spec.Id + ": the self-test notecard file cannot be read (a regular file of at most 63,000 bytes, UTF-8).");
                    return null;
                }

                notecards.Add(new BundleNotecard { Name = "cases-00", Description = string.Empty, Text = selfTest });
                for (int i = 0; i < spec.Cases.Count; i++)
                {
                    string text = LslCatalogue.ReadText(catalogue.Directory, spec.Cases[i], LslCatalogue.MaxCaseFileBytes);
                    if (text == null)
                    {
                        error.WriteLine(spec.Id + ": the case file " + spec.Cases[i] + " cannot be read (a regular file of at most 63,000 bytes, UTF-8).");
                        return null;
                    }

                    notecards.Add(new BundleNotecard { Name = "cases-" + (i + 1).ToString("00", CultureInfo.InvariantCulture), Description = string.Empty, Text = text });
                }
            }
            else
            {
                scriptText = LslCatalogue.ReadText(catalogue.Directory, spec.Probe, HarnessLimits.ScriptBytesMax);
                scriptName = Path.GetFileNameWithoutExtension(spec.Probe);
                if (scriptText == null)
                {
                    error.WriteLine(spec.Id + ": the probe script cannot be read (a regular file of at most 64,000 bytes, UTF-8).");
                    return null;
                }
            }

            if (scriptText == null || !HarnessLimits.IsText(scriptText, true) || !HarnessLimits.IsItemName(scriptName))
            {
                error.WriteLine(spec.Id + ": the script is empty, over 64,000 bytes, or has a name the viewer would refuse.");
                return null;
            }

            foreach (LslNotecardSpec n in spec.Notecards)
                notecards.Add(new BundleNotecard { Name = n.Name, Description = n.Description, Text = n.Text });
            return new PreparedCheck { Spec = spec, ScriptName = scriptName, ScriptText = scriptText, Notecards = notecards };
        }

        private static string DecodeStrict(byte[] bytes)
        {
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        // ---- the state file ----

        private static bool WriteState(string directory, string run, string grid, IReadOnlyList<StateEntry> entries)
        {
            string part = StateName + ".part";
            try
            {
                string partPath = Path.Combine(directory, part);
                if (File.Exists(partPath))
                    File.Delete(partPath);
                using MemoryStream stream = new MemoryStream();
                using (Utf8JsonWriter w = new Utf8JsonWriter(stream))
                {
                    w.WriteStartObject();
                    w.WriteNumber("schema", 1);
                    w.WriteString("run", run);
                    w.WriteString("grid", grid);
                    w.WriteStartArray("checks");
                    foreach (StateEntry e in entries)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", e.Id);
                        w.WriteString("outcome", e.Outcome);
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                    w.WriteEndObject();
                }

                using (TextWriter writer = ResultFiles.CreateWriter(directory, part))
                    writer.Write(Encoding.UTF8.GetString(stream.ToArray()));
                File.Move(partPath, Path.Combine(directory, StateName), true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PrivatePathException)
            {
                return false;
            }
        }

        private static readonly HashSet<string> StateOutcomes = new HashSet<string>(CheckLogSchema.Outcomes.Concat(new[] { "not-run", "failed" }), StringComparer.Ordinal);

        private static List<StateEntry> ReadState(string directory, string grid, out string problem)
        {
            problem = null;
            byte[] bytes = ResultFiles.Exists(directory, StateName) ? ResultFiles.ReadBounded(directory, StateName, 1 << 20, out string why) : null;
            if (bytes == null)
            {
                problem = "There is no previous run to resume in the results directory.";
                return null;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
                JsonElement root = doc.RootElement;
                if (root.GetProperty("schema").GetInt32() != 1)
                    throw new FormatException();
                if (root.GetProperty("grid").GetString() != grid)
                {
                    problem = "The last run was for another grid label than --grid.";
                    return null;
                }

                List<StateEntry> entries = new List<StateEntry>();
                foreach (JsonElement e in root.GetProperty("checks").EnumerateArray())
                {
                    string id = e.GetProperty("id").GetString();
                    string outcome = e.GetProperty("outcome").GetString();
                    if (!CheckBundle.IsCheckId(id) || !StateOutcomes.Contains(outcome))
                        throw new FormatException();
                    entries.Add(new StateEntry { Id = id, Outcome = outcome });
                }

                return entries;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                problem = "The state file of the last run is not in the form this tool writes.";
                return null;
            }
        }

        // ---- running ----

        private sealed class Session
        {
            public Program.Arguments Command;
            public LslCatalogue Catalogue;
            public List<LslCheckSpec> Specs;
            public List<PreparedCheck> Prepared;
            public string Directory;
            public string ResultsDirectory;
            public string Helper;
            public string Python;
            public string Run;
            public string Grid;
            public LslCheckDependencies Deps;
            public TextWriter Output;
            public bool RegisterOn;
            public bool CompareOn;
            public IReadOnlyList<RegisterRow> RegisterRows;
        }

        /// <summary>What came of one run of one check.</summary>
        private sealed class RunReport
        {
            public LslCheckSpec Spec;
            public string Suffix;
            public string Outcome;
            public bool Deleted = true;
            public int Lines;
            public bool Good;

            /// <summary>What the driver's check line says it created (items put into the object), how many chat lines the viewer and the driver dropped, and the code of what ended it (a code of the closed set, or null).</summary>
            public int Created;

            public int Dropped;
            public string Reason;

            /// <summary>The outcome as a summary line says it: a fault, a failed rez or a missing capability carries its code (never the viewer's words). A missing kit folder is said in a sentence of its own after the list, so its code is not repeated.</summary>
            public string OutcomeText => Reason != null && CheckLogSchema.OutcomesWithReason.Contains(Outcome) && !(Outcome == "rez-failed" && Reason == "kit-folder-missing") ? Outcome + " (" + Reason + ")" : Outcome;

            /// <summary>The results file's name (a results or a lines file), or null.</summary>
            public IReadOnlyList<string> Files = Array.Empty<string>();

            public ParsedResults Results;
            public string Line;
            public IReadOnlyList<string> Extra = Array.Empty<string>();
            public string RegisterPiece;
        }

        private static int Execute(Session s)
        {
            TextWriter output = s.Output;
            long total = s.Specs.Sum(c => (long)c.Seconds * c.Runs.Count);
            output.WriteLine("lsl-check " + s.Run + " on " + s.Grid + (s.Grid == GridLabels.SecondLifeBeta ? " (Second Life's beta grid)" : string.Empty) + ": " + s.Specs.Count.ToString(CultureInfo.InvariantCulture) + " checks, "
                + s.Specs.Sum(c => c.Runs.Count).ToString(CultureInfo.InvariantCulture) + " runs, up to " + Minutes(total) + " of script time plus about half a minute a run to rez, fill and compile.");
            for (int i = 0; i < s.Specs.Count; i++)
            {
                LslCheckSpec spec = s.Specs[i];
                output.WriteLine("  " + (i + 1).ToString(CultureInfo.InvariantCulture) + ". " + spec.Id + "  " + spec.Title + " (" + spec.Runs.Count.ToString(CultureInfo.InvariantCulture) + (spec.Runs.Count == 1 ? " run" : " runs") + ", up to " + Minutes(spec.Seconds * (long)spec.Runs.Count) + ")");
                output.WriteLine("       needs: " + spec.Needs);
                if (!spec.Manual.StartsWith("none", StringComparison.Ordinal))
                    output.WriteLine("       by hand: " + spec.Manual);
            }

            output.WriteLine();
            output.WriteLine("The viewer must be the patched build started with the same --dir as this command, logged in by hand, with you standing where the first check needs. The bundle is good for 15 minutes.");
            output.WriteLine("In the viewer, type: /wire check");
            output.WriteLine("Waiting for it to start (up to " + ((int)s.Deps.StartTimeout.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " minutes). /wire stop in the viewer ends the run after the current step; Ctrl+C here stops waiting.");

            List<RunReport> reports = new List<RunReport>();
            string logName = s.Run + ".check.jsonl";
            int seen = 0;
            bool finished = false;
            bool started = false;
            string viewerBuild = "unknown";
            DateTime begun = s.Deps.UtcNow();
            DateTime lastProgress = begun;
            TimeSpan idle = TimeSpan.FromSeconds(s.Specs.Max(c => c.Seconds) + 180);
            string firstFailure = null;
            while (!finished)
            {
                if (s.Deps.Cancellation.IsCancellationRequested)
                    break;
                if (ResultFiles.Exists(s.Directory, logName))
                {
                    byte[] bytes = ResultFiles.ReadBounded(s.Directory, logName, 4 << 20, out string why);
                    if (bytes == null)
                    {
                        output.WriteLine("The check log cannot be read: " + why);
                        firstFailure = "log";
                        break;
                    }

                    started = true;
                    string text = Encoding.UTF8.GetString(bytes);
                    string[] lines = text.Split('\n');
                    // Only complete lines (the last piece has no line end yet).
                    int complete = lines.Length - 1;
                    for (; seen < complete; seen++)
                    {
                        lastProgress = s.Deps.UtcNow();
                        if (!Handle(s, lines[seen], reports, ref viewerBuild))
                        {
                            finished = true;
                            break;
                        }
                    }
                }
                else if (s.Deps.UtcNow() - begun > s.Deps.StartTimeout)
                {
                    output.WriteLine("Nothing started: no check log appeared in " + ((int)s.Deps.StartTimeout.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " minutes. Did you type /wire check in the viewer started with --dir " + Printable(s.Directory) + "?");
                    return 4;
                }

                if (finished)
                    break;
                if (started && s.Deps.UtcNow() - lastProgress > idle)
                {
                    output.WriteLine("The check log stopped growing for " + Minutes((long)idle.TotalSeconds) + ": taking what arrived.");
                    firstFailure = "idle";
                    break;
                }

                s.Deps.Sleep(s.Deps.PollInterval);
            }

            if (!started && s.Deps.Cancellation.IsCancellationRequested)
            {
                output.WriteLine("Stopped waiting. Nothing started.");
                return 4;
            }

            if (s.Deps.Cancellation.IsCancellationRequested)
                output.WriteLine("Stopped waiting: the viewer may still be running (/wire stop there). Taking what arrived.");
            return Finish(s, reports, firstFailure);
        }

        /// <summary>One line of the check log: a header, a run's line (processed at once) or the last line (false: the run is over).</summary>
        private static bool Handle(Session s, string line, List<RunReport> reports, ref string viewerBuild)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 4 });
                JsonElement e = doc.RootElement;
                string type = e.GetProperty("type").GetString();
                if (type == "header")
                {
                    string build = e.GetProperty("viewer").GetString();
                    if (SignatureWriter.IsViewerBuild(build))
                        viewerBuild = build;
                    return true;
                }

                if (type == "outcome")
                    return false;
                if (type != "check")
                    return true;
                string id = e.GetProperty("id").GetString();
                string suffix = e.GetProperty("suffix").GetString();
                string outcome = e.GetProperty("outcome").GetString();
                LslCheckSpec spec = s.Specs.FirstOrDefault(c => c.Id == id);
                if (spec == null || spec.Runs.All(r => r.Suffix != suffix) || !CheckLogSchema.Outcomes.Contains(outcome) || reports.Any(r => r.Spec == spec && r.Suffix == suffix))
                {
                    s.Output.WriteLine("A line of the check log is not one of this run's and is ignored.");
                    return true;
                }

                RunReport report = new RunReport
                {
                    Spec = spec,
                    Suffix = suffix,
                    Outcome = outcome,
                    Lines = e.GetProperty("lines").GetInt32(),
                    Deleted = e.GetProperty("deleted").ValueKind == JsonValueKind.True,
                    Created = e.TryGetProperty("created", out JsonElement created) && created.ValueKind == JsonValueKind.Number && created.TryGetInt32(out int c) ? Math.Max(0, c) : 0,
                    Dropped = e.TryGetProperty("dropped", out JsonElement dropped) && dropped.ValueKind == JsonValueKind.Number && dropped.TryGetInt32(out int d) ? Math.Max(0, d) : 0,
                    // A log of an older driver has no reason; a reason outside the closed set of codes is never shown (a line's words are the driver's, and the set is the tool's).
                    Reason = e.TryGetProperty("reason", out JsonElement reason) && reason.ValueKind == JsonValueKind.String && HarnessCodes.All.Contains(reason.GetString()) ? reason.GetString() : null,
                };
                ProcessRun(s, report, viewerBuild);
                string said = DroppedOrStalled(report, spec);
                if (said != null && report.Line != null)
                    report.Line += "; " + said;
                reports.Add(report);
                s.Output.WriteLine(report.Line);
                foreach (string extra in report.Extra)
                    s.Output.WriteLine("    " + extra);
                return true;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
            {
                s.Output.WriteLine("A line of the check log is not in the form this tool reads and is ignored.");
                return true;
            }
        }

        /// <summary>What a run that ended short is said to have lost: the lines the viewer dropped (its chat cap), or, for a stall that dropped nothing, how long nothing came. Null for any other outcome.</summary>
        private static string DroppedOrStalled(RunReport r, LslCheckSpec spec)
        {
            if (r.Outcome is not ("stalled" or "incomplete" or "log-limit"))
                return null;
            if (r.Dropped > 0)
                return "the viewer dropped " + r.Dropped.ToString(CultureInfo.InvariantCulture) + " lines (its chat cap)";
            if (r.Outcome == "stalled")
                return "no line for " + spec.StallSeconds.ToString(CultureInfo.InvariantCulture) + " s after the last one";
            return null;
        }

        private static string ChatName(Session s, RunReport r)
        {
            return s.Run + "-" + r.Spec.Id + r.Suffix + ".chat.txt";
        }

        private static void ProcessRun(Session s, RunReport r, string viewerBuild)
        {
            string label = r.Spec.Id + r.Suffix;
            string chat = ChatName(s, r);
            string chatPath = Path.Combine(s.Directory, chat);
            bool hasChat = false;
            try
            {
                FileInfo info = new FileInfo(chatPath);
                hasChat = ResultFiles.IsPlainName(chat) && info.Exists && info.LinkTarget == null && info.Length > 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            if (!Parseable.Contains(r.Outcome))
            {
                r.Line = label + ": " + r.OutcomeText + ", nothing to parse" + (r.Outcome == "uncompiled" || r.Outcome == "no-start" ? " (the script did not start)" : string.Empty);
                return;
            }

            if (!hasChat)
            {
                r.Line = label + ": " + r.OutcomeText + ", no chat file or an empty one: nothing to parse";
                return;
            }

            DateTime date = s.Deps.LocalNow();
            if (r.Spec.LinesOnly)
            {
                ProcessLines(s, r, label, chat, date, viewerBuild);
                return;
            }

            // The case files are looked up again before anything is made: one that vanished or became a link since the catalogue was read fails this check in fixed words (nothing is reserved, nothing is run).
            List<string> caseFiles = new List<string>();
            if (r.Spec.Kind == "harness")
            {
                caseFiles.Add(LslCatalogue.SelfTestCases);
                caseFiles.AddRange(r.Spec.Cases);
            }
            else
            {
                caseFiles.AddRange(r.Spec.Runs.First(x => x.Suffix == r.Suffix).Cases ?? r.Spec.Cases);
            }

            List<string> casePaths = caseFiles.Select(f => LslCatalogue.ResolveFile(s.Catalogue.Directory, f)).ToList();
            if (casePaths.Any(p => p == null))
            {
                r.Line = label + ": " + r.OutcomeText + ", a case file cannot be found any more: nothing to parse; the chat file is kept: " + chat;
                return;
            }

            // The results file: reserved empty and new, so that the helper cannot replace anything.
            string stem = LslResultNames.Stem(r.Spec.Id, r.Suffix, date, s.Grid);
            string name;
            string chosenStem;
            try
            {
                name = LslResultNames.Reserve(s.ResultsDirectory, stem, ".json", out chosenStem);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                r.Line = label + ": " + r.OutcomeText + ", the results file cannot be made in the results folder";
                return;
            }

            List<string> arguments = new List<string> { "-I", s.Helper, "parse", chatPath, Path.Combine(s.ResultsDirectory, name) };
            if (casePaths.Count > 0)
            {
                arguments.Add("--cases");
                arguments.AddRange(casePaths);
            }

            PythonResult result = s.Deps.RunPython(s.Python, arguments, s.Catalogue.Directory);
            byte[] json = null;
            try
            {
                FileInfo info = new FileInfo(Path.Combine(s.ResultsDirectory, name));
                if (info.Exists && info.Length > 0 && info.Length < 64 << 20)
                    json = File.ReadAllBytes(info.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            ParsedResults parsed = json == null || result.TimedOut || !result.Started || result.ExitCode > 1 ? null : ParsedResults.Read(json, out _);
            if (parsed == null)
            {
                try
                {
                    File.Delete(Path.Combine(s.ResultsDirectory, name));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }

                r.Line = label + ": " + r.OutcomeText + ", the helper could not parse the chat file (" + (!result.Started ? "it did not start: check --python" : result.TimedOut ? "it took more than 60 seconds" : "exit " + result.ExitCode.ToString(CultureInfo.InvariantCulture)) + "); the chat file is kept: " + chat;
                return;
            }

            r.Results = parsed;
            r.Files = new[] { name };
            List<string> extra = new List<string>();
            (int answered, int asked) = parsed.Coverage;
            string selfTest = parsed.SelfTestRan ? (parsed.SelfTestPassed ? "ok" : "FAILED") : "none";
            (int passed, int knownTotal) = parsed.Known;
            string fixture = "none";
            string pieceFixture = string.Empty;
            if (s.CompareOn && r.Spec.Fixture != null)
            {
                FixtureComparison cmp = CompareFixture(s, r.Spec, parsed);
                if (cmp != null)
                {
                    string beta = s.Grid == GridLabels.SecondLifeBeta ? " (beta)" : string.Empty;
                    fixture = "same " + cmp.Same.ToString(CultureInfo.InvariantCulture) + ", changed " + cmp.Changed.Count.ToString(CultureInfo.InvariantCulture)
                        + (cmp.NotInFixture.Count > 0 ? ", not in the fixture " + cmp.NotInFixture.Count.ToString(CultureInfo.InvariantCulture) : string.Empty)
                        + (cmp.MissingNow.Count > 0 ? ", missing now " + cmp.MissingNow.Count.ToString(CultureInfo.InvariantCulture) : string.Empty) + beta;
                    foreach ((string id, string recorded, string now) in cmp.Changed.Take(20))
                        extra.Add("changed since recorded" + beta + ": " + id + ": recorded " + recorded + ", now " + now);
                    if (cmp.Changed.Count > 20)
                        extra.Add("... and " + (cmp.Changed.Count - 20).ToString(CultureInfo.InvariantCulture) + " more changed");
                    if (cmp.Changed.Count > 0)
                        extra.Add("a change is a finding for the reconcile step (Second Life changed, or the run is wrong); no fixture was changed");
                }
                else
                {
                    fixture = "not read (the fixture is not found in the Halcyon work tree)";
                }
            }

            if (GridGuard.IsHalcyonLabel(s.Grid))
                extra.AddRange(CompareWithSecondLife(s, r, name, chosenStem));

            bool outcomeComplete = r.Outcome == "complete";
            bool selfOk = !parsed.SelfTestRan || parsed.SelfTestPassed;
            // A probe with no case file has nothing to count answers against: it says how many lines it kept, and it is marked only when it kept at least one.
            bool noCases = r.Spec.Kind == "probe" && casePaths.Count == 0;
            r.Good = outcomeComplete && parsed.Complete && selfOk && parsed.Missing.Count == 0 && passed == knownTotal && (!noCases || r.Lines > 0);
            string lineCount = r.Lines.ToString(CultureInfo.InvariantCulture) + " lines";
            if (noCases)
            {
                r.Line = label + ": " + r.OutcomeText + (outcomeComplete && !parsed.Complete ? " (the chat has no complete end)" : string.Empty) + ", " + lineCount + ", fixture: " + fixture + ", " + name;
                if (!selfOk)
                    extra.Insert(0, "SETUP FAILED: the self-test did not pass, so this run says nothing about Second Life; the register is not marked");
                r.Extra = extra;
                r.RegisterPiece = (r.Suffix.Length > 0 ? r.Suffix.TrimStart('-') + ": " : string.Empty) + lineCount + ", complete";
                return;
            }

            string answeredText = parsed.HadCases ? answered.ToString(CultureInfo.InvariantCulture) + "/" + asked.ToString(CultureInfo.InvariantCulture) : parsed.Answers.Count.ToString(CultureInfo.InvariantCulture) + " answers";
            r.Line = label + ": " + r.OutcomeText + (outcomeComplete && !parsed.Complete ? " (the chat has no complete end)" : string.Empty) + ", " + answeredText + ", self-test " + selfTest
                + ", known answers " + passed.ToString(CultureInfo.InvariantCulture) + "/" + knownTotal.ToString(CultureInfo.InvariantCulture) + ", fixture: " + fixture + ", " + name;
            if (!selfOk)
                extra.Insert(0, "SETUP FAILED: the self-test did not pass, so this run says nothing about Second Life; the register is not marked");
            r.Extra = extra;
            r.RegisterPiece = (r.Suffix.Length > 0 ? r.Suffix.TrimStart('-') + ": " : string.Empty) + answeredText + " cases, complete, self-test " + (parsed.SelfTestRan ? "passed" : "none") + ", known answers " + passed.ToString(CultureInfo.InvariantCulture) + "/" + knownTotal.ToString(CultureInfo.InvariantCulture);
        }

        private static FixtureComparison CompareFixture(Session s, LslCheckSpec spec, ParsedResults parsed)
        {
            if (s.Deps.RepositoryRoot == null)
                return null;
            string text = LslCatalogue.ReadText(s.Deps.RepositoryRoot, spec.Fixture, 4 << 20);
            return text == null ? null : FixtureComparison.Compare(text, parsed);
        }

        /// <summary>A Halcyon run is compared with the newest Second Life results of the same check, with the checks helper's diff; the diff is written next to the results, mode 0600 and new.</summary>
        private static IEnumerable<string> CompareWithSecondLife(Session s, RunReport r, string name, string chosenStem)
        {
            string other = LslResultNames.NewestSecondLife(s.ResultsDirectory, r.Spec.Id, r.Suffix);
            if (other == null)
                return new[] { "no Second Life results of this check to compare with" };
            string diffName = chosenStem + ".diff.json";
            try
            {
                using (LslResultNames.CreatePrivateNew(Path.Combine(s.ResultsDirectory, diffName)))
                {
                }
            }
            catch (IOException)
            {
                return new[] { "the diff file exists already and was not replaced" };
            }
            catch (UnauthorizedAccessException)
            {
                return new[] { "the diff file cannot be made in the results folder" };
            }

            PythonResult result = s.Deps.RunPython(s.Python, new[] { "-I", s.Helper, "diff", Path.Combine(s.ResultsDirectory, other), Path.Combine(s.ResultsDirectory, name), "--out", Path.Combine(s.ResultsDirectory, diffName) }, s.Catalogue.Directory);
            return new[] { result.Started && !result.TimedOut && result.ExitCode == 0 ? "compared with " + other + ", the diff is " + diffName : "the helper's diff against " + other + " failed" };
        }

        private static void ProcessLines(Session s, RunReport r, string label, string chat, DateTime date, string viewerBuild)
        {
            string stem = LslResultNames.Stem(r.Spec.Id, r.Suffix, date, s.Grid);
            try
            {
                string linesName = LslResultNames.Reserve(s.ResultsDirectory, stem, ".lines.txt", out string chosenStem);
                // The lines as said, the D| lines kept: copied into the file just made (it is new and empty).
                using (FileStream source = new FileStream(Path.Combine(s.Directory, chat), FileMode.Open, FileAccess.Read, FileShare.Read))
                using (FileStream target = new FileStream(Path.Combine(s.ResultsDirectory, linesName), FileMode.Open, FileAccess.Write, FileShare.None))
                    source.CopyTo(target);
                string readyLine = ProbeLine(Path.Combine(s.Directory, chat));
                string stub = "# " + r.Spec.Id + r.Suffix + ": " + r.Spec.Title + " (" + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ")\n\n"
                    + "**Environment:** viewer " + viewerBuild + (readyLine != null ? "; probe " + readyLine : string.Empty) + "; run on " + s.Grid + ", " + date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".\n\n"
                    + "Script part run by halcyon-wire lsl-check: outcome " + r.Outcome + ", " + r.Lines.ToString(CultureInfo.InvariantCulture) + " lines, kept as said in `" + linesName + "` (the `D|` lines are the debug channel's, percent-encoded).\n\n"
                    + "Still to do by hand: " + r.Spec.Manual + "\n";
                string stubName = LslResultNames.Reserve(s.ResultsDirectory, chosenStem, ".md", out _);
                // Written into the file Reserve just made (new, empty, 0600): opened, never created, so its mode stays.
                using (FileStream stubFile = new FileStream(Path.Combine(s.ResultsDirectory, stubName), FileMode.Open, FileAccess.Write, FileShare.None))
                    stubFile.Write(new UTF8Encoding(false).GetBytes(stub));
                r.Files = new[] { linesName, stubName };
                r.Good = r.Outcome == "complete" && r.Lines > 0;
                r.Line = label + ": " + r.OutcomeText + ", " + r.Lines.ToString(CultureInfo.InvariantCulture) + " lines kept as said, " + linesName + " and " + stubName + "; the steps by hand are in " + stubName;
                r.RegisterPiece = "script part complete, " + r.Lines.ToString(CultureInfo.InvariantCulture) + " lines kept as said (" + linesName + ")";
                r.Extra = new[] { "by hand: " + r.Spec.Manual };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                r.Line = label + ": " + r.OutcomeText + ", the lines file cannot be made in the results folder";
            }
        }

        /// <summary>The first probe line (<c>P|...</c>) of a chat file, bounded and printable: the probe's own name and version.</summary>
        private static string ProbeLine(string path)
        {
            try
            {
                foreach (string line in File.ReadLines(path).Take(50))
                {
                    if (line.StartsWith("P|", StringComparison.Ordinal))
                        return Printable(line.Substring(2));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            return null;
        }

        // ---- the end: the register, the state and the summary ----

        private static int Finish(Session s, List<RunReport> reports, string firstFailure)
        {
            TextWriter output = s.Output;
            string date = s.Deps.LocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            bool betaOrSl = s.Grid == "sl" || s.Grid == GridLabels.SecondLifeBeta;
            List<StateEntry> state = new List<StateEntry>();
            List<string> notes = new List<string>();
            foreach (LslCheckSpec spec in s.Specs)
            {
                List<RunReport> mine = reports.Where(r => r.Spec == spec).ToList();
                bool allThere = spec.Runs.All(run => mine.Any(r => r.Suffix == run.Suffix));
                // The check's outcome for --resume: complete only when every run is there and good; else the first outcome that was not complete, "not-run" when a run never came, "failed" when the driver said complete and the parse did not.
                string firstBad = mine.FirstOrDefault(r => r.Outcome != "complete")?.Outcome;
                string outcome = mine.Count == 0 ? "not-run" : !allThere ? firstBad ?? "not-run" : mine.All(r => r.Good) ? "complete" : firstBad ?? "failed";
                state.Add(new StateEntry { Id = spec.Id, Outcome = outcome });
                if (allThere && mine.All(r => r.Good) && s.RegisterOn && betaOrSl)
                {
                    string label = s.Grid == "sl" ? "Run" : "Run on " + s.Grid;
                    string status = "**" + label + "** (" + date + ", halcyon-wire lsl-check): " + string.Join(" and ", mine.Select(r => r.RegisterPiece))
                        + (spec.LinesOnly ? "; by hand: " + spec.Manual : string.Empty);
                    notes.Add(MarkRegister(s, spec, status, mine.SelectMany(r => r.Files).ToList()));
                }
            }

            if (s.RegisterOn && !betaOrSl)
                notes.Add("register: a Halcyon run is not marked (the rows are for Second Life's answers)");
            if (!WriteState(s.Directory, s.Run, s.Grid, state))
                notes.Add("the state file cannot be written, so --resume will not find this run");

            output.WriteLine();
            output.WriteLine("Summary of " + s.Run + " on " + s.Grid + ":");
            foreach (LslCheckSpec spec in s.Specs)
            {
                foreach (LslRunSpec run in spec.Runs)
                {
                    RunReport r = reports.FirstOrDefault(x => x.Spec == spec && x.Suffix == run.Suffix);
                    output.WriteLine("  " + (r != null ? r.Line : spec.Id + run.Suffix + ": not run"));
                }
            }

            foreach (string note in notes.Where(n => !string.IsNullOrEmpty(n)))
                output.WriteLine("  " + note);
            // An object is left in the world when something was created in it and it was not deleted: a run that never rezzed anything (created 0) left nothing, whatever the removal said.
            List<string> left = reports.Where(r => !r.Deleted && r.Created > 0).Select(r => ObjectName(r.Spec) + " (" + r.Spec.Id + r.Suffix + ")").ToList();
            if (left.Count > 0)
                output.WriteLine("left in the world (delete by hand): " + string.Join("; ", left));
            List<string> noKit = reports.Where(r => r.Outcome == "rez-failed" && r.Reason == "kit-folder-missing").Select(r => r.Spec.Id + r.Suffix).ToList();
            if (noKit.Count > 0)
                output.WriteLine("the kit folder \"Halcyon LSL checks\" was not found in My Inventory: nothing was rezzed for " + string.Join(", ", noKit) + "; make the folder (the guide's chapter on running the Second Life LSL checks) or run the checks that need no kit");
            List<string> byHand = s.Specs.Where(c => !c.Manual.StartsWith("none", StringComparison.Ordinal)).Select(c => c.Id + ": " + c.Manual).ToList();
            if (s.RegisterRows != null)
            {
                List<string> rowsByHand = ByHandRows(s.Catalogue, s.RegisterRows);
                if (rowsByHand.Count > 0)
                    byHand.Add("the register's checks that have no description: " + string.Join("; ", rowsByHand));
            }

            if (byHand.Count > 0)
                output.WriteLine("by hand: " + string.Join(" | ", byHand));
            if (reports.Any(r => r.Good))
                output.WriteLine("next: reconcile the rows marked Run (the checks folder's process document, section 6).");
            if (state.Any(e => e.Outcome != "complete"))
                output.WriteLine("lsl-check --resume --grid " + s.Grid + " runs again what did not finish.");

            bool everything = firstFailure == null && state.All(e => e.Outcome == "complete");
            return everything ? 0 : 1;
        }

        private static string MarkRegister(Session s, LslCheckSpec spec, string status, IReadOnlyList<string> files)
        {
            string path = Path.Combine(s.ResultsDirectory, "README.md");
            string text = ReadRegister(s.ResultsDirectory, out string problem);
            if (text == null)
                return "register: not marked (" + problem + ")";
            string marked = LslRegister.Mark(text, spec.Register, status, files, out problem);
            if (marked == null)
                return "register: " + spec.Id + " not marked (" + problem + ")";
            string part = path + ".part";
            try
            {
                if (File.Exists(part))
                    File.Delete(part);
                File.WriteAllBytes(part, new UTF8Encoding(false).GetBytes(marked));
                File.SetUnixFileMode(part, File.GetUnixFileMode(path));
                File.Move(part, path, true);
                return "register: " + spec.Id + " marked";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return "register: " + spec.Id + " not marked (the file cannot be written)";
            }
        }
    }
}

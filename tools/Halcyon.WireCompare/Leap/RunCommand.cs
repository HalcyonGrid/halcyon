using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Capture;
using Halcyon.WireCompare.Kit;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>A process the orchestrator started (the capture program, the viewer): whether it has exited, how to ask it to stop, how to make it, and how to wait.</summary>
    internal sealed class RunProcess
    {
        public Func<bool> HasExited { get; init; }

        /// <summary>Ask it to finish what it is doing (SIGINT: the capture program flushes its file and exits).</summary>
        public Action Interrupt { get; init; }

        /// <summary>Ask it to quit (SIGTERM).</summary>
        public Action Terminate { get; init; }

        public Action Kill { get; init; }

        public Func<TimeSpan, Task<bool>> WaitForExit { get; init; }

        /// <summary>What the process wrote to its error output (the capture program says why it was refused).</summary>
        public Func<string[]> Diagnostics { get; init; } = () => Array.Empty<string>();
    }

    /// <summary>Everything <c>run</c> does to the outside world, replaceable so that the orchestration is tested without a capture program or a viewer.</summary>
    [UnsupportedOSPlatform("windows")]
    internal sealed class RunDependencies
    {
        public Func<CaptureRequest, CapturePlan> PrepareCapture { get; init; }

        public Func<CapturePlan, RunProcess> StartCapture { get; init; }

        public Func<string, IReadOnlyList<string>, RunProcess> StartViewer { get; init; }

        /// <summary>The short commit of the Halcyon work tree this tool is in, or null.</summary>
        public Func<string> CurrentCommit { get; init; }

        public Func<string, string, string> SendTrigger { get; init; }

        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (t, c) => Task.Delay(t, c);

        public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

        /// <summary>The reducer, called in this process with the arguments of the <c>reduce</c> command.</summary>
        public Func<string[], TextWriter, TextWriter, int> Reduce { get; init; }

        public string TriggerPath { get; init; }

        public string DefaultSignatureDirectory { get; init; }

        public string DefaultReportDirectory { get; init; } = "~/wire-reports";

        public CancellationToken Cancellation { get; init; }

        [DllImport("libc", SetLastError = true)]
        private static extern int kill(int pid, int signal);

        private static void Signal(Process p, int signal)
        {
            try
            {
                if (!p.HasExited)
                    kill(p.Id, signal);
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
            {
            }
        }

        private static RunProcess Wrap(Process process, List<string> diagnostics)
        {
            return new RunProcess
            {
                HasExited = () => process.HasExited,
                Interrupt = () => Signal(process, 2),
                Terminate = () => Signal(process, 15),
                Kill = () =>
                {
                    try
                    {
                        process.Kill();
                    }
                    catch (InvalidOperationException)
                    {
                    }
                },
                WaitForExit = async t =>
                {
                    using CancellationTokenSource limit = new CancellationTokenSource(t);
                    try
                    {
                        await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                        return true;
                    }
                    catch (OperationCanceledException)
                    {
                        return false;
                    }
                },
                Diagnostics = () =>
                {
                    lock (diagnostics)
                        return diagnostics.ToArray();
                },
            };
        }

        public static RunDependencies Production()
        {
            CancellationTokenSource shared = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                shared.Cancel();
            };
            return new RunDependencies
            {
                PrepareCapture = request => CaptureHelper.Prepare(request, Environment.GetEnvironmentVariable("PATH"), Environment.IsPrivilegedProcess, DateTime.UtcNow),
                StartCapture = plan =>
                {
                    ProcessStartInfo start = new ProcessStartInfo(plan.Program) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
                    foreach (string argument in plan.Arguments)
                        start.ArgumentList.Add(argument);
                    List<string> diagnostics = new List<string>();
                    Process process = Process.Start(start);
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
                    return Wrap(process, diagnostics);
                },
                StartViewer = (viewer, arguments) =>
                {
                    ProcessStartInfo start = new ProcessStartInfo(viewer) { UseShellExecute = false };
                    foreach (string argument in arguments)
                        start.ArgumentList.Add(argument);
                    return Wrap(Process.Start(start), new List<string>());
                },
                CurrentCommit = () => Program.CurrentCommitOfThisTool(),
                SendTrigger = (path, line) => TriggerPipe.Send(path, line),
                Reduce = (args, output, error) => Program.Run(args, output, error),
                TriggerPath = TriggerPipe.DefaultPath(),
                DefaultSignatureDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "wire-signatures"),
                Cancellation = shared.Token,
            };
        }
    }

    /// <summary>
    /// <c>halcyon-wire run</c> (brief 51 stage C): an end-to-end **attended** run. It checks what a capture and a driver need, starts the capture, tells the owner what to type, waits for the driver's own end (the outcome line of its log,
    /// in the private directory they share), stops the capture, reduces it with the driver's log merged, leaves the capture where the helper put it (directory 0700, file 0600) and tells the owner to delete it, and prints the compare
    /// command. The owner logs in and starts the scenario themselves: **there is no unattended Second Life run, in this command or anywhere**. <c>--unattended</c> is for Halcyon test accounts only: it starts the viewer with the
    /// viewer's own saved account, refuses Second Life by every spelling before anything is started, and the driver checks the grid again when the viewer says which it is on.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    internal static class RunCommand
    {
        /// <summary>The time allowed for the owner to log in at the login screen of a viewer the run started, when the scenario does not wait for the world itself.</summary>
        private const int LoginSeconds = 600;

        private static readonly string[] Flags = { "--start-viewer", "--unattended", "--share-safe", "--no-date", "--keep-driver-log" };

        private static readonly string[] Known = { "--grid", "--dir", "--run", "--runs", "--port", "--viewer", "--viewer-grid", "--halcyon-commit", "--sig-dir", "--time-resolution", "--timeout", "--grid-labels", "--iface" };

        public static int Execute(string[] args, TextWriter output, TextWriter error, RunDependencies deps)
        {
            return ExecuteAsync(args, output, error, deps).GetAwaiter().GetResult();
        }

        private static bool TryInt(string text, int min, int max, out int value)
        {
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
        }

        internal static double TimeoutSeconds(ScenarioFile s)
        {
            double hand = s.Steps.Where(x => x.Op is "hand" or "world").Sum(x => x.TimeoutSeconds);
            return Math.Min(10_800, s.DurationSeconds + hand + 180);
        }

        private static async Task<int> ExecuteAsync(string[] args, TextWriter output, TextWriter error, RunDependencies deps)
        {
            Program.Arguments a = Program.Arguments.Parse(args, Flags, Known);
            if (a.Error != null || a.Positional.Count != 1 || a.Get("--grid") == null || a.Get("--dir") == null)
            {
                error.WriteLine(a.Error ?? "run needs a scenario, --grid LABEL and --dir DIR.");
                error.WriteLine("usage: halcyon-wire run SCENARIO --grid LABEL --dir DIR [--run N] [--runs N] [--port 13000] [--start-viewer] [--viewer PATH] [--halcyon-commit SHA] [--sig-dir DIR]");
                return 2;
            }

            ScenarioFile scenario = ScenarioKit.Find(a.Positional[0]);
            if (scenario == null)
            {
                error.WriteLine("There is no scenario of that name in the catalogue (halcyon-wire scenario list).");
                return 2;
            }

            string grid = a.Get("--grid");
            if (!SignatureWriter.IsLabel(grid))
            {
                error.WriteLine("The grid is a label: lower-case letters, digits, '.', '_' or '-' (at most 32 characters, starting with a letter or digit).");
                return 2;
            }

            // The tool never starts a login (no option of the viewer's that logs in is ever passed): --start-viewer starts the viewer to its login screen and the owner logs in; --unattended only means that the owner is not asked to type /wire.
            bool unattended = a.Get("--unattended") != null;
            bool startViewer = a.Get("--start-viewer") != null;
            int firstRun = 1;
            int runs = 1;
            int port = 13000;
            int resolution = 0;
            if ((a.Get("--run") != null && !TryInt(a.Get("--run"), 1, 1_000_000, out firstRun)) || (a.Get("--runs") != null && !TryInt(a.Get("--runs"), 1, 20, out runs))
                || (a.Get("--port") != null && !TryInt(a.Get("--port"), 1, 65535, out port)) || (a.Get("--time-resolution") != null && !TryInt(a.Get("--time-resolution"), 1, 10_000, out resolution)))
            {
                error.WriteLine("--run, --runs (1 to 20), --port and --time-resolution are whole numbers in their ranges.");
                return 2;
            }

            double timeout = TimeoutSeconds(scenario);
            if (startViewer && scenario.Steps[0].Op != "world")
            {
                // The owner logs in at the viewer's login screen before the driver can begin: that time is waited for too.
                timeout = Math.Min(10_800, timeout + LoginSeconds);
            }

            if (a.Get("--timeout") != null)
            {
                if (!TryInt(a.Get("--timeout"), 10, 36_000, out int t))
                {
                    error.WriteLine("--timeout is whole seconds, 10 to 36000.");
                    return 2;
                }

                timeout = t;
            }

            // The attended-only rule, the first check: nothing is started, written or created before an unattended run for Second Life is refused.
            GridLabels labels = GridLabels.Load(a.Get("--grid-labels") ?? GridLabels.DefaultPath(), out List<string> labelProblems);
            foreach (string problem in labelProblems)
                error.WriteLine(problem);
            string viewerGrid = null;
            if (unattended)
            {
                // The label must be a Halcyon one the grid-label file names, and --viewer-grid, when given, is an id of that file mapped to exactly that label: never free text. All of it before anything is created, started or written.
                string refusal = GridGuard.RefuseLabel(grid, labels);
                viewerGrid = a.Get("--viewer-grid") ?? labels.GridIdOf(grid);
                refusal ??= GridGuard.RefuseViewerGrid(grid, viewerGrid, labels);
                if (refusal != null)
                {
                    error.WriteLine(refusal);
                    return 3;
                }
            }
            else if (a.Get("--viewer-grid") != null)
            {
                error.WriteLine("--viewer-grid is for an unattended run.");
                return 2;
            }

            string viewer = null;
            if (startViewer)
            {
                viewer = LeapCommands.ResolveViewer(a.Get("--viewer"), error);
                if (viewer == null)
                    return 2;
            }

            string directory;
            try
            {
                directory = PrivateDirectory.Prepare(a.Get("--dir"));
            }
            catch (PrivatePathException e)
            {
                error.WriteLine(e.Message);
                return 1;
            }

            string signatureDirectory = a.Get("--sig-dir") ?? deps.DefaultSignatureDirectory;

            // The Halcyon commit at capture time (stage B, question 4): a signature of a Halcyon run says which build it was.
            string commit = a.Get("--halcyon-commit");
            if (commit != null && !SignatureWriter.IsCommit(commit))
            {
                error.WriteLine("--halcyon-commit is a hexadecimal commit id (4 to 40 characters).");
                return 2;
            }

            if (grid == "halcyon")
            {
                commit ??= deps.CurrentCommit();
                if (commit == null)
                {
                    error.WriteLine("The Halcyon commit cannot be taken from here (this tool is not in a Halcyon work tree): give --halcyon-commit.");
                    return 2;
                }

                output.WriteLine("Halcyon commit at capture time: " + commit + ". The grid you test must be a build of this commit; the signature says so.");
            }

            // The driver and the viewer it belongs to, when the viewer is already running.
            DriverStatus status = null;
            if (!startViewer)
            {
                status = DriverStatus.Read(directory);
                if (status == null)
                {
                    error.WriteLine("No driver is attached in that directory. Start the viewer first: halcyon-wire viewer --dir " + a.Get("--dir") + " (and log in), or add --start-viewer.");
                    return 1;
                }

                // The status is the driver's own word of a minute ago, not a file left by one that has ended (a driver writes it every ten seconds and deletes it when it ends).
                if (!status.IsFresh(deps.UtcNow(), DriverStatus.MaxAge))
                {
                    error.WriteLine("The driver's status file is old: no driver is running in that directory now. Start the viewer (halcyon-wire viewer --dir " + a.Get("--dir") + "), log in, and run again.");
                    return 1;
                }

                if (unattended && !status.InWorld)
                {
                    error.WriteLine("An unattended run goes on only when you are already logged in: the avatar is not in the world yet. Log in yourself, then run again.");
                    return 1;
                }

                bool needsPatch = ScenarioRunner.NeedsPatch(scenario, false).Count > 0;
                if (needsPatch && status.FsTest != ViewerApi.FsTestVersion)
                {
                    error.WriteLine("This scenario needs the patched viewer (FSTest version " + ViewerApi.FsTestVersion.ToString(CultureInfo.InvariantCulture) + "), and the driver found none. Build it and start it with `halcyon-wire viewer`.");
                    return 1;
                }

                if (!status.InWorld && scenario.Steps[0].Op != "world")
                {
                    error.WriteLine("The avatar is not in the world yet. Log in, stand in the cleared test space, and run again.");
                    return 1;
                }

                if (status.Grid != grid)
                {
                    error.WriteLine("The driver maps the viewer's grid to the label '" + status.Grid + "', and --grid says '" + grid + "'. Name the grid in the grid-label file, or correct --grid.");
                    return 1;
                }
            }

            int failures = 0;
            for (int i = 0; i < runs; i++)
            {
                int runNumber = firstRun + i;
                string signature = Path.Combine(signatureDirectory, scenario.Name + "-" + grid + "-" + runNumber.ToString(CultureInfo.InvariantCulture) + ".jsonl");
                if (File.Exists(signature))
                {
                    error.WriteLine("A signature of that name exists (" + Path.GetFileName(signature) + "). Give the next run another --run number.");
                    return 1;
                }

                int code = await OneRunAsync(scenario, grid, runNumber, i + 1, runs, a, directory, signature, signatureDirectory, port, resolution, timeout, commit, status, viewer, viewerGrid, labels, startViewer, unattended, output, error, deps).ConfigureAwait(false);
                if (code == 3 || code == 2)
                    return code;
                if (code != 0)
                    failures++;
                if (code == 1 && deps.Cancellation.IsCancellationRequested)
                    return 1;
                if (i + 1 < runs)
                    await deps.Delay(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false);
            }

            return failures == 0 ? 0 : 1;
        }

        private static string[] ExistingLogs(string directory, string scenario)
        {
            return Directory.GetFiles(directory, scenario + "-*.driver.jsonl");
        }

        /// <summary>The tail of a driver log holds its outcome line once the scenario has ended: the check is of the last few kilobytes, not a read of the whole log on every poll.</summary>
        internal static bool HasOutcome(string path)
        {
            try
            {
                using FileStream f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                long length = f.Length;
                long from = Math.Max(0, length - 4096);
                f.Seek(from, SeekOrigin.Begin);
                byte[] buffer = new byte[length - from];
                int read = f.Read(buffer, 0, buffer.Length);
                return Encoding.UTF8.GetString(buffer, 0, read).Contains("\"k\":\"outcome\"", StringComparison.Ordinal);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static async Task<int> OneRunAsync(ScenarioFile scenario, string grid, int runNumber, int index, int runs, Program.Arguments a, string directory, string signature, string signatureDirectory, int port, int resolution, double timeout,
            string commit, DriverStatus status, string viewer, string viewerGrid, GridLabels labels, bool startViewer, bool unattended, TextWriter output, TextWriter error, RunDependencies deps)
        {
            output.WriteLine();
            output.WriteLine("Run " + index.ToString(CultureInfo.InvariantCulture) + " of " + runs.ToString(CultureInfo.InvariantCulture) + ": " + scenario.Name + " on " + grid + " (run number " + runNumber.ToString(CultureInfo.InvariantCulture) + ").");
            HashSet<string> before = new HashSet<string>(ExistingLogs(directory, scenario.Name), StringComparer.Ordinal);

            CapturePlan plan;
            try
            {
                plan = deps.PrepareCapture(new CaptureRequest { Scenario = scenario.Name, Grid = grid, Run = runNumber, Directory = directory, Port = port, Interface = a.Get("--iface") ?? "any" });
            }
            catch (CaptureRefusedException e)
            {
                error.WriteLine(e.Message);
                return 1;
            }

            RunProcess capture = deps.StartCapture(plan);
            await deps.Delay(TimeSpan.FromSeconds(1), CancellationToken.None).ConfigureAwait(false);
            if (capture.HasExited())
            {
                foreach (string line in capture.Diagnostics())
                    error.WriteLine(line);
                error.WriteLine("The capture program stopped at once. If it was not allowed to capture, give it permission rather than running this tool as root: dumpcap: join the wireshark group (sudo usermod -aG wireshark \"$USER\", then log in again); tcpdump: sudo setcap cap_net_raw,cap_net_admin=eip \"$(command -v tcpdump)\".");
                try
                {
                    if (new FileInfo(plan.FilePath).Length == 0)
                        File.Delete(plan.FilePath);
                }
                catch (IOException)
                {
                }

                return 1;
            }

            output.WriteLine("Capturing to " + plan.FilePath + " (a live credential while the session lasts: you delete it when this is done).");

            RunProcess viewerProcess = null;
            if (startViewer)
            {
                IReadOnlyList<string> viewerArguments;
                try
                {
                    viewerArguments = ViewerLaunch.Arguments(new ViewerLaunchOptions
                    {
                        Viewer = viewer, Port = port, Directory = directory, Scenario = scenario, Tool = ViewerLaunch.ToolCommand(), Unattended = unattended, GridLabel = grid, ViewerGridName = viewerGrid, Labels = labels,
                        GridLabelsPath = a.Get("--grid-labels") != null ? Path.GetFullPath(a.Get("--grid-labels")) : null,
                    });
                }
                catch (InvalidOperationException e)
                {
                    capture.Interrupt();
                    await capture.WaitForExit(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    error.WriteLine(e.Message);
                    return 3;
                }

                viewerProcess = deps.StartViewer(viewer, viewerArguments);
                output.WriteLine(unattended
                    ? "The viewer is started at its login screen. This tool never logs in: log in yourself on the Halcyon test account (grid '" + grid + "'). Once you are in the world the driver checks the grid again, runs " + scenario.Name + " by itself and asks the viewer to quit; "
                        + "on any other grid it takes no step and asks the viewer to quit."
                    : "The viewer is started at its login screen. Log in by hand on the grid you mean to test" + (scenario.Steps[0].Op == "world" ? ": the driver runs " + scenario.Name + " by itself once the avatar is in the world, and the capture has the login." : ", then type /wire " + scenario.Name + " in the chat bar."));
            }
            else if (unattended)
            {
                // The viewer is already logged in on a grid the file names (checked above from the driver's own status): the scenario is started through the driver's private trigger pipe, so no /wire is typed. The viewer stays: it is the owner's.
                string failure = deps.TriggerPath == null ? "no trigger pipe path" : deps.SendTrigger(deps.TriggerPath, scenario.Name);
                if (failure != null)
                {
                    capture.Interrupt();
                    await capture.WaitForExit(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                    error.WriteLine("The scenario could not be started through the trigger pipe (" + failure + "). Nothing was run; the capture is at " + plan.FilePath + ": delete it.");
                    return 1;
                }

                output.WriteLine("The scenario was started through the driver's trigger pipe on the viewer you are logged in with; nothing to type.");
            }
            else if (status.FsTest == ViewerApi.FsTestVersion)
            {
                output.WriteLine("Now type  /wire " + scenario.Name + "  in the viewer's chat bar. Stand in the cleared test space first; " + (scenario.Course.Count > 0 ? "the course pieces (" + string.Join(", ", scenario.Course) + ") must be in place. " : string.Empty)
                    + "Do not type anything else while it runs. /wire stop ends it early (the run is then marked incomplete).");
            }
            else
            {
                string failure = deps.TriggerPath == null ? "no trigger pipe path" : deps.SendTrigger(deps.TriggerPath, scenario.Name);
                output.WriteLine(failure == null ? "The viewer has no patch: the scenario was started through the trigger pipe." : "The viewer has no patch and the trigger pipe could not be used (" + failure + "). Run `halcyon-wire trigger " + scenario.Name + "` yourself.");
            }

            // Wait for the driver's own end: the outcome line of a new driver log in the shared directory.
            string logPath = null;
            DateTime deadline = deps.UtcNow().AddSeconds(timeout);
            bool cancelled = false;
            bool viewerGone = false;
            while (true)
            {
                if (deps.Cancellation.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                string found = ExistingLogs(directory, scenario.Name).Where(p => !before.Contains(p)).OrderBy(p => p, StringComparer.Ordinal).LastOrDefault(HasOutcome);
                if (found != null)
                {
                    logPath = found;
                    break;
                }

                if (viewerProcess != null && viewerProcess.HasExited())
                {
                    // The driver may have written its outcome just before the viewer went: look once more after a moment.
                    await deps.Delay(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
                    logPath = ExistingLogs(directory, scenario.Name).Where(p => !before.Contains(p)).OrderBy(p => p, StringComparer.Ordinal).LastOrDefault();
                    viewerGone = true;
                    break;
                }

                if (deps.UtcNow() >= deadline)
                {
                    logPath = ExistingLogs(directory, scenario.Name).Where(p => !before.Contains(p)).OrderBy(p => p, StringComparer.Ordinal).LastOrDefault();
                    error.WriteLine("The driver did not finish within " + timeout.ToString("0", CultureInfo.InvariantCulture) + " seconds. The run is incomplete.");
                    break;
                }

                try
                {
                    await deps.Delay(TimeSpan.FromMilliseconds(500), deps.Cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                    break;
                }
            }

            // Whatever ended it, the capture is stopped (SIGINT: the program flushes the file and exits) and, in an unattended run, the viewer is given the time to quit.
            if (!cancelled)
                await deps.Delay(TimeSpan.FromSeconds(unattended ? 2 : 3), CancellationToken.None).ConfigureAwait(false);
            capture.Interrupt();
            if (!await capture.WaitForExit(TimeSpan.FromSeconds(15)).ConfigureAwait(false))
                capture.Kill();
            if (viewerProcess != null && unattended)
            {
                if (cancelled)
                    viewerProcess.Terminate();
                if (!await viewerProcess.WaitForExit(TimeSpan.FromSeconds(60)).ConfigureAwait(false))
                {
                    viewerProcess.Terminate();
                    if (!await viewerProcess.WaitForExit(TimeSpan.FromSeconds(10)).ConfigureAwait(false))
                        viewerProcess.Kill();
                }
            }

            if (cancelled)
            {
                output.WriteLine("Stopped. The capture is at " + plan.FilePath + " and was not reduced; delete it: rm \"" + plan.FilePath + "\".");
                return 1;
            }

            if (!File.Exists(plan.FilePath) || new FileInfo(plan.FilePath).Length == 0)
            {
                error.WriteLine("The capture file is empty: the filter saw no packet on port " + port.ToString(CultureInfo.InvariantCulture) + ". Is the viewer's fixed connection port set (halcyon-wire viewer sets it)?");
                return 1;
            }

            if (commit != null && deps.CurrentCommit() is string now && now != commit && a.Get("--halcyon-commit") == null)
                output.WriteLine("Warning: the work tree's commit changed during the run (" + commit + " at the start, " + now + " now). The signature says " + commit + ".");

            if (logPath == null)
            {
                output.WriteLine("No driver log was written" + (viewerGone ? " (the viewer closed before the driver began)" : string.Empty) + ". The capture was not reduced. Delete it: rm \"" + plan.FilePath + "\".");
                return 1;
            }

            // The driver deletes its status file when it ends, so the viewer's build is the driver log's own (the status file is the fallback for a driver that is still there).
            DriverLogData data;
            using (StreamReader reader = new StreamReader(logPath, new UTF8Encoding(false)))
                data = DriverLogReader.Read(reader);
            DriverStatus finalStatus = DriverStatus.Read(directory);
            string build = data.Viewer != null && SignatureWriter.IsViewerBuild(data.Viewer) ? data.Viewer : finalStatus != null ? finalStatus.Viewer : status?.Viewer ?? "unknown";
            List<string> reduce = new List<string>
            {
                "reduce", plan.FilePath, "--scenario", scenario.Name, "--grid", grid, "--run", runNumber.ToString(CultureInfo.InvariantCulture), "--port", port.ToString(CultureInfo.InvariantCulture), "--viewer-build", build,
                "--driver-log", logPath, "-o", signature,
            };
            if (commit != null)
            {
                reduce.Add("--halcyon-commit");
                reduce.Add(commit);
            }

            if (a.Get("--share-safe") != null)
                reduce.Add("--share-safe");
            if (a.Get("--no-date") != null)
                reduce.Add("--no-date");
            if (resolution > 0)
            {
                reduce.Add("--time-resolution");
                reduce.Add(resolution.ToString(CultureInfo.InvariantCulture));
            }

            int reduced = deps.Reduce(reduce.ToArray(), output, error);
            if (reduced != 0)
            {
                error.WriteLine("The reduce failed (above). The capture and the driver log are kept: " + plan.FilePath);
                return 1;
            }

            if (a.Get("--keep-driver-log") == null)
            {
                // The driver log holds the wall clock the reducer related to the capture's: it goes with the reduce.
                try
                {
                    File.Delete(logPath);
                }
                catch (IOException)
                {
                }
            }

            output.WriteLine();
            output.WriteLine("Signature: " + signature + (data.Complete ? string.Empty : "   INCOMPLETE (" + (data.Reason ?? "interrupted") + "): read its differences with that in mind, or run it again."));
            output.WriteLine("The capture is still at " + plan.FilePath + " (directory 0700, file 0600). It is a live credential while the session lasts: delete it now: rm \"" + plan.FilePath + "\".");
            output.WriteLine("Compare it with the other grid's signature of the same scenario: halcyon-wire compare " + signature + " OTHER.jsonl --scenario " + scenario.Name + " -o " + deps.DefaultReportDirectory + "/" + scenario.Name + ".md");
            return data.Complete ? 0 : 1;
        }
    }
}

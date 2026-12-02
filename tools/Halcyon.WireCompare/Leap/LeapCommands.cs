using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Halcyon.WireCompare.Kit;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>
    /// The command-line verbs of stage C (brief 51): <c>viewer</c> (the command line of the owner's patched viewer, printed or run), <c>trigger</c> (one command to the driver of a viewer that has no patch), <c>drive</c> (the LEAP child the
    /// viewer starts) and <c>run</c> (an end-to-end run: <see cref="RunCommand"/>). Exit codes: 0 done, 1 failed, 2 a bad command line, 3 an unattended run refused.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    internal static class LeapCommands
    {
        public const string ViewerEnvironment = "HALCYON_WIRE_VIEWER";

        public static int Run(string verb, string[] args, TextWriter output, TextWriter error)
        {
            switch (verb)
            {
                case "viewer":
                    return Viewer(args, output, error);
                case "trigger":
                    return Trigger(args, output, error);
                case "drive":
                    return Drive(args, Console.OpenStandardInput(), Console.OpenStandardOutput(), error);
                case "run":
                    return RunCommand.Execute(args, output, error, RunDependencies.Production());
                default:
                    error.WriteLine("Unknown command.");
                    return 2;
            }
        }

        private static string DefaultDirectory()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "wire-captures");
        }

        /// <summary>The viewer's executable: <c>--viewer</c>, else the environment variable. It must exist and be executable; the owner's patched build is the one this is for.</summary>
        internal static string ResolveViewer(string given, TextWriter error)
        {
            string path = given ?? Environment.GetEnvironmentVariable(ViewerEnvironment);
            if (string.IsNullOrEmpty(path))
            {
                error.WriteLine("Name the viewer: --viewer PATH, or set " + ViewerEnvironment + " to the patched Firestorm's executable.");
                return null;
            }

            string full = Path.GetFullPath(path);
            if (!File.Exists(full) || (File.GetUnixFileMode(full) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
            {
                error.WriteLine("The viewer is not an executable file at the path given.");
                return null;
            }

            return full;
        }

        private static Program.Arguments Parse(string[] args, string[] flags, string[] known, TextWriter error, out bool bad)
        {
            Program.Arguments a = Program.Arguments.Parse(args, flags, known);
            bad = a.Error != null;
            if (bad)
                error.WriteLine(a.Error);
            return a;
        }

        private static bool TryPort(string text, out int port, TextWriter error)
        {
            port = 13000;
            if (text == null)
                return true;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535)
            {
                error.WriteLine("--port is a whole number from 1 to 65535.");
                return false;
            }

            return true;
        }

        private static int Viewer(string[] args, TextWriter output, TextWriter error)
        {
            Program.Arguments a = Parse(args, new[] { "--run", "--unattended" }, new[] { "--viewer", "--port", "--dir", "--scenario", "--grid-labels" }, error, out bool bad);
            if (bad || a.Positional.Count != 0)
            {
                error.WriteLine("viewer takes options only: [--viewer PATH] [--port 13000] [--dir DIR] [--scenario NAME] [--run].");
                return 2;
            }

            if (a.Get("--unattended") != null)
            {
                error.WriteLine("viewer starts your viewer for an attended run, and you log in by hand. An unattended run is `halcyon-wire run --unattended`, for Halcyon test accounts only: it never logs in to Second Life.");
                return 3;
            }

            if (!TryPort(a.Get("--port"), out int port, error))
                return 2;
            ScenarioFile scenario = null;
            if (a.Get("--scenario") != null)
            {
                scenario = ScenarioKit.Find(a.Get("--scenario"));
                if (scenario == null)
                {
                    error.WriteLine("There is no scenario of that name in the catalogue (halcyon-wire scenario list).");
                    return 2;
                }
            }

            string viewer = ResolveViewer(a.Get("--viewer"), error);
            if (viewer == null)
                return 2;
            string directory;
            try
            {
                directory = PrivateDirectory.Prepare(a.Get("--dir") ?? DefaultDirectory());
            }
            catch (PrivatePathException e)
            {
                error.WriteLine(e.Message);
                return 1;
            }

            IReadOnlyList<string> viewerArguments;
            try
            {
                viewerArguments = ViewerLaunch.Arguments(new ViewerLaunchOptions { Viewer = viewer, Port = port, Directory = directory, Scenario = scenario, Tool = ViewerLaunch.ToolCommand(), GridLabelsPath = a.Get("--grid-labels") != null ? Path.GetFullPath(a.Get("--grid-labels")) : null });
            }
            catch (InvalidOperationException e)
            {
                error.WriteLine(e.Message);
                return 2;
            }

            if (a.Get("--run") == null)
            {
                output.WriteLine(ViewerLaunch.ShellLine(viewer, viewerArguments));
                output.WriteLine();
                output.WriteLine("That is the exact command (not run). Log in by hand on the grid you mean to test, stand in the cleared test space, then type /wire <scenario> in the chat bar (halcyon-wire scenario list). Or let `halcyon-wire run` do the capture and the reduce around it.");
                if (scenario != null)
                    output.WriteLine("The driver starts " + scenario.Name + " as soon as the avatar is in the world, so start the capture first (halcyon-wire run " + scenario.Name + " --start-viewer does).");
                return 0;
            }

            ProcessStartInfo start = new ProcessStartInfo(viewer) { UseShellExecute = false };
            foreach (string argument in viewerArguments)
                start.ArgumentList.Add(argument);
            try
            {
                using Process process = Process.Start(start);
                output.WriteLine("The viewer is running. Log in by hand; the driver waits for your /wire commands.");
                process.WaitForExit();
                return 0;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                error.WriteLine("The viewer could not be started.");
                return 1;
            }
        }

        private static int Trigger(string[] args, TextWriter output, TextWriter error)
        {
            string pipe = null;
            List<string> words = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--pipe" && i + 1 < args.Length)
                    pipe = args[++i];
                else
                    words.Add(args[i]);
            }

            if (words.Count == 0)
            {
                error.WriteLine("trigger takes a command: a scenario name and a number of runs, or stop, next, list, status.");
                return 2;
            }

            pipe ??= TriggerPipe.DefaultPath();
            if (pipe == null)
            {
                error.WriteLine("XDG_RUNTIME_DIR is not set, so there is no trigger pipe to find.");
                return 1;
            }

            string failure = TriggerPipe.Send(pipe, string.Join(" ", words));
            if (failure != null)
            {
                error.WriteLine(failure);
                return 1;
            }

            output.WriteLine("Sent to the driver.");
            return 0;
        }

        /// <summary>The LEAP child. Standard output carries LEAP frames and nothing else; every word of its own goes to standard error, which the viewer puts in its log.</summary>
        internal static int Drive(string[] args, Stream input, Stream output, TextWriter log, TimeSpan? firstMessageTimeout = null)
        {
            Program.Arguments a = Parse(args, new[] { "--attended", "--unattended" }, new[] { "--dir", "--scenario", "--grid", "--grid-labels" }, log, out bool bad);
            if (bad || a.Positional.Count != 0 || (a.Get("--attended") != null && a.Get("--unattended") != null))
            {
                log.WriteLine("halcyon-wire drive: the viewer starts it (--leap); options: [--attended|--unattended] [--dir DIR] [--scenario NAME] [--grid LABEL] [--grid-labels FILE].");
                return 2;
            }

            bool attended = a.Get("--unattended") == null;
            string label = a.Get("--grid");
            if (!attended)
            {
                // The first of the driver's checks: before it speaks to the viewer at all. The label is a Halcyon one that the grid-label file names.
                GridLabels file = GridLabels.Load(a.Get("--grid-labels") ?? GridLabels.DefaultPath(), out _);
                string refusal = GridGuard.RefuseLabel(label ?? "none", file) ?? (a.Get("--scenario") == null ? "An unattended run has its scenario on the command line." : null);
                if (label == null || !SignatureWriter.IsLabel(label))
                    refusal ??= "An unattended run names the grid label it is for (--grid).";
                if (refusal != null)
                {
                    log.WriteLine("halcyon-wire drive: refused: " + refusal);
                    return Driver.Refused;
                }
            }

            string directory = null;
            if (a.Get("--dir") != null)
            {
                try
                {
                    directory = PrivateDirectory.Prepare(a.Get("--dir"));
                }
                catch (PrivatePathException e)
                {
                    log.WriteLine("halcyon-wire drive: " + e.Message);
                    return 1;
                }
            }

            string labels = a.Get("--grid-labels") ?? GridLabels.DefaultPath();
            DriverOptions options = new DriverOptions { Attended = attended, Scenario = a.Get("--scenario"), GridLabel = label, Directory = directory, GridLabelsPath = labels, TriggerPath = TriggerPipe.DefaultPath(), Log = log, FirstMessageTimeout = firstMessageTimeout ?? TimeSpan.FromSeconds(60) };
            try
            {
                // The viewer's pipe is read on a thread of its own: the console's stream cannot be interrupted, so a timeout could not end a read of a silent viewer.
                return Driver.RunAsync(new BackgroundReadStream(input), output, options, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (PrivatePathException e)
            {
                log.WriteLine("halcyon-wire drive: " + e.Message);
                return 1;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using Halcyon.WireCompare.Capture;
using Halcyon.WireCompare.Show;
using Halcyon.WireCompare.Signature;

namespace Halcyon.WireCompare
{
    /// <summary>
    /// <c>halcyon-wire</c> (ADR 0041, brief 51; docs/wire-comparison.md). Stage A: <c>capture</c>, <c>reduce</c> and <c>show</c>. Stage B: <c>compare</c> and <c>scenario</c>. Exit codes of the first three: 0 done, 1 failed,
    /// 2 a bad command line; of <c>compare</c>: 0 same or tolerable, 1 differences, 2 refused.
    /// </summary>
    public static class Program
    {
        private const string Usage = @"halcyon-wire: reduce a viewer's packet capture to a signature without credentials, names, text, ids or places, and show it.

  halcyon-wire capture --scenario NAME --grid LABEL --run N --dir DIR [--port 13000] [--iface any]
      Runs dumpcap (or tcpdump) with the filter 'udp port PORT' and writes a private capture file in DIR (mode 0600, DIR mode 0700, never inside a git work tree).
  halcyon-wire reduce CAPTURE --scenario NAME --grid LABEL --run N [--port 13000] [--halcyon-commit SHA] [--viewer-build TEXT] [--max-packets 500000]
                      [--share-safe] [--no-date] [--time-resolution MS] [--driver-log DRIVER.jsonl] -o SIGNATURE.jsonl
      Reads a pcap or pcapng capture and writes the signature: message names, counts, sizes, timings, aliased ids, and numbers only where the reviewed allowlist says. Delete the capture afterwards: it is a live credential.
      -o goes outside every git work tree (refused inside one; its folder is made); the signature and its .part are created mode 0600; --halcyon-commit defaults to the commit of the Halcyon work tree this tool is in.
      A signature is not location-anonymous: its object lists, sizes, terrain and overlay lengths, handshake and avatar counts match a region to anyone who can visit it. For a signature that leaves your machine
      use --share-safe (drops them, and says so in the header), --no-date (no capture date) and --time-resolution MS (times in multiples of MS milliseconds; microsecond times show your frame rate and network path).
      --driver-log merges the viewer's own record of what it did with each update of the avatar (the driver's log of an attended or unattended run, schema 4's second record kind): relative positions only, placed by the
      capture's clock, which is never written; a run the driver could not finish says so in the header.
  halcyon-wire show SIGNATURE.jsonl
      A terminal summary of one run.
  halcyon-wire compare A.jsonl B.jsonl [--scenario NAME] [-o REPORT.md]
      Compares two signatures (a Halcyon run with a Second Life run, or any two) phase by phase and writes a report that holds no more than the two signatures hold. Only closed signatures of the schema this tool reads;
      it opens the two files and nothing else. Exit 0: same or tolerable differences. 1: differences. 2: refused (damaged, truncated or another schema, a scenario that is not the one asked for, nothing to compare).
      -o goes outside every git work tree (refused inside one), is created mode 0600 and never replaces a signature; without -o the report goes to the terminal.
  halcyon-wire scenario list | show NAME
      The scenario kit: the scenarios an attended run follows on both grids, and one scenario's steps, markers and manual procedure.
  halcyon-wire viewer [--viewer PATH] [--port 13000] [--dir DIR] [--scenario NAME] [--run]
      The command line that starts your patched viewer with the fixed connection port and the driver as its LEAP child (--leap). Printed, not run, unless --run. You log in by hand; there is no password or login option on it.
  halcyon-wire trigger COMMAND [ARGS...]
      One command to the driver of a viewer that has no patch (scenario [runs], stop, next, list, status), through the private trigger pipe. With the patch you type /wire COMMAND in the viewer's chat bar instead.
  halcyon-wire run SCENARIO --grid LABEL --dir DIR [--run N] [--runs N] [--port 13000] [--start-viewer] [--viewer PATH] [--halcyon-commit SHA] [--sig-dir DIR] [--share-safe] [--no-date] [--time-resolution MS]
      An attended run end to end: checks, starts the capture, tells you what to do, waits for the driver, stops the capture, reduces it with the driver's log and prints the compare command. --unattended is for Halcyon test accounts only and
      refuses Second Life. The capture is a live credential: it stays in DIR (0700, file 0600) and you delete it.
  halcyon-wire lsl-check list [--checks-dir DIR]
  halcyon-wire lsl-check <id ...|all|new> --grid sl|sl-beta|halcyon[-...] [--checks-dir DIR] [--results-dir DIR] [--dir DIR] [--resume] [--no-register] [--no-compare] [--bundle-only] [--python PATH]
      The Second Life LSL checks, run by the patched viewer: prepares a bundle (the harness script, the case notecards, what each check needs), prints what to do, and waits while YOU type /wire check in the viewer (logged in by hand, started with
      `viewer --dir` the same DIR); then parses each run's chat file with the checks helper, compares the answers with the recorded fixture, marks the register and prints a summary. The tool never logs in and never types into the viewer, and there is
      no unattended mode. The checks folder is --checks-dir or HALCYON_SL_CHECKS; --results-dir defaults to ../sl-results beside it; DIR defaults to ~/wire-captures. sl-beta is Second Life's beta grid (attended only, like sl). --bundle-only stops after the
      bundle is written. Exit 0 every run complete with its self-test passed, 1 otherwise, 2 a bad command line or description, 3 refused, 4 nothing started.
  halcyon-wire drive [--attended|--unattended] [--dir DIR] [--scenario NAME] [--grid LABEL]
      The LEAP child the viewer starts (--leap). Not a command to type.

NAME and LABEL are lower-case letters, digits, '.', '_' or '-'. See docs/wire-comparison.md.
";

        /// <summary>Where the tool is running from: the repository whose commit a Halcyon run is stamped with is the one that contains this directory. Only the tests set it.</summary>
        internal static string ToolDirectory { get; set; } = AppContext.BaseDirectory;

        /// <summary>How <c>reduce</c> opens its capture. Only the tests replace it (a capture that changes between the two reads).</summary>
        internal static Func<string, Stream> OpenCapture { get; set; } = path => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.None);

        /// <summary>Called with the path of the partial file as soon as it exists. Only the tests set it (to look at its mode).</summary>
        internal static Action<string> AfterPartCreated { get; set; }

        /// <summary>Called with the path of the partial file just before it is created, after the check that it is not there. Only the tests set it (to plant a file or a link in the gap).</summary>
        internal static Action<string> BeforePartCreated { get; set; }

        public static int Main(string[] args)
        {
            return Run(args, Console.Out, Console.Error);
        }

        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            QuietLibrary.Ensure();
            if (args == null || args.Length == 0)
            {
                error.Write(Usage);
                return 2;
            }

            string verb = args[0];
            string[] rest = args[1..];
            switch (verb)
            {
                case "--help":
                case "-h":
                case "help":
                    output.Write(Usage);
                    return 0;
                case "reduce":
                    return Reduce(rest, output, error);
                case "show":
                    return Show(rest, output, error);
                case "compare":
                    return Compare(rest, output, error);
                case "scenario":
                    return Scenario(rest, output, error);
                case "viewer":
                case "trigger":
                case "run":
                case "drive":
                    if (OperatingSystem.IsWindows())
                    {
                        error.WriteLine("halcyon-wire " + verb + " uses Unix file permissions, pipes and the capture helper, and is not supported on Windows.");
                        return 2;
                    }

                    return Halcyon.WireCompare.Leap.LeapCommands.Run(verb, rest, output, error);
                case "lsl-check":
                    if (OperatingSystem.IsWindows())
                    {
                        error.WriteLine("halcyon-wire lsl-check uses Unix file permissions and is not supported on Windows.");
                        return 2;
                    }

                    return Halcyon.WireCompare.Leap.LslCheckCommand.Run(rest, output, error);
                case "capture":
                    if (OperatingSystem.IsWindows())
                    {
                        error.WriteLine("capture runs dumpcap or tcpdump with Unix file permissions and is not supported on Windows; reduce and show work anywhere.");
                        return 2;
                    }

                    return Capture(rest, error, output);
            }

            error.WriteLine("Unknown command '" + Printable(verb) + "'.");
            error.Write(Usage);
            return 2;
        }

        /// <summary>An argument for an error message: a bounded, printable form, so a stray argument cannot flood or garble the terminal.</summary>
        private static string Printable(string s)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in s.Length > 40 ? s.Substring(0, 40) : s)
                b.Append(c >= 32 && c < 127 ? c : '?');
            return b.ToString();
        }

        internal sealed class Arguments
        {
            public readonly List<string> Positional = new List<string>();
            public readonly Dictionary<string, string> Options = new Dictionary<string, string>(StringComparer.Ordinal);
            public string Error;

            public static Arguments Parse(string[] args, params string[] known)
            {
                return Parse(args, Array.Empty<string>(), known);
            }

            /// <summary>Options that take a value (<paramref name="known"/>) and options that stand alone (<paramref name="flags"/>, stored as "true").</summary>
            public static Arguments Parse(string[] args, string[] flags, string[] known)
            {
                Arguments a = new Arguments();
                for (int i = 0; i < args.Length; i++)
                {
                    if (Array.IndexOf(flags, args[i]) >= 0)
                    {
                        a.Options[args[i]] = "true";
                    }
                    else if (args[i].StartsWith("-", StringComparison.Ordinal) && args[i].Length > 1)
                    {
                        if (Array.IndexOf(known, args[i]) < 0)
                        {
                            a.Error = "Unknown option '" + Printable(args[i]) + "'.";
                            return a;
                        }

                        if (i + 1 >= args.Length)
                        {
                            a.Error = "The option " + args[i] + " needs a value.";
                            return a;
                        }

                        a.Options[args[i]] = args[++i];
                    }
                    else
                    {
                        a.Positional.Add(args[i]);
                    }
                }

                return a;
            }

            public string Get(string name)
            {
                return Options.TryGetValue(name, out string v) ? v : null;
            }
        }

        private static bool TryInt(string text, int min, int max, out int value)
        {
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
        }

        private static int Reduce(string[] args, TextWriter output, TextWriter error)
        {
            Arguments a = Arguments.Parse(args, new[] { "--share-safe", "--no-date" }, new[] { "--scenario", "--grid", "--run", "--port", "--halcyon-commit", "--viewer-build", "--max-packets", "--time-resolution", "--driver-log", "-o" });
            if (a.Error != null || a.Positional.Count != 1)
            {
                error.WriteLine(a.Error ?? "reduce takes exactly one capture file.");
                error.Write(Usage);
                return 2;
            }

            string scenario = a.Get("--scenario");
            string grid = a.Get("--grid");
            string outputPath = a.Get("-o");
            if (scenario == null || grid == null || a.Get("--run") == null || outputPath == null)
            {
                error.WriteLine("reduce needs --scenario, --grid, --run and -o.");
                error.Write(Usage);
                return 2;
            }

            if (!SignatureWriter.IsLabel(scenario) || !SignatureWriter.IsLabel(grid))
            {
                error.WriteLine("The scenario and the grid are lower-case letters, digits, '.', '_' or '-' (at most 32 characters, starting with a letter or digit).");
                return 2;
            }

            if (!TryInt(a.Get("--run"), 1, 1_000_000, out int run))
            {
                error.WriteLine("--run is a whole number, 1 or more.");
                return 2;
            }

            int port = 13000;
            if (a.Get("--port") != null && !TryInt(a.Get("--port"), 1, 65535, out port))
            {
                error.WriteLine("--port is a whole number from 1 to 65535.");
                return 2;
            }

            int maxPackets = Limits.MaxPackets;
            if (a.Get("--max-packets") != null && !TryInt(a.Get("--max-packets"), 1, 20_000_000, out maxPackets))
            {
                error.WriteLine("--max-packets is a whole number from 1 to 20000000.");
                return 2;
            }

            int resolution = 0;
            if (a.Get("--time-resolution") != null && !TryInt(a.Get("--time-resolution"), 1, 10_000, out resolution))
            {
                error.WriteLine("--time-resolution is a whole number of milliseconds from 1 to 10000.");
                return 2;
            }

            string viewer = a.Get("--viewer-build") ?? "unknown";
            if (!SignatureWriter.IsViewerBuild(viewer))
            {
                error.WriteLine("--viewer-build is letters, digits, spaces and . _ + - only (at most 64 characters).");
                return 2;
            }

            string commit = a.Get("--halcyon-commit");
            if (commit != null && !SignatureWriter.IsCommit(commit))
            {
                error.WriteLine("--halcyon-commit is a hexadecimal commit id (4 to 40 characters).");
                return 2;
            }

            if (commit == null && grid == "halcyon")
            {
                commit = CurrentCommit();
                if (commit == null)
                {
                    error.WriteLine("The commit of the Halcyon grid cannot be taken from here: this tool is not running from a Halcyon work tree (a directory with Halcyon.slnx and a .git). Give --halcyon-commit.");
                    return 2;
                }
            }

            commit ??= "none";

            // The driver's log (stage C): the viewer's own records and the markers the driver sent, read as input (bounded, closed schema) and merged by the capture's clock.
            Halcyon.WireCompare.Leap.DriverLogData driverData = null;
            if (a.Get("--driver-log") != null)
            {
                int logCode = ReadDriverLog(a.Get("--driver-log"), scenario, out driverData, error);
                if (logCode != 0)
                    return logCode;
            }

            string capturePath = a.Positional[0];
            if (Path.GetFullPath(capturePath) == Path.GetFullPath(outputPath))
            {
                error.WriteLine("The signature would overwrite the capture; choose another -o.");
                return 2;
            }

            string partial = outputPath + ".part";
            string parent = Path.GetDirectoryName(Path.GetFullPath(outputPath));
            string tree = PrivatePaths.WorkTreeContaining(OperatingSystem.IsWindows() ? parent : PrivatePaths.RealPath(parent));
            if (tree != null)
            {
                error.WriteLine("The signature would be written inside a git work tree. A signature is kept out of repositories (reference signatures stay with the check results, and under mise run a relative -o "
                    + "lands in the repository root): choose a folder outside every work tree, such as ~/wire-signatures. " + PrivatePaths.OutsideAnyWorkTree);
                return 1;
            }

            if (File.Exists(partial) || new FileInfo(partial).LinkTarget != null)
            {
                error.WriteLine("The partial file (the output name with .part) already exists, or is a link. It is not followed or overwritten: look at what it is, delete it if it is a leftover of an interrupted reduce, and run again.");
                return 1;
            }

            string notRegular = InputFile.Refusal(capturePath);
            if (notRegular != null)
            {
                error.WriteLine("Cannot read the capture: " + notRegular);
                return 1;
            }

            Stream stream;
            try
            {
                stream = OpenCapture(capturePath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error.WriteLine("Cannot read the capture: " + e.GetType().Name + ".");
                return 1;
            }

            // The signature is written as it is produced, to a file beside the output that replaces it when the run is done: the memory needed does not grow with the capture.
            SignatureHeader h;
            int records;
            bool created = false;
            ViewerMergeInfo merge = driverData == null ? null : new ViewerMergeInfo();
            try
            {
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);
                using (stream)
                using (FileStream part = CreatePrivate(partial))
                using (StreamWriter writer = new StreamWriter(part, new UTF8Encoding(false), 1 << 16))
                {
                    created = true;
                    AfterPartCreated?.Invoke(partial);
                    (h, records) = Reducer.ReduceTo(stream, new ReduceOptions { Scenario = scenario, Grid = grid, Run = run, Port = port, HalcyonCommit = commit, Viewer = viewer, Tool = "halcyon-wire", MaxPackets = maxPackets, ShareSafe = a.Get("--share-safe") != null, NoDate = a.Get("--no-date") != null, TimeResolutionMs = resolution,
                        ViewerRecords = driverData?.Records, DriverMarks = driverData?.Marks, Merge = merge, Incomplete = driverData == null || driverData.Complete ? null : driverData.Reason ?? "interrupted" }, writer);
                }

                File.Move(partial, outputPath, overwrite: true);
            }
            catch (CaptureChangedException)
            {
                if (created)
                    DeleteQuietly(partial);
                error.WriteLine("The capture changed while it was being reduced (the two reads of it disagree): something is still writing to it, or it was replaced. Nothing was written. "
                    + "Stop the capture program and run reduce again on the finished file.");
                return 2;
            }
            catch (InvalidDataException e)
            {
                if (created)
                    DeleteQuietly(partial);
                error.WriteLine("Not a usable capture: " + e.Message);
                return 1;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (created)
                    DeleteQuietly(partial);
                error.WriteLine("Cannot read the capture or write the signature: " + e.GetType().Name + ".");
                return 1;
            }
            catch
            {
                // A fault in the reducer that the writer's closed-schema check stopped: no half-written signature stays behind.
                if (created)
                    DeleteQuietly(partial);
                throw;
            }

            output.WriteLine(scenario + " on " + grid + " run " + run.ToString(CultureInfo.InvariantCulture) + ": " + h.Packets.ToString(CultureInfo.InvariantCulture) + " packets, "
                + records.ToString(CultureInfo.InvariantCulture) + " records (skipped " + h.Skipped.ToString(CultureInfo.InvariantCulture) + ", fragments "
                + h.Fragments.ToString(CultureInfo.InvariantCulture) + ", decode failures " + h.DecodeFailures.ToString(CultureInfo.InvariantCulture) + ", other circuits "
                + h.OtherCircuits.ToString(CultureInfo.InvariantCulture) + ") -> " + outputPath);
            if (merge != null)
                ReportMerge(merge, driverData, output);
            output.WriteLine("The capture is a live credential while the session lasts: delete it now (rm \"" + capturePath + "\"). The signature holds no credential, name, text, id or absolute position and may be kept on this machine; it is not location-anonymous (see docs/wire-comparison.md: use --share-safe before it leaves).");
            return 0;
        }

        /// <summary>Reads the driver log named by <c>--driver-log</c>: a regular file, bounded, in the closed schema, and of the scenario being reduced. Exit 1 for a log that cannot be used, 2 for one of another scenario.</summary>
        private static int ReadDriverLog(string path, string scenario, out Halcyon.WireCompare.Leap.DriverLogData data, TextWriter error)
        {
            data = null;
            try
            {
                FileInfo info = new FileInfo(path);
                if (!info.Exists || info.Length > (1L << 30))
                {
                    error.WriteLine("The driver log does not exist or is larger than a gigabyte.");
                    return 1;
                }

                using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.None);
                using StreamReader reader = new StreamReader(stream, new UTF8Encoding(false));
                data = Halcyon.WireCompare.Leap.DriverLogReader.Read(reader);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error.WriteLine("Cannot read the driver log: " + e.GetType().Name + ".");
                return 1;
            }

            if (data.Refusal != null)
            {
                error.WriteLine("The driver log cannot be used: " + data.Refusal);
                return 1;
            }

            if (data.Rejected > 0)
            {
                error.WriteLine("The driver log holds " + data.Rejected.ToString(CultureInfo.InvariantCulture) + " line(s) outside its closed schema (they are not shown). Nothing was written: run the scenario again.");
                return 1;
            }

            if (data.Scenario != scenario)
            {
                error.WriteLine("The driver log is of another scenario than the one being reduced (--scenario).");
                return 2;
            }

            return 0;
        }

        /// <summary>What the merge did, for the owner: records placed and dropped, and how far the driver's markers and the capture's are apart (a lag far from a few milliseconds means the two clocks are not one machine's).</summary>
        private static void ReportMerge(ViewerMergeInfo merge, Halcyon.WireCompare.Leap.DriverLogData data, TextWriter output)
        {
            output.WriteLine("Viewer records: " + merge.Merged.ToString(CultureInfo.InvariantCulture) + " merged, " + merge.Dropped.ToString(CultureInfo.InvariantCulture) + " outside the capture and dropped; "
                + merge.MarkersMatched.ToString(CultureInfo.InvariantCulture) + " of " + data.Marks.Count.ToString(CultureInfo.InvariantCulture) + " driver markers matched in the capture"
                + (merge.MarkersMatched > 0 ? " (the capture saw each " + merge.MinMarkerLagMs.ToString("0.0", CultureInfo.InvariantCulture) + " to " + merge.MaxMarkerLagMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms after the driver sent it)" : string.Empty) + ".");
            if (merge.Dropped > 0)
                output.WriteLine("Warning: records outside the capture's span are of another run or another clock; they were left out.");
            if (data.Marks.Count > 0 && merge.MarkersMatched < data.Marks.Count)
                output.WriteLine("Warning: some markers the driver sent are not in the capture (the capture was started late or stopped early, or the filter missed the viewer's port).");
            if (merge.MarkersMatched > 0 && (merge.MinMarkerLagMs < -50 || merge.MaxMarkerLagMs > 2000))
                output.WriteLine("Warning: the driver's clock and the capture's are not close (a marker lag outside -50 to 2000 ms): the viewer records may be misplaced in time. Were the capture and the viewer on one machine?");
            if (!data.HasOutcome)
                output.WriteLine("Warning: the driver log has no outcome line: the run was interrupted, and the signature says so.");
        }

        /// <summary>
        /// Creates the file with mode 0600 from the first byte (the mode is given to the create call, so the umask can only narrow it) and never follows a link: <c>CreateNew</c> fails on any existing name, a
        /// planted symbolic link included. The finished signature is this file renamed, so it is private as well.
        /// </summary>
        private static FileStream CreatePrivate(string path)
        {
            BeforePartCreated?.Invoke(path);
            FileStreamOptions options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 1 << 16 };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            return new FileStream(path, options);
        }

        private static void DeleteQuietly(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        /// <summary>
        /// <c>compare A B</c>: the one command that reads two signatures and writes a report. It opens the two named files and, with <c>-o</c>, the report file, and nothing else; the report is made by
        /// <see cref="Halcyon.WireCompare.Compare.Comparer"/>, which holds no more than the signatures hold. Exit 0 same or tolerable, 1 differences, 2 refused.
        /// </summary>
        private static int Compare(string[] args, TextWriter output, TextWriter error)
        {
            Arguments a = Arguments.Parse(args, new[] { "--scenario", "-o" });
            if (a.Error != null || a.Positional.Count != 2)
            {
                error.WriteLine(a.Error ?? "compare takes exactly two signature files.");
                error.Write(Usage);
                return 2;
            }

            string outputPath = a.Get("-o");
            string partial = null;
            if (outputPath != null)
            {
                string fullOutput = Path.GetFullPath(outputPath);
                foreach (string input in a.Positional)
                {
                    string fullInput = Path.GetFullPath(input);
                    bool same = fullOutput == fullInput || (!OperatingSystem.IsWindows() && PrivatePaths.RealPath(fullOutput) == PrivatePaths.RealPath(fullInput));
                    if (same)
                    {
                        error.WriteLine("The report would overwrite a signature; choose another -o.");
                        return 2;
                    }
                }

                string parent = Path.GetDirectoryName(fullOutput);
                if (PrivatePaths.WorkTreeContaining(OperatingSystem.IsWindows() ? parent : PrivatePaths.RealPath(parent)) != null)
                {
                    error.WriteLine("The report would be written inside a git work tree. A report is made of what the signatures hold and stays out of repositories: choose a folder outside every work tree, such as ~/wire-reports. " + PrivatePaths.OutsideAnyWorkTree);
                    return 2;
                }

                partial = outputPath + ".part";
                if (File.Exists(partial) || new FileInfo(partial).LinkTarget != null)
                {
                    error.WriteLine("The partial file (the output name with .part) already exists, or is a link. It is not followed or overwritten: look at what it is, delete it if it is a leftover, and run again.");
                    return 2;
                }
            }

            foreach (string input in a.Positional)
            {
                string notRegular = InputFile.Refusal(input);
                if (notRegular != null)
                {
                    error.WriteLine("Cannot read a signature: " + notRegular);
                    return 2;
                }
            }

            Halcyon.WireCompare.Compare.CompareResult result;
            try
            {
                using FileStream fileA = new FileStream(a.Positional[0], FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.None);
                using FileStream fileB = new FileStream(a.Positional[1], FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.None);
                using StreamReader readerA = new StreamReader(fileA, new UTF8Encoding(false));
                using StreamReader readerB = new StreamReader(fileB, new UTF8Encoding(false));
                result = Halcyon.WireCompare.Compare.Comparer.Compare(readerA, readerB, new Halcyon.WireCompare.Compare.ComparisonOptions { Scenario = a.Get("--scenario") });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error.WriteLine("Cannot read a signature: " + e.GetType().Name + ".");
                return 2;
            }

            if (result.Report.Length == 0)
            {
                error.WriteLine(result.Refusal);
                return result.ExitCode;
            }

            if (result.Refusal != null)
                error.WriteLine(result.Refusal);
            if (outputPath == null)
            {
                output.Write(result.Report);
                return result.ExitCode;
            }

            bool created = false;
            try
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);
                using (FileStream part = CreatePrivate(partial))
                using (StreamWriter writer = new StreamWriter(part, new UTF8Encoding(false)))
                {
                    created = true;
                    writer.Write(result.Report);
                }

                File.Move(partial, outputPath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Only a partial file this run created is deleted: a name that was taken between the check and the create belongs to someone else.
                if (created)
                    DeleteQuietly(partial);
                error.WriteLine("Cannot write the report: " + e.GetType().Name + ".");
                return 2;
            }

            foreach (string line in result.ShareWarnings)
                output.WriteLine(Halcyon.WireCompare.Compare.Comparer.ShareWarningPrefix + line);
            output.WriteLine("comparison: " + result.Summary + " -> " + outputPath);
            return result.ExitCode;
        }

        /// <summary><c>scenario list</c> and <c>scenario show NAME</c>: the kit's scenarios, read from the catalogue embedded in the tool (a name is looked up there and never opened as a path).</summary>
        private static int Scenario(string[] args, TextWriter output, TextWriter error)
        {
            if (args.Length == 1 && args[0] == "list")
            {
                output.Write(Halcyon.WireCompare.Kit.ScenarioKit.List());
                return 0;
            }

            if (args.Length == 2 && args[0] == "show")
            {
                Halcyon.WireCompare.Kit.ScenarioFile scenario = Halcyon.WireCompare.Kit.ScenarioKit.Find(args[1]);
                if (scenario == null)
                {
                    error.WriteLine("There is no scenario of that name in the catalogue (halcyon-wire scenario list).");
                    return 2;
                }

                output.Write(Halcyon.WireCompare.Kit.ScenarioKit.Describe(scenario));
                return 0;
            }

            error.WriteLine("scenario takes list, or show NAME.");
            error.Write(Usage);
            return 2;
        }

        private static int Show(string[] args, TextWriter output, TextWriter error)
        {
            Arguments a = Arguments.Parse(args);
            if (a.Error != null || a.Positional.Count != 1)
            {
                error.WriteLine(a.Error ?? "show takes exactly one signature file.");
                error.Write(Usage);
                return 2;
            }

            string notRegular = InputFile.Refusal(a.Positional[0]);
            if (notRegular != null)
            {
                error.WriteLine("Cannot read the signature: " + notRegular);
                return 1;
            }

            try
            {
                using StreamReader reader = new StreamReader(a.Positional[0], new UTF8Encoding(false));
                SignatureFile file = SignatureReader.Read(reader);
                if (file.UnsupportedSchema != null)
                {
                    error.WriteLine("That signature is schema " + file.UnsupportedSchema.Value.ToString(CultureInfo.InvariantCulture) + "; this tool reads schema " + SignatureHeader.CurrentSchema.ToString(CultureInfo.InvariantCulture)
                        + " only (positions and sequence numbers changed meaning between schemas). Reduce the capture again.");
                    return 1;
                }

                if (file.Header.Scenario == null)
                {
                    error.WriteLine("That file has no signature header.");
                    return 1;
                }

                output.Write(ShowReport.Render(file));
                return 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                error.WriteLine("Cannot read the signature: " + e.GetType().Name + ".");
                return 1;
            }
        }

        [UnsupportedOSPlatform("windows")]
        private static int Capture(string[] args, TextWriter error, TextWriter output)
        {
            Arguments a = Arguments.Parse(args, "--scenario", "--grid", "--run", "--dir", "--port", "--iface");
            if (a.Error != null || a.Positional.Count != 0 || a.Get("--scenario") == null || a.Get("--grid") == null || a.Get("--run") == null || a.Get("--dir") == null)
            {
                error.WriteLine(a.Error ?? "capture needs --scenario, --grid, --run and --dir.");
                error.Write(Usage);
                return 2;
            }

            if (!TryInt(a.Get("--run"), 1, 1_000_000, out int run))
            {
                error.WriteLine("--run is a whole number, 1 or more.");
                return 2;
            }

            int port = 13000;
            if (a.Get("--port") != null && !TryInt(a.Get("--port"), 1, 65535, out port))
            {
                error.WriteLine("--port is a whole number from 1 to 65535.");
                return 2;
            }

            return CaptureHelper.Run(new CaptureRequest { Scenario = a.Get("--scenario"), Grid = a.Get("--grid"), Run = run, Directory = a.Get("--dir"), Port = port, Interface = a.Get("--iface") ?? "any" }, output, error);
        }

        /// <summary>
        /// The directory above <paramref name="start"/> (or <paramref name="start"/> itself) that is the root of a Halcyon work tree: it has <c>Halcyon.slnx</c> and a <c>.git</c> (a directory, or the file a
        /// linked work tree has). Null when there is none: a tool copied elsewhere does not know a Halcyon commit.
        /// </summary>
        internal static string HalcyonRepositoryAbove(string start)
        {
            string current = start;
            while (!string.IsNullOrEmpty(current))
            {
                if (File.Exists(Path.Combine(current, "Halcyon.slnx")) && (Directory.Exists(Path.Combine(current, ".git")) || File.Exists(Path.Combine(current, ".git"))))
                    return current;
                current = Path.GetDirectoryName(current.TrimEnd(Path.DirectorySeparatorChar));
            }

            return null;
        }

        /// <summary>
        /// <c>git rev-parse --short HEAD</c> of the Halcyon work tree the tool itself is in (never the directory it is run from, which may be another repository whose HEAD would be stamped on a
        /// Halcyon run), or null when the tool is not in one or git fails.
        /// </summary>
        internal static string CurrentCommitOfThisTool()
        {
            return CurrentCommit();
        }

        private static string CurrentCommit()
        {
            string root = HalcyonRepositoryAbove(ToolDirectory);
            if (root == null)
                return null;
            try
            {
                ProcessStartInfo start = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = root };
                start.ArgumentList.Add("-C");
                start.ArgumentList.Add(root);
                start.ArgumentList.Add("rev-parse");
                start.ArgumentList.Add("--short");
                start.ArgumentList.Add("HEAD");
                using Process p = Process.Start(start);
                string text = p.StandardOutput.ReadToEnd().Trim();
                if (!p.WaitForExit(5000) || p.ExitCode != 0)
                    return null;
                return SignatureWriter.IsCommit(text) ? text : null;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                return null;
            }
        }
    }
}

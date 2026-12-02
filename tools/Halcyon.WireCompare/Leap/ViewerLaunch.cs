using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.WireCompare.Kit;

namespace Halcyon.WireCompare.Leap
{
    /// <summary>What decides the command line of the owner's viewer. <see cref="Unattended"/> is for Halcyon test accounts only; <see cref="Arguments"/> refuses it for Second Life.</summary>
    internal sealed class ViewerLaunchOptions
    {
        /// <summary>The viewer's executable (from <c>--viewer</c> or <c>HALCYON_WIRE_VIEWER</c>).</summary>
        public string Viewer { get; set; }

        /// <summary>Firestorm's fixed connection port, the one the capture's filter names.</summary>
        public int Port { get; set; } = 13000;

        /// <summary>The private directory the driver writes its log and status file to.</summary>
        public string Directory { get; set; }

        /// <summary>The scenario the driver runs as soon as it is attached (a login, or an unattended run); null waits for <c>/wire</c>. Its settings are set on the command line and a cold cache adds <c>--purge</c>.</summary>
        public ScenarioFile Scenario { get; set; }

        /// <summary>How to run this tool: the executable, and the assembly when the host is <c>dotnet</c>.</summary>
        public IReadOnlyList<string> Tool { get; set; }

        public bool Unattended { get; set; }

        /// <summary>The label of the grid (unattended runs).</summary>
        public string GridLabel { get; set; }

        /// <summary>The viewer's own name for the grid (<c>--grid</c>, unattended runs): an id the grid-label file maps to exactly <see cref="GridLabel"/>, never free text.</summary>
        public string ViewerGridName { get; set; }

        /// <summary>The grid-label file's content, which an unattended run checks the label and the grid name against.</summary>
        public GridLabels Labels { get; set; }

        /// <summary>The grid-label file the driver reads, when it is not the default.</summary>
        public string GridLabelsPath { get; set; }
    }

    /// <summary>
    /// The command lines of the owner's patched viewer (brief 51 stage C): <c>halcyon-wire viewer</c> prints or runs one, <c>run</c> starts one. **No password, account name or login option is ever on a line, in any mode, and no setting
    /// that could start a login**: the viewer is started to its login screen and the owner logs in (the viewer's saved account too is the owner's click). The arguments are a closed set (the connection port, the allow-listed scenario settings,
    /// <c>--purge</c>, <c>--grid</c> with an id of the grid-label file for an unattended run, <c>--leap</c>), pinned by a test. The <c>--leap</c> value is one argument that the viewer cuts into words itself (its tokeniser knows a quote and a
    /// backslash), so every word is quoted for that, and the line printed for a shell is quoted for a shell.
    /// </summary>
    internal static class ViewerLaunch
    {
        private static readonly Regex Plain = new Regex(@"^[A-Za-z0-9_./:=@%+,-]+\z", RegexOptions.CultureInvariant);
        private static readonly Regex ShellPlain = new Regex(@"^[A-Za-z0-9_./:=@%+,-]+\z", RegexOptions.CultureInvariant);

        /// <summary>How the viewer should start this tool as its LEAP child: the running executable, or the <c>dotnet</c> host and the assembly under it. Absolute paths: the viewer changes directory before it starts a child.</summary>
        public static string[] ToolCommand()
        {
            string process = Environment.ProcessPath ?? "halcyon-wire";
            string host = Path.GetFileNameWithoutExtension(process);
            if (string.Equals(host, "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                string assembly = typeof(ViewerLaunch).Assembly.Location;
                return new[] { Path.GetFullPath(process), Path.GetFullPath(assembly) };
            }

            return new[] { Path.GetFullPath(process) };
        }

        /// <summary>The viewer's arguments (not its program): the port, the scenario's allow-listed settings, <c>--purge</c> for a cold cache, <c>--grid</c> (a grid-label file id) for an unattended run, and <c>--leap</c>. Never a login.</summary>
        public static IReadOnlyList<string> Arguments(ViewerLaunchOptions options)
        {
            ArgumentNullException.ThrowIfNull(options);
            if (options.Port < 1 || options.Port > 65535)
                throw new InvalidOperationException("The connection port is 1 to 65535.");
            if (string.IsNullOrEmpty(options.Directory) || options.Tool == null || options.Tool.Count == 0)
                throw new InvalidOperationException("A results directory and the tool's own command are needed.");

            List<string> args = new List<string>();
            if (options.Unattended)
            {
                // The viewer is started to its login screen and the owner logs in. Nothing here can log in: the grid the screen shows first is the one the grid-label file names for the label, which the viewer's own check then confirms
                // once the owner is in the world. A grid id that is not one the file maps to exactly the label is never passed on (it is free text to the viewer, which looks an unknown name up as a DNS name).
                string refusal = GridGuard.RefuseViewerGrid(options.GridLabel, options.ViewerGridName, options.Labels);
                if (refusal != null)
                    throw new InvalidOperationException(refusal);
                args.Add("--grid");
                args.Add(options.ViewerGridName);
            }

            if (options.Scenario != null && options.Scenario.Cache == "cold")
                args.Add("--purge");
            args.Add("--set");
            args.Add("ConnectionPortEnabled");
            args.Add("1");
            args.Add("--set");
            args.Add("ConnectionPort");
            args.Add(options.Port.ToString(CultureInfo.InvariantCulture));
            if (options.Scenario != null)
            {
                foreach (KeyValuePair<string, string> setting in options.Scenario.ViewerSettings.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    // A second lock behind the scenario validator: only the allow-listed settings and values ever reach the viewer's command line.
                    if (!ScenarioKit.AllowedViewerSettings.TryGetValue(setting.Key, out string[] values) || Array.IndexOf(values, setting.Value) < 0)
                        throw new InvalidOperationException("A scenario's viewer setting is not on the allow-list (AlwaysRun, 0 or 1).");
                    args.Add("--set");
                    args.Add(setting.Key);
                    args.Add(setting.Value);
                }
            }

            List<string> driver = new List<string>(options.Tool) { "drive", options.Unattended ? "--unattended" : "--attended", "--dir", options.Directory };
            if (options.Scenario != null)
            {
                driver.Add("--scenario");
                driver.Add(options.Scenario.Name);
            }

            if (options.Unattended)
            {
                driver.Add("--grid");
                driver.Add(options.GridLabel);
            }

            if (options.GridLabelsPath != null)
            {
                driver.Add("--grid-labels");
                driver.Add(options.GridLabelsPath);
            }

            args.Add("--leap");
            args.Add(string.Join(" ", driver.Select(LeapWord)));
            return args;
        }

        /// <summary>One word of a <c>--leap</c> string as the viewer's tokeniser reads it: plain, or in double quotes with a backslash before a quote or a backslash. A control character cannot be quoted and is refused.</summary>
        private static string LeapWord(string word)
        {
            if (string.IsNullOrEmpty(word) || word.Any(c => c < 0x20 || c == 0x7F))
                throw new InvalidOperationException("A word of the viewer's command line is empty or holds a control character.");
            if (Plain.IsMatch(word))
                return word;
            StringBuilder b = new StringBuilder("\"");
            foreach (char c in word)
            {
                if (c == '"' || c == '\\')
                    b.Append('\\');
                b.Append(c);
            }

            return b.Append('"').ToString();
        }

        /// <summary>The command as one line for a POSIX shell: every word in single quotes unless it is plain.</summary>
        public static string ShellLine(string program, IEnumerable<string> arguments)
        {
            return string.Join(" ", new[] { program }.Concat(arguments).Select(ShellWord));
        }

        private static string ShellWord(string word)
        {
            if (word.Any(c => c < 0x20 || c == 0x7F))
                throw new InvalidOperationException("A word of the command line holds a control character.");
            if (ShellPlain.IsMatch(word))
                return word;
            return "'" + word.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
        }
    }
}

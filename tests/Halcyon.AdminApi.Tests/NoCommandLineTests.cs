using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// ADR 0037 decision 1: a typed route calls the service or module method directly, never a console command. There is no passthrough any more (brief 43 stage 5: the remote console is removed), so no
    /// file that serves a route (found by a rule, see <c>RouteFiles</c>) may run a command line: no exception is made. A route file that does not also own console commands may not name the console at all.
    /// </summary>
    [TestFixture]
    public sealed class NoCommandLineTests
    {
        private static string Root()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("The repository root was not found.");
        }

        private static readonly Regex RouteVocabulary = new Regex(@"Halcyon\.AdminApi|\bRequireScope\b|\bRequireAnyScope\b|\bAdminApiRouteGroup\b", RegexOptions.Compiled);

        /// <summary>A line that runs a console command line: a call of <c>RunCommand</c> on a console, or the command table's resolver.</summary>
        private static readonly Regex RunsACommandLine = new Regex(@"\.RunCommand\(|\bCommands\.Resolve\(", RegexOptions.Compiled);

        /// <summary>
        /// The files that also own console commands, so that they may name <c>MainConsole</c> and <c>Commands.</c> (registering a command is not running one); they are held to the narrower rule
        /// (no call that runs a command line). Every other route file is held to the wider one.
        /// </summary>
        private static readonly string[] OwnConsoleCommands =
        {
            "src/Halcyon.UserServer/Main.cs",                    // sets MainConsole.Instance and runs its start-up command file
            "src/Halcyon.UserServer/UserServerCommandModule.cs", // registers the user server's commands
            "src/Halcyon.GridServer/GridServerBase.cs",          // the grid server's console
            "src/Halcyon/HalcyonBase.cs",                        // the simulator's console and CloseRegion
        };

        /// <summary>
        /// Every file that registers or serves an admin API route, found by a rule and not by a list (review 4 of brief 43 stage 5: a hand-kept list had missed
        /// <c>SimulatorDiagnosticsRoutes</c>, <c>AdminApiStartup</c> and the route lambdas of the user server and the grid server): all of <c>src/Halcyon.AdminApi</c>, and any other file under
        /// <c>src</c> that names the library (<c>Halcyon.AdminApi</c>) or its route vocabulary (<c>RequireScope</c>, <c>RequireAnyScope</c>, <c>AdminApiRouteGroup</c>).
        /// </summary>
        private static string[] RouteFiles(string root)
        {
            string src = Path.Combine(root, "src");
            string library = Path.Combine(src, "Halcyon.AdminApi") + Path.DirectorySeparatorChar;
            string objDir = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
            return Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(objDir))
                .Where(f => f.StartsWith(library, StringComparison.Ordinal) || RouteVocabulary.IsMatch(File.ReadAllText(f)))
                .ToArray();
        }

        private static string Relative(string root, string file)
        {
            return Path.GetRelativePath(root, file).Replace('\\', '/');
        }

        private static IEnumerable<(string File, int Line, string Text)> CodeLines(string root, string file)
        {
            return File.ReadAllLines(file)
                .Select((line, i) => (File: Relative(root, file), Line: i + 1, Text: line))
                .Where(l => !l.Text.TrimStart().StartsWith("//"));
        }

        [Test]
        public void TheRouteFilesAreFoundByARuleAndIncludeTheOnesAHandKeptListMissed()
        {
            string root = Root();
            string[] names = RouteFiles(root).Select(f => Relative(root, f)).ToArray();

            Assert.That(names.Length, Is.GreaterThan(30));
            Assert.That(names, Does.Contain("src/Halcyon/Startup/SimulatorDiagnosticsRoutes.cs"));
            Assert.That(names, Does.Contain("src/Halcyon/Startup/AdminApiStartup.cs"));
            Assert.That(names, Does.Contain("src/Halcyon/Startup/SimulatorContentRoutes.cs"));
            Assert.That(names, Does.Contain("src/Halcyon.UserServer/Main.cs"));
            Assert.That(names, Does.Contain("src/Halcyon.GridServer/GridServerBase.cs"));
            Assert.That(OwnConsoleCommands, Is.SubsetOf(names), "every exception names a route file, so a stale entry fails here");
        }

        [Test]
        public void NoTypedRouteRunsACommandLine()
        {
            string root = Root();

            string[] found = RouteFiles(root)
                .SelectMany(f => CodeLines(root, f))
                .Where(l => RunsACommandLine.IsMatch(l.Text))
                .Select(l => l.File + ":" + l.Line + " " + l.Text.Trim())
                .ToArray();

            Assert.That(found, Is.Empty, "a typed route must call the method, not a console command");
        }

        [Test]
        public void ARouteFileThatOwnsNoConsoleCommandsDoesNotTouchTheConsoleAtAll()
        {
            string root = Root();

            string[] found = RouteFiles(root)
                .Where(f => !OwnConsoleCommands.Contains(Relative(root, f)))
                .SelectMany(f => CodeLines(root, f))
                .Where(l => l.Text.Contains("RunCommand") || l.Text.Contains("MainConsole") || l.Text.Contains("Commands."))
                .Select(l => l.File + ":" + l.Line + " " + l.Text.Trim())
                .ToArray();

            Assert.That(found, Is.Empty, "a typed route must call the method, not a console command");
        }
    }
}

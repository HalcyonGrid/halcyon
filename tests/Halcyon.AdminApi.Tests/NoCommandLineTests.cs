using System;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// ADR 0037 decision 1: a typed route calls the service or module method directly, never a console command. The passthrough (<c>Consoles/</c>) is the only place in the API that
    /// runs a command line; nothing else in the library, and none of the simulator's route groups, may name the console's way of running one.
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

        [Test]
        public void NoTypedRouteRunsACommandLine()
        {
            string root = Root();
            string[] files = Directory.GetFiles(Path.Combine(root, "src", "Halcyon.AdminApi"), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Replace('\\', '/').Contains("/Consoles/"))
                .Concat(new[] { "SimulatorOperationRoutes.cs", "SimulatorSessionRoutes.cs", "SimulatorModerationRoutes.cs", "SimulatorLifecycleRoutes.cs", "SimulatorContentRoutes.cs", "RegionLifecycle.cs" }.Select(f => Path.Combine(root, "src", "Halcyon", "Startup", f)))
                .ToArray();
            Assert.That(files.Length, Is.GreaterThan(30));

            string[] found = files
                .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: Path.GetRelativePath(root, f), Line: i + 1, Text: line)))
                .Where(l => !l.Text.TrimStart().StartsWith("///") && !l.Text.TrimStart().StartsWith("//"))
                .Where(l => l.Text.Contains("RunCommand") || l.Text.Contains("MainConsole") || l.Text.Contains("Commands."))
                .Select(l => l.File + ":" + l.Line + " " + l.Text.Trim())
                .ToArray();

            Assert.That(found, Is.Empty, "a typed route must call the method, not a console command");
        }
    }
}

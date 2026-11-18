using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Halcyon.Simulator.Tests.Metrics;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The log4net files the repository ships (every <c>app.config</c> and <c>deploy/docker/log4net.*.config</c>) name appender
    /// types by string, which no compiler checks. ADR 0039 renamed the console appender; a file that still names the old type
    /// would start a process with no console output, so every appender type in them must resolve.
    /// </summary>
    [TestFixture]
    public class LoggingConfigTypesTests
    {
        private static IEnumerable<string> LoggingConfigs()
        {
            string root = MetricsCatalog.RepositoryRoot();
            string[] skip = { "artifacts", "obj", "bin", ".git", ".claude", "node_modules" };   // .claude holds other sessions' worktrees: their copies are not the repository

            foreach (string file in Directory.EnumerateFiles(root, "*.config", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(root, file);
                if (relative.Split(Path.DirectorySeparatorChar).Any(part => skip.Contains(part)))
                    continue;

                string name = Path.GetFileName(file);
                if (name == "app.config" || name.StartsWith("log4net.", StringComparison.Ordinal))
                    yield return file;
            }
        }

        private static Type Resolve(string typeName)
        {
            // "Namespace.Type, Assembly" is how Halcyon's own appender is named; log4net's own types are written without an assembly.
            Type type = typeName.Contains(',') ? Type.GetType(typeName) : null;
            return type ?? typeof(log4net.ILog).Assembly.GetType(typeName.Split(',')[0].Trim());
        }

        [Test]
        public void EveryAppenderTypeInTheShippedLoggingConfigsResolves()
        {
            string[] files = LoggingConfigs().ToArray();
            Assert.That(files, Is.Not.Empty);

            List<string> unresolved = new List<string>();
            foreach (string file in files)
            {
                foreach (XElement appender in XDocument.Load(file).Descendants("appender"))
                {
                    string typeName = (string)appender.Attribute("type");
                    if (typeName != null && Resolve(typeName) == null)
                        unresolved.Add(Path.GetFileName(Path.GetDirectoryName(file)) + "/" + Path.GetFileName(file) + ": " + typeName);
                }
            }

            Assert.That(unresolved, Is.Empty, "an appender type that no longer exists (renamed?): log4net would start with no output");
        }

        [Test]
        public void TheConsoleAppenderIsNamedAnsiConsoleAppender()
        {
            Type type = Type.GetType("Halcyon.Framework.Console.AnsiConsoleAppender, Halcyon.Framework");
            Assert.That(type, Is.Not.Null);
            Assert.That(typeof(log4net.Appender.IAppender).IsAssignableFrom(type), Is.True);

            string halcyonConfig = LoggingConfigs().First(f => Path.GetFileName(f) == "log4net.halcyon.config");
            Assert.That(File.ReadAllText(halcyonConfig), Does.Contain("Halcyon.Framework.Console.AnsiConsoleAppender, Halcyon.Framework"));
        }
    }
}

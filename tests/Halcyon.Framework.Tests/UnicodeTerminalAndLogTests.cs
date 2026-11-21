using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Halcyon.Framework;
using Halcyon.Simulator.Tests.Metrics;
using Halcyon.Testing;
using log4net;
using log4net.Appender;
using log4net.Config;
using log4net.Core;
using log4net.Layout;
using log4net.Repository;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The terminal and the log files (handoff brief 62 item 4, <c>docs/unicode.md</c>): what a process prints and reads at a terminal is UTF-8 whatever the locale says, the log files are BOM-less UTF-8, and a log line
    /// never breaks on a character (a lone surrogate is a replacement character, not an exception that loses the line).
    /// </summary>
    [TestFixture]
    public class UnicodeTerminalAndLogTests
    {
        [Test]
        public void TheConsoleIsSetToUtf8WithoutAByteOrderMark()
        {
            Encoding outputBefore = System.Console.OutputEncoding;
            Encoding inputBefore = System.Console.InputEncoding;
            try
            {
                System.Console.OutputEncoding = Encoding.Latin1;
                System.Console.InputEncoding = Encoding.Latin1;
                ConsoleText.UseUtf8();

                Assert.That(System.Console.OutputEncoding.CodePage, Is.EqualTo(65001));
                Assert.That(System.Console.OutputEncoding.GetPreamble(), Is.Empty);
                Assert.That(System.Console.InputEncoding.CodePage, Is.EqualTo(65001));
            }
            finally
            {
                // both are process-wide and the setters can disturb a test runner's captured console: put both back
                System.Console.OutputEncoding = outputBefore;
                System.Console.InputEncoding = inputBefore;
            }
        }

        /// <summary>
        /// log4net writes a UTF-8 byte order mark at the start of every file it opens when the appender is given an <c>&lt;encoding value="utf-8" /&gt;</c> (its UTF8Encoding has the preamble on),
        /// and a mark on line 1 breaks the line-anchored filters operators run on a log. Without the element the file is BOM-less UTF-8 on .NET already, so no appender says it
        /// (measured with log4net 3.6.0, handoff brief 62 review).
        /// </summary>
        [Test]
        public void NoFileAppenderSetsAnEncodingBecauseThatWritesAByteOrderMark()
        {
            string[] configs = AppConfigsWithAFileAppender();
            foreach (string config in configs)
                Assert.That(File.ReadAllText(config), Does.Not.Match(@"<encoding\b"), config + ": an <encoding> element on a log4net appender puts a byte order mark at the start of the log file");

            Assert.That(configs.Length, Is.GreaterThanOrEqualTo(5), "the simulator, the three grid servers and Aperture");
        }

        /// <summary>
        /// The real path: the process's own <c>app.config</c> element and its own file appender, configured by <c>XmlConfigurator</c> as the process does (only the file's place and the size at which it rolls are changed),
        /// written to until it rolls. No file starts with EF BB BF, every one is UTF-8, and an e with an acute accent is C3 A9.
        /// </summary>
        [TestCase("Halcyon")]
        [TestCase("Halcyon.UserServer")]
        [TestCase("Halcyon.GridServer")]
        [TestCase("Halcyon.MessagingServer")]
        [TestCase("Halcyon.Aperture")]
        public void TheLogFileAProcessConfiguresIsBomlessUtf8AndKeepsTheCorpus(string project)
        {
            string config = Path.Combine(MetricsCatalog.RepositoryRoot(), "src", project, "app.config");
            string directory = Path.Combine(Path.GetTempPath(), "halcyon-log-config-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            XmlDocument document = new XmlDocument();
            document.Load(config);
            XmlElement log4net = (XmlElement)document.SelectSingleNode("/configuration/log4net");
            XmlElement fileAppender = (XmlElement)log4net.SelectSingleNode("appender[@type='log4net.Appender.RollingFileAppender']");
            XmlElement file = (XmlElement)fileAppender.SelectSingleNode("file");
            string logFile = Path.Combine(directory, Path.GetFileName(file.GetAttribute("value")));
            file.SetAttribute("value", logFile);
            ((XmlElement)fileAppender.SelectSingleNode("maximumFileSize")).SetAttribute("value", "2KB");
            // the console appenders print every line: leave only the file
            foreach (XmlElement other in log4net.SelectNodes("appender[@type!='log4net.Appender.RollingFileAppender']").Cast<XmlElement>().ToList())
                log4net.RemoveChild(other);
            foreach (XmlElement reference in log4net.SelectNodes("root/appender-ref[@ref!='RollingFileAppender']").Cast<XmlElement>().ToList())
                reference.ParentNode.RemoveChild(reference);

            // a file from an earlier run: a rolling style of "Once" rolls it when the appender starts, so the new file is a new one too
            File.WriteAllText(logFile, "left from before\n", new UTF8Encoding(false));

            string repositoryName = "halcyon-unicode-log-" + Guid.NewGuid().ToString("N");
            ILoggerRepository repository = LogManager.CreateRepository(repositoryName);
            try
            {
                XmlConfigurator.Configure(repository, log4net);
                ILog log = LogManager.GetLogger(repositoryName, "unicode");
                for (int round = 0; round < 3; round++)
                    foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
                        log.Info(entry.Text);
                log.Info("café");
                repository.Shutdown();

                string[] files = Directory.GetFiles(directory);
                Assert.That(files.Length, Is.GreaterThanOrEqualTo(1));
                foreach (string written in files)
                {
                    byte[] bytes = File.ReadAllBytes(written);
                    if (bytes.Length >= 3)
                        Assert.That(bytes.Take(3).ToArray(), Is.Not.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }), written + " starts with a byte order mark");
                    Assert.That(() => new UTF8Encoding(false, true).GetString(bytes), Throws.Nothing, written + " is valid UTF-8");
                }

                byte[] current = File.ReadAllBytes(logFile);
                Assert.That(current.Length, Is.GreaterThan(0));
                Assert.That(current.AsSpan().IndexOf(new byte[] { 0x63, 0x61, 0x66, 0xC3, 0xA9 }), Is.GreaterThanOrEqualTo(0), "an e with an acute accent is C3 A9 (UTF-8), not E9 or a question mark");
            }
            finally
            {
                repository.Shutdown();
                Directory.Delete(directory, true);
            }
        }

        [Test]
        public void ALogFileHoldsTheCorpusAsUtf8AndALoneSurrogateDoesNotLoseTheLine()
        {
            // a file appender with no encoding set: what the process configurations say, and the .NET default
            string path = Path.Combine(Path.GetTempPath(), "halcyon-unicode-log-" + Guid.NewGuid().ToString("N") + ".log");
            FileAppender appender = new FileAppender
            {
                File = path,
                AppendToFile = false,
                Layout = new PatternLayout("%message%newline"),
                LockingModel = new FileAppender.MinimalLock(),
            };
            appender.ActivateOptions();

            try
            {
                foreach (UnicodeCorpus.Entry entry in UnicodeCorpus.All)
                    appender.DoAppend(new LoggingEvent(new LoggingEventData { Message = entry.Text, Level = Level.Info, LoggerName = "t", TimeStampUtc = DateTime.UtcNow }));
                appender.DoAppend(new LoggingEvent(new LoggingEventData { Message = "lone \uD83D half", Level = Level.Info, LoggerName = "t", TimeStampUtc = DateTime.UtcNow }));
                appender.DoAppend(new LoggingEvent(new LoggingEventData { Message = "after", Level = Level.Info, LoggerName = "t", TimeStampUtc = DateTime.UtcNow }));
                appender.Close();

                byte[] bytes = File.ReadAllBytes(path);
                Assert.That(bytes.Take(3).ToArray(), Is.Not.EqualTo(new byte[] { 0xEF, 0xBB, 0xBF }), "no byte order mark");

                string[] lines = File.ReadAllLines(path, new UTF8Encoding(false, true));
                Assert.That(lines.Take(UnicodeCorpus.All.Count), Is.EqualTo(UnicodeCorpus.All.Select(e => e.Text)));
                Assert.That(lines[UnicodeCorpus.All.Count], Does.StartWith("lone ").And.EndWith(" half"), "the line is written, with a replacement character for the half");
                Assert.That(lines[UnicodeCorpus.All.Count + 1], Is.EqualTo("after"));
            }
            finally
            {
                appender.Close();
                File.Delete(path);
            }
        }

        private static string[] AppConfigsWithAFileAppender()
        {
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "src");
            return Directory.EnumerateFiles(root, "app.config", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                .Where(f => Regex.IsMatch(File.ReadAllText(f), @"log4net\.Appender\.(Rolling)?FileAppender"))
                .ToArray();
        }
    }
}

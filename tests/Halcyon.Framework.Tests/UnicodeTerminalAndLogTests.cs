using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Halcyon.Framework;
using Halcyon.Simulator.Tests.Metrics;
using Halcyon.Testing;
using log4net.Appender;
using log4net.Core;
using log4net.Layout;
using NUnit.Framework;

namespace Halcyon.Framework.Tests
{
    /// <summary>
    /// The terminal and the log files (handoff brief 62 item 4, <c>docs/unicode.md</c>): what a process prints and reads at a terminal is UTF-8 whatever the locale says, the log files are UTF-8, and a log line
    /// never breaks on a character (a lone surrogate is a replacement character, not an exception that loses the line).
    /// </summary>
    [TestFixture]
    public class UnicodeTerminalAndLogTests
    {
        [Test]
        public void TheConsoleIsSetToUtf8WithoutAByteOrderMark()
        {
            Encoding before = System.Console.OutputEncoding;
            try
            {
                System.Console.OutputEncoding = Encoding.Latin1;
                ConsoleText.UseUtf8();

                Assert.That(System.Console.OutputEncoding.CodePage, Is.EqualTo(65001));
                Assert.That(System.Console.OutputEncoding.GetPreamble(), Is.Empty);
                Assert.That(System.Console.InputEncoding.CodePage, Is.EqualTo(65001));
            }
            finally
            {
                System.Console.OutputEncoding = before;
            }
        }

        [Test]
        public void EveryProcessThatWritesALogFileSaysItIsUtf8()
        {
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "src");
            string[] configs = Directory.EnumerateFiles(root, "app.config", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)).ToArray();

            int withFile = 0;
            foreach (string config in configs)
            {
                string text = File.ReadAllText(config);
                foreach (Match appender in Regex.Matches(text, @"<appender [^>]*type=""log4net\.Appender\.(Rolling)?FileAppender""[^>]*>(.*?)</appender>", RegexOptions.Singleline))
                {
                    withFile++;
                    Assert.That(appender.Groups[2].Value, Does.Match(@"<encoding value=""utf-8""\s*/>"), config + ": a file appender with no encoding takes the platform's default");
                }
            }

            Assert.That(withFile, Is.GreaterThanOrEqualTo(5), "the simulator, the three grid servers and Aperture");
        }

        [Test]
        public void ALogFileHoldsTheCorpusAsUtf8AndALoneSurrogateDoesNotLoseTheLine()
        {
            string path = Path.Combine(Path.GetTempPath(), "halcyon-unicode-log-" + Guid.NewGuid().ToString("N") + ".log");
            FileAppender appender = new FileAppender
            {
                File = path,
                AppendToFile = false,
                Encoding = new UTF8Encoding(false),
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
    }
}

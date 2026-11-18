using System;
using Halcyon.Framework.Console;
using log4net.Core;
using log4net.Layout;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>
    /// What a process has for its log, built by hand: the console appender (the one the processes' log4net configuration names "Console"), attached to a real console as
    /// <c>BaseHalcyonServer</c> attaches it, so a line logged here goes to the terminal side and to the log stream's tap, and what a command writes to the console goes only to the console.
    /// </summary>
    internal sealed class LogHarness : IDisposable
    {
        public readonly CommandConsole Console = new CommandConsole("Test");
        public readonly AnsiConsoleAppender Appender;

        public LogHarness(Level threshold = null)
        {
            Appender = new AnsiConsoleAppender
            {
                Name = "Console",
                Layout = new PatternLayout("%-5level %logger - %message%newline"),
                Threshold = threshold ?? Level.All,
                Console = Console,
            };
            Appender.ActivateOptions();
        }

        /// <summary>Logs a line the way a logger of the process does: through the appender, subject to its threshold.</summary>
        public void Log(Level level, string message, Exception exception = null)
        {
            Appender.DoAppend(new LoggingEvent(typeof(LogHarness), log4net.LogManager.GetRepository(typeof(LogHarness).Assembly), "Test.Logger", level, message, exception));
        }

        public void Info(string message)
        {
            Log(Level.Info, message);
        }

        public void Dispose()
        {
            Appender.Close();
        }
    }
}

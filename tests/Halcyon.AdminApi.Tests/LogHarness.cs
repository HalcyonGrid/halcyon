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

        private log4net.Repository.Hierarchy.Hierarchy m_attached;
        private Level m_rootLevel;

        /// <summary>
        /// Makes this the appender of the admin API's real loggers too (the root of the library's repository, at INFO as the container configuration has it), so a line the library logs
        /// itself (the audit line) goes through this appender's threshold exactly as it does in a process.
        /// </summary>
        public void AttachToRepository()
        {
            m_attached = (log4net.Repository.Hierarchy.Hierarchy)log4net.LogManager.GetRepository(typeof(AdminApiServer).Assembly);
            m_rootLevel = m_attached.Root.Level;
            m_attached.Root.Level = Level.Info;
            m_attached.Root.AddAppender(Appender);
            m_attached.Configured = true;
        }

        public void Dispose()
        {
            if (m_attached != null)
            {
                m_attached.Root.RemoveAppender(Appender);
                m_attached.Root.Level = m_rootLevel;
                m_attached = null;
            }
            Appender.Close();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using log4net;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;

namespace Halcyon.ServiceHost.Tests.Contract
{
    /// <summary>
    /// Collects what the process logs while it is alive, so a test can assert what is in the log and, more to the point, what is
    /// not: a token, a connection string, a request path, the text of an exception. Rendered messages and exception text are both
    /// searched by <see cref="Text"/>, because a logger that is handed an exception writes its message.
    /// </summary>
    public sealed class LogCapture : IDisposable
    {
        private readonly MemoryAppender m_appender = new MemoryAppender();
        private readonly Hierarchy m_hierarchy;
        private readonly Level m_level;
        private readonly bool m_configured;

        public LogCapture()
        {
            m_hierarchy = (Hierarchy)LogManager.GetRepository(typeof(TokenGuard).Assembly);
            m_level = m_hierarchy.Root.Level;
            m_configured = m_hierarchy.Configured;

            m_appender.ActivateOptions();
            m_hierarchy.Root.AddAppender(m_appender);
            m_hierarchy.Root.Level = Level.All;
            m_hierarchy.Configured = true;
        }

        public IReadOnlyList<LoggingEvent> Events
        {
            get { return m_appender.GetEvents(); }
        }

        /// <summary>The events at one level, as rendered messages (and the exception, if there is one).</summary>
        public IReadOnlyList<string> Lines(Level level)
        {
            return Events.Where(e => e.Level == level).Select(Render).ToList();
        }

        /// <summary>Everything logged, as one string: every message and every exception, in full.</summary>
        public string Text()
        {
            return String.Join("\n", Events.Select(Render));
        }

        private static string Render(LoggingEvent e)
        {
            string exception = e.GetExceptionString();
            return e.RenderedMessage + (String.IsNullOrEmpty(exception) ? String.Empty : "\n" + exception);
        }

        public void Dispose()
        {
            m_hierarchy.Root.RemoveAppender(m_appender);
            m_hierarchy.Root.Level = m_level;
            m_hierarchy.Configured = m_configured;
            m_appender.Close();
        }
    }
}

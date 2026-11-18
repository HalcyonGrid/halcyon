using System;
using System.Collections.Generic;
using System.Linq;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;

namespace Halcyon.Framework.Tests.Health
{
    /// <summary>
    /// Collects what Halcyon.Framework logs at or above a level, so a test can assert on log lines
    /// without a log file.
    /// </summary>
    internal sealed class LogCapture : IDisposable
    {
        private readonly Hierarchy m_repository;
        private readonly MemoryAppender m_appender = new MemoryAppender();
        private readonly Level m_previousLevel;

        public LogCapture(Level threshold)
        {
            m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(Halcyon.Framework.Util).Assembly);
            m_previousLevel = m_repository.Root.Level;
            m_appender.Threshold = threshold;
            m_appender.ActivateOptions();
            m_repository.Root.AddAppender(m_appender);
            m_repository.Root.Level = Level.All;
            m_repository.Configured = true;
        }

        public void Clear()
        {
            m_appender.Clear();
        }

        public IList<LoggingEvent> Events
        {
            get { return m_appender.GetEvents().ToList(); }
        }

        public void Dispose()
        {
            m_repository.Root.RemoveAppender(m_appender);
            m_repository.Root.Level = m_previousLevel;
        }
    }
}

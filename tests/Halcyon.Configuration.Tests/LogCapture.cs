using System;
using System.Collections.Generic;
using System.Linq;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;

namespace Halcyon.Configuration.Tests
{
    /// <summary>Collects what Halcyon.Configuration logs at or above a level.</summary>
    internal sealed class LogCapture : IDisposable
    {
        private readonly Hierarchy m_repository;
        private readonly MemoryAppender m_appender = new MemoryAppender();
        private readonly Level m_previousLevel;

        public LogCapture(Level threshold)
        {
            m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(IConfig).Assembly);
            m_previousLevel = m_repository.Root.Level;
            m_appender.Threshold = threshold;
            m_appender.ActivateOptions();
            m_repository.Root.AddAppender(m_appender);
            m_repository.Root.Level = Level.All;
            m_repository.Configured = true;
        }

        public IList<string> Messages
        {
            get { return m_appender.GetEvents().Select(e => e.RenderedMessage).ToList(); }
        }

        public void Dispose()
        {
            m_repository.Root.RemoveAppender(m_appender);
            m_repository.Root.Level = m_previousLevel;
        }
    }
}

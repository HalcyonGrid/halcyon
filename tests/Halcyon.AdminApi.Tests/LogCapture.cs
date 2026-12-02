using System;
using System.Collections.Generic;
using System.Linq;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;

namespace Halcyon.AdminApi.Tests
{
    /// <summary>Collects everything the admin API logs, at every level, with each exception's full text.</summary>
    internal sealed class LogCapture : IDisposable
    {
        private readonly Hierarchy m_repository;
        private readonly MemoryAppender m_appender = new MemoryAppender();
        private readonly Level m_previousLevel;

        public LogCapture()
        {
            m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(AdminApiServer).Assembly);
            m_previousLevel = m_repository.Root.Level;
            m_appender.Threshold = Level.All;
            m_appender.ActivateOptions();
            m_repository.Root.AddAppender(m_appender);
            m_repository.Root.Level = Level.All;
            m_repository.Configured = true;
        }

        /// <summary>Every message and every exception's <see cref="Exception.ToString"/>, in order.</summary>
        public IList<string> Lines
        {
            get
            {
                return m_appender.GetEvents()
                    .SelectMany(e => e.ExceptionObject == null ? new[] { e.RenderedMessage } : new[] { e.RenderedMessage, e.ExceptionObject.ToString() })
                    .ToList();
            }
        }

        public void Dispose()
        {
            m_repository.Root.RemoveAppender(m_appender);
            m_repository.Root.Level = m_previousLevel;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;

namespace Halcyon.UserServer.Tests
{
    /// <summary>
    /// Collects everything the user server and the shared store log, at every level, with each exception's full text. Each assembly
    /// has a log4net repository of its own, so the appender goes on all of them.
    /// </summary>
    internal sealed class LogCapture : IDisposable
    {
        private readonly List<(Hierarchy Repository, Level Previous)> m_repositories = new List<(Hierarchy, Level)>();
        private readonly MemoryAppender m_appender = new MemoryAppender();

        public LogCapture()
        {
            m_appender.Threshold = Level.All;
            m_appender.ActivateOptions();
            foreach (System.Reflection.Assembly assembly in new[]
            {
                typeof(Halcyon.Grid.UserServer.Modules.MessageServerRegistry).Assembly,
                typeof(Halcyon.SharedStore.SharedStoreConnection).Assembly,
                typeof(Halcyon.Framework.Util).Assembly,
            })
            {
                Hierarchy repository = (Hierarchy)log4net.LogManager.GetRepository(assembly);
                if (m_repositories.Any(r => r.Repository == repository))
                    continue;
                m_repositories.Add((repository, repository.Root.Level));
                repository.Root.AddAppender(m_appender);
                repository.Root.Level = Level.All;
                repository.Configured = true;
            }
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

        /// <summary>The messages logged at warning or above.</summary>
        public IList<string> Warnings
        {
            get { return m_appender.GetEvents().Where(e => e.Level >= Level.Warn).Select(e => e.RenderedMessage).ToList(); }
        }

        /// <summary>The messages logged at information.</summary>
        public IList<string> Infos
        {
            get { return m_appender.GetEvents().Where(e => e.Level == Level.Info).Select(e => e.RenderedMessage).ToList(); }
        }

        public string All
        {
            get { return String.Join("\n", Lines); }
        }

        public void Dispose()
        {
            foreach ((Hierarchy repository, Level previous) in m_repositories)
            {
                repository.Root.RemoveAppender(m_appender);
                repository.Root.Level = previous;
            }
        }
    }
}

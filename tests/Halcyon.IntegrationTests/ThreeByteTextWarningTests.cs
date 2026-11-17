using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Database;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;
using OpenSim.Data.MySQL;

namespace Halcyon.IntegrationTests
{
    /// <summary>
    /// Decision 11 of brief 42: nothing refuses to start on a database whose resident text is still three bytes a character, but the
    /// user data store says so once, at Warn, naming the command that fixes it, and never says it for a converted database.
    /// </summary>
    [TestFixture]
    public class ThreeByteTextWarningTests
    {
        private sealed class LogCapture : IDisposable
        {
            private readonly Hierarchy m_repository;
            private readonly MemoryAppender m_appender = new MemoryAppender();
            private readonly Level m_previous;

            public LogCapture()
            {
                m_repository = (Hierarchy)log4net.LogManager.GetRepository(typeof(MySQLUserData).Assembly);
                m_previous = m_repository.Root.Level;
                m_appender.ActivateOptions();
                m_repository.Root.AddAppender(m_appender);
                m_repository.Root.Level = Level.All;
                m_repository.Configured = true;
            }

            public List<LoggingEvent> Events { get { return m_appender.GetEvents().ToList(); } }

            public void Dispose()
            {
                m_repository.Root.RemoveAppender(m_appender);
                m_repository.Root.Level = m_previous;
            }
        }

        [Test]
        public void AnUnconvertedDatabaseGetsOneWarningNamingTheCommandAndStillStarts()
        {
            string frozen = FrozenSchemas.Create(SchemaKind.Core);
            try
            {
                using (LogCapture log = new LogCapture())
                {
                    MySQLUserData users = new MySQLUserData();
                    Assert.DoesNotThrow(() => users.Initialize(FrozenSchemas.ConnectionString(frozen)));

                    var warnings = log.Events.Where(e => e.Level == Level.Warn && e.RenderedMessage.Contains("three bytes")).ToList();
                    Assert.That(warnings, Has.Count.EqualTo(1));
                    Assert.That(warnings[0].RenderedMessage, Does.Contain("hc-database --upgrade --type core").And.Contain("--type both").And.Contain("--type rdb").And.Contain("docs/database.md"));
                }
            }
            finally
            {
                FrozenSchemas.Drop(frozen);
            }
        }

        [Test]
        public void AConvertedDatabaseGetsNoWarning()
        {
            using (LogCapture log = new LogCapture())
            {
                new MySQLUserData().Initialize(HalcyonDatabase.CoreConnectionString);

                Assert.That(log.Events.Where(e => e.RenderedMessage.Contains("three bytes")), Is.Empty);
            }
        }
    }
}

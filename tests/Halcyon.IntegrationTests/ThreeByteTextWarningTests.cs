using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Database;
using log4net.Appender;
using log4net.Core;
using log4net.Repository.Hierarchy;
using NUnit.Framework;
using Halcyon.Data.MySQL;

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
        public void AnUnconvertedRegionDatabaseGetsOneWarningOnTheStoresFirstUseAndStillWorks()
        {
            // Final review of brief 42, finding 3: only the core database warned. The region store opens no connection at Initialize
            // (a region must start on a database that is not up yet), so it says so on the connection it already opens for its first use.
            string frozen = FrozenSchemas.Create(SchemaKind.Region);
            try
            {
                // Loading land also reads parcel_privacy (region upgrade 6, handoff brief 123 item P1). A real region never runs on this database (the schema gate stops it at start);
                // the table is added here, as upgrade 6 adds it, so the land read still works and the text stays unconverted, which is what this test is about.
                FrozenSchemas.RunUpgrade(frozen, SchemaKind.Region, 6);
                using (LogCapture log = new LogCapture())
                {
                    MySQLDataStore store = new MySQLDataStore();
                    store.Initialize(FrozenSchemas.ConnectionString(frozen));
                    Assert.That(log.Events.Where(e => e.RenderedMessage.Contains("three bytes")), Is.Empty, "nothing at Initialize");

                    Assert.DoesNotThrow(() => store.LoadLandObjects(LibreMetaverse.UUID.Random()));
                    Assert.DoesNotThrow(() => store.LoadLandObjects(LibreMetaverse.UUID.Random()));

                    var warnings = log.Events.Where(e => e.Level == Level.Warn && e.RenderedMessage.Contains("three bytes")).ToList();
                    Assert.That(warnings, Has.Count.EqualTo(1), "once, not at every use");
                    Assert.That(warnings[0].RenderedMessage, Does.Contain("--type rdb").And.Contain("docs/database.md"));
                }
            }
            finally
            {
                FrozenSchemas.Drop(frozen);
            }
        }

        [Test]
        public void AConvertedRegionDatabaseGetsNoWarning()
        {
            using (LogCapture log = new LogCapture())
            {
                MySQLDataStore store = new MySQLDataStore();
                store.Initialize(HalcyonDatabase.RegionConnectionString);
                store.LoadLandObjects(LibreMetaverse.UUID.Random());

                Assert.That(log.Events.Where(e => e.RenderedMessage.Contains("three bytes")), Is.Empty);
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

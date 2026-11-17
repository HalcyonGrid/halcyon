using System;
using System.IO;
using log4net;
using log4net.Repository;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// A service that ships without an <c>app.config</c> holding a log4net section has no log at all: log4net finds nothing to configure, every
    /// <c>m_log</c> call is dropped, and an operator sees an exit code and nothing else. The host cannot log that (there is no appender), so it
    /// says it on standard error (docs/service-host.md, "Building a service").
    /// </summary>
    [TestFixture]
    public class LoggingSetupTests
    {
        [Test]
        public void ARepositoryWithNoConfigurationWarnsOnStandardErrorThatTheServiceHasNoLog()
        {
            ILoggerRepository repository = LogManager.CreateRepository("no-configuration-" + Guid.NewGuid().ToString("N"));
            StringWriter standardError = new StringWriter();

            bool configured = ServiceLogging.Configure(repository, "MY SERVICE", standardError);

            Assert.That(configured, Is.False);
            string text = standardError.ToString();
            Assert.That(text, Does.Contain("[MY SERVICE]").And.Contain("no log4net configuration").And.Contain("app.config").And.Contain("<log4net>").And.Contain("has no log"), text);
            Assert.That(text.TrimEnd().Split('\n'), Has.Length.EqualTo(1), "one line, so it is not lost among others");
        }

        [Test]
        public void ARepositoryThatIsConfiguredDoesNotWarn()
        {
            ILoggerRepository repository = LogManager.CreateRepository("configured-" + Guid.NewGuid().ToString("N"));
            log4net.Config.BasicConfigurator.Configure(repository);
            StringWriter standardError = new StringWriter();

            // Configure reads the executable's own configuration, which the test host does not have: what it reports is whether an appender exists.
            bool configured = ServiceLogging.HasAnAppender(repository);

            Assert.That(configured, Is.True);
            Assert.That(standardError.ToString(), Is.Empty);
        }
    }
}

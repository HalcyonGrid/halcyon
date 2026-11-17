using System;
using System.Collections;
using System.IO;
using Halcyon.Configuration;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>The service host's part of the metrics export (ADR 0038): the service's name, and a mistake in <c>[Metrics]</c> stopping start-up like any other setting.</summary>
    [TestFixture]
    public class MetricsTests
    {
        [Test]
        public void TheMetricsServiceNameDefaultsToHalcyonAndTheSectionInLowerCase()
        {
            Assert.That(TestService.Definition().MetricsServiceName, Is.EqualTo("halcyon-testservice"));
        }

        [Test]
        public void ADefinitionMayNameItsMetricsServiceItself()
        {
            ServiceDefinition<TestSettings> definition = new ServiceDefinition<TestSettings>(TestSettings.SectionName, "TEST SERVICE", "testservice.toml",
                source => new TestSettings(), (builder, settings) => { })
            {
                MetricsServiceName = "halcyon-something-else",
            };

            Assert.That(definition.MetricsServiceName, Is.EqualTo("halcyon-something-else"));
        }

        [Test]
        public void AMistakeInTheMetricsSettingsIsExitCodeOneAndAFatalLineThatNamesTheKeyAndNeverTheValue()
        {
            bool configured = false;
            ServiceDefinition<TestSettings> definition = new ServiceDefinition<TestSettings>(TestSettings.SectionName, "TEST SERVICE", "testservice.toml",
                source => new TestSettings(), (builder, settings) => configured = true);
            Hashtable environment = new Hashtable
            {
                { "HALCYON__METRICS__OTLP_ENDPOINT", "http://admin:hunter2@collector:4318" },
                { "HALCYON__METRICS__OTLP_PROTOCOL", "carrier-pigeon" },
            };

            using (LogCapture log = new LogCapture())
            {
                int exit = ServiceProgram.Run(new[] { "-config=" + Path.Combine(Path.GetTempPath(), "halcyon-no-such-" + Guid.NewGuid().ToString("N") + ".toml") }, definition,
                    new ServiceRunContext { Environment = environment, ConfigureLogging = false, HandleCrashes = false });

                Assert.That(exit, Is.EqualTo(1));
                Assert.That(configured, Is.False, "nothing is built when a setting is wrong");
                Assert.That(log.Lines(Level.Fatal), Has.Count.EqualTo(2), log.Text());
                Assert.That(log.Text(), Does.Contain("otlp_endpoint").And.Contain("otlp_protocol"));
                Assert.That(log.Text(), Does.Not.Contain("hunter2"));
                Assert.That(log.Text(), Does.Not.Contain("carrier-pigeon"));
            }
        }
    }
}

using System;
using System.Linq;
using Halcyon.Framework.Communications.Services;
using Halcyon.Simulator.Tests.Metrics;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Metrics
{
    /// <summary>
    /// The password check's counter (ADR 0052 point 4, AGENTS.md rule 14): one count per check, by an outcome from a fixed list, in the login meter. Never a name, an address, an id or a code; a word that is not on the list is counted
    /// as <c>unavailable</c>, the one outcome that says "no answer was given" (an outcome that is not one of the four is a fault of ours, not a resident's).
    /// </summary>
    [TestFixture]
    public class CredentialCheckMetricsTests
    {
        private MetricCollector<long> m_checks;

        [SetUp]
        public void Listen()
        {
            m_checks = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.credentials.checks");
        }

        [TearDown]
        public void StopListening()
        {
            m_checks.Dispose();
        }

        [Test]
        public void TheOutcomesAreTheFourTheDesignNames()
        {
            Assert.That(LoginMetrics.CredentialOutcomes, Is.EqualTo(new[] { "good", "second_factor", "refused", "unavailable" }));
        }

        [TestCase("good")]
        [TestCase("second_factor")]
        [TestCase("refused")]
        [TestCase("unavailable")]
        public void ACheckIsCountedUnderItsOutcomeAndNoOther(string outcome)
        {
            LoginMetrics.RecordCredentialCheck(outcome);

            CollectedMeasurement<long> count = m_checks.GetMeasurementSnapshot().Single();
            Assert.That(count.Value, Is.EqualTo(1));
            Assert.That(count.Tags.Keys, Is.EquivalentTo(new[] { "halcyon.outcome" }));
            Assert.That((string)count.Tags["halcyon.outcome"], Is.EqualTo(outcome));
        }

        [Test]
        public void AWordNotOnTheListIsCountedAsUnavailable()
        {
            LoginMetrics.RecordCredentialCheck("Alice Jones typed this");

            Assert.That((string)m_checks.GetMeasurementSnapshot().Single().Tags["halcyon.outcome"], Is.EqualTo("unavailable"));
        }

        [Test]
        public void TheInstrumentAndItsAttributesAreInTheCatalog()
        {
            LoginMetrics.RecordCredentialCheck("good");
            LoginMetrics.RecordCredentialCheck("refused");

            System.Collections.Generic.List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());
            Assert.That(catalog.Select(r => r.Instrument), Does.Contain("halcyon.credentials.checks"));
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.credentials.checks", m_checks.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys)), Is.Empty);
        }

        [Test]
        public void AFaultyListenerNeverFailsACheck()
        {
            using System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == LoginMetrics.MeterName)
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => throw new InvalidOperationException("a faulty listener"));
            listener.Start();

            Assert.DoesNotThrow(() => LoginMetrics.RecordCredentialCheck("good"));
        }
    }
}

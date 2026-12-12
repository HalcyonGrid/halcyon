using System;
using System.Linq;
using Halcyon.Framework.Communications.Services;
using Halcyon.Simulator.Tests.Metrics;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Metrics
{
    /// <summary>
    /// The password reset counter (ADR 0051 decision 18, AGENTS.md rule 14, brief 123 item C3 stage 1): one count per redeem, by an outcome from a fixed list, in the login meter. Never a name, an address, an id or a code; a word that
    /// is not on the list is counted as <c>error</c>.
    /// </summary>
    [TestFixture]
    public class PasswordResetMetricsTests
    {
        private MetricCollector<long> m_resets;

        [SetUp]
        public void Listen()
        {
            m_resets = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.passwordreset.attempts");
        }

        [TearDown]
        public void StopListening()
        {
            m_resets.Dispose();
        }

        [TestCase("reset")]
        [TestCase("refused")]
        [TestCase("bad_new_password")]
        [TestCase("busy")]
        [TestCase("unavailable")]
        [TestCase("bad_request")]
        [TestCase("error")]
        public void ARedeemIsCountedUnderItsOutcomeAndNoOther(string outcome)
        {
            LoginMetrics.RecordPasswordReset(outcome);

            CollectedMeasurement<long> count = m_resets.GetMeasurementSnapshot().Single();
            Assert.That(count.Value, Is.EqualTo(1));
            Assert.That(count.Tags.Keys, Is.EquivalentTo(new[] { "halcyon.outcome" }));
            Assert.That((string)count.Tags["halcyon.outcome"], Is.EqualTo(outcome));
        }

        [Test]
        public void AWordNotOnTheListIsCountedAsAnError()
        {
            LoginMetrics.RecordPasswordReset("Alice Jones typed this");

            Assert.That((string)m_resets.GetMeasurementSnapshot().Single().Tags["halcyon.outcome"], Is.EqualTo("error"));
        }

        [Test]
        public void TheAttributesAreInTheCatalog()
        {
            LoginMetrics.RecordPasswordReset("reset");
            LoginMetrics.RecordPasswordReset("refused");

            System.Collections.Generic.List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());
            Assert.That(catalog.Select(r => r.Instrument), Does.Contain("halcyon.passwordreset.attempts"));
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.passwordreset.attempts", m_resets.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys)), Is.Empty);
        }

        [Test]
        public void AFaultyListenerNeverFailsAReset()
        {
            using System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == LoginMetrics.MeterName)
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => throw new InvalidOperationException("a faulty listener"));
            listener.Start();

            Assert.DoesNotThrow(() => LoginMetrics.RecordPasswordReset("reset"));
        }
    }
}

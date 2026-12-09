using System;
using System.Linq;
using Halcyon.Framework.Communications.Services;
using Halcyon.Simulator.Tests.Metrics;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Metrics
{
    /// <summary>
    /// The sign-up counter (ADR 0051 decision 18, AGENTS.md rule 14, brief 123 item C1 stage 2): one count per attempt, by an outcome from a fixed list, in the login meter. Never a name, an address or an id; a word that is not on
    /// the list is counted as <c>error</c>.
    /// </summary>
    [TestFixture]
    public class SignUpMetricsTests
    {
        private MetricCollector<long> m_signUps;

        [SetUp]
        public void Listen()
        {
            m_signUps = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.signup.attempts");
        }

        [TearDown]
        public void StopListening()
        {
            m_signUps.Dispose();
        }

        [TestCase("created")]
        [TestCase("closed")]
        [TestCase("busy")]
        [TestCase("name_unavailable")]
        [TestCase("bad_name")]
        [TestCase("bad_password")]
        [TestCase("bad_code")]
        [TestCase("terms_required")]
        [TestCase("bad_request")]
        [TestCase("error")]
        public void AnAttemptIsCountedUnderItsOutcomeAndNoOther(string outcome)
        {
            LoginMetrics.RecordSignUp(outcome);

            CollectedMeasurement<long> count = m_signUps.GetMeasurementSnapshot().Single();
            Assert.That(count.Value, Is.EqualTo(1));
            Assert.That(count.Tags.Keys, Is.EquivalentTo(new[] { "halcyon.outcome" }));
            Assert.That((string)count.Tags["halcyon.outcome"], Is.EqualTo(outcome));
        }

        [TestCase("applied")]
        [TestCase("full")]
        [TestCase("waiting")]
        [TestCase("approved")]
        [TestCase("not_approved")]
        public void AnApplicationIsCountedUnderItsOutcomeAndNoOther(string outcome)
        {
            using MetricCollector<long> applications = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.signup.applications");

            LoginMetrics.RecordApplication(outcome);
            LoginMetrics.RecordApplication("Alice Jones typed this");

            System.Collections.Generic.IReadOnlyList<CollectedMeasurement<long>> counted = applications.GetMeasurementSnapshot();
            Assert.That(counted.Select(m => (string)m.Tags["halcyon.outcome"]), Is.EqualTo(new[] { outcome, "error" }), "a word not on the list is an error, never an attribute");
            Assert.That(counted.SelectMany(m => m.Tags.Keys).Distinct(), Is.EquivalentTo(new[] { "halcyon.outcome" }));
            System.Collections.Generic.List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());
            Assert.That(catalog.Select(r => r.Instrument), Does.Contain("halcyon.signup.applications"));
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.signup.applications", counted.SelectMany(m => m.Tags.Keys)), Is.Empty);
        }

        [Test]
        public void AWordNotOnTheListIsCountedAsAnError()
        {
            LoginMetrics.RecordSignUp("Alice Jones typed this");

            Assert.That((string)m_signUps.GetMeasurementSnapshot().Single().Tags["halcyon.outcome"], Is.EqualTo("error"));
        }

        [Test]
        public void TheAttributesAreInTheCatalog()
        {
            LoginMetrics.RecordSignUp("created");
            LoginMetrics.RecordSignUp("busy");

            System.Collections.Generic.List<CatalogRow> catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());
            Assert.That(catalog.Select(r => r.Instrument), Does.Contain("halcyon.signup.attempts"));
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.signup.attempts", m_signUps.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys)), Is.Empty);
        }

        [Test]
        public void AFaultyListenerNeverFailsASignUp()
        {
            using System.Diagnostics.Metrics.MeterListener listener = new System.Diagnostics.Metrics.MeterListener();
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == LoginMetrics.MeterName)
                    l.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, state) => throw new InvalidOperationException("a faulty listener"));
            listener.Start();

            Assert.DoesNotThrow(() => LoginMetrics.RecordSignUp("created"));
        }
    }
}

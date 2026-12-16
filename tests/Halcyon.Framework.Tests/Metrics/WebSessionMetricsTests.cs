using System.Linq;
using Halcyon.Framework.Communications.Services;
using Halcyon.Simulator.Tests.Metrics;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using NUnit.Framework;

namespace Halcyon.Framework.Tests.Metrics
{
    /// <summary>
    /// The browser-session counter (ADR 0051 decision 18, AGENTS.md rule 14, brief 123 item C4 stage 1): one count per call of the sign-in token and the session, by an outcome from a fixed list, in the login meter.
    /// Never an account, an address, a token or a session; a word that is not on the list is counted as <c>error</c>.
    /// </summary>
    [TestFixture]
    public class WebSessionMetricsTests
    {
        [TestCase("issued")]
        [TestCase("not_issued")]
        [TestCase("exchanged")]
        [TestCase("replayed")]
        [TestCase("refused")]
        [TestCase("checked")]
        [TestCase("no_session")]
        [TestCase("ended")]
        [TestCase("error")]
        [TestCase("page_signed_in")]
        [TestCase("page_refused")]
        public void ACallIsCountedUnderItsOutcomeAndNoOther(string outcome)
        {
            using MetricCollector<long> calls = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.websession.calls");

            LoginMetrics.RecordWebSession(outcome);
            LoginMetrics.RecordWebSession("token=abcdef typed by a stranger");

            var counted = calls.GetMeasurementSnapshot();
            Assert.That(counted.Select(m => (string)m.Tags["halcyon.outcome"]), Is.EqualTo(new[] { outcome, "error" }));
            Assert.That(counted.SelectMany(m => m.Tags.Keys).Distinct(), Is.EquivalentTo(new[] { "halcyon.outcome" }));
        }

        [Test]
        public void TheAttributesAreInTheCatalog()
        {
            using MetricCollector<long> calls = new MetricCollector<long>(null, LoginMetrics.MeterName, "halcyon.websession.calls");
            foreach (string outcome in LoginMetrics.WebSessionOutcomes)
                LoginMetrics.RecordWebSession(outcome);

            var catalog = MetricsCatalog.ParseCatalog(MetricsCatalog.ReadDocument());
            Assert.That(catalog.Select(r => r.Instrument), Does.Contain("halcyon.websession.calls"));
            Assert.That(MetricsCatalog.UnlistedAttributeKeys(catalog, "halcyon.websession.calls", calls.GetMeasurementSnapshot().SelectMany(m => m.Tags.Keys)), Is.Empty);
        }
    }
}

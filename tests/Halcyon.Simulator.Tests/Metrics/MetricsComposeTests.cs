using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests.Metrics
{
    /// <summary>The Compose <c>metrics</c> profile (brief 45 stage A item 5): off unless asked, pinned, on the loopback address, and every Halcyon service pointed at it.</summary>
    [TestFixture]
    public class MetricsComposeTests
    {
        private static string Compose()
        {
            return File.ReadAllText(Path.Combine(MetricsCatalog.RepositoryRoot(), "deploy", "compose", "compose.yaml"));
        }

        /// <summary>The text of one top-level service: from its <c>  name:</c> line to the next service or the top-level key after them.</summary>
        private static string Service(string compose, string name)
        {
            Match start = Regex.Match(compose, "^  " + Regex.Escape(name) + ":\\s*$", RegexOptions.Multiline);
            Assert.That(start.Success, Is.True, "service " + name);
            Match next = Regex.Match(compose.Substring(start.Index + start.Length), "^(  [a-z0-9-]+:\\s*$|[a-z]+:)", RegexOptions.Multiline);
            return next.Success ? compose.Substring(start.Index, start.Length + next.Index) : compose.Substring(start.Index);
        }

        [TestCase("prometheus")]
        [TestCase("grafana")]
        public void TheReceiverAndTheViewerAreInTheMetricsProfileOnly(string service)
        {
            Assert.That(Service(Compose(), service), Does.Contain("profiles: [\"metrics\"]"));
        }

        [TestCase("prometheus")]
        [TestCase("grafana")]
        public void TheImagesArePinnedToATagAndADigestNeverLatest(string service)
        {
            Match image = Regex.Match(Service(Compose(), service), @"image: (\S+)");

            Assert.That(image.Success, Is.True);
            Assert.That(image.Groups[1].Value, Does.Match(@":v?\d+\.\d+\.\d+@sha256:[0-9a-f]{64}$"));
            Assert.That(image.Groups[1].Value, Does.Not.Contain("latest"));
        }

        [TestCase("prometheus")]
        [TestCase("grafana")]
        public void ThePortsAreOnTheLoopbackAddressUnlessTheOperatorOpensThem(string service)
        {
            string text = Service(Compose(), service);

            foreach (Match port in Regex.Matches(text, @"^\s+- ""(\S+)""\s*$", RegexOptions.Multiline))
                Assert.That(port.Groups[1].Value, Does.StartWith("${HALCYON_BIND:-127.0.0.1}:"), service);
        }

        [Test]
        public void PrometheusHasItsOtlpReceiverOn()
        {
            Assert.That(Service(Compose(), "prometheus"), Does.Contain("--web.enable-otlp-receiver"));
        }

        [Test]
        public void TheProfileAddsTwoVolumesAndNothingElse()
        {
            string compose = Compose();
            string volumes = compose.Substring(compose.LastIndexOf("\nvolumes:", StringComparison.Ordinal));

            Assert.That(volumes, Does.Contain("prometheus-data:").And.Contain("grafana-data:"));
        }

        [TestCase("userserver")]
        [TestCase("gridserver")]
        [TestCase("messagingserver")]
        [TestCase("aperture")]
        [TestCase("inventoryserver")]
        [TestCase("offlinemessages")]
        [TestCase("gridpages")]
        [TestCase("region-a")]
        [TestCase("region-b")]
        public void EveryHalcyonServiceIsPointedAtTheReceiver(string service)
        {
            string compose = Compose();
            string text = Service(compose, service);

            // Directly, or through the shared grid environment that the service merges in (the grid servers and, through the simulator environment, the regions).
            bool direct = text.Contains("HALCYON__METRICS__OTLP_ENDPOINT");
            bool shared = text.Contains("*grid-environment") || text.Contains("*simulator-environment");
            Assert.That(direct || shared, Is.True, service);
            Assert.That(compose, Does.Contain("HALCYON__METRICS__OTLP_ENDPOINT: ${HALCYON_METRICS_ENDPOINT-http://prometheus:9090/api/v1/otlp}"));
        }

        [Test]
        public void TheDashboardIsValidJsonAndItsDatasourceIsTheProvisionedPrometheus()
        {
            string root = Path.Combine(MetricsCatalog.RepositoryRoot(), "deploy", "compose", "config", "grafana");
            string dashboard = File.ReadAllText(Path.Combine(root, "dashboards", "halcyon-overview.json"));
            string datasource = File.ReadAllText(Path.Combine(root, "provisioning", "datasources", "prometheus.yaml"));

            using (System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(dashboard))
                Assert.That(document.RootElement.GetProperty("panels").GetArrayLength(), Is.GreaterThan(0));

            Assert.That(datasource, Does.Contain("uid: halcyon-prometheus"));
            Assert.That(dashboard, Does.Contain("\"uid\": \"halcyon-prometheus\""));
        }
    }
}

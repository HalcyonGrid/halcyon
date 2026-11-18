using System;
using System.Collections;
using System.Linq;
using Halcyon.Configuration;
using NUnit.Framework;
using Halcyon.Framework.Metrics;

namespace Halcyon.Framework.Tests.Metrics
{
    /// <summary>[Metrics] (docs/metrics.md): the four keys, their defaults, what is refused, and that a refusal never quotes a value.</summary>
    [TestFixture]
    public class MetricsSettingsTests
    {
        private static MetricsSettings From(params string[] keyValues)
        {
            ConfigSource source = new ConfigSource();
            IConfig section = source.AddConfig("Metrics");
            for (int i = 0; i < keyValues.Length; i += 2)
                section.Set(keyValues[i], keyValues[i + 1]);
            return MetricsSettings.FromConfig(source);
        }

        [Test]
        public void WithNoSectionNothingIsExported()
        {
            MetricsSettings settings = MetricsSettings.FromConfig(new ConfigSource());

            Assert.That(settings.Enabled, Is.False);
            Assert.That(settings.OtlpEndpoint, Is.Empty);
            Assert.That(settings.OtlpProtocol, Is.EqualTo("http/protobuf"));
            Assert.That(settings.ExportIntervalSeconds, Is.EqualTo(15));
            Assert.That(settings.OtlpHeaders, Is.Empty);
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void AnEmptyOrBlankEndpointIsOff()
        {
            Assert.That(From("otlp_endpoint", "").Enabled, Is.False);
            Assert.That(From("otlp_endpoint", "   ").Enabled, Is.False);

            // A setting that would be a problem is not one while nothing is exported.
            Assert.That(From("otlp_endpoint", "", "otlp_protocol", "carrier-pigeon").Problems(), Is.Empty);
        }

        [Test]
        public void TheKeysAreRead()
        {
            MetricsSettings settings = From("otlp_endpoint", "http://collector:4318", "otlp_protocol", "GRPC", "export_interval_seconds", "5", "otlp_headers", "authorization=Bearer abc");

            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.OtlpEndpoint, Is.EqualTo("http://collector:4318"));
            Assert.That(settings.OtlpProtocol, Is.EqualTo("grpc"));
            Assert.That(settings.ExportIntervalSeconds, Is.EqualTo(5));
            Assert.That(settings.OtlpHeaders, Is.EqualTo("authorization=Bearer abc"));
            Assert.That(settings.Problems(), Is.Empty);
        }

        [Test]
        public void TheEnvironmentLayerSetsTheKeys()
        {
            ConfigSource source = new ConfigSource();
            source.Merge(new EnvironmentConfigSource(new Hashtable { { "HALCYON__METRICS__OTLP_ENDPOINT", "https://otel.example:4318" } }));

            MetricsSettings settings = MetricsSettings.FromConfig(source);

            Assert.That(settings.Enabled, Is.True);
            Assert.That(settings.OtlpEndpoint, Is.EqualTo("https://otel.example:4318"));
        }

        [TestCase("receiver.example:4318")]
        [TestCase("/just/a/path")]
        [TestCase("ftp://collector/")]
        [TestCase("not a url")]
        public void AnEndpointThatIsNotAnHttpUrlIsRefusedWithoutQuotingIt(string endpoint)
        {
            string[] problems = From("otlp_endpoint", endpoint).Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("otlp_endpoint"));
            Assert.That(problems[0], Does.Not.Contain(endpoint));
        }

        [Test]
        public void ACredentialInTheEndpointIsRefusedAndNeverShown()
        {
            MetricsSettings settings = From("otlp_endpoint", "http://admin:hunter2@collector:4318");

            string[] problems = settings.Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Not.Contain("hunter2"));
            Assert.That(problems[0], Does.Contain("otlp_headers"));
        }

        [Test]
        public void AnUnknownProtocolIsRefused()
        {
            string[] problems = From("otlp_endpoint", "http://c:4318", "otlp_protocol", "json").Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("otlp_protocol"));
        }

        [TestCase("0")]
        [TestCase("3601")]
        [TestCase("-5")]
        [TestCase("often")]
        [TestCase("1.5")]
        public void AnIntervalOutOfRangeOrNotANumberIsRefused(string seconds)
        {
            string[] problems = From("otlp_endpoint", "http://c:4318", "export_interval_seconds", seconds).Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("export_interval_seconds"));
        }

        [TestCase("1")]
        [TestCase("3600")]
        public void TheEdgesOfTheIntervalAreAccepted(string seconds)
        {
            Assert.That(From("otlp_endpoint", "http://c:4318", "export_interval_seconds", seconds).Problems(), Is.Empty);
        }

        [TestCase("hunter2")]
        [TestCase("=hunter2")]
        [TestCase("a b=hunter2")]
        [TestCase("ok=1,hunter2")]
        public void MalformedHeadersAreRefusedAndTheirValueIsNeverShown(string headers)
        {
            string[] problems = From("otlp_endpoint", "http://c:4318", "otlp_headers", headers).Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(1));
            Assert.That(problems[0], Does.Contain("otlp_headers"));
            Assert.That(problems[0], Does.Not.Contain(headers));
        }

        [TestCase("authorization=Bearer abc")]
        [TestCase("x-a=1, x-b=2")]
        [TestCase("x-a=1,,x-b=")]
        public void WellFormedHeadersAreAccepted(string headers)
        {
            Assert.That(From("otlp_endpoint", "http://c:4318", "otlp_headers", headers).Problems(), Is.Empty);
        }

        [Test]
        public void HeadersWrittenInASettingsFileAreRefusedLikeAServiceToken()
        {
            ConfigSource file = new ConfigSource();
            file.AddConfig("Metrics").Set("otlp_headers", "authorization=Bearer hunter2-the-secret");

            string problem = MetricsSettings.FileProblem(file, "/etc/halcyon/Halcyon.toml");

            Assert.That(problem, Does.Contain("/etc/halcyon/Halcyon.toml").And.Contain("[Metrics]").And.Contain("otlp_headers"));
            Assert.That(problem, Does.Contain("HALCYON__METRICS__OTLP_HEADERS"), "it says where the secret belongs");
            Assert.That(problem, Does.Not.Contain("hunter2").And.Not.Contain("Bearer"), "the sentence names the key and never the value");
        }

        [Test]
        public void AnEmptyHeadersValueOrNoSectionOrNoFileIsNotASecretAndIsNotRefused()
        {
            ConfigSource empty = new ConfigSource();
            empty.AddConfig("Metrics").Set("otlp_headers", "");
            ConfigSource other = new ConfigSource();
            other.AddConfig("Metrics").Set("otlp_endpoint", "http://collector:4318");

            Assert.That(MetricsSettings.FileProblem(empty, "f.toml"), Is.Null);
            Assert.That(MetricsSettings.FileProblem(other, "f.toml"), Is.Null);
            Assert.That(MetricsSettings.FileProblem(new ConfigSource(), "f.toml"), Is.Null);
            Assert.That(MetricsSettings.FileProblem(null, "f.toml"), Is.Null);
        }

        [Test]
        public void HeadersFromTheEnvironmentLayerAreStillRead()
        {
            ConfigSource file = new ConfigSource();
            file.AddConfig("Metrics").Set("otlp_endpoint", "http://collector:4318");
            file.Merge(new EnvironmentConfigSource(new Hashtable { { "HALCYON__METRICS__OTLP_HEADERS", "authorization=Bearer abc" } }));

            Assert.That(MetricsSettings.FromConfig(file).OtlpHeaders, Is.EqualTo("authorization=Bearer abc"));
        }

        [TestCase("http://collector:4318", "http/protobuf", "http://collector:4318/v1/metrics")]
        [TestCase("http://collector:4318/", "http/protobuf", "http://collector:4318/v1/metrics")]
        [TestCase("http://prometheus:9090/api/v1/otlp", "http/protobuf", "http://prometheus:9090/api/v1/otlp/v1/metrics")]
        [TestCase("http://prometheus:9090/api/v1/otlp/v1/metrics", "http/protobuf", "http://prometheus:9090/api/v1/otlp/v1/metrics")]
        [TestCase("http://collector:4317", "grpc", "http://collector:4317/")]
        public void TheSignalPathIsAddedForHttpOnly(string endpoint, string protocol, string expected)
        {
            Assert.That(From("otlp_endpoint", endpoint, "otlp_protocol", protocol).ExporterEndpoint().ToString(), Is.EqualTo(expected));
        }

        [Test]
        public void TheLoggedEndpointHasNoQueryAndNoUserName()
        {
            MetricsSettings settings = From("otlp_endpoint", "https://otel.example:4318/base?token=secret#frag");

            Assert.That(settings.EndpointForLog(), Is.EqualTo("https://otel.example:4318/base"));
        }
    }
}

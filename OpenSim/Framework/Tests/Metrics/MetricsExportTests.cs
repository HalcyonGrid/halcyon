using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Halcyon.Configuration;
using log4net.Core;
using NUnit.Framework;
using OpenSim.Framework.Metrics;
using OpenSim.Framework.Tests.Health;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace OpenSim.Framework.Tests.Metrics
{
    /// <summary>
    /// The export (ADR 0038): off with no endpoint, a pipeline that carries the three resource attributes, and, over a real socket,
    /// what OTLP sends and what it does not (the SDK's own OTEL_* variables, a secret header in a log line).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MetricsExportTests
    {
        private static readonly string[] OtelVariables =
        {
            "OTEL_EXPORTER_OTLP_ENDPOINT", "OTEL_EXPORTER_OTLP_METRICS_ENDPOINT", "OTEL_EXPORTER_OTLP_HEADERS", "OTEL_EXPORTER_OTLP_METRICS_HEADERS",
            "OTEL_EXPORTER_OTLP_PROTOCOL", "OTEL_METRIC_EXPORT_INTERVAL", "OTEL_SERVICE_NAME", "OTEL_RESOURCE_ATTRIBUTES",
        };

        private readonly Dictionary<string, string> m_savedVariables = new Dictionary<string, string>();

        [SetUp]
        public void SaveOtelVariables()
        {
            foreach (string name in OtelVariables)
                m_savedVariables[name] = Environment.GetEnvironmentVariable(name);
        }

        [TearDown]
        public void RestoreOtelVariables()
        {
            foreach (string name in OtelVariables)
                Environment.SetEnvironmentVariable(name, m_savedVariables[name]);
        }

        private static MetricsSettings Settings(string endpoint, string headers = "")
        {
            ConfigSource source = new ConfigSource();
            IConfig section = source.AddConfig("Metrics");
            section.Set("otlp_endpoint", endpoint);
            section.Set("otlp_headers", headers);
            section.Set("export_interval_seconds", "1");
            return MetricsSettings.FromConfig(source);
        }

        [Test]
        public void WithNoEndpointNothingIsStarted()
        {
            Assert.That(MetricsExport.Start(MetricsSettings.FromConfig(new ConfigSource()), "halcyon-test", "1.2.3"), Is.Null);
            Assert.That(MetricsExport.Start(Settings(""), "halcyon-test", "1.2.3"), Is.Null);
            Assert.That(MetricsExport.Start(null, "halcyon-test", "1.2.3"), Is.Null);
        }

        [Test]
        public void StoppingNothingIsFine()
        {
            Assert.DoesNotThrow(() => MetricsExport.Stop(null));
        }

        [Test]
        public void SettingsWithAProblemStartNothingAndLogItWithoutTheValue()
        {
            using (LogCapture log = new LogCapture(Level.All))
            {
                MeterProvider provider = MetricsExport.Start(Settings("http://c:4318", "x-token=hunter2,broken"), "halcyon-test", "1.2.3");

                Assert.That(provider, Is.Null);
                string text = String.Join("\n", log.Events.Select(e => e.RenderedMessage));
                Assert.That(text, Does.Contain("otlp_headers"));
                Assert.That(text, Does.Not.Contain("hunter2"));
            }
        }

        [Test]
        public void ARecordedMetricArrivesWithTheServiceNameVersionAndInstanceAndTheBuiltInMetersAreListenedTo()
        {
            const string meterName = "Halcyon.Test.Export";
            List<Metric> exported = new List<Metric>();
            using (Meter meter = new Meter(meterName))
            {
                Counter<long> counter = meter.CreateCounter<long>("halcyon.test.things", "{thing}");

                using (MeterProvider provider = MetricsExport.Build("halcyon-test", "9.8.7", "instance-1", new[] { meterName }, builder => builder.AddInMemoryExporter(exported)))
                {
                    counter.Add(3, new KeyValuePair<string, object>("halcyon.outcome", "success"));
                    provider.ForceFlush(10000);

                    Metric metric = exported.FirstOrDefault(m => m.Name == "halcyon.test.things");
                    Assert.That(metric, Is.Not.Null, "the test meter's instrument is exported");
                    Assert.That(metric.Unit, Is.EqualTo("{thing}"));

                    Dictionary<string, object> resource = provider.GetResource().Attributes.ToDictionary(a => a.Key, a => a.Value);
                    Assert.That(resource["service.name"], Is.EqualTo("halcyon-test"));
                    Assert.That(resource["service.version"], Is.EqualTo("9.8.7"));
                    Assert.That(resource["service.instance.id"], Is.EqualTo("instance-1"));
                    Assert.That(resource["host.name"], Is.EqualTo(Environment.MachineName));

                    Assert.That(exported.Any(m => m.MeterName == "System.Runtime"), Is.True, "the runtime's meter is added by name");
                }
            }
        }

        [Test]
        public void ThePipelineListensToNoMeterItWasNotGiven()
        {
            List<Metric> exported = new List<Metric>();
            using (Meter other = new Meter("Some.Other.Meter"))
            {
                Counter<long> counter = other.CreateCounter<long>("other.things");

                using (MeterProvider provider = MetricsExport.Build("halcyon-test", "1", "i", new string[0], builder => builder.AddInMemoryExporter(exported)))
                {
                    counter.Add(1);
                    provider.ForceFlush(10000);

                    Assert.That(exported.Any(m => m.Name == "other.things"), Is.False);
                }
            }
        }

        [Test]
        public void TheNamesOfTheMetersAreExactAndHaveNoWildcard()
        {
            foreach (string name in MetricsExport.HalcyonMeterNames.Concat(MetricsExport.BuiltInMeterNames))
            {
                Assert.That(name, Does.Not.Contain("*"));
                Assert.That(name.Trim(), Is.EqualTo(name));
                Assert.That(name, Is.Not.Empty);
            }

            Assert.That(MetricsExport.HalcyonMeterNames.Concat(MetricsExport.BuiltInMeterNames), Is.Unique);
            Assert.That(MetricsExport.BuiltInMeterNames, Is.EquivalentTo(new[] { "System.Runtime", "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel" }));
        }

        [Test]
        public async Task OverHttpTheMetricsArePostedToTheSignalPathWithTheHeadersAndTheResource()
        {
            using (OtlpReceiver receiver = new OtlpReceiver())
            using (LogCapture log = new LogCapture(Level.All))
            {
                MeterProvider provider = MetricsExport.Start(Settings(receiver.BaseUrl, "x-halcyon-token=sekrit-value"), "halcyon-wire", "4.5.6");
                Assert.That(provider, Is.Not.Null);

                try
                {
                    MetricsExport.Stop(provider);
                    provider = null;

                    Received request = await receiver.FirstRequest();
                    Assert.That(request, Is.Not.Null, "the final flush at Stop reaches the receiver");
                    Assert.That(request.Method, Is.EqualTo("POST"));
                    Assert.That(request.Path, Is.EqualTo("/v1/metrics"));
                    Assert.That(request.ContentType, Does.StartWith("application/x-protobuf"));
                    Assert.That(request.Headers["x-halcyon-token"], Is.EqualTo("sekrit-value"));

                    string body = Encoding.Latin1.GetString(request.Body);
                    Assert.That(body, Does.Contain("service.name"));
                    Assert.That(body, Does.Contain("halcyon-wire"));
                    Assert.That(body, Does.Contain("4.5.6"));
                    Assert.That(body, Does.Contain("service.instance.id"));
                    Assert.That(body, Does.Contain("host.name"));
                    Assert.That(body, Does.Contain("System.Runtime"));
                }
                finally
                {
                    MetricsExport.Stop(provider);
                }

                string logged = String.Join("\n", log.Events.Select(e => e.RenderedMessage + " " + e.ExceptionObject));
                Assert.That(logged, Does.Contain("Exporting metrics as http/protobuf to " + receiver.BaseUrl.TrimEnd('/')));
                Assert.That(logged, Does.Not.Contain("sekrit-value"), "the headers are never logged");
                Assert.That(logged, Does.Not.Contain("x-halcyon-token"));
            }
        }

        [Test]
        public async Task TheSdksOwnEnvironmentVariablesAreNotASecondSource()
        {
            // Every variable the SDK reads, set to something that would show: a header, a service name, resource attributes, another endpoint.
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_HEADERS", "x-from-env=leaked");
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_METRICS_HEADERS", "x-from-env-metrics=leaked");
            Environment.SetEnvironmentVariable("OTEL_SERVICE_NAME", "from-env-service");
            Environment.SetEnvironmentVariable("OTEL_RESOURCE_ATTRIBUTES", "from.env=leaked");
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc");
            Environment.SetEnvironmentVariable("OTEL_METRIC_EXPORT_INTERVAL", "999999");
            Environment.SetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT", "http://127.0.0.1:1/");

            using (OtlpReceiver receiver = new OtlpReceiver())
            {
                MeterProvider provider = MetricsExport.Start(Settings(receiver.BaseUrl), "halcyon-wire", "4.5.6");
                Assert.That(provider, Is.Not.Null);
                MetricsExport.Stop(provider);

                Received request = await receiver.FirstRequest();
                Assert.That(request, Is.Not.Null, "the endpoint and protocol are the settings', not the environment's");
                Assert.That(request.Path, Is.EqualTo("/v1/metrics"));
                Assert.That(request.Headers.AllKeys.Select(k => k.ToLowerInvariant()), Has.None.StartsWith("x-from-env"));

                string body = Encoding.Latin1.GetString(request.Body);
                Assert.That(body, Does.Contain("halcyon-wire"));
                Assert.That(body, Does.Not.Contain("from-env-service"));
                Assert.That(body, Does.Not.Contain("from.env"));
            }
        }

        [Test]
        public void AReceiverThatIsNotThereCostsAWarningAtMostAndStopStillReturns()
        {
            int port = FreePort();
            MeterProvider provider = MetricsExport.Start(Settings("http://127.0.0.1:" + port), "halcyon-wire", "1");
            Assert.That(provider, Is.Not.Null, "an unreachable receiver does not stop the process starting the export");

            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            Assert.DoesNotThrow(() => MetricsExport.Stop(provider));
            Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(30)));
        }

        private static int FreePort()
        {
            TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private sealed class Received
        {
            public string Method;
            public string Path;
            public string ContentType;
            public System.Collections.Specialized.NameValueCollection Headers;
            public byte[] Body;
        }

        /// <summary>A receiver on a free loopback port that answers 200 with an empty body and keeps what it was sent.</summary>
        private sealed class OtlpReceiver : IDisposable
        {
            private readonly HttpListener m_listener = new HttpListener();
            private readonly TaskCompletionSource<Received> m_first = new TaskCompletionSource<Received>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly Task m_loop;

            public OtlpReceiver()
            {
                // A port that was free a moment ago; another process taking it in between is the one race a test of a socket cannot avoid.
                int port = FreePort();
                BaseUrl = "http://127.0.0.1:" + port;
                m_listener.Prefixes.Add(BaseUrl + "/");
                m_listener.Start();
                m_loop = Task.Run(Serve);
            }

            public string BaseUrl { get; }

            private async Task Serve()
            {
                try
                {
                    while (m_listener.IsListening)
                    {
                        HttpListenerContext context = await m_listener.GetContextAsync();
                        using (MemoryStream body = new MemoryStream())
                        {
                            await context.Request.InputStream.CopyToAsync(body);
                            m_first.TrySetResult(new Received
                            {
                                Method = context.Request.HttpMethod,
                                Path = context.Request.Url.AbsolutePath,
                                ContentType = context.Request.ContentType,
                                Headers = context.Request.Headers,
                                Body = body.ToArray(),
                            });
                        }

                        context.Response.StatusCode = 200;
                        context.Response.ContentType = "application/x-protobuf";
                        context.Response.ContentLength64 = 0;
                        context.Response.Close();
                    }
                }
                catch (Exception e) when (e is HttpListenerException || e is ObjectDisposedException || e is InvalidOperationException)
                {
                    // The listener was closed.
                }
            }

            public async Task<Received> FirstRequest()
            {
                Task finished = await Task.WhenAny(m_first.Task, Task.Delay(TimeSpan.FromSeconds(20)));
                return finished == m_first.Task ? m_first.Task.Result : null;
            }

            public void Dispose()
            {
                m_listener.Close();
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Reflection;
using log4net;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Halcyon.Framework.Metrics
{
    /// <summary>
    /// Starts the export of a process's metrics over OTLP (ADR 0038, docs/metrics.md). Metrics themselves are recorded with
    /// <c>System.Diagnostics.Metrics</c> where they are measured; this is the one place that names the meters the SDK listens to
    /// (rule 1 of AGENTS.md: no wildcard, no scanning) and the one function that builds the pipeline. Export is off unless
    /// <c>[Metrics] otlp_endpoint</c> is set, and then nothing from the SDK is started at all.
    /// <para>
    /// Every process calls <see cref="Start"/> once at start-up and <see cref="Stop"/> at shutdown, after its drain, so the last values
    /// are sent. Aperture, which does not reference Halcyon.Framework, compiles this file and <see cref="MetricsSettings"/> in
    /// (as it does the health types), so there is one implementation of the endpoint, header and environment rules.
    /// </para>
    /// </summary>
    public static class MetricsExport
    {
        private static readonly ILog m_log = LogManager.GetLogger(MethodBase.GetCurrentMethod().DeclaringType);

        /// <summary>
        /// Every meter Halcyon's own code creates, by name, one per area (ADR 0038 point 1): the value of each metrics class's
        /// <c>MeterName</c>. A test fails when this list and the metrics classes differ (<c>MetricsGuardTests</c>).
        /// </summary>
        public static readonly IReadOnlyList<string> HalcyonMeterNames = new string[]
        {
            "Halcyon.Region",
            "Halcyon.Http",
            "Halcyon.Login",
            "Halcyon.Scripting",
            "Halcyon.Physics",
            "Chattel",
            "Halcyon.Aperture",
        };

        /// <summary>
        /// The meters the runtime and ASP.NET Core create themselves (ADR 0038 point 3): the runtime's, the hosting meter (request
        /// duration, active requests) and Kestrel's (connections). A process that is not an ASP.NET Core one simply has none of the last two.
        /// </summary>
        public static readonly IReadOnlyList<string> BuiltInMeterNames = new string[]
        {
            "System.Runtime",
            "Microsoft.AspNetCore.Hosting",
            "Microsoft.AspNetCore.Server.Kestrel",
        };

        /// <summary>How long <see cref="Stop"/> waits for the last export.</summary>
        private const int StopFlushMilliseconds = 5000;

        /// <summary>
        /// Starts exporting. Returns the provider to hand to <see cref="Stop"/>, or null when nothing is exported: no endpoint is set, the
        /// settings have a problem (logged as an error; a metrics mistake does not stop a grid process), or the SDK could not start.
        /// </summary>
        /// <param name="settings">The <c>[Metrics]</c> settings.</param>
        /// <param name="serviceName">The process kind: <c>halcyon-region</c>, <c>halcyon-userserver</c>, <c>halcyon-gridserver</c>,
        /// <c>halcyon-messagingserver</c>, <c>halcyon-inventory</c>, <c>halcyon-offlinemessages</c>, <c>halcyon-aperture</c>.</param>
        /// <param name="serviceVersion">The version the process reports.</param>
        public static MeterProvider Start(MetricsSettings settings, string serviceName, string serviceVersion)
        {
            if (settings == null || !settings.Enabled)
                return null;

            bool problem = false;
            foreach (string sentence in settings.Problems())
            {
                m_log.Error("[METRICS]: " + sentence + " Metrics are not exported.");
                problem = true;
            }

            if (problem)
                return null;

            try
            {
                MeterProvider provider = Build(serviceName, serviceVersion, Guid.NewGuid().ToString(), HalcyonMeterNames, builder =>
                {
                    builder.AddOtlpExporter((exporter, reader) =>
                    {
                        // Every option is set here, from the settings, so that none is taken from the SDK's own OTEL_* variables.
                        exporter.Endpoint = settings.ExporterEndpoint();
                        exporter.Protocol = settings.OtlpProtocol == MetricsSettings.ProtocolGrpc ? OtlpExportProtocol.Grpc : OtlpExportProtocol.HttpProtobuf;
                        exporter.Headers = String.IsNullOrWhiteSpace(settings.OtlpHeaders) ? null : settings.OtlpHeaders;
                        exporter.TimeoutMilliseconds = 10000;
                        reader.TemporalityPreference = MetricReaderTemporalityPreference.Cumulative;
                        reader.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = settings.ExportIntervalSeconds * 1000;
                        reader.PeriodicExportingMetricReaderOptions.ExportTimeoutMilliseconds = 10000;
                    });
                });

                m_log.InfoFormat("[METRICS]: Exporting metrics as {0} to {1} every {2} s, service {3}", settings.OtlpProtocol, settings.EndpointForLog(), settings.ExportIntervalSeconds, serviceName);
                return provider;
            }
            catch (Exception e)
            {
                // The type only: the SDK's messages can quote an option's value, and the headers are a secret.
                m_log.ErrorFormat("[METRICS]: The metrics export could not be started ({0}). Metrics are not exported.", e.GetType().Name);
                return null;
            }
        }

        /// <summary>Sends what has been recorded since the last export and releases the provider. Null is fine. Never throws.</summary>
        public static void Stop(IDisposable provider)
        {
            if (provider == null)
                return;

            try
            {
                MeterProvider meters = provider as MeterProvider;
                if (meters != null)
                    meters.ForceFlush(StopFlushMilliseconds);
                provider.Dispose();
            }
            catch (Exception e)
            {
                m_log.ErrorFormat("[METRICS]: Stopping the metrics export failed ({0}).", e.GetType().Name);
            }
        }

        /// <summary>
        /// The pipeline: the resource attributes, every Halcyon meter and every built-in one by name, and whatever exporter
        /// <paramref name="addExporter"/> adds. A test hands a list of meters of its own and an in-memory exporter.
        /// </summary>
        internal static MeterProvider Build(string serviceName, string serviceVersion, string instanceId, IEnumerable<string> halcyonMeters, Action<MeterProviderBuilder> addExporter)
        {
            MeterProviderBuilder builder = Sdk.CreateMeterProviderBuilder();

            // service.name, service.version, service.instance.id (unique per running process, so two instances behind a balancer are
            // two series) and host.name. Built empty, not from the SDK's defaults, which read OTEL_RESOURCE_ATTRIBUTES and OTEL_SERVICE_NAME.
            builder.SetResourceBuilder(ResourceBuilder.CreateEmpty()
                .AddService(serviceName, serviceVersion: serviceVersion, autoGenerateServiceInstanceId: false, serviceInstanceId: instanceId)
                .AddAttributes(new KeyValuePair<string, object>[] { new KeyValuePair<string, object>("host.name", Environment.MachineName) }));

            foreach (string name in halcyonMeters)
                builder.AddMeter(name);
            foreach (string name in BuiltInMeterNames)
                builder.AddMeter(name);

            addExporter(builder);
            return builder.Build();
        }
    }
}

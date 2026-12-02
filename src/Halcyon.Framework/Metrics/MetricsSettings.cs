using System;
using System.Collections.Generic;
using System.Globalization;
using Halcyon.Configuration;

namespace Halcyon.Framework.Metrics
{
    /// <summary>
    /// <c>[Metrics]</c> (ADR 0038, docs/metrics.md): where a process sends its metrics, and how. The same four keys in every Halcyon
    /// process, read through <see cref="IConfigSource"/> so that <c>HALCYON__METRICS__OTLP_ENDPOINT</c> works as for every setting.
    /// Nothing here is read from the SDK's own <c>OTEL_*</c> variables. This file is compiled into Aperture as well, which does not
    /// reference Halcyon.Framework, so it depends on the configuration layer only.
    /// </summary>
    public sealed class MetricsSettings
    {
        public const string Section = "Metrics";

        public const string ProtocolHttpProtobuf = "http/protobuf";
        public const string ProtocolGrpc = "grpc";

        public const int DefaultExportIntervalSeconds = 15;
        public const int MinimumExportIntervalSeconds = 1;
        public const int MaximumExportIntervalSeconds = 3600;

        private readonly List<string> m_readProblems = new List<string>();

        /// <summary>
        /// <c>otlp_endpoint</c>: the receiver's base URL (<c>http://collector:4318</c>, <c>http://prometheus:9090/api/v1/otlp</c>). Empty, the
        /// default, means no export, and nothing from OpenTelemetry is started. For <c>http/protobuf</c> the signal path <c>v1/metrics</c> is
        /// added to it.
        /// </summary>
        public string OtlpEndpoint { get; set; } = String.Empty;

        /// <summary><c>otlp_protocol</c>: <c>http/protobuf</c> (the default) or <c>grpc</c>.</summary>
        public string OtlpProtocol { get; set; } = ProtocolHttpProtobuf;

        /// <summary><c>export_interval_seconds</c>: how often the metrics are sent. 15.</summary>
        public int ExportIntervalSeconds { get; set; } = DefaultExportIntervalSeconds;

        /// <summary>
        /// <c>otlp_headers</c>: <c>key=value,key=value</c>, for a receiver that wants a token. A secret: it is never logged, never put in a
        /// resource attribute and never in an exception message. Set it in the environment rather than in a file.
        /// </summary>
        public string OtlpHeaders { get; set; } = String.Empty;

        /// <summary>Whether anything is exported: an endpoint is set.</summary>
        public bool Enabled
        {
            get { return !String.IsNullOrWhiteSpace(OtlpEndpoint); }
        }

        public static MetricsSettings FromConfig(IConfigSource source)
        {
            MetricsSettings settings = new MetricsSettings();
            IConfig config = source == null ? null : source.Configs[Section];
            if (config == null)
                return settings;

            settings.OtlpEndpoint = (config.GetString("otlp_endpoint", String.Empty) ?? String.Empty).Trim();
            settings.OtlpProtocol = (config.GetString("otlp_protocol", ProtocolHttpProtobuf) ?? ProtocolHttpProtobuf).Trim().ToLowerInvariant();
            settings.OtlpHeaders = (config.GetString("otlp_headers", String.Empty) ?? String.Empty).Trim();

            // Read as text: a typo must be a sentence from Problems(), and the exception of a number reader quotes the value.
            string interval = (config.GetString("export_interval_seconds", String.Empty) ?? String.Empty).Trim();
            if (interval.Length > 0)
            {
                int seconds;
                if (Int32.TryParse(interval, NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
                    settings.ExportIntervalSeconds = seconds;
                else
                    settings.m_readProblems.Add("[Metrics] export_interval_seconds is not a whole number of seconds.");
            }

            return settings;
        }

        /// <summary>
        /// <c>otlp_headers</c> is a secret (a token the receiver wants), so a settings file may not set it, as it may not set a service's
        /// <c>token</c>: a file is copied, committed, backed up and read by whoever can read the directory. Every process that reads a file calls this on the
        /// file's own layer, before the environment is merged over it. Returns the sentence to log, or null when the file is clean. The sentence names
        /// the key and the file, never the value; an empty value is not a secret, so a sample that ships <c>otlp_headers = ""</c> is not refused.
        /// </summary>
        /// <param name="fileLayer">One settings file, read alone.</param>
        /// <param name="path">The file's path, for the sentence.</param>
        public static string FileProblem(IConfigSource fileLayer, string path)
        {
            IConfig config = fileLayer?.Configs[Section];
            if (config == null || String.IsNullOrEmpty(config.Get("otlp_headers")))
                return null;

            return path + " sets otlp_headers in [Metrics]. A secret is not accepted from a settings file, which is copied, backed up and read by anyone who can read the directory. "
                + "Set " + EnvironmentVariableName + " in the environment instead.";
        }

        /// <summary>The environment variable that sets <c>otlp_headers</c>.</summary>
        public const string EnvironmentVariableName = "HALCYON__METRICS__OTLP_HEADERS";

        /// <summary>
        /// What stops metrics being exported, as sentences for the log. Empty when the settings are fine, or when no endpoint is set. A
        /// sentence names a key and never quotes a value (an endpoint and the headers may hold a credential).
        /// </summary>
        public IEnumerable<string> Problems()
        {
            if (!Enabled)
                yield break;

            foreach (string problem in m_readProblems)
                yield return problem;

            Uri endpoint;
            if (!Uri.TryCreate(OtlpEndpoint, UriKind.Absolute, out endpoint) || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
                yield return "[Metrics] otlp_endpoint is not an absolute http or https URL (for example http://collector:4318).";
            else if (endpoint.UserInfo.Length > 0)
                yield return "[Metrics] otlp_endpoint holds a user name or password. Put a token in otlp_headers (HALCYON__METRICS__OTLP_HEADERS) instead.";

            if (OtlpProtocol != ProtocolHttpProtobuf && OtlpProtocol != ProtocolGrpc)
                yield return "[Metrics] otlp_protocol must be http/protobuf or grpc.";

            if (ExportIntervalSeconds < MinimumExportIntervalSeconds || ExportIntervalSeconds > MaximumExportIntervalSeconds)
                yield return "[Metrics] export_interval_seconds must be from " + MinimumExportIntervalSeconds + " to " + MaximumExportIntervalSeconds + ".";

            if (!HeadersAreWellFormed(OtlpHeaders))
                yield return "[Metrics] otlp_headers is not key=value,key=value. (Its value is not shown.)";
        }

        /// <summary>
        /// The endpoint the exporter posts to: for <c>http/protobuf</c> the base URL with <c>v1/metrics</c> added (the OTLP signal path),
        /// unless it already ends so; for <c>grpc</c> as given. Null when the endpoint is not valid.
        /// </summary>
        public Uri ExporterEndpoint()
        {
            Uri endpoint;
            if (!Uri.TryCreate(OtlpEndpoint, UriKind.Absolute, out endpoint))
                return null;

            if (OtlpProtocol != ProtocolHttpProtobuf)
                return endpoint;

            UriBuilder builder = new UriBuilder(endpoint);
            string path = builder.Path.TrimEnd('/');
            if (!path.EndsWith("/v1/metrics", StringComparison.Ordinal))
                path += "/v1/metrics";
            builder.Path = path;
            return builder.Uri;
        }

        /// <summary>The endpoint as the start-up log may show it: scheme, host, port and path, never a query, a fragment or a user name.</summary>
        public string EndpointForLog()
        {
            Uri endpoint;
            if (!Uri.TryCreate(OtlpEndpoint, UriKind.Absolute, out endpoint))
                return "(not a valid URL)";

            // Uri.Authority is the host and port only, without a user name.
            return endpoint.Scheme + "://" + endpoint.Authority + endpoint.AbsolutePath.TrimEnd('/');
        }

        private static bool HeadersAreWellFormed(string headers)
        {
            if (String.IsNullOrWhiteSpace(headers))
                return true;

            foreach (string pair in headers.Split(','))
            {
                if (pair.Trim().Length == 0)
                    continue;

                int equals = pair.IndexOf('=');
                if (equals <= 0 || pair.Substring(0, equals).Trim().Length == 0)
                    return false;

                foreach (char c in pair.Substring(0, equals).Trim())
                {
                    // An HTTP header name: letters, digits and the token punctuation, no space, no control character.
                    if (c <= ' ' || c >= 0x7f || "()<>@,;:\\\"/[]?={}".IndexOf(c) >= 0)
                        return false;
                }
            }

            return true;
        }
    }
}

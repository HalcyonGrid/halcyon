using System;
using System.Text;

namespace OpenSim.Framework.Health
{
    /// <summary>
    /// The health endpoints' contract (ADR 0028): paths, status codes, content type and the two
    /// bodies. Operators script against these, so a change to any of them is a breaking change.
    /// Both HTTP stacks (the simulator and grid servers' BaseHttpServer, Aperture's Kestrel) write
    /// exactly these bytes.
    /// </summary>
    public static class HealthResponse
    {
        public const string LivePath = "/health/live";
        public const string StartupPath = "/health/startup";
        public const string ReadyPath = "/health/ready";

        public const string ContentType = "application/json";

        public const string HealthyJson = "{\"status\":\"Healthy\"}";
        public const string UnhealthyJson = "{\"status\":\"Unhealthy\"}";

        public static readonly byte[] HealthyBody = Encoding.ASCII.GetBytes(HealthyJson);
        public static readonly byte[] UnhealthyBody = Encoding.ASCII.GetBytes(UnhealthyJson);

        public static int StatusCode(bool healthy)
        {
            return healthy ? 200 : 503;
        }

        public static byte[] Body(bool healthy)
        {
            return healthy ? HealthyBody : UnhealthyBody;
        }

        /// <summary>
        /// Which probe a request path is for. A query string is ignored; nothing else is: no other
        /// case, no trailing slash and no longer path.
        /// </summary>
        public static bool TryGetKind(string rawPath, out HealthCheckKind kind)
        {
            kind = HealthCheckKind.Live;
            if (rawPath == null)
                return false;

            int query = rawPath.IndexOf('?');
            string path = query < 0 ? rawPath : rawPath.Substring(0, query);

            if (String.Equals(path, LivePath, StringComparison.Ordinal))
                kind = HealthCheckKind.Live;
            else if (String.Equals(path, StartupPath, StringComparison.Ordinal))
                kind = HealthCheckKind.Startup;
            else if (String.Equals(path, ReadyPath, StringComparison.Ordinal))
                kind = HealthCheckKind.Ready;
            else
                return false;

            return true;
        }
    }
}

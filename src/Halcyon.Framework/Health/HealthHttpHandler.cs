using System.IO;
using Halcyon.Framework.Servers.HttpServer;

namespace Halcyon.Framework.Health
{
    /// <summary>
    /// Serves one health endpoint (one path, one of GET and HEAD) on a <see cref="BaseHttpServer"/>.
    /// Unauthenticated, and not logged above debug: a probe every few seconds is noise.
    /// </summary>
    public sealed class HealthHttpHandler : IStreamedRequestHandler
    {
        private readonly HealthState m_state;
        private readonly string m_method;
        private readonly string m_path;

        private HealthHttpHandler(HealthState state, string method, string path)
        {
            m_state = state;
            m_method = method;
            m_path = path;
        }

        /// <summary>
        /// Adds /health/live, /health/startup and /health/ready (GET and HEAD) to the server.
        /// Registers the same on a server that is replaced, such as the messaging server's after a
        /// re-registration.
        /// </summary>
        public static void Register(BaseHttpServer server, HealthState state)
        {
            foreach (string path in new[] { HealthResponse.LivePath, HealthResponse.StartupPath, HealthResponse.ReadyPath })
            {
                server.AddStreamHandler(new HealthHttpHandler(state, "GET", path));
                server.AddStreamHandler(new HealthHttpHandler(state, "HEAD", path));
            }
        }

        public string Name { get { return "HealthHttpHandler"; } }

        public string Description { get { return "Health endpoint " + m_path; } }

        public string ContentType { get { return HealthResponse.ContentType; } }

        public string HttpMethod { get { return m_method; } }

        public string Path { get { return m_path; } }

        public byte[] Handle(string path, Stream request, OSHttpRequest httpRequest, OSHttpResponse httpResponse)
        {
            // Handlers are matched by prefix, so make sure this is exactly the endpoint.
            HealthCheckKind kind;
            if (!HealthResponse.TryGetKind(path, out kind))
            {
                httpResponse.StatusCode = 404;
                return new byte[0];
            }

            bool healthy = m_state.Evaluate(kind);

            httpResponse.StatusCode = HealthResponse.StatusCode(healthy);
            httpResponse.ContentType = HealthResponse.ContentType;

            return HealthResponse.Body(healthy);
        }
    }
}

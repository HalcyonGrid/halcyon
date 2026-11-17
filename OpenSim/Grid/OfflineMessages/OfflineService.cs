using System;
using Halcyon.ServiceHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Halcyon.OfflineMessages
{
    /// <summary>
    /// The offline message service on <see cref="ServiceProgram"/> (brief 37). Scaling position: <b>shared-state</b> (MySQL, the grid's
    /// core database): any copy answers any call and the state is the rows of <c>offlines</c>; there is no cache and no per-agent state in
    /// memory (ADR 0032, AGENTS.md rule 13). So far the service is empty: stage 1 has the host, the image and the Compose entry, and one
    /// route, <c>GET /offline/v1/status</c>.
    /// </summary>
    public static class OfflineService
    {
        /// <summary>The wire contract's version (<c>/offline/v1/</c>), a contract from its first release (ADR 0029 point 5).</summary>
        public const int Contract = 1;

        public static readonly ServiceDefinition<OfflineSettings> Definition = new ServiceDefinition<OfflineSettings>(
            OfflineSettings.SectionName, "OFFLINE MESSAGES", "offlinemessages.toml", OfflineSettings.FromConfig, Configure)
        {
            // The connection string holds the database password: accepted from the environment or a _file key, refused in the settings file like the token.
            SecretKeys = new[] { "core_connection_string" },
        };

        private static void Configure(ServiceAppBuilder builder, OfflineSettings settings)
        {
            builder.MapRoutes(MapRoutes);
        }

        internal static void MapRoutes(IEndpointRouteBuilder app)
        {
            // Behind the region token like everything but the health endpoints; the host checks it first.
            app.MapGet("/offline/v1/status", () => Results.Json(new StatusReply("offline-messages", Contract)));
        }

        /// <summary>The reply of <c>GET /offline/v1/status</c>: who answers and which contract it speaks. Pinned by a golden file.</summary>
        internal sealed record StatusReply(string Service, int Contract);
    }
}

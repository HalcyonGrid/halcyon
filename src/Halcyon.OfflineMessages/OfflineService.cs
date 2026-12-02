using System;
using Halcyon.ServiceHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Halcyon.OfflineMessages
{
    /// <summary>
    /// The offline message service on <see cref="ServiceProgram"/> (brief 37, ADR offline-messages/0001). Scaling position: <b>shared-state</b> (MySQL,
    /// the grid's core database): any copy answers any call and the state is the rows of <c>offlines</c> and <c>offlinesenderrate</c>; there is no cache and
    /// no per-agent state in memory, a claim is one atomic <c>UPDATE</c> so two copies never hand one row to two regions, the expiry purge is idempotent and
    /// runs on every copy, and every comparison of time is the database's clock (ADR 0032, AGENTS.md rule 13). The routes are <c>store</c>, <c>claim</c>,
    /// <c>ack</c> and <c>stats</c> (<see cref="OfflineEndpoints"/>) and <c>GET status</c>, which touches no database.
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
            // The core series (the offlines tables are core upgrades 2 and 6), read once before the service listens (ADR 0047 point 8).
            SchemaTargets = settings => new[] { Halcyon.Data.SchemaTarget.Core(settings.CoreConnectionString) },
        };

        private static void Configure(ServiceAppBuilder builder, OfflineSettings settings)
        {
            // The one store of this copy: it holds settings and a connection string and nothing else, no cache and no state per agent.
            OfflineStore store = new OfflineStore(settings);
            builder.MaxRequestBodyBytes = OfflineEndpoints.MaxBodyBytes;
            builder.ConfigureServices(services =>
            {
                services.AddSingleton(store);
                services.AddHostedService<OfflinePurgeService>();
            });
            builder.MapRoutes(app =>
            {
                MapRoutes(app);
                OfflineEndpoints.Map(app, store, settings);
            });
        }

        internal static void MapRoutes(IEndpointRouteBuilder app)
        {
            // Behind the region token like everything but the health endpoints; the host checks it first.
            app.MapGet("/offline/v1/status", () => Results.Json(new StatusReply("offline-messages", Contract)));
        }

        /// <summary>The reply of <c>GET /offline/v1/status</c>: who answers and which contract it speaks. Pinned by a golden file. Touches no database.</summary>
        internal sealed record StatusReply(string Service, int Contract);
    }
}

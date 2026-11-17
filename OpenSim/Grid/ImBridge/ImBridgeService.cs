using Halcyon.ServiceHost;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Halcyon.ImBridge
{
    /// <summary>
    /// The instant-message bridge on <see cref="ServiceProgram"/> (brief 41, ADR messaging/0001). Placeholder: the real wiring replaces <see cref="Configure"/>.
    /// </summary>
    public static class ImBridgeService
    {
        /// <summary>The wire contract's version (<c>/im/v1/</c> for the operator routes), a contract from its first release (ADR 0029 point 5).</summary>
        public const int Contract = 1;

        public static readonly ServiceDefinition<ImBridgeSettings> Definition = new ServiceDefinition<ImBridgeSettings>(
            ImBridgeSettings.SectionName, "IM BRIDGE", "imbridge.toml", ImBridgeSettings.FromConfig, Configure)
        {
            SecretKeys = new[] { "core_connection_string", "offline_secret", "xmpp_component_secret", "xmpp_admin_password", "offline_upstream_token" },
        };

        private static void Configure(ServiceAppBuilder builder, ImBridgeSettings settings)
        {
            builder.MapRoutes(app => app.MapGet("/im/v1/status", () => Results.Json(new StatusReply("im-bridge", Contract))));
        }

        /// <summary>The reply of <c>GET /im/v1/status</c>: who answers and which contract it speaks. Pinned by a golden file. Touches no database and not the XMPP server.</summary>
        internal sealed record StatusReply(string Service, int Contract);
    }
}

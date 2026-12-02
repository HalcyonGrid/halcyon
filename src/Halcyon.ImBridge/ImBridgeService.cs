using System;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Halcyon.ImBridge.Admin;
using Halcyon.ImBridge.Data;
using Halcyon.ImBridge.Grid;
using Halcyon.ImBridge.Messaging;
using Halcyon.ImBridge.Offline;
using Halcyon.ImBridge.Xmpp;
using Halcyon.ServiceHost;
using Halcyon.SharedStore;
using log4net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Halcyon.ImBridge
{
    /// <summary>
    /// The instant-message bridge on <see cref="ServiceProgram"/> (brief 41, ADR messaging/0001 with its Amendment 1). Scaling position: <b>shared-state</b>. Every copy connects to the
    /// XMPP server as the same component; the server accepts several connections for one domain and routes each stanza to one of them at random (verified, brief 40); a stanza
    /// routed to a connection that died silently is lost until the server notices (up to about 78 s measured, about 13 s with <c>net.ipv4.tcp_retries2=5</c> on the server's
    /// container); there is no lock and no standby. The grid-facing half is stateless apart from MySQL: any copy answers any <c>SaveMessage</c>, any command, any delivery. State: the
    /// <c>im_links</c> table (MySQL), the rate counters (in the grid's shared store when <c>[SharedStore]</c> names one, so one bound holds for every copy; otherwise in this copy's
    /// memory, and the bound is the limit times the number of copies), and one cache, the 60-second account state, whose bound holds with several copies because it is a lifetime, not
    /// an invalidation. The two sweeps (expired pending links, links of blocked accounts) are idempotent on every copy: each row is changed by one conditional statement. SIGTERM turns readiness to 503 first (the host), the drain runs, the listeners stop, and then the XMPP stream is closed
    /// cleanly (<c>&lt;/stream:stream&gt;</c>). <b>The health endpoints never look at the XMPP server</b> (AGENTS.md rule 10): an XMPP outage restarts nothing, and the stream's state is a
    /// log line and <c>GET /im/v1/stream</c>.
    /// <para>
    /// The region's two offline URLs are the routes <c>POST /offline-hook/{secret}/SaveMessage/</c> and <c>/RetrieveMessages/</c>, exempt from the token by a declaration here and
    /// guarded by the secret in the path (<see cref="OfflineHook"/>). Everything else is behind the token.
    /// </para>
    /// </summary>
    public static class ImBridgeService
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(ImBridgeService));

        /// <summary>The wire contract's version (<c>/im/v1/</c> for the operator routes), a contract from its first release (ADR 0029 point 5).</summary>
        public const int Contract = 1;

        public static readonly ServiceDefinition<ImBridgeSettings> Definition = CreateDefinition(ImBridgeRuntime.Create);

        /// <summary>The definition, with the parts of the process (the database, the grid, the stream) made by <paramref name="create"/>: the real ones, or a test's stand-ins.</summary>
        internal static ServiceDefinition<ImBridgeSettings> CreateDefinition(Func<ImBridgeSettings, ImBridgeRuntime> create)
        {
            return new ServiceDefinition<ImBridgeSettings>(
                ImBridgeSettings.SectionName, "IM BRIDGE", "imbridge.toml", ImBridgeSettings.FromConfig, (builder, settings) => Configure(builder, settings, create))
            {
                // Every secret is accepted from the environment or a _file key and refused in the settings file, like the token.
                SecretKeys = new[] { "core_connection_string", "offline_secret", "xmpp_component_secret", "xmpp_admin_password", "grid_key" },
                // The core series (the bridge's tables and views are core upgrades 9, 10 and 12), read once before the bridge listens or connects anywhere (ADR 0047 point 8).
                SchemaTargets = settings => new[] { Halcyon.Data.SchemaTarget.Core(settings.CoreConnectionString) },
            };
        }

        private static void Configure(ServiceAppBuilder builder, ImBridgeSettings settings, Func<ImBridgeSettings, ImBridgeRuntime> create)
        {
            ImBridgeRuntime runtime = create(settings);

            // No setting's value is logged (the process contract checks): the mode is one of three fixed words, the domains and addresses are the operator's.
            Log.Info("[IM BRIDGE] The bridge answers for its component domain on the XMPP server, offline upstream: " + settings.OfflineUpstream
                + ". This process's address must be one the user server trusts (trustednetworks.txt there).");

            string adminWarning = AdminApiWarning(settings, EnvironmentOf());
            if (adminWarning != null)
                Log.Warn(adminWarning);

            builder.MaxRequestBodyBytes = GridImXml.MaxBodyBytes;

            // The region's offline module cannot send a header: its two routes check a secret in the path themselves. Declared in code, as a fixed prefix, for POST only.
            builder.ExemptFromToken(TokenExemptRoute.Prefix(ImBridgeSettings.HookPrefix, TokenExemptionMode.SelfAuthenticated, "POST"));

            builder.ConfigureServices(services =>
            {
                services.AddSingleton(runtime);
                services.AddHostedService<XmppStreamService>();
                services.AddHostedService<LinkSweepService>();
                services.AddHostedService<PresenceService>();
            });

            // The operator routes (list, read, revoke): on the bridge's own [AdminApi] listener, which the environment turns on (docs/admin-api.md). No route creates a link.
            builder.AdminApi(new[] { Admin.ImRoutes.Group(runtime.Store) });

            builder.MapRoutes(app =>
            {
                MapRoutes(app, runtime);
                OfflineHook.Map(app, settings, runtime.Messenger, runtime.Upstream);
            });
        }

        private static System.Collections.Generic.IDictionary<string, string> EnvironmentOf()
        {
            System.Collections.Generic.Dictionary<string, string> environment = new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string name in new[] { "HALCYON__ADMINAPI__ENABLED", "HALCYON__ADMINAPI__TOKEN_STORE" })
            {
                string value = Environment.GetEnvironmentVariable(name);
                if (value != null)
                    environment[name] = value;
            }

            return environment;
        }

        /// <summary>The warning for an admin API that is on while the shared store is not: null when there is nothing to say.</summary>
        internal static string AdminApiWarning(ImBridgeSettings settings, System.Collections.Generic.IDictionary<string, string> environment)
        {
            environment.TryGetValue("HALCYON__ADMINAPI__ENABLED", out string enabled);
            if (!String.Equals(enabled?.Trim(), "true", StringComparison.OrdinalIgnoreCase))
                return null;

            environment.TryGetValue("HALCYON__ADMINAPI__TOKEN_STORE", out string tokenStore);
            bool memory = String.Equals(tokenStore?.Trim(), "memory", StringComparison.OrdinalIgnoreCase);
            if (settings.SharedStore.IsConfigured && !memory)
                return null;

            return "[IM BRIDGE] The admin API is enabled but the bridge's tokens are kept in this process, not in the grid's shared store ("
                + (memory ? "[AdminApi] token_store is memory" : "[SharedStore] connection is not set") + "): a token made on the user server is not known here, so every call to /v1/im answers 401. "
                + "Set [SharedStore] for the bridge (the same store the user server uses) and leave token_store at auto; docs/in-world-messaging.md section 12.3.";
        }

        internal static void MapRoutes(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder app, ImBridgeRuntime runtime)
        {
            // Behind the token like everything but the health endpoints and the two offline routes. Neither looks at the XMPP server or the database.
            app.MapGet("/im/v1/status", () => Results.Json(new StatusReply("im-bridge", Contract)));
            app.MapGet("/im/v1/stream", () => Results.Json(new StreamReply(runtime.Stream != null && runtime.Stream.IsConnected)));
        }

        /// <summary>The reply of <c>GET /im/v1/status</c>: who answers and which contract it speaks. Pinned by a golden file. Touches no database and not the XMPP server.</summary>
        internal sealed record StatusReply(string Service, int Contract);

        /// <summary>The reply of <c>GET /im/v1/stream</c>: whether this copy's XMPP stream is up right now. An operator's question, never a health check.</summary>
        internal sealed record StreamReply(bool Connected);
    }

    /// <summary>The parts of one copy of the bridge: its database, its grid clients, its XMPP stream, its messaging logic and its upstream. Built once at start-up.</summary>
    internal sealed class ImBridgeRuntime
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(ImBridgeRuntime));

        public ImBridgeRuntime(ImBridgeSettings settings, ImStore store, GridClient grid, ComponentStream stream, BridgeMessenger messenger, OfflineUpstream upstream,
            SharedStoreConnection sharedStore = null)
        {
            SharedStore = sharedStore;
            Settings = settings;
            Store = store;
            Grid = grid;
            Stream = stream;
            Messenger = messenger;
            Upstream = upstream;
        }

        public ImBridgeSettings Settings { get; }
        public ImStore Store { get; }
        public GridClient Grid { get; }

        /// <summary>The XMPP stream; null in a test that stands in for it.</summary>
        public ComponentStream Stream { get; }
        public BridgeMessenger Messenger { get; }
        public OfflineUpstream Upstream { get; }

        /// <summary>The grid's shared store, or null when none is configured (the rate counters are then in this copy's memory).</summary>
        public SharedStoreConnection SharedStore { get; }

        public static ImBridgeRuntime Create(ImBridgeSettings settings)
        {
            ImStore store = new ImStore(settings.CoreConnectionString);
            GridClient grid = new GridClient(settings.UserServerUrl, settings.GridServerUrl, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3), settings.GridKey);

            ComponentStream stream = null;
            BridgeMessenger messenger = null;
            stream = new ComponentStream(new ComponentOptions
            {
                Host = settings.XmppServerHost,
                Port = settings.XmppComponentPort,
                Domain = settings.EffectiveComponentDomain,
                ServerDomain = settings.XmppDomain.Trim().ToLowerInvariant(),
                Secret = settings.XmppComponentSecret,
                ReconnectMinimum = TimeSpan.FromSeconds(settings.ReconnectMinSeconds),
                ReconnectMaximum = TimeSpan.FromSeconds(settings.ReconnectMaxSeconds),
                PingInterval = TimeSpan.FromSeconds(settings.PingIntervalSeconds),
                PingTimeout = TimeSpan.FromSeconds(settings.PingTimeoutSeconds),
                TcpKeepAlive = TimeSpan.FromSeconds(settings.TcpKeepAliveSeconds),
            }, stanza => messenger.HandleStanzaAsync(stanza));

            // The rate counters: in the grid's shared store when [SharedStore] names one (one bound for every copy, brief 34), otherwise in this copy's memory (the bound is the limit times the
            // copies, and the docs say so). A store that is configured and cannot be reached stops the start with a message that names the server and never the connection string.
            SharedStoreConnection shared = settings.SharedStore.IsConfigured ? SharedStoreConnection.Open(settings.SharedStore, SharedStoreFeatures.Counters, "halcyon-imbridge") : null;
            IRateCounters counters = shared != null ? new SharedRateCounters(shared) : new MemoryRateCounters(TimeProvider.System);
            Log.Info(shared != null
                ? "[IM BRIDGE] Rate counters: in the grid's shared store; one bound holds for every copy."
                : "[IM BRIDGE] Rate counters: in this copy's memory ([SharedStore] is not set); with several copies the bound is the limit times the number of copies.");

            // One upstream, used for the regions' offline calls and for a phone's message to an avatar who is not online: there is no store of the bridge's own.
            OfflineUpstream upstream = new OfflineUpstream(settings);
            messenger = new BridgeMessenger(settings, store, grid, stanza => stream.SendAsync(stanza), TimeProvider.System, counters, new InviteClient(settings), upstream: upstream);
            return new ImBridgeRuntime(settings, store, grid, stream, messenger, upstream, shared);
        }
    }

    /// <summary>
    /// Holds this copy's XMPP stream for the life of the process: started with the host, stopped after the listeners (so a stanza in flight still has its stream), and a stop writes
    /// the closing tag. A <see cref="BackgroundService"/> so the host watches it (a fault is exit code 4); the stream itself never throws for a lost connection, it reconnects.
    /// </summary>
    internal sealed class XmppStreamService : BackgroundService
    {
        private readonly ImBridgeRuntime m_runtime;

        public XmppStreamService(ImBridgeRuntime runtime)
        {
            m_runtime = runtime;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (m_runtime.Stream == null)
                return;
            await m_runtime.Stream.RunAsync(stoppingToken).ConfigureAwait(false);
        }

        public override async Task StopAsync(CancellationToken cancellationToken)
        {
            await base.StopAsync(cancellationToken).ConfigureAwait(false);

            // Phone messages already accepted are finished, within the host's own budget for this stop.
            try
            {
                await m_runtime.Messenger.WhenIdleAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            // The listeners have stopped and the stream is closed: nothing is counting any more.
            m_runtime.SharedStore?.Dispose();
        }
    }

    /// <summary>
    /// Runs this copy's sweeps (<see cref="LinkSweeper"/>) every <c>sweep_interval_seconds</c>, after a random first wait so several copies do not start together. Idempotent: any number of
    /// copies may run it. A failed pass (the database is away) is one log line with the exception's type and the next pass tries again; it never stops the process.
    /// </summary>
    internal sealed class LinkSweepService : BackgroundService
    {
        private static readonly ILog Log = LogManager.GetLogger(typeof(LinkSweepService));

        private readonly ImBridgeRuntime m_runtime;

        public LinkSweepService(ImBridgeRuntime runtime)
        {
            m_runtime = runtime;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            TimeSpan interval = TimeSpan.FromSeconds(m_runtime.Settings.SweepIntervalSeconds);
            LinkSweeper sweeper = new LinkSweeper(m_runtime.Store);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Random.Shared.NextDouble() * Math.Min(interval.TotalSeconds, 30)), stoppingToken).ConfigureAwait(false);
                using (PeriodicTimer timer = new PeriodicTimer(interval))
                {
                    do
                    {
                        try
                        {
                            await sweeper.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                        }
                        catch (Exception e) when (!(e is OperationCanceledException && stoppingToken.IsCancellationRequested))
                        {
                            Log.Warn("[IM BRIDGE] A sweep of the phone links failed (" + e.GetType().Name + "); it will be tried again.");
                        }
                    }
                    while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
                }
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>
    /// Runs this copy's presence poll (<see cref="PresenceRelay.RunOnceAsync"/>) every <c>presence_poll_seconds</c>, after a random first wait so several copies do not start together; 0 turns it off.
    /// Every copy polls and tells only what changed against its own last known state, so a stanza may be sent twice and never needs to be coordinated (AGENTS.md rule 13). A failed pass is
    /// the relay's own log line; this loop never stops for it.
    /// </summary>
    internal sealed class PresenceService : BackgroundService
    {
        private readonly ImBridgeRuntime m_runtime;

        public PresenceService(ImBridgeRuntime runtime)
        {
            m_runtime = runtime;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (m_runtime.Settings.PresencePollSeconds <= 0)
                return;

            TimeSpan interval = TimeSpan.FromSeconds(m_runtime.Settings.PresencePollSeconds);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Random.Shared.NextDouble() * Math.Min(interval.TotalSeconds, 30)), stoppingToken).ConfigureAwait(false);
                using (PeriodicTimer timer = new PeriodicTimer(interval))
                {
                    do
                    {
                        await m_runtime.Messenger.Presence.RunOnceAsync(stoppingToken).ConfigureAwait(false);
                    }
                    while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
                }
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}

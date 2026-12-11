using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace Halcyon.GridInit
{
    /// <summary>A file a run writes: where (relative to the output directory, forward slashes), what, and whether it holds a secret (mode 0600 in a 0700 directory) or not (0644).</summary>
    public sealed class PlannedFile
    {
        public string Path { get; init; }

        public string Content { get; init; }

        public bool Secret { get; init; }

        public string Description { get; init; }

        /// <summary>Whether the file is only written when it does not exist (a file the operator is expected to edit, never replaced by --force).</summary>
        public bool CreateOnly { get; init; }
    }

    /// <summary>
    /// One process of the grid, as data (handoff brief 12: "the emitted service list is data, so a new service is one more entry"). Both the Compose project and the systemd units are
    /// rendered from these, and the configuration directory each process reads is its own (<see cref="ConfigDirectory"/>), so a process reads the same files whichever way it runs.
    /// The list is derived from <c>deploy/compose/compose.yaml</c> and its overlays (<c>GridPlanTests</c> compares it with them).
    /// </summary>
    public sealed class ServiceSpec
    {
        /// <summary>The Compose service name and the unit's suffix: <c>userserver</c>, <c>region-9000</c>.</summary>
        public string Name { get; init; }

        /// <summary>The image, without registry and tag: <c>halcyon-userserver</c>.</summary>
        public string Image { get; init; }

        /// <summary>The executable in the release archive (<c>Halcyon.UserServer</c>, <c>aperture</c>).</summary>
        public string Executable { get; init; }

        public string Title { get; init; }

        /// <summary>Seconds the process is given to stop: 60 for a region (it persists its objects), 30 for the others, as the Compose test grid.</summary>
        public int GraceSeconds { get; init; } = 30;

        /// <summary>The services this one starts after (Compose <c>depends_on</c> with healthy, systemd <c>After=</c> and <c>Wants=</c>).</summary>
        public List<string> After { get; } = new List<string>();

        /// <summary>Its configuration directory, relative to the output directory (<c>config/userserver</c>), mounted at <c>/config</c> and named by <c>HALCYON_CONFIG_DIR</c>.</summary>
        public string ConfigDirectory { get; init; }

        /// <summary>The environment file that holds its secrets (<c>secrets/userserver.env</c>), or null.</summary>
        public string SecretFile { get; init; }

        /// <summary>Its secrets, as variable and value. Written only to <see cref="SecretFile"/>, never to a unit, a Compose file or a configuration file.</summary>
        public List<KeyValuePair<string, string>> Secrets { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>Settings that are not secret and are the same wherever it runs.</summary>
        public List<KeyValuePair<string, string>> Env { get; } = new List<KeyValuePair<string, string>>();

        public List<KeyValuePair<string, string>> ComposeEnv { get; } = new List<KeyValuePair<string, string>>();

        public List<KeyValuePair<string, string>> SystemdEnv { get; } = new List<KeyValuePair<string, string>>();

        /// <summary>Command-line arguments with <c>{config}</c> (the configuration directory) and <c>{install}</c> (the release archive's directory) placeholders; the same for both deployments except where noted.</summary>
        public List<string> Arguments { get; } = new List<string>();

        /// <summary>True when the process writes state worth keeping (a volume at <c>/data</c>, a directory under <c>data/</c>).</summary>
        public bool KeepsData { get; init; }

        public bool IsRegion { get; init; }

        public int Port { get; init; }
    }

    public sealed class GridPlan
    {
        public GridAnswers Answers { get; init; }

        public SecretSet Secrets { get; init; }

        public IReadOnlyList<ServiceSpec> Services { get; init; }

        /// <summary>Every file a run writes, in the order they are written.</summary>
        public IReadOnlyList<PlannedFile> Files { get; init; }

        /// <summary>The first administrator's id, or null in a dry run before the account exists.</summary>
        public Guid? AdminId { get; init; }
    }

    /// <summary>
    /// Everything a run writes, worked out from the answers, the secrets and the first administrator's id, with no side effect: the same inputs always give the same text, so a second run
    /// can tell "unchanged" from "differs". The regions' ids are a function of the schema and the port for the same reason.
    /// </summary>
    public static class GridPlanner
    {
        private const string CoreOptions = "Pooling=True;Min Pool Size=0;";

        /// <summary>The problems the combination of answers has beyond each one being valid (they would have to be known before a database is touched).</summary>
        public static IReadOnlyList<string> Check(GridAnswers a)
        {
            List<string> problems = new List<string>();
            if (a.EmitCompose && !IsLoopback(a.ServicesAddress))
                problems.Add("In the Compose project every process shares one network namespace and meets on 127.0.0.1: --services-address must be 127.0.0.1 with --emit compose (the processes of a grid on several machines are configured by hand).");
            if (a.EmitCompose && (IsLoopback(a.ProcessDatabaseHost)))
                problems.Add("A container cannot reach 127.0.0.1 of its host: give --services-database-host the address the containers reach the database at (for example the host's address, or a Docker network alias).");
            if (a.EmitSystemd)
            {
                // A unit is installed as root and names this path: the absolute form (the current directory is part of it for a relative --output) must be as plain as --output is.
                string full = System.IO.Path.GetFullPath(a.OutputDirectory);
                if (!full.StartsWith('/') || !System.Text.RegularExpressions.Regex.IsMatch(full, "^[A-Za-z0-9._/-]{1,300}\\z"))
                    problems.Add("A systemd unit names the paths of the machine it runs on, and is installed as root: give --output as an absolute /path of letters, digits and . _ - / on a Linux machine (the absolute form of the one given is not that).");
            }
            return problems;
        }

        public static bool IsLoopback(string host) => host == "localhost" || host.StartsWith("127.", StringComparison.Ordinal);

        public static GridPlan Plan(GridAnswers a, SecretSet secrets, Guid? adminId)
        {
            List<ServiceSpec> services = Services(a, secrets);
            RefuseBothOfflineStores(services);
            List<PlannedFile> files = new List<PlannedFile>();

            files.Add(SecretsFile(a, secrets));
            foreach (IGrouping<string, ServiceSpec> group in services.Where(s => s.SecretFile != null).GroupBy(s => s.SecretFile))
            {
                ServiceSpec first = group.First();
                files.Add(new PlannedFile
                {
                    Path = group.Key,
                    Secret = true,
                    Description = "the secrets of " + string.Join(", ", group.Select(s => s.Title)),
                    Content = EnvFile.Render(
                        "Written by halcyon-admin grid init. Secrets of " + string.Join(", ", group.Select(s => s.Title)) + ": mode 0600, read by systemd's EnvironmentFile= or Compose's env_file:.\nDo not commit, copy or print this file.",
                        first.Secrets),
                });
            }

            foreach (PlannedFile file in ConfigFiles(a, services, adminId))
                files.Add(file);

            GridPlan plan = new GridPlan { Answers = a, Secrets = secrets, Services = services, Files = files, AdminId = adminId };
            if (!a.EmitSystemd && !a.EmitCompose)
                return plan;

            // The deployments are rendered from the plan's own services and files, and added to it.
            List<PlannedFile> all = new List<PlannedFile>(files);
            if (a.EmitSystemd)
                all.AddRange(SystemdRenderer.Render(plan));
            if (a.EmitCompose)
                all.AddRange(ComposeRenderer.Render(plan));
            return new GridPlan { Answers = a, Secrets = secrets, Services = services, Files = all, AdminId = adminId };
        }

        /// <summary>
        /// The built-in offline message service and the instant-message bridge are exclusive on a grid (ADR messaging/0001 amendment 5): a plan that holds the service beside the bridge, or a
        /// region whose offline URL is the bridge's beside the service, is refused with one line. <see cref="Services"/> never builds one; this is the check that keeps it so.
        /// </summary>
        public static void RefuseBothOfflineStores(IReadOnlyList<ServiceSpec> services)
        {
            bool service = services.Any(x => x.Name == "offlinemessages");
            bool bridge = services.Any(x => x.Name == "imbridge")
                || services.Any(x => x.IsRegion && x.Secrets.Concat(x.Env).Any(p => p.Key == "HALCYON__MESSAGING__OFFLINEMESSAGEURL"));
            if (service && bridge)
                throw new GridInitException("The built-in offline message service and the instant-message bridge are exclusive: a region cannot use both, and the bridge does not store messages in the service. "
                    + "Choose one. A grid with the bridge that still wants offline messages kept runs its own store behind the bridge (offline_upstream = \"legacy\" and offline_upstream_url in imbridge.toml).");
        }

        // ---- the secrets -------------------------------------------------------------------------------------------------------------------------------

        private static PlannedFile SecretsFile(GridAnswers a, SecretSet secrets)
        {
            return new PlannedFile
            {
                Path = "secrets/secrets.env",
                Secret = true,
                Description = "every generated and supplied secret, by name (the other secret files are made from it)",
                Content = EnvFile.Render(
                    "Written by halcyon-admin grid init: the grid's secrets, by name. Mode 0600. A later run keeps every value here (it never rewrites one); to change one,\ndelete its line, run grid init again with --force, and restart what uses it. Do not commit, copy or print this file.",
                    SecretSet.Needed(a, secrets.All).Where(secrets.Has).Select(n => new KeyValuePair<string, string>(n, secrets[n]))),
            };
        }

        // ---- the processes --------------------------------------------------------------------------------------------------------------------------

        private static string Connection(GridAnswers a, SecretSet s, string schema, int minPool) =>
            "Server=" + a.ProcessDatabaseHost + ";Port=" + a.ProcessDatabasePort.ToString(CultureInfo.InvariantCulture) + ";Database=" + schema + ";User ID=" + a.LimitedUser + ";Password="
            + s[SecretNames.DatabasePassword] + ";Pooling=True;Min Pool Size=" + minPool.ToString(CultureInfo.InvariantCulture) + ";" + Ssl(a);

        private static string Ssl(GridAnswers a) => a.ProcessSslMode == null ? string.Empty : "SslMode=" + a.ProcessSslMode + ";";

        private static string Template(GridAnswers a, SecretSet s) =>
            "Database=" + a.RdbSchema + ";User ID=" + a.LimitedUser + ";Password=" + s[SecretNames.DatabasePassword] + ";" + CoreOptions + Ssl(a);

        private static string StoreConnection(GridAnswers a, SecretSet s)
        {
            if (a.SharedStore == SharedStoreKind.None)
                return null;
            string address = a.SharedStore == SharedStoreKind.Compose ? "valkey:" + GridPorts.SharedStore.ToString(CultureInfo.InvariantCulture) : a.SharedStoreAddress;
            return s.Has(SecretNames.SharedStorePassword) ? address + ",password=" + s[SecretNames.SharedStorePassword] : address;
        }

        private static void Add(List<KeyValuePair<string, string>> list, string key, string value) => list.Add(new KeyValuePair<string, string>(key, value));

        private static string WhipUrl(GridAnswers a, SecretSet s) => "whip://" + s[SecretNames.WhipPassword] + "@" + a.WhipHost + ":" + a.WhipPort.ToString(CultureInfo.InvariantCulture);

        public static List<ServiceSpec> Services(GridAnswers a, SecretSet s)
        {
            List<ServiceSpec> list = new List<ServiceSpec>();
            string metrics = a.Metrics == MetricsKind.Compose ? "http://prometheus:9090/api/v1/otlp" : a.Metrics == MetricsKind.Endpoint ? a.MetricsEndpoint : null;
            string store = StoreConnection(a, s);
            string svc = a.ServicesAddress;
            bool loopbackServices = IsLoopback(svc);

            void Common(ServiceSpec spec)
            {
                if (metrics != null)
                    Add(spec.Env, "HALCYON__METRICS__OTLP_ENDPOINT", metrics);
            }

            ServiceSpec user = new ServiceSpec { Name = "userserver", Image = "halcyon-userserver", Executable = "Halcyon.UserServer", Title = "the user server", ConfigDirectory = "config/userserver", SecretFile = "secrets/userserver.env", Port = GridPorts.UserServer };
            Add(user.Secrets, "HALCYON_GRID_KEY", s[SecretNames.GridKey]);
            Add(user.Secrets, "HALCYON_CORE_CONNECTION", Connection(a, s, a.CoreSchema, 0));
            Add(user.Secrets, "HALCYON__STARTUP__CORE_CONNECTION_STRING", Connection(a, s, a.CoreSchema, 0));
            if (store != null)
                Add(user.Secrets, "HALCYON__SHAREDSTORE__CONNECTION", store);
            // The account service channel the grid pages call (ADR 0051 decision 1.3): one secret, in the user server's file and the grid pages', and in no other process.
            Add(user.Secrets, "HALCYON__ACCOUNTSERVICE__TOKEN", s[SecretNames.AccountServiceToken]);
            // The key that seals the two-factor keys the user server stores (ADR 0051 decision 12.4): the user server only, and the switch ([TwoFactor] enabled) is the operator's to turn on.
            Add(user.Secrets, "HALCYON__TWOFACTOR__SECRET_KEY", s[SecretNames.TwoFactorKey]);
            Add(user.Env, "HALCYON__ADMINAPI__ENABLED", "true");
            Add(user.ComposeEnv, "HALCYON__ADMINAPI__LISTEN", "*:" + GridPorts.AdminApi.ToString(CultureInfo.InvariantCulture));
            Add(user.SystemdEnv, "HALCYON__ADMINAPI__LISTEN", "127.0.0.1:" + GridPorts.AdminApi.ToString(CultureInfo.InvariantCulture));
            if (a.SharedStore == SharedStoreKind.Compose)
                user.After.Add("valkey");
            // Behind a proxy (ADR 0030): the user server believes X-Forwarded-For from the proxy and from no one else. Caddy's address is fixed on the edge network; an external proxy's are the ones given.
            if (a.Tls == TlsKind.Caddy)
                Add(user.ComposeEnv, "HALCYON__USERSERVER__TRUSTED_PROXIES", ComposeRenderer.EdgeProxyAddress);
            else if (a.TrustedProxies.Count > 0)
                Add(user.Env, "HALCYON__USERSERVER__TRUSTED_PROXIES", string.Join(",", a.TrustedProxies));
            Common(user);
            user.Arguments.Add("-background=true");
            list.Add(user);

            ServiceSpec grid = new ServiceSpec { Name = "gridserver", Image = "halcyon-gridserver", Executable = "Halcyon.GridServer", Title = "the grid server", ConfigDirectory = "config/gridserver", SecretFile = "secrets/gridserver.env", Port = GridPorts.GridServer };
            Add(grid.Secrets, "HALCYON_GRID_KEY", s[SecretNames.GridKey]);
            Add(grid.Secrets, "HALCYON_CORE_CONNECTION", Connection(a, s, a.CoreSchema, 0));
            Add(grid.Secrets, "HALCYON_WHIP_URL", WhipUrl(a, s));
            grid.After.Add("userserver");
            Common(grid);
            grid.Arguments.Add("-background=true");
            list.Add(grid);

            ServiceSpec messaging = new ServiceSpec { Name = "messagingserver", Image = "halcyon-messagingserver", Executable = "Halcyon.MessagingServer", Title = "the messaging server", ConfigDirectory = "config/messagingserver", SecretFile = "secrets/messagingserver.env", Port = GridPorts.MessagingServer };
            Add(messaging.Secrets, "HALCYON_GRID_KEY", s[SecretNames.GridKey]);
            Add(messaging.Secrets, "HALCYON_CORE_CONNECTION", Connection(a, s, a.CoreSchema, 0));
            messaging.After.Add("gridserver");
            Common(messaging);
            messaging.Arguments.Add("-background=true");
            list.Add(messaging);

            ServiceSpec aperture = new ServiceSpec { Name = "aperture", Image = "halcyon-aperture", Executable = "aperture", Title = "Aperture", ConfigDirectory = "config/aperture", SecretFile = "secrets/aperture.env", KeepsData = true, Port = GridPorts.Aperture };
            Add(aperture.Secrets, "HALCYON__SERVER__ADMINTOKEN", s[SecretNames.ApertureToken]);
            Add(aperture.Secrets, "HALCYON__ASSETWHIP1__PASSWORD", s[SecretNames.WhipPassword]);
            Add(aperture.ComposeEnv, "HALCYON__ASSETSREAD__CACHEPATH", "/data/aperture-cache");
            aperture.After.Add("messagingserver");
            aperture.Arguments.Add("-config={config}/aperture.toml");
            Common(aperture);
            list.Add(aperture);

            ServiceSpec inventory = new ServiceSpec { Name = "inventoryserver", Image = "halcyon-inventoryserver", Executable = "Halcyon.InventoryServer", Title = "the inventory service", ConfigDirectory = "config/inventoryserver", SecretFile = "secrets/inventoryserver.env", Port = GridPorts.InventoryInternal };
            Add(inventory.Secrets, "HALCYON__INVENTORYSERVER__TOKEN", s[SecretNames.InventoryToken]);
            Add(inventory.Secrets, "HALCYON__INVENTORYSERVER__INVENTORY_CONNECTION_STRING", Connection(a, s, a.CoreSchema, 0));
            if (store != null)
                Add(inventory.Secrets, "HALCYON__SHAREDSTORE__CONNECTION", store);
            inventory.After.Add("messagingserver");
            if (a.SharedStore == SharedStoreKind.Compose)
                inventory.After.Add("valkey");
            Common(inventory);
            list.Add(inventory);

            // The built-in offline message service and the instant-message bridge are exclusive on a grid (ADR messaging/0001 amendment 5): a region cannot use both the service and
            // OfflineMessageURL, and the bridge does not chain to the service. With the bridge there is no service here (and no token for it).
            if (!a.ImBridge)
            {
                ServiceSpec offline = new ServiceSpec { Name = "offlinemessages", Image = "halcyon-offlinemessages", Executable = "Halcyon.OfflineMessages", Title = "the offline message service", ConfigDirectory = "config/offlinemessages", SecretFile = "secrets/offlinemessages.env", Port = GridPorts.OfflineMessages };
                Add(offline.Secrets, "HALCYON__OFFLINEMESSAGES__TOKEN", s[SecretNames.OfflineToken]);
                Add(offline.Secrets, "HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING", Connection(a, s, a.CoreSchema, 0));
                // Compose: the port is not published, the network is private, so the plain-HTTP warning is answered. systemd: bind the loopback address when everything is on this machine.
                Add(offline.ComposeEnv, "HALCYON__OFFLINEMESSAGES__BEHIND_TLS_PROXY", "true");
                if (loopbackServices)
                    Add(offline.SystemdEnv, "HALCYON__OFFLINEMESSAGES__LISTEN_ADDRESS", "127.0.0.1");
                Common(offline);
                list.Add(offline);
            }

            ServiceSpec pages = new ServiceSpec { Name = "gridpages", Image = "halcyon-gridpages", Executable = "Halcyon.GridPages", Title = "the grid pages", ConfigDirectory = "config/gridpages", SecretFile = "secrets/gridpages.env", Port = GridPorts.GridPages };
            Add(pages.Secrets, "HALCYON__GRIDPAGES__TOKEN", s[SecretNames.PagesToken]);
            Add(pages.Secrets, "HALCYON__GRIDPAGES__CORE_CONNECTION_STRING", Connection(a, s, a.CoreSchema, 0));
            Add(pages.Env, "HALCYON__GRIDPAGES__PUBLIC_URL", PagesUrl(a));
            Add(pages.Env, "HALCYON__GRIDPAGES__LOGIN_URL", LoginUrl(a));
            // The grid pages show what the user server decides (ADR 0051): the channel's address on the private network and its secret, and the proxies the pages believe for a visitor's address (the ones the user server believes).
            Add(pages.Secrets, "HALCYON__GRIDPAGES__ACCOUNT_SERVICE_TOKEN", s[SecretNames.AccountServiceToken]);
            Add(pages.Env, "HALCYON__GRIDPAGES__ACCOUNT_SERVICE_URL", Url(svc, GridPorts.UserServer));
            if (a.Tls == TlsKind.Caddy)
                Add(pages.ComposeEnv, "HALCYON__GRIDPAGES__TRUSTED_PROXIES", ComposeRenderer.EdgeProxyAddress);
            else if (a.TrustedProxies.Count > 0)
                Add(pages.Env, "HALCYON__GRIDPAGES__TRUSTED_PROXIES", string.Join(",", a.TrustedProxies));
            // The pages port is published to viewers' browsers: the plain-HTTP warning stays unless the operator says a TLS-terminating proxy is in front.
            if (a.BehindTlsProxy)
                Add(pages.ComposeEnv, "HALCYON__GRIDPAGES__BEHIND_TLS_PROXY", "true");
            Common(pages);
            list.Add(pages);

            if (a.ImBridge)
            {
                ServiceSpec bridge = new ServiceSpec { Name = "imbridge", Image = "halcyon-imbridge", Executable = "Halcyon.ImBridge", Title = "the instant-message bridge", ConfigDirectory = "config/imbridge", SecretFile = "secrets/imbridge.env", Port = GridPorts.ImBridge };
                Add(bridge.Secrets, "HALCYON__IMBRIDGE__TOKEN", s[SecretNames.ImBridgeToken]);
                Add(bridge.Secrets, "HALCYON__IMBRIDGE__CORE_CONNECTION_STRING", Connection(a, s, a.CoreSchema, 0));
                Add(bridge.Secrets, "HALCYON__IMBRIDGE__OFFLINE_SECRET", s[SecretNames.OfflineHookSecret]);
                Add(bridge.Secrets, "HALCYON__IMBRIDGE__GRID_KEY", s[SecretNames.GridKey]);
                Add(bridge.Secrets, "HALCYON__IMBRIDGE__XMPP_COMPONENT_SECRET", s[SecretNames.XmppComponentSecret]);
                Add(bridge.Secrets, "HALCYON__IMBRIDGE__XMPP_ADMIN_PASSWORD", s[SecretNames.XmppAdminPassword]);
                if (s.Has(SecretNames.ImBridgeValkeyPassword))
                    Add(bridge.Secrets, "HALCYON__SHAREDSTORE__CONNECTION", "valkey:" + GridPorts.SharedStore.ToString(CultureInfo.InvariantCulture) + ",user=imbridge,password=" + s[SecretNames.ImBridgeValkeyPassword]);
                Add(bridge.Env, "HALCYON__IMBRIDGE__USER_SERVER_URL", "http://" + svc + ":" + GridPorts.UserServer.ToString(CultureInfo.InvariantCulture));
                Add(bridge.Env, "HALCYON__IMBRIDGE__GRID_SERVER_URL", "http://" + svc + ":" + GridPorts.GridServer.ToString(CultureInfo.InvariantCulture));
                Add(bridge.Env, "HALCYON__IMBRIDGE__SERVICE_AVATAR_ID", StableId("service-avatar", a.CoreSchema).ToString());
                Add(bridge.Env, "HALCYON__IMBRIDGE__XMPP_DOMAIN", a.XmppDomain);
                Add(bridge.Env, "HALCYON__IMBRIDGE__XMPP_SERVER_HOST", a.XmppServerHost);
                Add(bridge.Env, "HALCYON__IMBRIDGE__XMPP_ADMIN_API_URL", a.XmppAdminApiUrl);
                Add(bridge.Env, "HALCYON__IMBRIDGE__XMPP_ADMIN_USER", a.XmppAdminUser);
                Add(bridge.ComposeEnv, "HALCYON__IMBRIDGE__BEHIND_TLS_PROXY", "true");
                if (a.SharedStore == SharedStoreKind.Compose)
                    bridge.After.Add("valkey");
                Common(bridge);
                list.Add(bridge);
            }

            for (int i = 0; i < a.RegionCount; i++)
            {
                int port = a.RegionPort(i);
                string name = "region-" + port.ToString(CultureInfo.InvariantCulture);
                ServiceSpec region = new ServiceSpec
                {
                    Name = name, Image = "halcyon-simulator", Executable = "Halcyon", Title = "region " + a.RegionName(i), GraceSeconds = 60, KeepsData = true, IsRegion = true, Port = port,
                    ConfigDirectory = "config/" + name, SecretFile = "secrets/regions.env",
                };
                if (i == 0)
                {
                    Add(region.Secrets, "HALCYON__STARTUP__CORE_CONNECTION_STRING", Connection(a, s, a.CoreSchema, 0));
                    Add(region.Secrets, "HALCYON__STARTUP__ESTATE_CONNECTION_STRING", Connection(a, s, a.CoreSchema, 0));
                    Add(region.Secrets, "HALCYON__STARTUP__STORAGE_CONNECTION_STRING", Connection(a, s, a.RdbSchema, 0));
                    Add(region.Secrets, "HALCYON__STARTUP__RDB_CONNECTION_TEMPLATE", Template(a, s));
                    Add(region.Secrets, "HALCYON__PROFILE__PROFILECONNSTRING", Connection(a, s, a.CoreSchema, 5));
                    foreach (string key in new[] { "GRID_SEND_KEY", "GRID_RECV_KEY", "USER_SEND_KEY", "USER_RECV_KEY" })
                        Add(region.Secrets, "HALCYON__NETWORK__" + key, s[SecretNames.GridKey]);
                    Add(region.Secrets, "HALCYON__NETWORK__ASSET_SERVER_URL", WhipUrl(a, s));
                    Add(region.Secrets, "HALCYON__STARTUP__APERTURE_SERVER_CAPS_TOKEN", s[SecretNames.ApertureToken]);
                    Add(region.Secrets, "HALCYON__INVENTORYSERVICE__TOKEN", s[SecretNames.InventoryToken]);
                    if (a.ImBridge)
                    {
                        Add(region.Secrets, "HALCYON__MESSAGING__OFFLINEMESSAGEURL", "http://" + svc + ":" + GridPorts.ImBridge.ToString(CultureInfo.InvariantCulture) + "/offline-hook/" + s[SecretNames.OfflineHookSecret]);
                    }
                    else
                    {
                        Add(region.Secrets, "HALCYON__MESSAGING__OFFLINEMESSAGETOKEN", s[SecretNames.OfflineToken]);
                    }
                }
                else
                {
                    region.Secrets.AddRange(list.First(x => x.IsRegion).Secrets);
                }

                Add(region.Env, "HALCYON__NETWORK__HTTP_LISTENER_PORT", port.ToString(CultureInfo.InvariantCulture));
                if (a.Tls != TlsKind.None)
                {
                    // What a viewer is handed for this region and for Aperture (ADR 0030): the proxy's address, the process's name as the prefix on the regions' host.
                    Add(region.Env, "HALCYON__NETWORK__PUBLIC_URL", RegionUrl(a, name));
                    Add(region.Env, "HALCYON__STARTUP__APERTURE_SERVER_URL", ApertureUrl(a));
                }
                Add(region.ComposeEnv, "HALCYON_HEALTHCHECK_URL", "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/health/ready");
                region.After.Add("aperture");
                region.After.Add("inventoryserver");
                region.Arguments.Add("-background=true");
                region.Arguments.Add("-config_master={install}/Halcyon.sample.toml");
                Common(region);
                list.Add(region);
            }

            return list;
        }

        // ---- the configuration files ----------------------------------------------------------------------------------------------------------------

        /// <summary>A UUID that is a function of its inputs (the first 16 bytes of a SHA-256, marked version 4), so a rerun renders the same region files.</summary>
        public static Guid StableId(string kind, string key)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("halcyon-grid-init|" + kind + "|" + key));
            byte[] bytes = hash.Take(16).ToArray();
            bytes[6] = (byte)((bytes[6] & 0x0F) | 0x40);
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
            return new Guid(bytes);
        }

        private static string Q(string text)
        {
            // A TOML basic string: every value written here is checked (a name, an address, a URL), but the quoting is complete anyway.
            StringBuilder b = new StringBuilder("\"");
            foreach (char c in text)
            {
                if (c == '"')
                    b.Append("\\\"");
                else if (c == '\\')
                    b.Append("\\\\");
                else if (c == '\n')
                    b.Append("\\n");
                else if (c == '\r' || c == '\t' || char.IsControl(c))
                    b.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                else
                    b.Append(c);
            }
            return b.Append('"').ToString();
        }

        private static string X(string text) => SecurityElement.Escape(text);

        private static string Url(string host, int port) => "http://" + host + ":" + port.ToString(CultureInfo.InvariantCulture);

        // ---- the addresses a viewer is handed (ADR 0030 decision 9) ---------------------------------------------------------------------------------------
        // Without --tls: http, the public address and the listener's own port. With it: https, the grid's name or the regions' name, and the route's prefix, on 443.

        private static string ViewerUrl(GridAnswers a, int port, string prefix) =>
            a.Tls == TlsKind.None ? Url(a.PublicAddress, port) : "https://" + a.PublicAddress + (prefix ?? string.Empty);

        public static string LoginUrl(GridAnswers a) => ViewerUrl(a, GridPorts.UserServer, ProxyPrefixes.Login);

        public static string ApertureUrl(GridAnswers a) => ViewerUrl(a, GridPorts.Aperture, ProxyPrefixes.Aperture);

        public static string InventoryUrl(GridAnswers a) => ViewerUrl(a, GridPorts.InventoryViewers, ProxyPrefixes.Inventory);

        public static string PagesUrl(GridAnswers a) => ViewerUrl(a, GridPorts.GridPages, null);

        /// <summary>A region process's public address, <c>--tls</c> only: the regions' host and the process's name (the route names the process, never the region).</summary>
        public static string RegionUrl(GridAnswers a, string processName) => "https://" + a.RegionAddress + ProxyPrefixes.Region(processName);

        /// <summary>
        /// The host name the regions are known by to the rest of the grid, for server-to-server calls and the region's own address: the public address, except behind a proxy, where the regions' public
        /// name resolves to an address the grid's own processes must not use (the hairpin: the plain ports are not published there) and the processes meet on the services' address.
        /// </summary>
        public static string RegionHost(GridAnswers a) => a.Tls == TlsKind.None ? a.PublicAddress : a.ServicesAddress;

        private static PlannedFile Config(string path, string description, string content, bool createOnly = false) => new PlannedFile { Path = path, Description = description, Content = content, CreateOnly = createOnly };

        public static IEnumerable<PlannedFile> ConfigFiles(GridAnswers a, IReadOnlyList<ServiceSpec> services, Guid? adminId)
        {
            string svc = a.ServicesAddress;
            string pub = a.PublicAddress;
            string halcyonToml = HalcyonToml(a);

            yield return Config("config/userserver/Halcyon.toml", "the settings the user server reads (grid information, the inventory and offline message services)", halcyonToml);
            yield return Config("config/userserver/UserServer_Config.xml", "the user server's configuration", UserServerXml(a));
            yield return Config("config/gridserver/GridServer_Config.xml", "the grid server's configuration", GridServerXml(a));
            yield return Config("config/messagingserver/MessagingServer_Config.xml", "the messaging server's configuration", MessagingServerXml(a));
            yield return Config("config/aperture/aperture.toml", "Aperture's configuration", ApertureToml(a));
            yield return Config("config/inventoryserver/inventoryserver.toml", "the inventory service's configuration", InventoryToml());
            if (!a.ImBridge)
                yield return Config("config/offlinemessages/offlinemessages.toml", "the offline message service's configuration", OfflineToml());
            yield return Config("config/gridpages/gridpages.toml", "the grid pages' configuration", GridPagesToml(a));
            if (a.ImBridge)
                yield return Config("config/imbridge/imbridge.toml", "the instant-message bridge's configuration", ImBridgeToml());

            if (a.Tls != TlsKind.None)
                yield return Config("config/proxy/Caddyfile", "the proxy tier's routing table (ADR 0030): the one table every proxy instance carries, generated from the grid's processes", ProxyTableFile(a, services));

            for (int i = 0; i < a.RegionCount; i++)
            {
                string dir = "config/region-" + a.RegionPort(i).ToString(CultureInfo.InvariantCulture);
                yield return Config(dir + "/Halcyon.toml", "the settings region " + a.RegionName(i) + " reads", halcyonToml);
                yield return Config(dir + "/Regions/region.toml", "region " + a.RegionName(i), RegionToml(a, i, adminId));
            }
        }

        /// <summary>
        /// The routing table (ADR 0030 decision 10): one Caddyfile, a route per region process, from the plan's own processes. With <c>--tls caddy</c> the upstreams are the <c>net</c> container's ports; with
        /// <c>--tls external</c> the services' address, for a Caddy of the operator's own (the same table is what any proxy instance carries; an ingress or a balancer is written to the same shape).
        /// </summary>
        public static string ProxyTableFile(GridAnswers a, IReadOnlyList<ServiceSpec> services)
        {
            bool caddy = a.Tls == TlsKind.Caddy;
            return CaddyfileRenderer.Render(new ProxyTable
            {
                GridHost = a.PublicAddress,
                RegionHost = a.RegionAddress,
                TlsArgument = a.AcmeEmail,
                Routes = ProxyRoutes.ForProcesses(caddy ? "net" : a.ServicesAddress, services.Where(s => s.IsRegion).Select(s => (s.Name, s.Port))),
                HealthListener = caddy,
                Header = "Written by halcyon-admin grid init for \"" + a.GridName.Replace("\"", "'").Replace("\n", " ") + "\" (--tls " + (caddy ? "caddy" : "external") + "): the proxy tier's routing table (ADR 0030, docs/scaling.md).\n"
                    + "Generated: a new region process is one more route, so run grid init again rather than editing it. Every process's public_url is the host and prefix of a route below.\n"
                    + "Certificates and the ACME account are kept in /data/caddy (a named volume), never in this directory.",
            });
        }

        public static string HalcyonToml(GridAnswers a)
        {
            string svc = a.ServicesAddress;
            StringBuilder t = new StringBuilder();
            t.Append("# The settings the user server and every region read (docs/configuration.md). Written by halcyon-admin grid init for \"").Append(a.GridName.Replace("\"", "'")).Append("\".\n");
            t.Append("# What differs between processes is an environment variable, and every secret is one (secrets/*.env): none is in this file.\n\n");
            t.Append("[Network]\n");
            t.Append("hostname = ").Append(Q(RegionHost(a))).Append('\n');
            t.Append("grid_server_url = ").Append(Q(Url(svc, GridPorts.GridServer))).Append('\n');
            t.Append("user_server_url = ").Append(Q(Url(svc, GridPorts.UserServer))).Append('\n');
            t.Append("messaging_server_url = ").Append(Q(Url(svc, GridPorts.MessagingServer))).Append("\n\n");
            t.Append("[Inventory]\n\n");
            t.Append("[InventoryService]\n");
            t.Append("public_url = ").Append(Q(InventoryUrl(a))).Append('\n');
            t.Append("control_url = ").Append(Q(Url(svc, GridPorts.InventoryInternal))).Append("\n\n");
            t.Append("[Messaging]\n");
            if (!a.ImBridge)
                t.Append("OfflineMessageService = ").Append(Q(Url(svc, GridPorts.OfflineMessages))).Append('\n');
            t.Append('\n');
            t.Append("[GridPages]\n");
            t.Append("public_url = ").Append(Q(PagesUrl(a))).Append("\n\n");
            t.Append("[Economy]\n");
            t.Append("CurrencySymbol = ").Append(Q(a.CurrencySymbol)).Append("\n\n");
            t.Append("[GridInfo]\n");
            t.Append("gridname = ").Append(Q(a.GridName)).Append('\n');
            t.Append("gridnick = ").Append(Q(a.GridNick)).Append('\n');
            t.Append("login = ").Append(Q(LoginUrl(a) + "/")).Append('\n');
            if (a.WebsiteUrl != null)
            {
                t.Append("about = ").Append(Q(a.WebsiteUrl)).Append('\n');
                t.Append("register = ").Append(Q(a.WebsiteUrl)).Append('\n');
            }
            return t.ToString();
        }

        private static string UserServerXml(GridAnswers a)
        {
            string svc = a.ServicesAddress;
            return "<Root>\n"
                + "  <!-- The user server. A value that starts with $ is read from the environment variable of that name, so the keys and the connection string are in secrets/userserver.env and not here. -->\n"
                + "  <Config\n"
                + "    default_startup_message=\"" + X("Welcome to " + a.GridName) + "\"\n"
                + "    default_grid_server=\"" + X(Url(svc, GridPorts.GridServer)) + "/\"\n"
                + "    grid_send_key=\"$HALCYON_GRID_KEY\"\n"
                + "    grid_recv_key=\"$HALCYON_GRID_KEY\"\n"
                + "    default_authentication_server=\"" + X(Url(svc, GridPorts.UserServer)) + "/\"\n"
                + "    library_name=\"Library\"\n"
                + "    library_location=\"./inventory/Libraries.xml\"\n"
                + "    database_connect=\"$HALCYON_CORE_CONNECTION\"\n"
                + "    http_port=\"" + GridPorts.UserServer.ToString(CultureInfo.InvariantCulture) + "\"\n"
                + "    http_ssl=\"False\"\n"
                + "    default_X=\"" + a.RegionLocationX.ToString(CultureInfo.InvariantCulture) + "\"\n"
                + "    default_Y=\"" + a.RegionLocationY.ToString(CultureInfo.InvariantCulture) + "\"\n"
                + "    map_server_uri=\"\"\n"
                + "    profile_server_uri=\"\"\n"
                + "    enable_hg_login=\"False\"\n"
                + "    default_loginLevel=\"0\"\n"
                + "    currency_symbol=\"" + X(a.CurrencySymbol) + "\"\n"
                + "  />\n"
                + "</Root>\n";
        }

        private static string GridServerXml(GridAnswers a)
        {
            string svc = a.ServicesAddress;
            return "<Root>\n"
                + "  <!-- The grid server. A value that starts with $ is read from the environment variable of that name (secrets/gridserver.env). -->\n"
                + "  <Config\n"
                + "    default_asset_server=\"$HALCYON_WHIP_URL\"\n"
                + "    asset_send_key=\"$HALCYON_GRID_KEY\"\n"
                + "    asset_recv_key=\"$HALCYON_GRID_KEY\"\n"
                + "    default_user_server=\"" + X(Url(svc, GridPorts.UserServer)) + "/\"\n"
                + "    user_send_key=\"$HALCYON_GRID_KEY\"\n"
                + "    user_recv_key=\"$HALCYON_GRID_KEY\"\n"
                + "    sim_send_key=\"$HALCYON_GRID_KEY\"\n"
                + "    sim_recv_key=\"$HALCYON_GRID_KEY\"\n"
                + "    database_connect=\"$HALCYON_CORE_CONNECTION\"\n"
                + "    http_port=\"" + GridPorts.GridServer.ToString(CultureInfo.InvariantCulture) + "\"\n"
                + "    allow_forceful_banlines=\"TRUE\"\n"
                + "    allow_region_registration=\"True\"\n"
                + "  />\n"
                + "</Root>\n";
        }

        private static string MessagingServerXml(GridAnswers a)
        {
            string svc = a.ServicesAddress;
            return "<Root>\n"
                + "  <!-- The messaging server. A value that starts with $ is read from the environment variable of that name (secrets/messagingserver.env). -->\n"
                + "  <Config\n"
                + "    default_user_server=\"" + X(Url(svc, GridPorts.UserServer)) + "/\"\n"
                + "    user_send_key=\"$HALCYON_GRID_KEY\"\n"
                + "    user_recv_key=\"$HALCYON_GRID_KEY\"\n"
                + "    default_grid_server=\"" + X(Url(svc, GridPorts.GridServer)) + "/\"\n"
                + "    grid_send_key=\"$HALCYON_GRID_KEY\"\n"
                + "    grid_recv_key=\"$HALCYON_GRID_KEY\"\n"
                + "    database_connect=\"$HALCYON_CORE_CONNECTION\"\n"
                + "    http_port=\"" + GridPorts.MessagingServer.ToString(CultureInfo.InvariantCulture) + "\"\n"
                + "    http_ssl=\"False\"\n"
                + "    published_ip=\"" + X(svc) + "\"\n"
                + "  />\n"
                + "</Root>\n";
        }

        private static string ApertureToml(GridAnswers a)
        {
            return "# Aperture (docs/aperture/README.md). The admin token and the WHIP password are in secrets/aperture.env (HALCYON__SERVER__ADMINTOKEN, HALCYON__ASSETWHIP1__PASSWORD).\n\n"
                + "[Server]\nAddress = \"*\"\nPort = " + GridPorts.Aperture.ToString(CultureInfo.InvariantCulture) + "\n\n"
                + "[AssetsRead]\n# CachePath is set by the deployment (HALCYON__ASSETSREAD__CACHEPATH): a path of a container or of a host has no place in a file both read.\nServers = \"AssetWHIP1\"\n\n"
                + "[AssetWHIP1]\nType = \"WHIP\"\nHost = " + Q(a.WhipHost) + "\nPort = " + a.WhipPort.ToString(CultureInfo.InvariantCulture) + "\n";
        }

        private static string InventoryToml()
        {
            return "# The inventory service (docs/inventory/api.md). The token and the connection string are in secrets/inventoryserver.env.\n\n"
                + "[InventoryServer]\nlisten_address = \"*\"\n# Viewers reach 8004; the regions' control routes and the health endpoint are on 8005, which nothing outside the grid needs.\n"
                + "viewer_port = " + GridPorts.InventoryViewers.ToString(CultureInfo.InvariantCulture) + "\ninternal_port = " + GridPorts.InventoryInternal.ToString(CultureInfo.InvariantCulture) + "\n";
        }

        private static string OfflineToml()
        {
            return "# The offline message service (docs/offline-messages/api.md). The token and the connection string are in secrets/offlinemessages.env.\n\n"
                + "[OfflineMessages]\nport = " + GridPorts.OfflineMessages.ToString(CultureInfo.InvariantCulture) + "\n";
        }

        private static string GridPagesToml(GridAnswers a)
        {
            string svc = a.ServicesAddress;
            StringBuilder t = new StringBuilder();
            t.Append("# The grid pages (docs/grid-pages.md). The token and the connection string are in secrets/gridpages.env; the public address and the content folder are set by the deployment.\n\n");
            t.Append("[GridPages]\nlisten_address = \"*\"\nport = ").Append(GridPorts.GridPages.ToString(CultureInfo.InvariantCulture)).Append('\n');
            t.Append("grid_name = ").Append(Q(a.GridName)).Append('\n');
            t.Append("status_services = [\n");
            t.Append("    ").Append(Q("user=" + Url(svc, GridPorts.UserServer) + "/health/ready")).Append(",\n");
            t.Append("    ").Append(Q("grid=" + Url(svc, GridPorts.GridServer) + "/health/ready")).Append(",\n");
            t.Append("    ").Append(Q("messaging=" + Url(svc, GridPorts.MessagingServer) + "/health/ready")).Append(",\n");
            t.Append("    ").Append(Q("inventory=" + Url(svc, GridPorts.InventoryInternal) + "/health/ready")).Append(",\n");
            t.Append("    ").Append(Q("aperture=" + Url(svc, GridPorts.Aperture) + "/health/ready")).Append(",\n");
            if (!a.ImBridge)
                t.Append("    ").Append(Q("offline-messages=" + Url(svc, GridPorts.OfflineMessages) + "/health/ready")).Append(",\n");
            for (int i = 0; i < a.RegionCount; i++)
                t.Append("    ").Append(Q("region-" + (i + 1).ToString(CultureInfo.InvariantCulture) + "=" + Url(svc, a.RegionPort(i)) + "/health/ready")).Append(",\n");
            t.Append("]\n");
            return t.ToString();
        }

        private static string ImBridgeToml()
        {
            return "# The instant-message bridge (docs/in-world-messaging.md). Every secret and address is in the environment (secrets/imbridge.env and the deployment).\n\n"
                + "# An IM for a resident who is not online and has no linked phone is not stored: the bridge and the built-in offline message service are exclusive, and \"none\" stores nothing.\n"
                + "# To keep such messages, run your own store that speaks the legacy offline protocol and set offline_upstream = \"legacy\" and offline_upstream_url (docs/in-world-messaging.md).\n"
                + "[ImBridge]\nlisten_address = \"*\"\nport = " + GridPorts.ImBridge.ToString(CultureInfo.InvariantCulture) + "\noffline_upstream = \"none\"\n";
        }

        private static string RegionToml(GridAnswers a, int index, Guid? adminId)
        {
            int port = a.RegionPort(index);
            Guid id = StableId("region", a.CoreSchema + "|" + port.ToString(CultureInfo.InvariantCulture));
            string owner = adminId.HasValue ? adminId.Value.ToString() : "00000000-0000-0000-0000-000000000000";
            return "# A region (docs/configuration.md, \"Region files\"). Its owner is the first administrator.\n"
                + "# No prim limits are set: the region holds 45000 prims (prim_limit, the prim COUNT) and a prim may be 256 m (max_prim_size) or, if physical, 10 m\n"
                + "# (physical_prim_max) on a side, the [Startup] NonPhysicalPrimMax and PhysicalPrimMax settings of the region process.\n"
                + "[Region]\n"
                + "sim_UUID = " + Q(id.ToString()) + "\n"
                + "sim_name = " + Q(a.RegionName(index)) + "\n"
                + "sim_location_x = " + Q((a.RegionLocationX + index).ToString(CultureInfo.InvariantCulture)) + "\n"
                + "sim_location_y = " + Q(a.RegionLocationY.ToString(CultureInfo.InvariantCulture)) + "\n"
                + "internal_ip_address = \"0.0.0.0\"\n"
                + "internal_ip_port = " + Q(port.ToString(CultureInfo.InvariantCulture)) + "\n"
                + "allow_alternate_ports = \"false\"\n"
                + "external_host_name = " + Q(RegionHost(a)) + "\n"
                + "master_avatar_uuid = " + Q(owner) + "\n"
                + "master_avatar_first = " + Q(a.AdminFirstName) + "\n"
                + "master_avatar_last = " + Q(a.AdminLastName) + "\n"
                + "lastmap_uuid = \"00000000-0000-0000-0000-000000000000\"\n"
                + "lastmap_refresh = \"0\"\n"
                + "clamp_prim_size = \"false\"\n"
                + "region_product = \"1\"\n"
                + "region_access = \"0\"\n"
                + "outside_ip = " + Q(a.Tls == TlsKind.None ? string.Empty : a.RegionIp) + "\n";
        }
    }
}

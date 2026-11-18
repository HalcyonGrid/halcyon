using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Halcyon.GridInit
{
    /// <summary>
    /// <c>--emit compose</c>: a Compose project in the output directory, rendered from the same list of processes as the systemd units and from the shape of <c>deploy/compose/compose.yaml</c> (the Compose test
    /// grid): one container per process, all in the network namespace of a <c>net</c> container so that they meet on 127.0.0.1 and only the viewer-facing ports are published, a read-only root filesystem,
    /// no capabilities, the process's own configuration directory mounted read-only at <c>/config</c>, and a health check that <c>depends_on</c> waits for.
    ///
    /// <para><b>What it leaves out of the test grid, on purpose:</b> the test grid's MySQL (the database is the operator's, and grid init has already made the schemas and the limited account in it),
    /// its WHIP server (a production grid brings its own), the seeded world, the fixed <c>Test User</c> account and the <c>db-init-*</c> steps (done by grid init, with the administrator's credential
    /// that Compose never sees). <b>Secrets are never in <c>compose.yaml</c> or <c>.env</c></b>: each service has an <c>env_file:</c> naming its secret file (mode 0600), and the Valkey and Grafana
    /// passwords are in files of their own. <c>.env</c> holds only what is not secret: the images, the published ports and the address they are published on.</para>
    /// </summary>
    public static class ComposeRenderer
    {
        // The pins of the test grid (deploy/compose/compose.yaml); a test holds these equal to it, so a bump there is a failing test here.
        public const string PauseImage = "registry.k8s.io/pause:3.10@sha256:ee6521f290b2168b6e0935a181d4cff9be1ac3f505666ef0e3c98fae8199917a";
        public const string ValkeyImage = "valkey/valkey:9.1@sha256:3add1a336a920ea54770a001ab6feb3da5fceea96a40373a3a2cd469b815f0b7";
        public const string PrometheusImage = "prom/prometheus:v3.16.0@sha256:e04987641b57704f408e31f6373ba4138ecf27cb4a165d24aabb6c38fddd0f06";
        public const string GrafanaImage = "grafana/grafana:13.3.1@sha256:0615ec4fbd4072004b7d86b46ded63013a74b7d6eb1119273dd89e8fa25c13cf";

        /// <summary>The Caddy of the TLS proxy tier (ADR 0030); a test holds it equal to <c>deploy/compose/compose.tls.yaml</c>'s.</summary>
        public const string CaddyImage = "caddy:2.11.9@sha256:4851e54a46b206517c574821bb5cc67f170d2156041e9fbc4c9193b45e84a75b";

        /// <summary>The <c>edge</c> network the proxy and the <c>net</c> container meet on, and their addresses in it (the test grid's defaults; change all three together if the subnet clashes with another network).</summary>
        public const string EdgeSubnet = "172.30.91.0/28";
        public const string EdgeNetAddress = "172.30.91.2";
        public const string EdgeProxyAddress = "172.30.91.3";

        public static IEnumerable<PlannedFile> Render(GridPlan plan)
        {
            GridAnswers a = plan.Answers;

            yield return new PlannedFile { Path = "compose.yaml", Description = "the Compose project", Content = ComposeFile(plan) };
            yield return new PlannedFile { Path = ".env", Description = "the Compose project's values (images and published ports: nothing secret)", Content = DotEnv(a) };

            if (a.SharedStore == SharedStoreKind.Compose)
            {
                List<KeyValuePair<string, string>> valkey = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("VALKEY_PASSWORD", plan.Secrets[SecretNames.SharedStorePassword]),
                    new KeyValuePair<string, string>("REDISCLI_AUTH", plan.Secrets[SecretNames.SharedStorePassword]),
                };
                if (plan.Secrets.Has(SecretNames.ImBridgeValkeyPassword))
                    valkey.Add(new KeyValuePair<string, string>("VALKEY_IMBRIDGE_PASSWORD", plan.Secrets[SecretNames.ImBridgeValkeyPassword]));
                yield return new PlannedFile
                {
                    Path = "secrets/valkey.env", Secret = true, Description = "the shared store's passwords",
                    Content = EnvFile.Render("Written by halcyon-admin grid init. The shared store's password (and, with the bridge, its own user's). Mode 0600; read by Compose's env_file:.\nDo not commit, copy or print this file.", valkey),
                };
            }

            if (a.Metrics == MetricsKind.Compose)
            {
                yield return new PlannedFile
                {
                    Path = "secrets/grafana.env", Secret = true, Description = "Grafana's administrator password",
                    Content = EnvFile.Render("Written by halcyon-admin grid init. Grafana's administrator password (the user is admin). Mode 0600; read by Compose's env_file:.\nDo not commit, copy or print this file.",
                        new[] { new KeyValuePair<string, string>("GF_SECURITY_ADMIN_PASSWORD", plan.Secrets[SecretNames.GrafanaPassword]) }),
                };
                foreach (string name in new[] { "prometheus.yml", "grafana/provisioning/dashboards/halcyon.yaml", "grafana/provisioning/datasources/prometheus.yaml", "grafana/dashboards/halcyon-overview.json" })
                {
                    yield return new PlannedFile
                    {
                        Path = "config/" + (name == "prometheus.yml" ? "prometheus/prometheus.yml" : name),
                        Description = "the metrics profile's " + Path.GetFileName(name) + " (the test grid's own)",
                        Content = Resource("metrics/" + name),
                    };
                }
            }
        }

        private static string Resource(string name)
        {
            using Stream stream = typeof(ComposeRenderer).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("The embedded file " + name + " is missing from this build.");
            using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd().Replace("\r\n", "\n");
        }

        /// <summary>The address the published ports are bound to: this machine only when the grid is for this machine only.</summary>
        public static string Bind(GridAnswers a) => GridPlanner.IsLoopback(a.PublicAddress) ? "127.0.0.1" : "0.0.0.0";

        private static string DotEnv(GridAnswers a)
        {
            StringBuilder t = new StringBuilder();
            t.Append("# Written by halcyon-admin grid init. The values of this Compose project: the images, and the host side of the published ports. Nothing here is secret (the secrets are in secrets/*.env).\n");
            t.Append("# A variable set in the environment of `docker compose` wins over this file.\n");
            t.Append("HALCYON_REGISTRY=").Append(a.ImageRegistry).Append('\n');
            t.Append("HALCYON_TAG=").Append(a.ImageTag).Append('\n');
            t.Append("# The address the viewer-facing ports are published on: ").Append(Bind(a) == "127.0.0.1" ? "this machine only (the public address is a loopback address)" : "every address of this machine (the public address is not loopback): put a firewall or a TLS-terminating proxy in front").Append(".\n");
            t.Append("HALCYON_BIND=").Append(Bind(a)).Append('\n');
            if (a.Tls == TlsKind.External)
                t.Append("# --tls external: the plain viewer ports are for your proxy, so they are published on this machine only; set this to 0.0.0.0 (or an address) when the proxy is on another machine and keep them off the internet.\nHALCYON_PROXY_BIND=127.0.0.1\n");
            t.Append("HALCYON_LOGIN_PORT=").Append(GridPorts.UserServer.ToString(CultureInfo.InvariantCulture)).Append('\n');
            t.Append("HALCYON_APERTURE_PORT=").Append(GridPorts.Aperture.ToString(CultureInfo.InvariantCulture)).Append('\n');
            t.Append("HALCYON_INVENTORY_PORT=").Append(GridPorts.InventoryViewers.ToString(CultureInfo.InvariantCulture)).Append('\n');
            t.Append("HALCYON_PAGES_PORT=").Append(GridPorts.GridPages.ToString(CultureInfo.InvariantCulture)).Append('\n');
            t.Append("# The admin API is published on 127.0.0.1 only, whatever HALCYON_BIND says: it speaks plain HTTP (docs/admin-api.md).\n");
            t.Append("HALCYON_ADMIN_API_PORT=").Append(GridPorts.AdminApi.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (a.Metrics == MetricsKind.Compose)
            {
                t.Append("HALCYON_PROMETHEUS_PORT=").Append(GridPorts.Prometheus.ToString(CultureInfo.InvariantCulture)).Append('\n');
                t.Append("HALCYON_GRAFANA_PORT=").Append(GridPorts.Grafana.ToString(CultureInfo.InvariantCulture)).Append('\n');
            }
            return t.ToString();
        }

        /// <summary>A YAML double-quoted scalar, with <c>$</c> doubled because Compose interpolates it.</summary>
        private static string Q(string text)
        {
            StringBuilder b = new StringBuilder("\"");
            foreach (char c in text)
            {
                if (c == '"')
                    b.Append("\\\"");
                else if (c == '\\')
                    b.Append("\\\\");
                else if (c == '$')
                    b.Append("$$");
                else if (c == '\n' || c == '\r' || c == '\t' || char.IsControl(c))
                    b.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
                else
                    b.Append(c);
            }
            return b.Append('"').ToString();
        }

        private static string ProjectName(GridAnswers a)
        {
            string name = "halcyon-" + new string(a.GridNick.ToLowerInvariant().Where(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_').ToArray());
            return name.Length > 60 ? name.Substring(0, 60) : name;
        }

        private static string Var(string name, string fallback) => "${" + name + ":-" + fallback + "}";

        private static string ImageRef(GridAnswers a, ServiceSpec s) => Var("HALCYON_REGISTRY", a.ImageRegistry) + "/" + s.Image + ":" + Var("HALCYON_TAG", a.ImageTag);

        private static string ComposeFile(GridPlan plan)
        {
            GridAnswers a = plan.Answers;
            StringBuilder y = new StringBuilder();
            y.Append("# Written by halcyon-admin grid init for the grid \"").Append(new string(a.GridNick.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray())).Append("\": every process of the grid, one container each, in the shape of deploy/compose/compose.yaml.\n");
            y.Append("#\n");
            y.Append("#   docker compose up --detach --wait          # returns when every process is healthy\n");
            y.Append("#   docker compose --profile metrics up ...    # with --metrics compose, also Prometheus and Grafana\n");
            y.Append("#\n");
            y.Append("# The database and the WHIP asset server are yours (this file does not run them). Every secret is in secrets/*.env, read through env_file:; nothing secret is in this file or in .env.\n");
            y.Append("# The images and the published ports are in .env.\n\n");
            y.Append("name: ").Append(ProjectName(a)).Append("\n\n");

            y.Append("# What every Halcyon container is: a read-only root filesystem, /tmp and /data as the only places to write, no capabilities, and the network of the \"net\" service.\n");
            y.Append("x-halcyon-service: &halcyon-service\n");
            y.Append("  network_mode: \"service:net\"\n  restart: unless-stopped\n  read_only: true\n  tmpfs:\n    - /tmp\n  cap_drop:\n    - ALL\n  security_opt:\n    - no-new-privileges:true\n\n");

            y.Append("services:\n");
            y.Append("  # The network the Halcyon processes share: every process meets the others on 127.0.0.1, and the ports published below are the only door.\n");
            y.Append("  net:\n");
            y.Append("    image: ").Append(PauseImage).Append('\n');
            y.Append("    restart: unless-stopped\n    read_only: true\n    cap_drop:\n      - ALL\n    security_opt:\n      - no-new-privileges:true\n");
            y.Append("    ports:\n");
            // With Caddy the plain TCP viewer ports are not published at all: the proxy reaches them across the edge network. With a proxy of your own they are for that proxy, on this machine unless told otherwise.
            string tcpBind = a.Tls == TlsKind.External ? Var("HALCYON_PROXY_BIND", "127.0.0.1") : Var("HALCYON_BIND", Bind(a));
            if (a.Tls != TlsKind.Caddy)
            {
                y.Append("      # Login (the user server), Aperture (textures and meshes), the inventory service's viewer port and the grid pages").Append(a.Tls == TlsKind.External ? ", for your proxy (--tls external)" : string.Empty).Append(".\n");
                foreach ((string variable, int port) in new[] { ("HALCYON_LOGIN_PORT", GridPorts.UserServer), ("HALCYON_APERTURE_PORT", GridPorts.Aperture), ("HALCYON_INVENTORY_PORT", GridPorts.InventoryViewers), ("HALCYON_PAGES_PORT", GridPorts.GridPages) })
                    y.Append("      - \"").Append(tcpBind).Append(':').Append(Var(variable, port.ToString(CultureInfo.InvariantCulture))).Append(':').Append(port.ToString(CultureInfo.InvariantCulture)).Append("\"\n");
            }
            y.Append("      # The admin API of the user server, on this machine only: log in with halcyon-admin --url http://127.0.0.1:").Append(GridPorts.AdminApi.ToString(CultureInfo.InvariantCulture)).Append(".\n");
            y.Append("      - \"127.0.0.1:").Append(Var("HALCYON_ADMIN_API_PORT", GridPorts.AdminApi.ToString(CultureInfo.InvariantCulture))).Append(':').Append(GridPorts.AdminApi.ToString(CultureInfo.InvariantCulture)).Append("\"\n");
            y.Append(a.Tls == TlsKind.None
                ? "      # The regions: the HTTP port and the UDP port viewers connect to, the same number on both sides because the region advertises it.\n"
                : "      # The regions' UDP port viewers connect to (nothing encrypts it in any viewer: TLS does not cover it), the same number on both sides because the region advertises it.\n");
            foreach (ServiceSpec region in plan.Services.Where(s => s.IsRegion))
            {
                string port = region.Port.ToString(CultureInfo.InvariantCulture);
                if (a.Tls != TlsKind.Caddy)
                    y.Append("      - \"").Append(a.Tls == TlsKind.External ? tcpBind : Var("HALCYON_BIND", Bind(a))).Append(':').Append(port).Append(':').Append(port).Append("\"\n");
                y.Append("      - \"").Append(Var("HALCYON_BIND", Bind(a))).Append(':').Append(port).Append(':').Append(port).Append("/udp\"\n");
            }
            if (a.Tls == TlsKind.Caddy)
            {
                y.Append("    networks:\n      default: {}\n      edge:\n        ipv4_address: ").Append(EdgeNetAddress).Append('\n');
                y.Append('\n');
                y.Append(ProxyService());
            }
            else
            {
                y.Append('\n');
            }

            if (a.SharedStore == SharedStoreKind.Compose)
                y.Append(ValkeyService(a, plan));

            foreach (ServiceSpec s in plan.Services)
                y.Append(Service(a, plan, s));

            if (a.Metrics == MetricsKind.Compose)
                y.Append(MetricsServices());

            if (a.Tls == TlsKind.Caddy)
                y.Append("networks:\n  edge:\n    ipam:\n      config:\n        - subnet: ").Append(EdgeSubnet).Append("\n\n");

            y.Append("volumes:\n");
            if (a.Tls == TlsKind.Caddy)
                y.Append("  proxy-data:\n");
            if (a.SharedStore == SharedStoreKind.Compose)
                y.Append("  valkey-data:\n");
            foreach (ServiceSpec s in plan.Services.Where(x => x.KeepsData))
                y.Append("  ").Append(DataVolume(s)).Append(":\n");
            if (a.Metrics == MetricsKind.Compose)
                y.Append("  prometheus-data:\n  grafana-data:\n");
            return y.ToString();
        }

        private static string DataVolume(ServiceSpec s) => s.Name == "aperture" ? "aperture-cache" : s.Name + "-data";

        private static string Service(GridAnswers a, GridPlan plan, ServiceSpec s)
        {
            StringBuilder y = new StringBuilder();
            y.Append("\n  # ").Append(s.Title).Append(s.IsRegion ? " (a region is one process; its grace period covers persisting its objects)" : string.Empty).Append('\n');
            y.Append("  ").Append(s.Name).Append(":\n");
            y.Append("    <<: *halcyon-service\n");
            y.Append("    image: ").Append(ImageRef(a, s)).Append('\n');
            if (s.IsRegion)
                y.Append("    command: [\"-background=true\", \"-config_master=/app/Halcyon.sample.toml\"]\n");
            if (s.SecretFile != null)
                y.Append("    env_file:\n      - ./").Append(s.SecretFile).Append('\n');

            List<KeyValuePair<string, string>> env = s.Env.Concat(s.ComposeEnv).ToList();
            if (env.Count > 0)
            {
                y.Append("    environment:\n");
                foreach (KeyValuePair<string, string> pair in env)
                    y.Append("      ").Append(pair.Key).Append(": ").Append(Q(pair.Value)).Append('\n');
            }

            y.Append("    volumes:\n");
            if (s.ConfigDirectory != null)
                y.Append("      - ./").Append(s.ConfigDirectory).Append(":/config:ro\n");
            if (s.KeepsData)
                y.Append("      - ").Append(DataVolume(s)).Append(":/data\n");
            y.Append("    healthcheck:\n      interval: 10s\n");
            y.Append("    stop_grace_period: ").Append(s.GraceSeconds.ToString(CultureInfo.InvariantCulture)).Append("s\n");

            List<string> after = s.After.Where(x => plan.Services.Any(o => o.Name == x) || x == "valkey").ToList();
            if (after.Count > 0)
            {
                y.Append("    depends_on:\n");
                foreach (string dependency in after)
                    y.Append("      ").Append(dependency).Append(":\n        condition: service_healthy\n");
            }
            return y.ToString();
        }

        private static string ProxyService()
        {
            StringBuilder y = new StringBuilder();
            y.Append("  # The proxy tier (--tls caddy, ADR 0030): Caddy on port 443, with certificates from an ACME authority for the grid's name and the regions' name, in front of every viewer-facing listener, routed by host and path\n");
            y.Append("  # prefix (config/proxy/Caddyfile: generated, a route per region process). It is a container of its own on the edge network because the Halcyon containers share the net container's namespace and would\n");
            y.Append("  # clash on the ports. Port 443 must be reachable from the internet for the ACME validation (docs/containers.md says what to do where it is not). The certificates and the ACME account are in the\n");
            y.Append("  # proxy-data volume and nowhere else; nothing is written under /config.\n");
            y.Append("  proxy:\n");
            y.Append("    image: ").Append(CaddyImage).Append('\n');
            y.Append("    restart: unless-stopped\n    read_only: true\n    tmpfs:\n      - /tmp\n    cap_drop:\n      - ALL\n    security_opt:\n      - no-new-privileges:true\n");
            y.Append("    sysctls:\n      net.ipv4.ip_unprivileged_port_start: \"0\"\n");
            y.Append("    environment:\n      XDG_DATA_HOME: /data\n      XDG_CONFIG_HOME: /tmp\n");
            y.Append("    ports:\n      - \"").Append(Var("HALCYON_BIND", "0.0.0.0")).Append(":443:443\"\n");
            y.Append("    volumes:\n      - ./config/proxy/Caddyfile:/etc/caddy/Caddyfile:ro\n      - proxy-data:/data\n");
            y.Append("    networks:\n      edge:\n        ipv4_address: ").Append(EdgeProxyAddress).Append('\n');
            y.Append("    healthcheck:\n      test: [\"CMD\", \"wget\", \"-q\", \"-O\", \"/dev/null\", \"http://127.0.0.1:2020/\"]\n      interval: 5s\n      timeout: 5s\n      retries: 20\n      start_period: 10s\n");
            y.Append("    depends_on:\n      net:\n        condition: service_started\n\n");
            return y.ToString();
        }

        private static string ValkeyService(GridAnswers a, GridPlan plan)
        {
            StringBuilder y = new StringBuilder();
            y.Append("  # The grid's shared store (ADR 0034): the admin API's tokens, the inventory service's registrations, the messaging servers' registry. It asks for a password, is not published and keeps\n");
            y.Append("  # its data (noeviction, appendonly: a server that evicts keys forgets tokens and revocations). The password is read from secrets/valkey.env by the shell and given to the server on its standard input,\n");
            y.Append("  # so it is on no command line.\n");
            y.Append("  valkey:\n");
            y.Append("    image: ").Append(ValkeyImage).Append('\n');
            y.Append("    restart: unless-stopped\n    user: \"999:999\"\n    read_only: true\n    tmpfs:\n      - /tmp\n    cap_drop:\n      - ALL\n    security_opt:\n      - no-new-privileges:true\n");
            y.Append("    env_file:\n      - ./secrets/valkey.env\n");
            y.Append("    entrypoint: [\"sh\", \"-c\"]\n");
            y.Append("    command:\n      - |\n");
            if (plan.Secrets.Has(SecretNames.ImBridgeValkeyPassword))
            {
                // The bridge's own user: the keys halcyon:imrate:* and halcyon:probe:* and the few commands its counters use, as compose.phone.yaml (a test holds the lists equal).
                y.Append("        printf 'requirepass %s\\nuser imbridge on >%s resetkeys ~halcyon:imrate:* ~halcyon:probe:* -@all ").Append(string.Join(" ", ImBridgeValkeyRules)).Append("\\n' \"$$VALKEY_PASSWORD\" \"$$VALKEY_IMBRIDGE_PASSWORD\" \\\n");
            }
            else
            {
                y.Append("        printf 'requirepass %s\\n' \"$$VALKEY_PASSWORD\" \\\n");
            }
            y.Append("          | exec valkey-server - --protected-mode yes --maxmemory-policy noeviction --appendonly yes --dir /data\n");
            y.Append("    volumes:\n      - valkey-data:/data\n");
            y.Append("    healthcheck:\n      test: [\"CMD\", \"valkey-cli\", \"--no-auth-warning\", \"ping\"]\n      interval: 5s\n      timeout: 5s\n      retries: 20\n      start_period: 10s\n\n");
            return y.ToString();
        }

        /// <summary>The commands the bridge's Valkey user may run (the list of <c>deploy/compose/compose.phone.yaml</c>, as ACL rules).</summary>
        public static readonly IReadOnlyList<string> ImBridgeValkeyRules = new[]
        {
            "+get", "+set", "+setex", "+psetex", "+del", "+unlink", "+incr", "+expire", "+pexpire", "+pexpireat", "+pttl", "+mget", "+multi", "+exec", "+discard", "+ping", "+time",
            "+client|setname", "+client|setinfo", "+client|id", "+hello", "+echo", "+info",
        };

        private static string MetricsServices()
        {
            StringBuilder y = new StringBuilder();
            y.Append("\n  # Metrics (the `metrics` profile, off unless asked: docker compose --profile metrics up). Prometheus 3 with its OTLP receiver: the processes push to it (nothing is scraped), and Grafana reads it with\n");
            y.Append("  # one starter dashboard (docs/metrics.md). No authentication on Prometheus and a 7 day retention: for an operator's own use, on this machine only.\n");
            y.Append("  prometheus:\n");
            y.Append("    profiles: [\"metrics\"]\n");
            y.Append("    image: ").Append(PrometheusImage).Append('\n');
            y.Append("    restart: unless-stopped\n");
            y.Append("    command:\n      - --config.file=/etc/prometheus/prometheus.yml\n      - --web.enable-otlp-receiver\n      - --storage.tsdb.path=/prometheus\n      - --storage.tsdb.retention.time=7d\n");
            y.Append("    ports:\n      - \"127.0.0.1:").Append(Var("HALCYON_PROMETHEUS_PORT", "9090")).Append(":9090\"\n");
            y.Append("    volumes:\n      - ./config/prometheus/prometheus.yml:/etc/prometheus/prometheus.yml:ro\n      - prometheus-data:/prometheus\n");
            y.Append("    healthcheck:\n      test: [\"CMD\", \"wget\", \"-q\", \"-O\", \"/dev/null\", \"http://127.0.0.1:9090/-/ready\"]\n      interval: 5s\n      timeout: 5s\n      retries: 20\n      start_period: 10s\n\n");
            y.Append("  grafana:\n");
            y.Append("    profiles: [\"metrics\"]\n");
            y.Append("    image: ").Append(GrafanaImage).Append('\n');
            y.Append("    restart: unless-stopped\n");
            y.Append("    ports:\n      - \"127.0.0.1:").Append(Var("HALCYON_GRAFANA_PORT", "3000")).Append(":3000\"\n");
            y.Append("    env_file:\n      - ./secrets/grafana.env\n");
            y.Append("    environment:\n      GF_USERS_ALLOW_SIGN_UP: \"false\"\n      GF_ANALYTICS_REPORTING_ENABLED: \"false\"\n      GF_ANALYTICS_CHECK_FOR_UPDATES: \"false\"\n      GF_ANALYTICS_CHECK_FOR_PLUGIN_UPDATES: \"false\"\n");
            y.Append("    volumes:\n      - ./config/grafana/provisioning:/etc/grafana/provisioning:ro\n      - ./config/grafana/dashboards:/var/lib/grafana/dashboards:ro\n      - grafana-data:/var/lib/grafana\n");
            y.Append("    healthcheck:\n      test: [\"CMD-SHELL\", \"wget -q -O /dev/null http://127.0.0.1:3000/api/health\"]\n      interval: 5s\n      timeout: 5s\n      retries: 60\n      start_period: 30s\n");
            y.Append("    depends_on:\n      prometheus:\n        condition: service_healthy\n\n");
            return y.ToString();
        }
    }
}

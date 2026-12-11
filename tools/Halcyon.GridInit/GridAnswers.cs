using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Framework.Communications;

namespace Halcyon.GridInit
{
    /// <summary>What an option is for, and where its value may come from.</summary>
    public sealed class AnswerOption
    {
        public string Name { get; init; }

        /// <summary>The environment variable that gives the same answer (<c>HALCYON_INIT_</c> and the name in capitals).</summary>
        public string Variable => "HALCYON_INIT_" + Name.ToUpperInvariant().Replace('-', '_');

        /// <summary>A flag takes no value (<c>--force</c>).</summary>
        public bool IsFlag { get; init; }

        public string Default { get; init; }

        public string Help { get; init; }

        /// <summary>Whether the answers file may carry it (none of the secrets' sources may).</summary>
        public bool InFile { get; init; } = true;
    }

    /// <summary>
    /// The options of <c>grid init</c>, as data: the command line, the environment variables, the answers file and the help are all made from this one table.
    /// <b>No option takes a secret as its value.</b> A secret (the database administrator's password, the first administrator's, the asset server's, the
    /// limited account's if it is not generated, the XMPP server's) comes from the environment (<c>HALCYON_INIT_*_PASSWORD</c>), from a file (<c>--NAME-file</c>) or from a prompt without
    /// echo, never from an option value (a command line is visible in process lists and shell history) and never from the answers file.
    /// </summary>
    public static class AnswerOptions
    {
        public static readonly IReadOnlyList<AnswerOption> All = new List<AnswerOption>
        {
            new AnswerOption { Name = "database-host", Default = "127.0.0.1", Help = "the MySQL 8.4 server grid init connects to (it must be running; grid init does not start one)" },
            new AnswerOption { Name = "database-port", Default = "3306", Help = "its port" },
            new AnswerOption { Name = "database-admin-user", Default = "root", Help = "the account that creates the schemas and the limited account (never stored; its password: HALCYON_INIT_DATABASE_ADMIN_PASSWORD, --database-admin-password-file, or a prompt)" },
            new AnswerOption { Name = "schema", Default = "halcyon", Help = "the core schema (accounts, grid, inventory)" },
            new AnswerOption { Name = "rdb-schema", Default = "halcyon_rdb", Help = "the region schema (what the regions store)" },
            new AnswerOption { Name = "website-schema", Help = "also grant the limited account SELECT, INSERT, UPDATE and DELETE on this website schema (the website toolkit's)" },
            new AnswerOption { Name = "limited-user", Default = "halcyon", Help = "the account the grid runs as: SELECT, INSERT, UPDATE and DELETE on the schemas and nothing else" },
            new AnswerOption { Name = "limited-user-host", Help = "the host part of the limited account: 127.0.0.1 when the database and the grid's processes are all on this machine, otherwise % (any host that can reach the database server; narrow it to the grid's address where you can)" },
            new AnswerOption { Name = "services-database-host", Help = "the database address the grid's processes use, when it is not the one grid init connects to (default: the same; a container cannot reach 127.0.0.1 of the host)" },
            new AnswerOption { Name = "services-database-port", Help = "its port (default: the same)" },
            new AnswerOption { Name = "database-tls", Help = "whether connections to the database are encrypted: required, preferred or disabled (default: required for a database that is not on this machine; the connection library's default, preferred, for one that is)" },
            new AnswerOption { Name = "tls", Default = "none", Help = "TLS for everything a viewer is handed (ADR 0030): none (plain HTTP with a port per listener, the default), caddy (a Caddy proxy service in the Compose project on port 443, ACME certificates for --public-address and --region-address) or external (your own proxy, ingress or balancer: the same https addresses and the same routing table, written to config/proxy/Caddyfile). Needs --region-address and --region-ip" },
            new AnswerOption { Name = "region-address", Help = "with --tls: the DNS name viewers reach the regions at (a name of its own, different from --public-address: a script can serve HTML from a region's address, and cookies are scoped by host). Each region process is a route under it, /region-<port>" },
            new AnswerOption { Name = "region-ip", Help = "with --tls: the IPv4 address, or the DNS name, viewers send UDP to (the regions' outside_ip). A name is resolved by each region when it registers with the grid server (never by the proxy or the grid's other servers) and must have exactly one IPv4 address" },
            new AnswerOption { Name = "acme-email", Help = "with --tls caddy: the contact address of the ACME account (certificate expiry notices); optional" },
            new AnswerOption { Name = "trusted-proxies", Help = "with --tls external: the address(es) of your proxy, comma separated, whose X-Forwarded-For the user server believes ([UserServer] trusted_proxies: exact addresses, never a range); optional" },
            new AnswerOption { Name = "behind-tls-proxy", IsFlag = true, Help = "you put a TLS-terminating proxy in front of the published grid pages port (Compose): the pages process then does not warn about plain HTTP" },
            new AnswerOption { Name = "grid-name", Default = "Halcyon Grid", Help = "the grid's long name" },
            new AnswerOption { Name = "grid-nick", Default = "halcyon", Help = "the grid's short name" },
            new AnswerOption { Name = "currency-symbol", Default = Halcyon.Framework.ConfigSettings.DefaultCurrencySymbol, Help = "the symbol shown beside amounts, on the login screen and in world (written to the user server's currency_symbol and the regions' [Economy] CurrencySymbol, which must match)" },
            new AnswerOption { Name = "website-url", Help = "the grid's web site, if it has one (published as the about and register pages; optional)" },
            new AnswerOption { Name = "services-address", Default = "127.0.0.1", Help = "where the regions reach the user, grid and messaging servers (127.0.0.1 for a grid on one machine)" },
            new AnswerOption { Name = "public-address", Default = "127.0.0.1", Help = "the region servers' external address: where viewers reach the regions, Aperture, the inventory service and the grid pages" },
            new AnswerOption { Name = "whip-host", Help = "the WHIP asset server (required; Halcyon does not run one: ADR 0026)" },
            new AnswerOption { Name = "whip-port", Default = "32700", Help = "its port (its password: HALCYON_INIT_WHIP_PASSWORD or --whip-password-file)" },
            new AnswerOption { Name = "regions", Default = "1", Help = "how many regions to make, each its own process" },
            new AnswerOption { Name = "region-base-port", Default = "9000", Help = "the first region's HTTP and UDP port; the next regions take the following ports" },
            new AnswerOption { Name = "region-location-x", Default = "1000", Help = "the first region's X on the map (the next ones follow along X)" },
            new AnswerOption { Name = "region-location-y", Default = "1000", Help = "the regions' Y on the map" },
            new AnswerOption { Name = "region-name-prefix", Help = "region names are this and a number (default: the grid's nick and 'Region')" },
            new AnswerOption { Name = "admin-name", Help = "the first administrator's avatar name, \"First Last\" (required; made if it does not exist; its password: HALCYON_INIT_ADMIN_PASSWORD, --admin-password-file, or a prompt)" },
            new AnswerOption { Name = "admin-email", Help = "its email address (optional)" },
            new AnswerOption { Name = "output", Default = "halcyon-grid", Help = "the directory everything is written to" },
            new AnswerOption { Name = "emit", Help = "also write a deployment: compose (a Compose project), systemd (units), or both with a comma; --emit helm waits for the chart (brief 26 stage 4) and is refused" },
            new AnswerOption { Name = "shared-store", Default = "none", Help = "the shared store (Valkey or Garnet) the grid needs when more than one copy of anything runs: none, compose (a valkey service in the Compose project), or HOST:PORT of one you run" },
            new AnswerOption { Name = "metrics", Default = "none", Help = "metrics: none, compose (Prometheus and Grafana in the Compose project's metrics profile), or the URL of an OTLP receiver" },
            new AnswerOption { Name = "im-bridge", IsFlag = true, Help = "also configure the instant-message bridge (EXPERIMENTAL; its image is not published, build it from source: docs/in-world-messaging.md; an XMPP server of your own is needed: --xmpp-*; the component secret is generated)" },
            new AnswerOption { Name = "xmpp-domain", Help = "the XMPP server's domain (with --im-bridge)" },
            new AnswerOption { Name = "xmpp-server-host", Help = "the XMPP server's address the bridge's component connects to (with --im-bridge)" },
            new AnswerOption { Name = "xmpp-admin-api-url", Help = "the XMPP server's HTTP API the bridge makes invites with (with --im-bridge)" },
            new AnswerOption { Name = "xmpp-admin-user", Help = "the account that makes invites there, user@domain (its password: HALCYON_INIT_XMPP_ADMIN_PASSWORD or --xmpp-admin-password-file)" },
            new AnswerOption { Name = "image-registry", Default = "ghcr.io/halcyongrid", Help = "where the images are, for the Compose project" },
            new AnswerOption { Name = "image-tag", Help = "the image tag of the Compose project (required with --emit compose unless this is a release build of the tool, which defaults it to its own version)" },
            new AnswerOption { Name = "install-dir", Default = "/opt/halcyon", Help = "where the release archive is unpacked, for the systemd units" },
            new AnswerOption { Name = "service-user", Default = "halcyon", Help = "the account the systemd units run as (grid init does not create it)" },
            new AnswerOption { Name = "promote-existing", IsFlag = true, InFile = false, Help = "let an existing account named by --admin-name that does not hold the administrator role template be given it (otherwise a refusal)" },
            new AnswerOption { Name = "allow-existing-grid", IsFlag = true, InFile = false, Help = "go on although the core schema already has accounts and this output directory has no secrets (the generated grid key would not match a running grid's: use it only to rebuild the files of a grid whose keys you replace everywhere)" },
            new AnswerOption { Name = "answers", InFile = false, Help = "a TOML file of answers (a flat list of these option names; never a secret)" },
            new AnswerOption { Name = "dry-run", IsFlag = true, InFile = false, Help = "print every step and file, and change nothing (no database connection is made)" },
            new AnswerOption { Name = "force", IsFlag = true, InFile = false, Help = "replace a file that differs from what this run would write (the old one is kept as NAME.bak); generated secrets are never regenerated" },
            new AnswerOption { Name = "non-interactive", IsFlag = true, InFile = false, Help = "never prompt: what is missing is an error" },
        };

        public static AnswerOption Find(string name) => All.FirstOrDefault(o => string.Equals(o.Name, name, StringComparison.Ordinal));

        /// <summary>The secrets that can come from a file named by <c>--NAME-file</c> as well as from the environment.</summary>
        public static readonly IReadOnlyList<string> SecretInputNames = new[]
        {
            "database-admin-password", "admin-password", "whip-password", "limited-user-password", "xmpp-admin-password", "shared-store-password",
        };

        public static string VariableOf(string secretInput) => "HALCYON_INIT_" + secretInput.ToUpperInvariant().Replace('-', '_');
    }

    /// <summary>The values of the secret inputs, from wherever the caller found them. Never printed, logged or put in an exception.</summary>
    public sealed class SecretInputs
    {
        public string DatabaseAdminPassword { get; set; }

        public string AdminPassword { get; set; }

        public string WhipPassword { get; set; }

        public string LimitedUserPassword { get; set; }

        public string XmppAdminPassword { get; set; }

        /// <summary>The password of a shared store you run yourself (<c>--shared-store HOST:PORT</c>); optional.</summary>
        public string SharedStorePassword { get; set; }

        public override string ToString() => "SecretInputs";
    }

    public enum SharedStoreKind
    {
        None,
        Compose,
        External,
    }

    public enum TlsKind
    {
        None,
        Caddy,
        External,
    }

    public enum MetricsKind
    {
        None,
        Compose,
        Endpoint,
    }

    /// <summary>The ports every process listens on. Fixed, as in the Compose test grid: they are what the configuration files of the processes point at.</summary>
    public static class GridPorts
    {
        public const int Aperture = 8000;
        public const int GridServer = 8001;
        public const int UserServer = 8002;
        public const int InventoryViewers = 8004;
        public const int InventoryInternal = 8005;
        public const int MessagingServer = 8006;
        public const int OfflineMessages = 8008;
        public const int GridPages = 8009;
        public const int ImBridge = 8011;
        public const int AdminApi = 9701;
        public const int SharedStore = 6379;
        public const int Prometheus = 9090;
        public const int Grafana = 3000;

        public static readonly IReadOnlyList<int> All = new[]
        {
            Aperture, GridServer, UserServer, InventoryViewers, InventoryInternal, MessagingServer, OfflineMessages, GridPages, ImBridge, AdminApi, SharedStore, Prometheus, Grafana,
        };
    }

    /// <summary>
    /// What the operator told grid init, checked. <see cref="Problems"/> lists every answer that is not usable, naming the option and never the value of a secret.
    /// </summary>
    public sealed class GridAnswers
    {
        public const int MaxRegions = 64;

        public string DatabaseHost { get; private set; }
        public int DatabasePort { get; private set; }
        public string DatabaseAdminUser { get; private set; }
        public string CoreSchema { get; private set; }
        public string RdbSchema { get; private set; }
        public string WebsiteSchema { get; private set; }
        public string LimitedUser { get; private set; }
        public string LimitedUserHost { get; private set; }
        public string ServicesDatabaseHost { get; private set; }
        public int ServicesDatabasePort { get; private set; }
        public string GridName { get; private set; }
        public string GridNick { get; private set; }
        public string CurrencySymbol { get; private set; }
        public string WebsiteUrl { get; private set; }
        public string ServicesAddress { get; private set; }
        public string PublicAddress { get; private set; }
        public string WhipHost { get; private set; }
        public int WhipPort { get; private set; }
        public int RegionCount { get; private set; }
        public int RegionBasePort { get; private set; }
        public int RegionLocationX { get; private set; }
        public int RegionLocationY { get; private set; }
        public string RegionNamePrefix { get; private set; }
        public string AdminFirstName { get; private set; }
        public string AdminLastName { get; private set; }
        public string AdminEmail { get; private set; }
        public string OutputDirectory { get; private set; }
        public bool EmitCompose { get; private set; }
        public bool EmitSystemd { get; private set; }
        public SharedStoreKind SharedStore { get; private set; }
        public string SharedStoreAddress { get; private set; }
        public MetricsKind Metrics { get; private set; }
        public string MetricsEndpoint { get; private set; }
        public bool ImBridge { get; private set; }
        public string XmppDomain { get; private set; }
        public string XmppServerHost { get; private set; }
        public string XmppAdminApiUrl { get; private set; }
        public string XmppAdminUser { get; private set; }
        public string ImageRegistry { get; private set; }
        public string ImageTag { get; private set; }
        public string InstallDirectory { get; private set; }
        public string ServiceUser { get; private set; }
        public bool DryRun { get; private set; }
        public bool Force { get; private set; }
        public bool PromoteExisting { get; private set; }

        /// <summary>The declared TLS-terminating proxy in front of the published grid pages (also true with --tls).</summary>
        public bool BehindTlsProxy { get; private set; }

        /// <summary><c>--tls</c> (ADR 0030): none, a Caddy service in the Compose project, or the operator's own proxy.</summary>
        public TlsKind Tls { get; private set; }

        /// <summary>With <c>--tls</c>: the DNS name of the regions' host, a name of its own.</summary>
        public string RegionAddress { get; private set; }

        /// <summary>With <c>--tls</c>: the IPv4 address or DNS name viewers send UDP to (the regions' <c>outside_ip</c>; a region resolves a name at each registration).</summary>
        public string RegionIp { get; private set; }

        /// <summary>With <c>--tls caddy</c>: the ACME account's contact address, or null.</summary>
        public string AcmeEmail { get; private set; }

        /// <summary>With <c>--tls external</c>: the proxy addresses the user server believes <c>X-Forwarded-For</c> from.</summary>
        public IReadOnlyList<string> TrustedProxies { get; private set; } = Array.Empty<string>();

        /// <summary>None, Preferred or Required for grid init's own connection to the database, or null for the library's default.</summary>
        public string AdminSslMode { get; private set; }

        /// <summary>The same for the connection strings the grid's processes are given.</summary>
        public string ProcessSslMode { get; private set; }
        public bool AllowExistingGrid { get; private set; }

        /// <summary>The secret inputs; the ones a run does not need may be null.</summary>
        public SecretInputs Secrets { get; private set; } = new SecretInputs();

        /// <summary>Every answer that is not usable, one sentence each (empty when the answers are good).</summary>
        public IReadOnlyList<string> Problems { get; private set; } = Array.Empty<string>();

        /// <summary>The database address the grid's processes use.</summary>
        public string ProcessDatabaseHost => ServicesDatabaseHost ?? DatabaseHost;

        public int ProcessDatabasePort => ServicesDatabasePort != 0 ? ServicesDatabasePort : DatabasePort;

        public string RegionName(int index) => (string.IsNullOrEmpty(RegionNamePrefix) ? GridNick + " Region" : RegionNamePrefix) + " " + (index + 1).ToString(CultureInfo.InvariantCulture);

        public int RegionPort(int index) => RegionBasePort + index;

        /// <summary>
        /// Reads the answers from a merged set (<see cref="AnswerSet"/>: defaults, the answers file, the environment and the command line, the later winning) and the secret inputs, and checks them.
        /// </summary>
        public static GridAnswers From(AnswerSet set, SecretInputs secrets)
        {
            List<string> problems = new List<string>();
            GridAnswers a = new GridAnswers { Secrets = secrets ?? new SecretInputs() };

            a.DatabaseHost = Host(set, "database-host", problems);
            a.DatabasePort = Port(set, "database-port", problems, 1);
            a.DatabaseAdminUser = Text(set, "database-admin-user", problems, 1, 80);
            a.CoreSchema = Match(set, "schema", s_schema, "letters, digits and underscores, starting with a letter, at most 64", problems);
            a.RdbSchema = Match(set, "rdb-schema", s_schema, "letters, digits and underscores, starting with a letter, at most 64", problems);
            if (string.Equals(a.CoreSchema, a.RdbSchema, StringComparison.OrdinalIgnoreCase))
                problems.Add("--schema and --rdb-schema must differ: the two schemas have tables of the same names.");
            a.WebsiteSchema = set.Has("website-schema") ? Match(set, "website-schema", s_schema, "letters, digits and underscores, starting with a letter, at most 64", problems) : null;
            a.LimitedUser = Match(set, "limited-user", s_dbUser, "letters, digits and underscores, starting with a letter, at most 32", problems);
            if (string.Equals(a.LimitedUser, a.DatabaseAdminUser, StringComparison.OrdinalIgnoreCase))
                problems.Add("--limited-user must not be the database administrator (--database-admin-user): the grid would run with the administrator's rights.");
            // Local grid: only this machine. Anything else (a Compose project's containers connect from the Docker network): any host, which the run says so about every time.
            if (!set.Has("limited-user-host"))
                set.Set("limited-user-host", IsLoopbackHost(set.Value("services-database-host") ?? set.Value("database-host")) && IsLoopbackHost(set.Value("database-host")) && IsLoopbackHost(set.Value("services-address")) ? "127.0.0.1" : "%");
            a.LimitedUserHost = Match(set, "limited-user-host", s_dbHost, "letters, digits and . _ % : -, at most 60", problems);
            a.ServicesDatabaseHost = set.Has("services-database-host") ? Host(set, "services-database-host", problems) : null;
            a.ServicesDatabasePort = set.Has("services-database-port") ? Port(set, "services-database-port", problems, 1) : 0;
            a.GridName = Text(set, "grid-name", problems, 1, 80);
            a.GridNick = Match(set, "grid-nick", s_nick, "letters, digits, - and _, at most 32", problems);
            a.CurrencySymbol = Text(set, "currency-symbol", problems, 1, 20);
            if (a.CurrencySymbol.StartsWith("$", StringComparison.Ordinal))
                problems.Add("--currency-symbol must not start with $: the user server's file reads a value that starts with $ as the name of an environment variable.");
            a.WebsiteUrl = set.Has("website-url") ? Url(set, "website-url", problems) : null;
            a.ServicesAddress = Host(set, "services-address", problems);
            a.PublicAddress = Host(set, "public-address", problems);
            a.WhipHost = set.Has("whip-host") ? Host(set, "whip-host", problems) : null;
            if (a.WhipHost == null)
                problems.Add("--whip-host is required: Halcyon does not run an asset server (the WHIP server is the operator's).");
            a.WhipPort = Port(set, "whip-port", problems, 1);
            if (string.IsNullOrEmpty(a.Secrets.WhipPassword))
                a.WhipPasswordMissing = true;
            else if (!IsSafeSecret(a.Secrets.WhipPassword) || !s_whipPassword.IsMatch(a.Secrets.WhipPassword))
                problems.Add("The asset server's password has a character that cannot be written safely into a whip:// URL (use letters, digits and . _ ~ + = ! * -, up to 128: no @, /, :, ?, # or %).");

            a.RegionCount = Int(set, "regions", problems, 1, MaxRegions);
            a.RegionBasePort = Port(set, "region-base-port", problems, 1024);
            a.RegionLocationX = Int(set, "region-location-x", problems, 0, (int)AccountRules.MaxRegionCoordinate);
            a.RegionLocationY = Int(set, "region-location-y", problems, 0, (int)AccountRules.MaxRegionCoordinate);
            a.RegionNamePrefix = set.Has("region-name-prefix") ? Text(set, "region-name-prefix", problems, 1, 60) : null;
            if (a.RegionNamePrefix != null && !s_regionPrefix.IsMatch(a.RegionNamePrefix))
                problems.Add("--region-name-prefix may hold only letters, digits, spaces, - and _.");
            if (a.RegionBasePort + a.RegionCount - 1 > 65535)
                problems.Add("--region-base-port and --regions run past port 65535.");
            for (int i = 0; i < a.RegionCount; i++)
            {
                if (GridPorts.All.Contains(a.RegionPort(i)))
                {
                    problems.Add("Region port " + a.RegionPort(i).ToString(CultureInfo.InvariantCulture) + " is a port the grid's own processes use (" + string.Join(", ", GridPorts.All) + "); choose another --region-base-port.");
                    break;
                }
            }

            if (set.Has("admin-name"))
            {
                string[] parts = set.Value("admin-name").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                string first = parts.Length == 2 ? AccountRules.NormalizeName(parts[0]) : null;
                string last = parts.Length == 2 ? AccountRules.NormalizeName(parts[1]) : null;
                if (parts.Length != 2 || !AccountRules.IsValidFirstName(first) || !AccountRules.IsValidName(last))
                    problems.Add("--admin-name must be \"First Last\", each 1 to 32 letters, marks and digits of any script (the first with no dot).");
                else
                {
                    a.AdminFirstName = first;
                    a.AdminLastName = last;
                }
            }
            else
            {
                problems.Add("--admin-name is required: the first administrator's avatar name, \"First Last\".");
            }

            a.AdminEmail = set.Has("admin-email") ? set.Value("admin-email") : string.Empty;
            if (!AccountRules.IsValidEmail(a.AdminEmail))
                problems.Add("--admin-email is not an email address.");

            a.OutputDirectory = Match(set, "output", s_outPath, "a path of letters, digits and . _ - / only (no space, quote, $, % or other character a shell or a unit would read specially), at most 300 characters", problems);

            foreach (string kind in (set.Value("emit") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (kind == "compose")
                    a.EmitCompose = true;
                else if (kind == "systemd")
                    a.EmitSystemd = true;
                else if (kind == "helm")
                    problems.Add("--emit helm is not built: it waits for the Helm chart (handoff brief 26 stage 4; none exists yet). Use --emit compose or --emit systemd.");
                else
                    problems.Add("--emit takes compose, systemd or both separated by a comma.");
            }

            string store = set.Value("shared-store") ?? "none";
            if (store == "none")
                a.SharedStore = SharedStoreKind.None;
            else if (store == "compose")
                a.SharedStore = SharedStoreKind.Compose;
            else if (s_hostPort.IsMatch(store))
            {
                a.SharedStore = SharedStoreKind.External;
                a.SharedStoreAddress = store;
            }
            else
                problems.Add("--shared-store is none, compose, or HOST:PORT.");
            if (a.SharedStore == SharedStoreKind.Compose && !a.EmitCompose)
                problems.Add("--shared-store compose adds a service to the Compose project: give --emit compose, or name your own server as HOST:PORT.");

            string metrics = set.Value("metrics") ?? "none";
            if (metrics == "none")
                a.Metrics = MetricsKind.None;
            else if (metrics == "compose")
                a.Metrics = MetricsKind.Compose;
            else if (Uri.TryCreate(metrics, UriKind.Absolute, out Uri endpoint) && (endpoint.Scheme == "http" || endpoint.Scheme == "https") && string.IsNullOrEmpty(endpoint.UserInfo) && s_safeUrl.IsMatch(metrics))
            {
                a.Metrics = MetricsKind.Endpoint;
                a.MetricsEndpoint = metrics;
            }
            else
                problems.Add("--metrics is none, compose, or the http(s) URL of an OTLP receiver (no credentials in it).");
            if (a.Metrics == MetricsKind.Compose && !a.EmitCompose)
                problems.Add("--metrics compose adds services to the Compose project: give --emit compose, or name your own receiver's URL.");

            a.ImBridge = set.Has("im-bridge");
            if (a.ImBridge)
            {
                a.XmppDomain = Match(set, "xmpp-domain", s_domain, "a domain name", problems);
                a.XmppServerHost = Host(set, "xmpp-server-host", problems);
                a.XmppAdminApiUrl = Url(set, "xmpp-admin-api-url", problems);
                a.XmppAdminUser = Match(set, "xmpp-admin-user", s_jid, "user@domain", problems);
                if (string.IsNullOrEmpty(a.Secrets.XmppAdminPassword))
                    a.XmppPasswordMissing = true;
                else if (!IsSafeSecret(a.Secrets.XmppAdminPassword))
                    problems.Add("The XMPP administrator's password has a character that cannot be written to a configuration file safely.");
            }

            a.ImageRegistry = Match(set, "image-registry", s_registry, "a registry path such as ghcr.io/halcyongrid", problems);
            a.ImageTag = set.Has("image-tag") ? Match(set, "image-tag", s_tag, "letters, digits, . _ -, at most 128", problems) : DefaultImageTag;
            if (a.EmitCompose && a.ImageTag == null)
                problems.Add("--image-tag is required with --emit compose: this build of the tool is not a release build, so its own version is not a tag any registry has. Name the tag you built or pulled.");
            a.InstallDirectory = Match(set, "install-dir", s_path, "an absolute path of letters, digits and . _ - /", problems);
            a.ServiceUser = Match(set, "service-user", s_dbUser, "letters, digits and underscores, starting with a letter, at most 32", problems);
            a.DryRun = set.Has("dry-run");
            a.Force = set.Has("force");
            a.PromoteExisting = set.Has("promote-existing");
            string tlsKind = set.Value("tls") ?? "none";
            if (tlsKind == "none")
                a.Tls = TlsKind.None;
            else if (tlsKind == "caddy")
                a.Tls = TlsKind.Caddy;
            else if (tlsKind == "external")
                a.Tls = TlsKind.External;
            else
                problems.Add("--tls is none, caddy or external.");
            ReadTls(set, a, problems);
            a.BehindTlsProxy = set.Has("behind-tls-proxy") || a.Tls != TlsKind.None;
            string tls = set.Value("database-tls");
            if (tls != null && tls != "required" && tls != "preferred" && tls != "disabled")
            {
                problems.Add("--database-tls is required, preferred or disabled.");
            }
            else
            {
                string explicitMode = tls == null ? null : tls == "required" ? "Required" : tls == "preferred" ? "Preferred" : "None";
                a.AdminSslMode = explicitMode ?? (IsLoopbackHost(a.DatabaseHost) ? null : "Required");
                a.ProcessSslMode = explicitMode ?? (IsLoopbackHost(a.ProcessDatabaseHost) ? null : "Required");
            }
            a.AllowExistingGrid = set.Has("allow-existing-grid");

            if (a.Secrets.LimitedUserPassword != null && !IsSafeSecret(a.Secrets.LimitedUserPassword))
                problems.Add("The limited account's password has a character that cannot be written to a configuration file safely (use letters, digits and - _ . ~ + / = : @ ! % ^ *, up to 128); or leave it out and one is generated.");

            if (a.Secrets.SharedStorePassword != null && !IsSafeSecret(a.Secrets.SharedStorePassword))
                problems.Add("The shared store's password has a character that cannot be written to a configuration file safely.");

            a.Problems = problems;
            return a;
        }

        /// <summary>The answers that go with <c>--tls</c> (ADR 0030 decisions 7 and 9): two names that differ, an address for UDP, and a proxy that suits the deployment.</summary>
        private static void ReadTls(AnswerSet set, GridAnswers a, List<string> problems)
        {
            if (a.Tls == TlsKind.Caddy)
            {
                if (!a.EmitCompose || a.EmitSystemd)
                    problems.Add("--tls caddy adds a service to the Compose project: give --emit compose (and not --emit systemd), or use --tls external and your own proxy.");
            }

            if (a.Tls != TlsKind.None)
            {
                if (IsLoopbackHost(a.PublicAddress) || s_ipv4.IsMatch(a.PublicAddress ?? string.Empty))
                    problems.Add("--public-address must be a DNS name with --tls: no certificate authority issues a certificate for an address, and the two names are what the proxy routes by (use deploy/compose/compose.tls.yaml's internal mode to try it on one machine).");
                if (!set.Has("region-address"))
                {
                    problems.Add("--region-address is required with --tls: the DNS name of the regions' host, a name of its own (not made from --public-address: a script can serve HTML from a region's address).");
                }
                else
                {
                    a.RegionAddress = Host(set, "region-address", problems);
                    if (IsLoopbackHost(a.RegionAddress) || s_ipv4.IsMatch(a.RegionAddress))
                        problems.Add("--region-address must be a DNS name with --tls, not an address.");
                    else if (string.Equals(a.RegionAddress, a.PublicAddress, StringComparison.OrdinalIgnoreCase))
                        problems.Add("--region-address and --public-address must be different names: regions are on a host of their own, so that a script's content shares no host with anything that keeps a cookie.");
                    else if (a.PublicAddress != null && a.RegionAddress.EndsWith("." + a.PublicAddress, StringComparison.OrdinalIgnoreCase))
                        problems.Add("--region-address must not be under --public-address: a script on a sub-domain of the grid pages' name can read a cookie the pages set for that name (the signed-in browser's session), so the regions need a name that is not the pages' and not under it.");
                }

                a.RegionIp = set.Value("region-ip");
                if (string.IsNullOrEmpty(a.RegionIp) || !Halcyon.Framework.OutsideIpRules.IsValid(a.RegionIp))
                    problems.Add("--region-ip is required with --tls and must be an IPv4 address or a DNS name: where viewers send UDP (the regions' outside_ip). A name is resolved by each region when it registers with the grid server, and must have exactly one IPv4 address; an IPv6 address cannot be used.");
            }
            else
            {
                if (set.Has("region-address"))
                    problems.Add("--region-address needs --tls (without it the regions are on the grid's address, with a port each).");
                if (set.Has("region-ip"))
                    problems.Add("--region-ip needs --tls.");
            }

            if (set.Has("acme-email"))
            {
                string email = set.Value("acme-email");
                if (a.Tls != TlsKind.Caddy)
                    problems.Add("--acme-email needs --tls caddy (your own proxy has its own ACME account).");
                else if (email == null || !s_email.IsMatch(email))
                    problems.Add("--acme-email must be an email address.");
                else
                    a.AcmeEmail = email;
            }

            List<string> proxies = new List<string>();
            foreach (string proxy in (set.Value("trusted-proxies") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!s_ipv4.IsMatch(proxy) && !(System.Net.IPAddress.TryParse(proxy, out System.Net.IPAddress parsed) && parsed.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && !proxy.Contains('/') && !proxy.Contains('%')))
                    problems.Add("--trusted-proxies lists exact addresses (an IPv4 or IPv6 address each, no range, no name).");
                else
                    proxies.Add(proxy);
            }
            if (set.Has("trusted-proxies") && a.Tls != TlsKind.External)
                problems.Add("--trusted-proxies lists the addresses of your own proxy: it needs --tls external (--tls caddy sets its one proxy itself).");
            a.TrustedProxies = proxies;
        }

        private static bool IsLoopbackHost(string host) => host == "localhost" || (host != null && host.StartsWith("127.", StringComparison.Ordinal));

        /// <summary>True when the asset server's password was not given (it is required by a run that writes; a rerun finds it in the secrets file).</summary>
        public bool WhipPasswordMissing { get; private set; }

        /// <summary>True when --im-bridge was asked for and the XMPP administrator's password was not given.</summary>
        public bool XmppPasswordMissing { get; private set; }

        /// <summary>Whether this tool was published by the release workflow (<c>-p:HalcyonRelease=true</c>): only then is its own version a tag the registry has.</summary>
        public static bool IsReleaseBuild => typeof(GridAnswers).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Any(m => m.Key == "HalcyonRelease" && string.Equals(m.Value, "true", StringComparison.OrdinalIgnoreCase));

        /// <summary>This tool's version as the release workflow built it (<c>10.0.0</c>, or <c>10.0.0-rc.1</c> for a candidate, without the commit), which the images are tagged with: null for a build that is not a release.</summary>
        public static string DefaultImageTag
        {
            get
            {
                if (!IsReleaseBuild)
                    return null;
                string version = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(GridAnswers).Assembly)?.InformationalVersion;
                if (string.IsNullOrEmpty(version))
                    return null;
                int plus = version.IndexOf('+');
                return plus < 0 ? version : version.Substring(0, plus);
            }
        }

        /// <summary>
        /// A secret that can be written into an environment file, a connection string and a SQL literal without quoting: the characters of URL-safe base64 and a few more,
        /// no space, quote, backslash, dollar, semicolon or hash. Generated secrets are always of this kind.
        /// </summary>
        public static bool IsSafeSecret(string text)
        {
            return text != null && text.Length >= 1 && text.Length <= 128 && s_safeSecret.IsMatch(text);
        }

        private static readonly Regex s_schema = new Regex("^[A-Za-z][A-Za-z0-9_]{0,63}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_dbUser = new Regex("^[A-Za-z][A-Za-z0-9_]{0,31}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_dbHost = new Regex("^[A-Za-z0-9_.%:-]{1,60}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_nick = new Regex("^[A-Za-z0-9_-]{1,32}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_ipv4 = new Regex("^(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])(\\.(25[0-5]|2[0-4][0-9]|1[0-9][0-9]|[1-9]?[0-9])){3}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_email = new Regex("^[A-Za-z0-9._%+-]{1,64}@[A-Za-z0-9]([A-Za-z0-9.-]{0,120}[A-Za-z0-9])?\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_hostName = new Regex("^[A-Za-z0-9]([A-Za-z0-9.-]{0,251}[A-Za-z0-9])?\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_hostPort = new Regex("^[A-Za-z0-9]([A-Za-z0-9.-]{0,120}[A-Za-z0-9])?:[0-9]{1,5}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_domain = new Regex("^[A-Za-z0-9]([A-Za-z0-9.-]{0,120}[A-Za-z0-9])?\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_jid = new Regex("^[A-Za-z0-9._-]{1,64}@[A-Za-z0-9]([A-Za-z0-9.-]{0,120}[A-Za-z0-9])?\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_registry = new Regex("^[a-z0-9]([a-z0-9._:/-]{0,200})\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_tag = new Regex("^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_outPath = new Regex("^[A-Za-z0-9._/-]{1,300}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_path = new Regex("^/[A-Za-z0-9_./-]{0,200}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_regionPrefix = new Regex("^[A-Za-z0-9 _-]{1,60}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_safeUrl = new Regex("^[A-Za-z0-9._~:/?&=%+@!*-]{1,300}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_whipPassword = new Regex("^[A-Za-z0-9._~+=!*-]{1,128}\\z", RegexOptions.CultureInvariant);
        private static readonly Regex s_safeSecret = new Regex("^[A-Za-z0-9_.~+/=:@!%^*-]{1,128}\\z", RegexOptions.CultureInvariant);

        private static string Text(AnswerSet set, string name, List<string> problems, int min, int max)
        {
            string value = set.Value(name);
            if (string.IsNullOrEmpty(value) || value.Length < min || value.Length > max || value.Any(c => char.IsControl(c)))
            {
                problems.Add("--" + name + " must be " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + " characters with no control character.");
                return value ?? string.Empty;
            }
            return value;
        }

        private static string Match(AnswerSet set, string name, Regex rule, string what, List<string> problems)
        {
            string value = set.Value(name);
            if (value == null || !rule.IsMatch(value))
            {
                problems.Add("--" + name + " must be " + what + ".");
                return value ?? string.Empty;
            }
            return value;
        }

        private static string Host(AnswerSet set, string name, List<string> problems)
        {
            return Match(set, name, s_hostName, "a host name or an IPv4 address (letters, digits, . and -)", problems);
        }

        private static string Url(AnswerSet set, string name, List<string> problems)
        {
            string value = set.Value(name);
            if (value == null || !Uri.TryCreate(value, UriKind.Absolute, out Uri uri) || (uri.Scheme != "http" && uri.Scheme != "https") || !string.IsNullOrEmpty(uri.UserInfo) || !s_safeUrl.IsMatch(value))
            {
                problems.Add("--" + name + " must be an http or https URL with no credentials in it.");
                return value ?? string.Empty;
            }
            return value;
        }

        private static int Int(AnswerSet set, string name, List<string> problems, int min, int max)
        {
            if (!int.TryParse(set.Value(name), NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
            {
                problems.Add("--" + name + " must be a whole number from " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture) + ".");
                return min;
            }
            return value;
        }

        private static int Port(AnswerSet set, string name, List<string> problems, int min) => Int(set, name, problems, min, 65535);
    }

    /// <summary>
    /// The answers as named values, merged from the sources in order of weight: the options' defaults, the answers file, the environment, the command line (the later wins).
    /// </summary>
    public sealed class AnswerSet
    {
        private readonly Dictionary<string, string> m_values = new Dictionary<string, string>(StringComparer.Ordinal);

        public bool Has(string name) => m_values.ContainsKey(name);

        public string Value(string name) => m_values.TryGetValue(name, out string value) ? value : null;

        public void Set(string name, string value) => m_values[name] = value;

        public void Remove(string name) => m_values.Remove(name);

        /// <summary>A set holding every option's default, for the other sources to be laid over.</summary>
        public static AnswerSet WithDefaults()
        {
            AnswerSet set = new AnswerSet();
            foreach (AnswerOption option in AnswerOptions.All.Where(o => o.Default != null))
                set.Set(option.Name, option.Default);
            return set;
        }

        /// <summary>Lays environment variables (<c>HALCYON_INIT_*</c>) over the set. A variable that holds a secret's name is not an option and is not read here.</summary>
        public void LayEnvironment(Func<string, string> getVariable)
        {
            foreach (AnswerOption option in AnswerOptions.All)
            {
                string value = getVariable(option.Variable);
                if (string.IsNullOrEmpty(value))
                    continue;
                if (option.IsFlag)
                {
                    if (value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
                        Set(option.Name, "true");
                }
                else
                {
                    Set(option.Name, value);
                }
            }
        }

        /// <summary>
        /// Lays an answers file (flat <c>key = "value"</c> lines, the option names; a boolean for a flag) over the set. A key that is not an option, an option the file may not carry,
        /// and above all a secret (a key that names a password) are problems, returned: a file that is kept in a repository must not hold one.
        /// </summary>
        public IReadOnlyList<string> LayFile(string text, string fileName)
        {
            List<string> problems = new List<string>();
            int number = 0;
            foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                number++;
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == '[')
                    continue;
                int equals = line.IndexOf('=');
                if (equals < 1)
                {
                    problems.Add(fileName + " line " + number.ToString(CultureInfo.InvariantCulture) + " is not key = value.");
                    continue;
                }

                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                if (key.Contains("password", StringComparison.OrdinalIgnoreCase) || key.Contains("secret", StringComparison.OrdinalIgnoreCase) || key.Contains("token", StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add(fileName + " line " + number.ToString(CultureInfo.InvariantCulture) + ": a secret does not belong in an answers file; give it in the environment or with --" + (key.EndsWith("-file", StringComparison.OrdinalIgnoreCase) ? key : key + "-file") + ".");
                    continue;
                }

                AnswerOption option = AnswerOptions.Find(key.Replace('_', '-'));
                if (option == null || !option.InFile)
                {
                    problems.Add(fileName + " line " + number.ToString(CultureInfo.InvariantCulture) + ": \"" + Printable(key) + "\" is not an option an answers file may set.");
                    continue;
                }

                if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
                    value = value.Substring(1, value.Length - 2);
                else if (value.Length >= 2 && value[0] == '\'' && value[value.Length - 1] == '\'')
                    value = value.Substring(1, value.Length - 2);
                else if (option.IsFlag && value == "false")
                    continue;
                else if (option.IsFlag && value == "true")
                    value = "true";

                Set(option.Name, value);
            }
            return problems;
        }

        private static string Printable(string text) => new string(text.Take(40).Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '?').ToArray());
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Halcyon.GridInit
{
    /// <summary>Which of the two host names a route is on (ADR 0030 decision 9): the grid's, or the regions' (a host of its own, because a script can serve HTML from a region's address).</summary>
    public enum ProxyHost
    {
        Grid,
        Regions,
    }

    /// <summary>
    /// One route of the proxy tier: a host, a path prefix (none for the one route that takes everything else) and the listener behind it. <b>A route names a process, never a region</b>
    /// (decision 9's first rule): a region moved to another process registers again and the grid server's public address for it changes; the table does not.
    /// </summary>
    public sealed class ProxyRoute
    {
        /// <summary>The process: <c>userserver</c>, <c>aperture</c>, <c>region-9000</c>. It names the route's matcher.</summary>
        public string Name { get; init; }

        public ProxyHost Host { get; init; }

        /// <summary>The path prefix (<c>/login</c>), or null for the route that takes every path no other route takes.</summary>
        public string Prefix { get; init; }

        /// <summary>The listener behind the route, <c>host:port</c>.</summary>
        public string Upstream { get; init; }

        /// <summary>The port whose <c>/health/ready</c> says whether the process takes viewers, when it is not the listener's own (the inventory service's viewer port has none: its internal port has).</summary>
        public int? HealthPort { get; init; }

        /// <summary>Whether the prefix is removed before the request is forwarded (it is: the process knows nothing of it). False for a path the process serves on the root (<c>/get_grid_info</c>).</summary>
        public bool StripPrefix { get; init; } = true;

        /// <summary>Whether the proxy probes the upstream's <c>/health/ready</c> (every Halcyon process answers it). False only for an upstream that is a test double with none (the viewer tests' balancer).</summary>
        public bool HealthCheck { get; init; } = true;

        /// <summary>Whether the upstream is sent its own <c>host:port</c> as the Host header instead of the client's. Halcyon's processes accept any host; the viewer tests' balancer, an <c>HttpListener</c> on 127.0.0.1, answers only to its own.</summary>
        public bool UpstreamHostHeader { get; init; }
    }

    /// <summary>The prefixes of decision 9's table. They are examples there and settings here: the processes' <c>public_url</c>s are written from these, so the proxy and the processes cannot disagree.</summary>
    public static class ProxyPrefixes
    {
        public const string Login = "/login";
        public const string Aperture = "/aperture";
        public const string Inventory = "/inventory";

        /// <summary>The path a viewer given only the grid's name asks for (the user server's, not the grid pages': the pages take every path that is nobody else's).</summary>
        public const string GridInfo = "/get_grid_info";

        /// <summary>A region process's prefix is the process's name.</summary>
        public static string Region(string processName) => "/" + processName;
    }

    /// <summary>What a Caddyfile is rendered from: the two host names, how certificates are made, and the routes.</summary>
    public sealed class ProxyTable
    {
        /// <summary>The grid's host name, or a Caddy placeholder such as <c>{$HALCYON_PUBLIC_HOST}</c> where the table is rendered once for any grid (the Compose test grid's).</summary>
        public string GridHost { get; init; }

        /// <summary>The regions' host name: its own, never derived from the grid's.</summary>
        public string RegionHost { get; init; }

        /// <summary>
        /// What follows <c>tls</c> in every site: <c>force_automate</c> for certificates from the ACME authority with no account address, an email address for the ACME account,
        /// <c>internal</c> for Caddy's own authority (the automated tests only), or a placeholder that says one of those. Null leaves the directive out (automatic HTTPS is the default).
        /// </summary>
        public string TlsArgument { get; init; }

        public IReadOnlyList<ProxyRoute> Routes { get; init; }

        /// <summary>Where Caddy keeps what it must keep (the certificates and the ACME account): the proxy's data volume, never the configuration (AGENTS.md rule 11).</summary>
        public string StorageDirectory { get; init; } = "/data/caddy";

        /// <summary>A text for the file's head, written as comments.</summary>
        public string Header { get; init; }

        /// <summary>Whether the proxy answers its own health on 127.0.0.1:2020 (the container's probe). A proxy on a machine of its own may not want the listener.</summary>
        public bool HealthListener { get; init; } = true;

        /// <summary>The port every site is served on, when it is not Caddy's own 443 (the viewer tests' proxy shares a machine with other things). Null leaves Caddy's default.</summary>
        public int? HttpsPort { get; init; }
    }

    /// <summary>The routes of the grid's listeners, from the list of its processes.</summary>
    public static class ProxyRoutes
    {
        /// <summary>
        /// The routes for the grid servers and the region processes given: <paramref name="upstreamHost"/> is where they are reached (<c>net</c>, the shared network container, in Compose; an address elsewhere).
        /// The listener ports are the fixed ones (<see cref="GridPorts"/>); each region is a process with a name and a port.
        /// </summary>
        public static IReadOnlyList<ProxyRoute> ForProcesses(string upstreamHost, IEnumerable<(string Name, int Port)> regions)
        {
            string At(int port) => upstreamHost + ":" + port.ToString(CultureInfo.InvariantCulture);
            List<ProxyRoute> routes = new List<ProxyRoute>
            {
                new ProxyRoute { Name = "userserver", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Login, Upstream = At(GridPorts.UserServer) },
                new ProxyRoute { Name = "gridinfo", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.GridInfo, Upstream = At(GridPorts.UserServer), StripPrefix = false },
                new ProxyRoute { Name = "aperture", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Aperture, Upstream = At(GridPorts.Aperture) },
                new ProxyRoute { Name = "inventory", Host = ProxyHost.Grid, Prefix = ProxyPrefixes.Inventory, Upstream = At(GridPorts.InventoryViewers), HealthPort = GridPorts.InventoryInternal },
                new ProxyRoute { Name = "gridpages", Host = ProxyHost.Grid, Prefix = null, Upstream = At(GridPorts.GridPages) },
            };
            foreach ((string name, int port) in regions)
                routes.Add(new ProxyRoute { Name = name, Host = ProxyHost.Regions, Prefix = ProxyPrefixes.Region(name), Upstream = At(port) });
            return routes;
        }

        /// <summary>
        /// The routing table of the Compose test grid's TLS overlay (<c>deploy/compose/compose.tls.yaml</c>): the names are the proxy container's environment variables, the upstream is the <c>net</c> container.
        /// <c>deploy/compose/config/proxy/Caddyfile</c> is this table rendered, and a test fails if it is anything else.
        /// </summary>
        public static ProxyTable TestGridTable() => new ProxyTable
        {
            GridHost = "{$HALCYON_PUBLIC_HOST}",
            RegionHost = "{$HALCYON_REGION_HOST}",
            TlsArgument = "{$HALCYON_TLS_ARG:force_automate}",
            // The two test regions and the map lab's (handoff brief 107): one process each, the HTTP port of region-lab-NN is 9002 + NN - 1.
            Routes = ForProcesses("net", new[] { ("region-a", 9000), ("region-b", 9001), ("region-lab-01", 9002), ("region-lab-02", 9003), ("region-lab-03", 9004), ("region-lab-04", 9005), ("region-lab-05", 9006), ("region-lab-06", 9007), ("region-lab-09", 9010), ("region-lab-0a", 9011), ("region-lab-0b", 9012), ("region-lab-0c", 9013), ("region-lab-0d", 9014), ("region-lab-07", 9008), ("region-lab-08", 9009) }),
            Header = "The Compose test grid's TLS proxy (compose.tls.yaml, ADR 0030, docs/containers.md): the routing table.\n"
                + "GENERATED by Halcyon.GridInit's CaddyfileRenderer from the grid's processes (ProxyRoutes.TestGridTable); a test fails if this file is anything else, so do not edit it.\n"
                + "To change it, change the generator and run: HALCYON_UPDATE_PROXY=1 mise exec -- dotnet test tests/Halcyon.GridInit.Tests --filter ProxyRoutingTests\n"
                + "`halcyon-admin grid init --tls caddy` writes the same table, for its own processes.\n"
                + "\n"
                + "Environment of the proxy container (compose.tls.yaml):\n"
                + "  HALCYON_PUBLIC_HOST  the grid's host name (the login, Aperture, the inventory service and the grid pages)\n"
                + "  HALCYON_REGION_HOST  the regions' host name: a name of its own, not derived from the grid's (a script can serve HTML from a region's address)\n"
                + "  HALCYON_TLS_ARG      what follows `tls`: force_automate (the default: ACME certificates), an email address for the ACME account, or internal (Caddy's own authority: tests only)",
        };
    }

    /// <summary>
    /// Renders a <see cref="ProxyTable"/> as a Caddyfile (the one routing table, ADR 0030 decision 10). Routes are by host and path prefix; the prefix is stripped (<c>uri strip_prefix</c>) before the process sees
    /// the request; every backend is probed on <c>/health/ready</c> (ADR 0028) so a draining process stops receiving viewers before it stops answering; there is no sticky policy anywhere (no request may need the same
    /// proxy instance or the same copy as an earlier one) and no access log (a capability URL is a bearer secret). Certificates and the ACME account are kept in <see cref="ProxyTable.StorageDirectory"/> only.
    /// </summary>
    public static class CaddyfileRenderer
    {
        public static string Render(ProxyTable table)
        {
            if (string.IsNullOrEmpty(table.GridHost) || string.IsNullOrEmpty(table.RegionHost))
                throw new ArgumentException("A grid host and a regions' host are both required.", nameof(table));
            if (string.Equals(table.GridHost, table.RegionHost, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The grid's host and the regions' host must be different names: a script can serve HTML from a region's address, and cookies are scoped by host.", nameof(table));

            StringBuilder c = new StringBuilder();
            if (!string.IsNullOrEmpty(table.Header))
            {
                foreach (string line in table.Header.Split('\n'))
                    c.Append(line.Length == 0 ? "#" : "# " + line).Append('\n');
            }

            c.Append("{\n");
            c.Append("\t# The admin endpoint is off, and the only state is the certificate store below, in the proxy's data volume (AGENTS.md rule 11).\n");
            c.Append("\tadmin off\n");
            if (table.HttpsPort.HasValue)
                c.Append("\thttps_port ").Append(table.HttpsPort.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
            c.Append("\tstorage file_system ").Append(table.StorageDirectory).Append('\n');
            c.Append("\t# HTTP/1.1 and HTTP/2: the viewers' HTTP stacks speak those, and there is no UDP listener to publish.\n");
            c.Append("\t# strict_sni_host: a request whose Host is not the name the client sent in the TLS handshake is a 421 (one certificate and connection cannot be used to reach the other host's site).\n");
            c.Append("\t# The headers of a request must arrive within 10 s. Body and response times are left at Caddy's defaults on purpose: an upload or a texture on a slow link is legitimate (docs/security.md).\n");
            c.Append("\tservers {\n\t\tprotocols h1 h2\n\t\tstrict_sni_host\n\t\ttimeouts {\n\t\t\tread_header 10s\n\t\t}\n\t}\n");
            c.Append("\t# Only 443 is published: no redirect listener on 80.\n");
            c.Append("\tauto_https disable_redirects\n");
            c.Append("\t# A capability URL is a bearer secret and a login is carried in headers: nothing the proxy logs (an error is logged with its request) carries a request's path, query or headers.\n");
            c.Append("\tlog {\n\t\tformat filter {\n\t\t\twrap json\n\t\t\tfields {\n\t\t\t\trequest>uri delete\n\t\t\t\trequest>headers delete\n\t\t\t}\n\t\t}\n\t}\n");
            c.Append("}\n\n");

            if (table.TlsArgument != null)
            {
                c.Append("# One snippet for the certificates of both hosts. TLS-ALPN-01 and HTTP-01 need 443 reachable from the internet; where it is not, give Caddy a DNS-01 issuer instead (docs/containers.md).\n");
                c.Append("(halcyon_tls) {\n\ttls ").Append(table.TlsArgument).Append("\n}\n\n");
            }

            if (table.HealthListener)
            {
                c.Append("# The proxy's own health, for the container's probe: loopback only, plain HTTP, no certificate.\n");
                c.Append("http://127.0.0.1:2020 {\n\tbind 127.0.0.1\n\trespond \"ok\" 200\n}\n\n");
            }

            c.Append("# Every backend is out of the rotation while its /health/ready is not 2xx (ADR 0028): a draining process stops receiving viewers before it stops answering.\n");
            c.Append("# The grid's host: the login, Aperture, the inventory service and the grid pages (ADR 0030 decision 9).\n");
            Site(c, table, ProxyHost.Grid, table.GridHost);
            c.Append('\n');
            c.Append("# The regions' host: one route per region process, the process's name as the prefix. Nothing else is here, and anything else is a 404.\n");
            Site(c, table, ProxyHost.Regions, table.RegionHost);
            return c.ToString();
        }

        private static void Site(StringBuilder c, ProxyTable table, ProxyHost host, string address)
        {
            c.Append(address).Append(" {\n");
            if (table.TlsArgument != null)
                c.Append("\timport halcyon_tls\n");

            // A path matcher sees the decoded, cleaned path while uri strip_prefix works on the raw one, so a path that hides a separator or a dot in an escape (/login/..%2faperture/x) is
            // routed by one reading and stripped by the other. Nothing is reachable that is not in the table, but the processes behind it are entitled to a prefix that was removed exactly once:
            // such a request is refused before any route is tried. Only the path is looked at (the query may carry any escape), and the rule is the site's first handle.
            c.Append("\t# A path with an encoded separator or dot (%2f, %5c, %2e) is refused before any route: the route is matched on the decoded path and the prefix stripped from the raw one (docs/security.md).\n");
            c.Append("\t@encoded_path expression `{http.request.uri}.matches('^[^?]*%(?i:2f|5c|2e)')`\n");

            List<ProxyRoute> routes = table.Routes.Where(r => r.Host == host).ToList();
            foreach (ProxyRoute route in routes.Where(r => r.Prefix != null))
                c.Append("\t@").Append(route.Name).Append(" path ").Append(route.Prefix).Append(' ').Append(route.Prefix).Append("/*\n");

            c.Append("\thandle @encoded_path {\n\t\trespond 400\n\t}\n");
            foreach (ProxyRoute route in routes.Where(r => r.Prefix != null))
            {
                c.Append("\thandle @").Append(route.Name).Append(" {\n");
                if (route.StripPrefix)
                    c.Append("\t\turi strip_prefix ").Append(route.Prefix).Append('\n');
                ReverseProxy(c, route);
                c.Append("\t}\n");
            }

            ProxyRoute fallback = routes.SingleOrDefault(r => r.Prefix == null);
            c.Append("\thandle {\n");
            if (fallback != null)
                ReverseProxy(c, fallback);
            else
                c.Append("\t\trespond 404\n");
            c.Append("\t}\n");
            c.Append("}\n");
        }

        private static void ReverseProxy(StringBuilder c, ProxyRoute route)
        {
            c.Append("\t\treverse_proxy ").Append(route.Upstream).Append(" {\n");
            if (route.UpstreamHostHeader)
                c.Append("\t\t\theader_up Host {upstream_hostport}\n");
            if (route.HealthCheck)
            {
                c.Append("\t\t\thealth_uri /health/ready\n");
                if (route.HealthPort.HasValue)
                    c.Append("\t\t\thealth_port ").Append(route.HealthPort.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
                c.Append("\t\t\thealth_interval 2s\n");
                c.Append("\t\t\thealth_timeout 2s\n");
                c.Append("\t\t\thealth_status 2xx\n");
            }
            c.Append("\t\t}\n");
        }
    }
}

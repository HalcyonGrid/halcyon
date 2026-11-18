using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    /// <summary>
    /// The proxy tier's routing table (ADR 0030 decisions 9 and 10): one generated table, written by the Compose test grid's overlay and by
    /// <c>grid init</c> from the same code, routing by host and path prefix with a route for each region PROCESS (never for a region), health on
    /// <c>/health/ready</c> and no affinity.
    /// </summary>
    [TestFixture]
    public class ProxyRoutingTests
    {
        private static readonly (string Name, int Port)[] TestGridRegions = { ("region-a", 9000), ("region-b", 9001) };

        private static string Caddyfile(string grid = "grid.example.org", string regions = "sim.example.org", string tls = "force_automate")
        {
            return CaddyfileRenderer.Render(new ProxyTable
            {
                GridHost = grid,
                RegionHost = regions,
                TlsArgument = tls,
                Routes = ProxyRoutes.ForProcesses("net", TestGridRegions),
            });
        }

        /// <summary>The text of one site block (a host's), from its address line to the closing brace at column 0.</summary>
        private static string Site(string caddyfile, string address)
        {
            Match start = Regex.Match(caddyfile, "(?m)^" + Regex.Escape(address) + " \\{\\n");
            Assert.That(start.Success, Is.True, address + " is not a site in\n" + caddyfile);
            int end = caddyfile.IndexOf("\n}\n", start.Index, StringComparison.Ordinal);
            return caddyfile.Substring(start.Index, end - start.Index + 3);
        }

        [Test]
        public void TheGridsHostRoutesEachListenerByPrefixAndTheGridPagesTakeEverythingElse()
        {
            string site = Site(Caddyfile(), "grid.example.org");

            // The table of decision 9: the prefix is stripped before the process sees the request; the pages have none.
            Assert.That(site, Does.Contain("@userserver path /login /login/*"));
            Assert.That(Block(site, "@userserver"), Does.Contain("uri strip_prefix /login").And.Contain("reverse_proxy net:8002"));
            Assert.That(Block(site, "@aperture"), Does.Contain("uri strip_prefix /aperture").And.Contain("reverse_proxy net:8000"));
            Assert.That(Block(site, "@inventory"), Does.Contain("uri strip_prefix /inventory").And.Contain("reverse_proxy net:8004"));

            string fallback = site.Substring(site.LastIndexOf("\thandle {\n", StringComparison.Ordinal));
            Assert.That(fallback, Does.Contain("reverse_proxy net:8009"), "the grid pages are the route with no prefix");
            Assert.That(fallback, Does.Not.Contain("strip_prefix"));
        }

        [Test]
        public void ADiscoveringViewerReachesTheGridInformationOnTheRootAndTheLoginOnItsPrefix()
        {
            string site = Site(Caddyfile(), "grid.example.org");

            // A viewer given only the grid's name asks it for /get_grid_info; that is the user server's, not the pages', and nothing else of the user server is on the root.
            Assert.That(Block(site, "@gridinfo"), Does.Contain("reverse_proxy net:8002").And.Not.Contain("strip_prefix"));
            Assert.That(site, Does.Contain("@gridinfo path /get_grid_info /get_grid_info/*"));
            Assert.That(Regex.Matches(site, "reverse_proxy net:8002").Count, Is.EqualTo(2), "login and grid information only");
        }

        [Test]
        public void TheRegionsHostHasOneRoutePerProcessNamedForTheProcessAndNothingElseAnswers()
        {
            string site = Site(Caddyfile(), "sim.example.org");

            Assert.That(Block(site, "@region-a"), Does.Contain("uri strip_prefix /region-a").And.Contain("reverse_proxy net:9000"));
            Assert.That(Block(site, "@region-b"), Does.Contain("uri strip_prefix /region-b").And.Contain("reverse_proxy net:9001"));
            Assert.That(site, Does.Contain("respond 404"));
            Assert.That(site, Does.Not.Contain("8002").And.Not.Contain("8009").And.Not.Contain("8004").And.Not.Contain("8000"), "no grid listener is on the regions' host (cookies are scoped by host: ADR 0030 decision 9)");
        }

        [Test]
        public void ARouteNamesAProcessNeverARegionSoMovingARegionChangesNoRoute()
        {
            // The table is a function of the processes: nothing a region says about itself (its name, id or location) is an input.
            string two = Caddyfile();
            string three = CaddyfileRenderer.Render(new ProxyTable
            {
                GridHost = "grid.example.org", RegionHost = "sim.example.org", TlsArgument = "force_automate",
                Routes = ProxyRoutes.ForProcesses("net", new[] { ("region-a", 9000), ("region-b", 9001), ("region-c", 9002) }),
            });

            Assert.That(Regex.Matches(two, "@region-[a-z] path").Count, Is.EqualTo(2));
            Assert.That(Regex.Matches(three, "@region-[a-z] path").Count, Is.EqualTo(3), "one more process is one more route");
            Assert.That(typeof(ProxyRoute).GetProperties().Select(p => p.Name), Has.None.Contain("Region").And.None.Contain("Handle").And.None.Contain("Uuid"));
        }

        [Test]
        public void EveryBackendIsProbedOnHealthReadyAndTheInventoryOnItsInternalPort()
        {
            string caddyfile = Caddyfile();

            foreach (string upstream in new[] { "net:8002", "net:8000", "net:8004", "net:8009", "net:9000", "net:9001" })
            {
                Match block = Regex.Match(caddyfile, "reverse_proxy " + Regex.Escape(upstream) + " \\{\\n(?<body>[^}]*)\\}");
                Assert.That(block.Success, Is.True, upstream);
                Assert.That(block.Groups["body"].Value, Does.Contain("health_uri /health/ready").And.Contain("health_status 2xx"), upstream);
            }

            Match inventory = Regex.Match(caddyfile, "reverse_proxy net:8004 \\{\\n(?<body>[^}]*)\\}");
            Assert.That(inventory.Groups["body"].Value, Does.Contain("health_port 8005"), "the viewer port of the inventory service has no health endpoint; the internal one has (ADR 0028)");
            Assert.That(Regex.Match(caddyfile, "reverse_proxy net:8009 \\{\\n(?<body>[^}]*)\\}").Groups["body"].Value, Does.Not.Contain("health_port"));
        }

        [Test]
        public void NothingNeedsAffinityAndNothingIsLogged()
        {
            string caddyfile = Caddyfile();

            // No sticky policy of any kind (a route that needs one is a defect against the ADR), and no access log (a capability URL is a bearer secret).
            Assert.That(caddyfile, Does.Not.Match("(?i)lb_policy|ip_hash|cookie|header_hash|uri_hash|sticky"));
            Assert.That(caddyfile, Does.Not.Match("(?m)^\\s*log\\b"));
        }

        [Test]
        public void StateIsInTheDataDirectoryTheAdminEndpointIsOffAndNoRedirectListenerIsAsked()
        {
            string caddyfile = Caddyfile();

            Assert.That(caddyfile, Does.Contain("admin off"));
            Assert.That(caddyfile, Does.Contain("storage file_system /data/caddy"), "certificates and the ACME account are in the data volume (AGENTS.md rule 11)");
            Assert.That(caddyfile, Does.Contain("auto_https disable_redirects"), "only 443 is published");
            Assert.That(caddyfile, Does.Not.Contain("/config"));
        }

        [Test]
        public void TheTlsArgumentIsOneSnippetAndEveryHostImportsIt()
        {
            string caddyfile = Caddyfile(tls: "{$HALCYON_TLS_ARG:force_automate}");

            Assert.That(caddyfile, Does.Contain("(halcyon_tls) {\n\ttls {$HALCYON_TLS_ARG:force_automate}\n}"));
            Assert.That(Regex.Matches(caddyfile, "import halcyon_tls").Count, Is.EqualTo(2), "the grid's host and the regions'");
        }

        [Test]
        public void ThePlaceholdersOfTheComposeGridsAreEnvironmentVariablesOfTheProxyAndNeitherNameIsDerivedFromTheOther()
        {
            string caddyfile = Caddyfile("{$HALCYON_PUBLIC_HOST}", "{$HALCYON_REGION_HOST}");

            Assert.That(caddyfile, Does.Contain("\n{$HALCYON_PUBLIC_HOST} {\n").And.Contain("\n{$HALCYON_REGION_HOST} {\n"));
        }

        [Test]
        public void TheTwoNamesMustDifferOrTheRegionsShareAHostWithTheGrid()
        {
            Assert.That(() => Caddyfile("grid.example.org", "GRID.example.org"), Throws.ArgumentException.With.Message.Contain("different"), "regions on a host of their own");
        }

        [Test]
        public void TheTestGridsCommittedTableIsExactlyWhatTheGeneratorWritesAndSaysSo()
        {
            string path = Path.Combine(GridPlanTests.RepositoryRoot(), "deploy", "compose", "config", "proxy", "Caddyfile");
            string expected = CaddyfileRenderer.Render(ProxyRoutes.TestGridTable());

            if (Environment.GetEnvironmentVariable("HALCYON_UPDATE_PROXY") == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, expected);
            }

            Assert.That(File.Exists(path), Is.True, "run once with HALCYON_UPDATE_PROXY=1");
            Assert.That(File.ReadAllText(path), Is.EqualTo(expected), "deploy/compose/config/proxy/Caddyfile is generated (HALCYON_UPDATE_PROXY=1 dotnet test tests/Halcyon.GridInit.Tests --filter ProxyRoutingTests): do not edit it");
            Assert.That(expected, Does.Contain("GENERATED"));
        }

        [Test]
        public void ThePrefixesAreOnesTheConfigurationAccepts()
        {
            foreach (ProxyRoute route in ProxyRoutes.TestGridTable().Routes.Where(r => r.Prefix != null))
                Assert.That(Halcyon.Framework.PublicUrlSetting.TryNormalize("https://x.example" + route.Prefix, out string normalized, out string problem), Is.True, route.Prefix + ": " + problem);
        }

        private static string Block(string site, string matcher)
        {
            Match m = Regex.Match(site, "\\thandle " + Regex.Escape(matcher) + " \\{\\n(?<body>(?:\\t\\t.*\\n|\\t\\t\\t.*\\n)*?)\\t\\}\\n");
            Assert.That(m.Success, Is.True, matcher + " has no handle block in\n" + site);
            return m.Groups["body"].Value;
        }
    }
}

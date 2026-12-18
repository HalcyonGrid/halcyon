using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    /// <summary>
    /// The Compose test grid's TLS overlay (<c>deploy/compose/compose.tls.yaml</c>, ADR 0030 decisions 7, 9 and 10) read through <c>docker compose config</c>, so that what
    /// the overlay hands viewers and what the proxy routes cannot drift: every <c>public_url</c> is the host and prefix of a route in the generated table, to the process that owns it.
    /// Where Docker is not available these do not run; the container tests bring the overlay up.
    /// </summary>
    [TestFixture]
    public class TlsOverlayTests
    {
        private static readonly string[] Both = { "HALCYON_PUBLIC_HOST=grid.example.org", "HALCYON_REGION_HOST=sim.example.org", "HALCYON_REGION_IP=203.0.113.10" };

        private static bool HasCompose()
        {
            try
            {
                using Process p = Process.Start(new ProcessStartInfo("docker", "compose version") { RedirectStandardOutput = true, RedirectStandardError = true });
                p.WaitForExit(30000);
                return p.ExitCode == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static (int ExitCode, string Output, string Error) Config(bool overlay, params string[] variables)
        {
            string dir = Path.Combine(GridPlanTests.RepositoryRoot(), "deploy", "compose");
            ProcessStartInfo start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir };
            foreach (string a in new[] { "compose", "-f", "compose.yaml" })
                start.ArgumentList.Add(a);
            if (overlay)
            {
                start.ArgumentList.Add("-f");
                start.ArgumentList.Add("compose.tls.yaml");
            }
            foreach (string a in new[] { "config", "--format", "json" })
                start.ArgumentList.Add(a);

            // A clean environment: what the machine running the test has set must not decide the result.
            foreach (string key in start.Environment.Keys.Where(k => k.StartsWith("HALCYON_", StringComparison.Ordinal)).ToList())
                start.Environment.Remove(key);
            foreach (string variable in variables)
            {
                int eq = variable.IndexOf('=');
                start.Environment[variable.Substring(0, eq)] = variable.Substring(eq + 1);
            }

            using Process p = Process.Start(start);
            string output = p.StandardOutput.ReadToEnd();
            string error = p.StandardError.ReadToEnd();
            p.WaitForExit(60000);
            return (p.ExitCode, output, error);
        }

        private static JsonElement Services(params string[] variables)
        {
            (int exit, string output, string error) = Config(true, variables);
            Assert.That(exit, Is.EqualTo(0), error);
            return JsonDocument.Parse(output).RootElement.GetProperty("services").Clone();
        }

        /// <summary>Every region service of the grid: the two test regions and the map lab's (handoff brief 107), each a process with its own route.</summary>
        private static string[] RegionServices(JsonElement services)
        {
            string[] regions = services.EnumerateObject().Select(p => p.Name).Where(n => n.StartsWith("region-", StringComparison.Ordinal)).ToArray();
            Assert.That(regions, Does.Contain("region-a").And.Contain("region-b").And.Contain("region-lab-01"), "the lab's regions are services of the grid");
            return regions;
        }

        private static string Env(JsonElement services, string service, string name)
        {
            return services.GetProperty(service).GetProperty("environment").TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
        }

        [SetUp]
        public void NeedsCompose()
        {
            Assume.That(HasCompose(), "docker compose is not available here");
        }

        [Test]
        public void TheOverlayAsksForBothNamesAndDerivesNeitherFromTheOther()
        {
            (int none, _, string noneError) = Config(true, "HALCYON_REGION_IP=203.0.113.10");
            Assert.That(none, Is.Not.EqualTo(0));
            // Both names are missing, and which one `docker compose config` reports first depends on its version: either is the right answer here,
            // and the two cases below, with one of the names set, ask for each by name.
            Assert.That(noneError, Does.Contain("HALCYON_PUBLIC_HOST").Or.Contain("HALCYON_REGION_HOST"));

            (int gridOnly, _, string gridOnlyError) = Config(true, "HALCYON_PUBLIC_HOST=grid.example.org", "HALCYON_REGION_IP=203.0.113.10");
            Assert.That(gridOnly, Is.Not.EqualTo(0), "the regions' name is required, not made from the grid's");
            Assert.That(gridOnlyError, Does.Contain("HALCYON_REGION_HOST"));

            (int regionsOnly, _, string regionsOnlyError) = Config(true, "HALCYON_REGION_HOST=sim.example.org", "HALCYON_REGION_IP=203.0.113.10");
            Assert.That(regionsOnly, Is.Not.EqualTo(0));
            Assert.That(regionsOnlyError, Does.Contain("HALCYON_PUBLIC_HOST"));

            (int noAddress, _, string noAddressError) = Config(true, "HALCYON_PUBLIC_HOST=grid.example.org", "HALCYON_REGION_HOST=sim.example.org");
            Assert.That(noAddress, Is.Not.EqualTo(0), "the address viewers send UDP to is required: neither name may be resolved from inside the grid");
            Assert.That(noAddressError, Does.Contain("HALCYON_REGION_IP"));
        }

        [Test]
        public void WithNeitherNameTheGridIsPlainHttpOnLoopbackAsToday()
        {
            (int exit, string output, string error) = Config(false);
            Assert.That(exit, Is.EqualTo(0), error);
            JsonElement services = JsonDocument.Parse(output).RootElement.GetProperty("services");

            Assert.That(services.EnumerateObject().Select(p => p.Name), Does.Not.Contain("proxy"));
            Assert.That(Env(services, "region-a", "HALCYON__NETWORK__PUBLIC_URL"), Is.Null, "no public_url: the stage 1 behaviour, unchanged");
            Assert.That(Env(services, "region-a", "HALCYON__NETWORK__HOSTNAME"), Is.EqualTo("127.0.0.1"));
            Assert.That(Env(services, "region-a", "HALCYON__STARTUP__APERTURE_SERVER_URL"), Is.Null);
            Assert.That(Env(services, "userserver", "HALCYON__USERSERVER__TRUSTED_PROXIES"), Is.Null);
            Assert.That(services.GetProperty("net").GetProperty("ports").EnumerateArray().Select(p => p.GetProperty("host_ip").GetString()), Has.All.EqualTo("127.0.0.1"));
        }

        [Test]
        public void EveryAddressAViewerIsHandedIsHttpsOnTheHostAndPrefixOfARouteToTheProcessThatOwnsIt()
        {
            JsonElement services = Services(Both);
            ProxyTable table = ProxyRoutes.TestGridTable();
            string[] regionServices = RegionServices(services);
            Dictionary<string, int> listenerPort = regionServices.ToDictionary(r => r, r => int.Parse(Env(services, r, "HALCYON__NETWORK__HTTP_LISTENER_PORT")));
            Assert.That(listenerPort.Values, Is.Unique, "one listener port for each region process");

            foreach (string region in regionServices)
            {
                string url = Env(services, region, "HALCYON__NETWORK__PUBLIC_URL");
                Assert.That(url, Is.EqualTo("https://sim.example.org/" + region), "the regions' host, the process's name as the prefix");

                ProxyRoute route = table.Routes.Single(r => r.Host == ProxyHost.Regions && r.Prefix == new Uri(url).AbsolutePath);
                Assert.That(route.Name, Is.EqualTo(region));
                Assert.That(route.Upstream, Is.EqualTo("net:" + listenerPort[region]), "the route goes to the listener of the process that owns the region");
                Assert.That(Env(services, region, "HALCYON__NETWORK__HTTP_LISTENER_PORT"), Is.EqualTo(listenerPort[region].ToString()));

                Assert.That(Env(services, region, "HALCYON__STARTUP__APERTURE_SERVER_URL"), Is.EqualTo("https://grid.example.org" + ProxyPrefixes.Aperture));
                Assert.That(Env(services, region, "HALCYON__INVENTORYSERVICE__PUBLIC_URL"), Is.EqualTo("https://grid.example.org" + ProxyPrefixes.Inventory));
                Assert.That(Env(services, region, "HALCYON__GRIDPAGES__PUBLIC_URL"), Is.EqualTo("https://grid.example.org"), "the grid pages have no prefix");
            }

            Assert.That(table.Routes.Single(r => r.Prefix == ProxyPrefixes.Aperture).Upstream, Is.EqualTo("net:8000"));
            Assert.That(table.Routes.Single(r => r.Prefix == ProxyPrefixes.Inventory).Upstream, Is.EqualTo("net:8004"));
            Assert.That(table.Routes.Single(r => r.Prefix == null).Upstream, Is.EqualTo("net:8009"));

            Assert.That(Env(services, "gridpages", "HALCYON__GRIDPAGES__PUBLIC_URL"), Is.EqualTo("https://grid.example.org"));
            Assert.That(Env(services, "gridpages", "HALCYON__GRIDPAGES__LOGIN_URL"), Is.EqualTo("https://grid.example.org" + ProxyPrefixes.Login));
            Assert.That(Env(services, "userserver", "HALCYON__GRIDPAGES__PUBLIC_URL"), Is.EqualTo("https://grid.example.org"));
            Assert.That(Env(services, "userserver", "HALCYON__GRIDINFO__login"), Is.EqualTo("https://grid.example.org" + ProxyPrefixes.Login + "/"), "the login URI a viewer is told");
        }

        [Test]
        public void ServerToServerStaysOnTheNamespaceAndNeitherPublicNameIsEverResolvedFromInsideTheGrid()
        {
            JsonElement services = Services(Both);

            foreach (string region in RegionServices(services))
            {
                // The hairpin: the regions' own host for server-to-server calls is the shared namespace, and viewers' UDP goes to the address given.
                Assert.That(Env(services, region, "HALCYON__NETWORK__HOSTNAME"), Is.EqualTo("127.0.0.1"), region);
                Assert.That(Env(services, region, "HALCYON_PUBLIC_HOST"), Is.EqualTo("127.0.0.1"), region + ": external_host_name is what the grid server calls back");
                Assert.That(Env(services, region, "HALCYON_REGION_IP"), Is.EqualTo("203.0.113.10"), region + ": outside_ip");
            }
        }

        [Test]
        public void TheUdpAddressMayBeADnsNameAndIsPassedToEveryRegionAsItIsForTheRegionToResolve()
        {
            // ADR 0030 decision 3: outside_ip is an IPv4 address or a DNS name; the overlay neither resolves nor rejects it, the region does at each registration.
            JsonElement services = Services("HALCYON_PUBLIC_HOST=grid.example.org", "HALCYON_REGION_HOST=sim.example.org", "HALCYON_REGION_IP=udp.sim.example.org");

            foreach (string region in RegionServices(services))
                Assert.That(Env(services, region, "HALCYON_REGION_IP"), Is.EqualTo("udp.sim.example.org"), region);
        }

        [Test]
        public void TheProxyIsOnAFixedAddressOfItsOwnAndTheUserServerBelievesThatAddressAndNoOther()
        {
            JsonElement services = Services(Both);

            Assert.That(Env(services, "userserver", "HALCYON__USERSERVER__TRUSTED_PROXIES"), Is.EqualTo("172.30.91.3"), "one exact address, never 127.0.0.1 or a range");
            JsonElement proxyNetworks = services.GetProperty("proxy").GetProperty("networks").GetProperty("edge");
            Assert.That(proxyNetworks.GetProperty("ipv4_address").GetString(), Is.EqualTo("172.30.91.3"));
            Assert.That(services.GetProperty("proxy").TryGetProperty("network_mode", out _), Is.False, "Caddy takes 443 in a container of its own, not in the namespace the processes share");
        }

        [Test]
        public void OnlyThePortThatMustBePublishedIsAndTheStateIsInANamedVolume()
        {
            JsonElement services = Services(Both);

            JsonElement proxy = services.GetProperty("proxy");
            Assert.That(proxy.GetProperty("image").GetString(), Is.EqualTo("caddy:2.11.9@sha256:ba5419d52b77fc3e52d78418342ed27f009d9d36dbae790d12a5dfbbde1b4ab7"));
            Assert.That(proxy.GetProperty("ports").EnumerateArray().Select(p => (p.GetProperty("target").GetInt32(), p.GetProperty("published").GetString())), Is.EqualTo(new[] { (443, "443") }), "443 only, as the ADR says");
            Assert.That(proxy.GetProperty("read_only").GetBoolean(), Is.True);
            Assert.That(proxy.GetProperty("volumes").EnumerateArray().Select(v => (v.GetProperty("type").GetString(), v.GetProperty("target").GetString())), Is.EquivalentTo(new[] { ("bind", "/etc/caddy/Caddyfile"), ("volume", "/data") }), "the table read only, the state in a named volume, nothing at /config");

            // The plain TCP viewer ports are not published; the regions' UDP is (nothing encrypts it in any viewer).
            JsonElement net = services.GetProperty("net").GetProperty("ports");
            Assert.That(net.EnumerateArray().Select(p => p.GetProperty("protocol").GetString()), Has.All.EqualTo("udp"));
            Assert.That(net.EnumerateArray().Select(p => p.GetProperty("target").GetInt32()), Is.EquivalentTo(new[] { 9000, 9001, 9002, 9003, 9004, 9005, 9006, 9007, 9008, 9009, 9010, 9011, 9012, 9013, 9014 }), "the two test regions and the map lab's (9002 + NN - 1)");
        }

        [Test]
        public void AnotherPublishedPortMovesBothTheHostSideAndTheAddressesViewersAreGiven()
        {
            JsonElement services = Services(Both.Concat(new[] { "HALCYON_TLS_PORT=8443" }).ToArray());

            Assert.That(services.GetProperty("proxy").GetProperty("ports").EnumerateArray().Single().GetProperty("published").GetString(), Is.EqualTo("8443"));
            Assert.That(Env(services, "region-a", "HALCYON__NETWORK__PUBLIC_URL"), Is.EqualTo("https://sim.example.org:8443/region-a"));
            Assert.That(Env(services, "region-a", "HALCYON__STARTUP__APERTURE_SERVER_URL"), Is.EqualTo("https://grid.example.org:8443/aperture"));
        }

        [Test]
        public void NoCertificateKeyOrAccountIsNamedAnywhereInTheOverlayOrTheTable()
        {
            string dir = Path.Combine(GridPlanTests.RepositoryRoot(), "deploy", "compose");
            foreach (string file in new[] { Path.Combine(dir, "compose.tls.yaml"), Path.Combine(dir, "config", "proxy", "Caddyfile") })
            {
                string text = File.ReadAllText(file);
                Assert.That(text, Does.Not.Match("(?i)BEGIN [A-Z ]*(PRIVATE KEY|CERTIFICATE)"), file);
                Assert.That(text, Does.Not.Match("(?i)\\b(api_token|api_key|secret_key)\\b"), file);
            }
            Assert.That(Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Where(f => Regex.IsMatch(f, "\\.(pem|crt|key|p12|pfx)$")), Is.Empty);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Halcyon.Configuration;
using Halcyon.GridInit;
using NUnit.Framework;

namespace Halcyon.GridInit.Tests
{
    /// <summary>
    /// <c>grid init --tls</c> (ADR 0030 decisions 7, 9 and 10, handoff brief 31 stage 2b): the grid behind one proxy tier on 443 with two host names. <c>none</c> (the default) is the grid it always
    /// made; <c>caddy</c> (Compose) adds a Caddy service with ACME certificates, and the plain TCP ports are no longer published; <c>external</c> is the operator's own proxy (an ingress, a balancer,
    /// their own Caddy), given the same generated routing table. Every address a viewer is handed is https on one of the two names under the prefix of a route; server-to-server calls stay on the
    /// services' address; the user server believes the proxy and no one else. A secret, a certificate or a key is never written into the table.
    /// </summary>
    [TestFixture]
    public class TlsTests
    {
        private static GridPlan Plan(params (string, string)[] changes)
        {
            List<(string, string)> all = new List<(string, string)> { ("public-address", "grid.example.org"), ("region-address", "sim.example.org"), ("region-ip", "203.0.113.10") };
            all.AddRange(changes);
            return GridPlanTests.PlanOf(GridPlanTests.WithEverything(all.ToArray()));
        }

        private static GridAnswers Answer(params (string, string)[] changes)
        {
            List<(string, string)> all = new List<(string, string)> { ("emit", "compose"), ("image-tag", "1.2.3"), ("public-address", "grid.example.org"), ("region-address", "sim.example.org"), ("region-ip", "203.0.113.10") };
            all.AddRange(changes);
            return Answers.Make(all.ToArray());
        }

        private static string Text(GridPlan plan, string path) => plan.Files.Single(f => f.Path == path).Content;

        private static string Env(GridPlan plan, string service, string key)
        {
            ServiceSpec spec = plan.Services.Single(s => s.Name == service);
            return spec.Env.Concat(spec.ComposeEnv).Concat(spec.SystemdEnv).FirstOrDefault(p => p.Key == key).Value;
        }

        private static string ServiceBlock(string compose, string name)
        {
            Match start = Regex.Match(compose, "(?m)^  " + Regex.Escape(name) + ":\\n");
            Assert.That(start.Success, Is.True, name + " is not in the Compose file");
            Match end = Regex.Match(compose.Substring(start.Index + start.Length), "(?m)^  [A-Za-z#][^\\n]*$|^[a-z]");
            return compose.Substring(start.Index, end.Success ? start.Length + end.Index : compose.Length - start.Index);
        }

        #region The answers

        [Test]
        public void TlsIsNoneByDefaultAndTheGridIsTodays()
        {
            GridAnswers a = Answers.Make();

            Assert.That(a.Problems, Is.Empty);
            Assert.That(a.Tls, Is.EqualTo(TlsKind.None));
        }

        [TestCase("caddy", TlsKind.Caddy)]
        [TestCase("external", TlsKind.External)]
        public void TlsTakesCaddyOrExternalAndAsksForBothNamesAndTheUdpAddress(string value, TlsKind expected)
        {
            GridAnswers a = Answer(("tls", value));

            Assert.That(a.Problems, Is.Empty, string.Join("\n", a.Problems));
            Assert.That(a.Tls, Is.EqualTo(expected));
            Assert.That(a.RegionAddress, Is.EqualTo("sim.example.org"));
            Assert.That(a.RegionIp, Is.EqualTo("203.0.113.10"));
        }

        [Test]
        public void ABadTlsValueIsAProblemThatNamesTheOption()
        {
            Assert.That(Answers.Make(("tls", "acme")).Problems, Has.Some.Contain("--tls"));
        }

        [Test]
        public void TheRegionsNameIsRequiredWithTlsAndMustBeANameOfItsOwn()
        {
            Assert.That(Answer(("tls", "caddy"), ("region-address", null)).Problems, Has.Some.Contain("--region-address"), "required: not made from the grid's");
            Assert.That(Answer(("tls", "caddy"), ("region-address", "GRID.example.org")).Problems, Has.Some.Contain("--region-address").And.Some.Contain("different"), "regions on a host of their own, whatever the case");
            Assert.That(Answer(("tls", "caddy"), ("region-address", "203.0.113.11")).Problems, Has.Some.Contain("--region-address"), "a name, not an address: no certificate is issued for one, and cookies are scoped by name");
            Assert.That(Answer(("tls", "caddy"), ("public-address", "203.0.113.11")).Problems, Has.Some.Contain("--public-address"));
            Assert.That(Answer(("tls", "caddy"), ("public-address", "localhost")).Problems, Has.Some.Contain("--public-address"));
            Assert.That(Answer(("tls", "caddy"), ("region-address", "sim.example.org"), ("public-address", "grid.example.org")).Problems, Is.Empty);
        }

        [TestCase("region.grid.example.org")]
        [TestCase("a.b.grid.example.org")]
        [TestCase("REGION.Grid.Example.ORG")]
        public void ARegionsNameUnderTheGridsNameIsRefusedToo(string regionAddress)
        {
            GridAnswers answers = Answer(("tls", "caddy"), ("region-address", regionAddress), ("public-address", "grid.example.org"));

            Assert.That(answers.Problems, Has.Some.Contain("--region-address").And.Some.Contain("under"),
                "a script on a sub-domain of the pages' name reads a cookie scoped to the pages' name (ADR 0051 decision 10.8): the session's host and every name under it are the pages' alone");
        }

        [TestCase("notgrid.example.org")]
        [TestCase("xgrid.example.org")]
        [TestCase("grid.example.net")]
        [TestCase("example.org")]
        public void ARegionsNameThatMerelyEndsLikeTheGridsNameIsNotUnderIt(string regionAddress)
        {
            Assert.That(Answer(("tls", "caddy"), ("region-address", regionAddress), ("public-address", "grid.example.org")).Problems, Is.Empty);
        }

        [Test]
        public void TheAddressViewersSendUdpToIsRequiredAndIsAnIPv4AddressOrADnsName()
        {
            Assert.That(Answer(("tls", "caddy"), ("region-ip", null)).Problems, Has.Some.Contain("--region-ip"));
            Assert.That(Answer(("tls", "caddy"), ("region-ip", "2001:db8::1")).Problems, Has.Some.Contain("--region-ip"), "an IPv6 address cannot be sent to a viewer");
            Assert.That(Answer(("tls", "caddy"), ("region-ip", "999.1.1.1")).Problems, Has.Some.Contain("--region-ip"));
            Assert.That(Answer(("tls", "caddy"), ("region-ip", "not a name")).Problems, Has.Some.Contain("--region-ip"));
            Assert.That(Answer(("tls", "caddy"), ("region-ip", "203.0.113.10")).Problems, Is.Empty);

            // ADR 0030 decision 3: a name is accepted. The region resolves it at each registration and sends the literal; nothing else resolves it.
            GridAnswers named = Answer(("tls", "caddy"), ("region-ip", "udp.sim.example.org"));
            Assert.That(named.Problems, Is.Empty, string.Join("\n", named.Problems));
            Assert.That(named.RegionIp, Is.EqualTo("udp.sim.example.org"));
        }

        [Test]
        public void ANameForTheUdpAddressIsWrittenToTheRegionFilesForTheRegionToResolve()
        {
            GridPlan plan = Plan(("tls", "caddy"), ("emit", "compose"), ("region-ip", "udp.sim.example.org"));

            foreach (ServiceSpec region in plan.Services.Where(s => s.IsRegion))
            {
                IConfig config = TomlConfigSource.Parse(Text(plan, region.ConfigDirectory + "/Regions/region.toml"), "region.toml").Configs["Region"];
                Assert.That(config.GetString("outside_ip"), Is.EqualTo("udp.sim.example.org"), region.Name);
            }
        }

        [Test]
        public void CaddyIsTheComposeProjectsProxyAndNothingForSystemd()
        {
            Assert.That(Answer(("tls", "caddy"), ("emit", "systemd")).Problems, Has.Some.Contain("--emit compose"));
            Assert.That(Answer(("tls", "caddy"), ("emit", null)).Problems, Has.Some.Contain("--emit compose"));
            Assert.That(Answer(("tls", "external"), ("emit", "systemd")).Problems, Is.Empty, "your own proxy needs no Compose project");
        }

        [Test]
        public void TrustedProxiesAreExactAddressesAndOnlyForAnExternalProxy()
        {
            GridAnswers good = Answer(("tls", "external"), ("trusted-proxies", "10.0.0.5,10.0.0.6"));
            Assert.That(good.Problems, Is.Empty, string.Join("\n", good.Problems));
            Assert.That(good.TrustedProxies, Is.EqualTo(new[] { "10.0.0.5", "10.0.0.6" }));

            Assert.That(Answer(("tls", "external"), ("trusted-proxies", "10.0.0.0/8")).Problems, Has.Some.Contain("--trusted-proxies"), "an exact address, never a range");
            Assert.That(Answer(("tls", "external"), ("trusted-proxies", "proxy.example")).Problems, Has.Some.Contain("--trusted-proxies"));
            Assert.That(Answer(("tls", "caddy"), ("trusted-proxies", "10.0.0.5")).Problems, Has.Some.Contain("--trusted-proxies"), "Caddy's one address is set by grid init");
            Assert.That(Answer(("trusted-proxies", "10.0.0.5")).Problems, Has.Some.Contain("--tls"), "named without a proxy");
            Assert.That(Answer(("tls", "external")).Problems, Is.Empty, "optional: without it the user server sees the proxy's address, which docs/security.md says");
        }

        [Test]
        public void TheAcmeContactIsAnEmailAddressOnlyForCaddy()
        {
            Assert.That(Answer(("tls", "caddy"), ("acme-email", "ops@example.org")).Problems, Is.Empty);
            Assert.That(Answer(("tls", "caddy"), ("acme-email", "not an address")).Problems, Has.Some.Contain("--acme-email"));
            Assert.That(Answer(("tls", "external"), ("acme-email", "ops@example.org")).Problems, Has.Some.Contain("--acme-email"), "your own proxy has its own account");
        }

        #endregion

        #region Nothing changes without it

        [Test]
        public void WithoutTlsEveryAddressIsPlainHttpWithAPortAndNoRegionHasAPublicUrl()
        {
            GridPlan plan = GridPlanTests.PlanOf(GridPlanTests.WithEverything(("public-address", "grid.example.org")));

            foreach (ServiceSpec region in plan.Services.Where(s => s.IsRegion))
            {
                Assert.That(Env(plan, region.Name, "HALCYON__NETWORK__PUBLIC_URL"), Is.Null, region.Name);
                Assert.That(Env(plan, region.Name, "HALCYON__STARTUP__APERTURE_SERVER_URL"), Is.Null, region.Name);
            }
            Assert.That(Env(plan, "userserver", "HALCYON__USERSERVER__TRUSTED_PROXIES"), Is.Null);
            Assert.That(plan.Files.Select(f => f.Path), Has.None.Contain("proxy"));
            Assert.That(Text(plan, "config/userserver/Halcyon.toml"), Does.Contain("public_url = \"http://grid.example.org:8004\"").And.Contain("login = \"http://grid.example.org:8002/\""));
            Assert.That(Text(plan, "config/region-9000/Regions/region.toml"), Does.Contain("external_host_name = \"grid.example.org\"").And.Contain("outside_ip = \"\""));
            Assert.That(Text(plan, "compose.yaml"), Does.Not.Contain("caddy").And.Not.Contain("proxy"));
        }

        #endregion

        #region What a viewer is handed

        [TestCase("caddy")]
        [TestCase("external")]
        public void EveryAddressAViewerIsHandedIsHttpsOnOneOfTheTwoNamesUnderThePrefixOfARoute(string kind)
        {
            GridPlan plan = Plan(("tls", kind), ("emit", kind == "caddy" ? "compose" : "compose,systemd"));
            IConfigSource halcyon = TomlConfigSource.Parse(Text(plan, "config/userserver/Halcyon.toml"), "Halcyon.toml");

            Assert.That(halcyon.Configs["InventoryService"].GetString("public_url"), Is.EqualTo("https://grid.example.org/inventory"));
            Assert.That(halcyon.Configs["GridPages"].GetString("public_url"), Is.EqualTo("https://grid.example.org"), "the grid pages have no prefix");
            Assert.That(halcyon.Configs["GridInfo"].GetString("login"), Is.EqualTo("https://grid.example.org/login/"));

            foreach (ServiceSpec region in plan.Services.Where(s => s.IsRegion))
            {
                Assert.That(Env(plan, region.Name, "HALCYON__NETWORK__PUBLIC_URL"), Is.EqualTo("https://sim.example.org/" + region.Name), "the regions' host, the process's name as the prefix");
                Assert.That(Env(plan, region.Name, "HALCYON__STARTUP__APERTURE_SERVER_URL"), Is.EqualTo("https://grid.example.org/aperture"));
            }
            Assert.That(Env(plan, "gridpages", "HALCYON__GRIDPAGES__PUBLIC_URL"), Is.EqualTo("https://grid.example.org"));
            Assert.That(Env(plan, "gridpages", "HALCYON__GRIDPAGES__LOGIN_URL"), Is.EqualTo("https://grid.example.org/login"));
            Assert.That(Env(plan, "gridpages", "HALCYON__GRIDPAGES__BEHIND_TLS_PROXY") ?? "true", Is.EqualTo("true"));
        }

        [Test]
        public void ThePrefixesAreOnesTheConfigurationAcceptsAndTheProxyAndTheProcessesAgree()
        {
            GridPlan plan = Plan(("tls", "caddy"), ("emit", "compose"));
            string table = Text(plan, "config/proxy/Caddyfile");

            foreach (ServiceSpec region in plan.Services.Where(s => s.IsRegion))
            {
                string url = Env(plan, region.Name, "HALCYON__NETWORK__PUBLIC_URL");
                Assert.That(Halcyon.Framework.PublicUrlSetting.TryNormalize(url, out string normalized, out string problem), Is.True, url + ": " + problem);
                Assert.That(table, Does.Contain("@" + region.Name + " path " + new Uri(url).AbsolutePath + " " + new Uri(url).AbsolutePath + "/*"));
                Assert.That(table, Does.Contain("reverse_proxy net:" + region.Port));
            }
        }

        #endregion

        #region Server to server, and the hairpin

        [TestCase("caddy")]
        [TestCase("external")]
        public void ServerToServerStaysOnTheServicesAddressAndTheViewersUdpGoesToTheAddressGiven(string kind)
        {
            GridPlan plan = Plan(("tls", kind), ("emit", kind == "caddy" ? "compose" : "compose,systemd"));

            // Neither public name is resolved from inside the grid: the regions' own host is the services' address, and outside_ip is the address viewers send UDP to.
            IConfigSource halcyon = TomlConfigSource.Parse(Text(plan, "config/userserver/Halcyon.toml"), "Halcyon.toml");
            Assert.That(halcyon.Configs["Network"].GetString("hostname"), Is.EqualTo("127.0.0.1"));
            foreach (ServiceSpec region in plan.Services.Where(s => s.IsRegion))
            {
                IConfig config = TomlConfigSource.Parse(Text(plan, region.ConfigDirectory + "/Regions/region.toml"), "region.toml").Configs["Region"];
                Assert.That(config.GetString("external_host_name"), Is.EqualTo("127.0.0.1"), region.Name);
                Assert.That(config.GetString("outside_ip"), Is.EqualTo("203.0.113.10"), region.Name);
            }
            Assert.That(halcyon.Configs["Network"].GetString("grid_server_url"), Is.EqualTo("http://127.0.0.1:8001"));
            Assert.That(halcyon.Configs["InventoryService"].GetString("control_url"), Is.EqualTo("http://127.0.0.1:8005"));
        }

        #endregion

        #region The user server believes the proxy and no one else

        [Test]
        public void CaddyIsTheOneTrustedProxyAtItsFixedAddressOnTheEdgeNetwork()
        {
            GridPlan plan = Plan(("tls", "caddy"), ("emit", "compose"));

            Assert.That(Env(plan, "userserver", "HALCYON__USERSERVER__TRUSTED_PROXIES"), Is.EqualTo(ComposeRenderer.EdgeProxyAddress), "one exact address, never 127.0.0.1 (every local caller) or a range");
            string compose = Text(plan, "compose.yaml");
            Assert.That(ServiceBlock(compose, "proxy"), Does.Contain("ipv4_address: " + ComposeRenderer.EdgeProxyAddress));
            Assert.That(ServiceBlock(compose, "net"), Does.Contain("ipv4_address: " + ComposeRenderer.EdgeNetAddress));
            Assert.That(compose, Does.Contain("- subnet: " + ComposeRenderer.EdgeSubnet));
        }

        [Test]
        public void AnExternalProxysAddressesAreTheOnesGiven()
        {
            GridPlan plan = Plan(("tls", "external"), ("emit", "compose,systemd"), ("trusted-proxies", "10.0.0.5,10.0.0.6"));

            Assert.That(Env(plan, "userserver", "HALCYON__USERSERVER__TRUSTED_PROXIES"), Is.EqualTo("10.0.0.5,10.0.0.6"));
            Assert.That(Plan(("tls", "external"), ("emit", "compose,systemd")).Services.SelectMany(s => s.Env.Concat(s.SystemdEnv)).Select(p => p.Key), Has.None.EqualTo("HALCYON__USERSERVER__TRUSTED_PROXIES"), "none given, none set");
        }

        #endregion

        #region The routing table

        [Test]
        public void TheTableIsTheGeneratedOneFromThePlansOwnProcessesAndHoldsNothingSecret()
        {
            GridPlan plan = Plan(("tls", "caddy"), ("emit", "compose"), ("regions", "3"));
            string table = Text(plan, "config/proxy/Caddyfile");

            string expected = CaddyfileRenderer.Render(new ProxyTable
            {
                GridHost = "grid.example.org", RegionHost = "sim.example.org", TlsArgument = null,
                Routes = ProxyRoutes.ForProcesses("net", plan.Services.Where(s => s.IsRegion).Select(s => (s.Name, s.Port))),
                Header = null,
            });
            Assert.That(table, Does.Contain(expected.Substring(expected.IndexOf("{\n", StringComparison.Ordinal))), "the same renderer as the test grid's table");
            Assert.That(table, Does.StartWith("# Written by halcyon-admin grid init"));
            Assert.That(table, Does.Contain("\ngrid.example.org {\n").And.Contain("\nsim.example.org {\n"));
            foreach (string name in new[] { "region-9000", "region-9001", "region-9002" })
                Assert.That(table, Does.Contain("@" + name + " path /" + name));

            foreach (string secret in plan.Secrets.All.Values)
                Assert.That(table, Does.Not.Contain(secret));
            Assert.That(table, Does.Not.Match("(?i)BEGIN [A-Z ]*(PRIVATE KEY|CERTIFICATE)"));
            Assert.That(plan.Files.Where(f => f.Path.StartsWith("config/proxy", StringComparison.Ordinal)).Select(f => f.Secret), Has.All.False, "a table is not a secret and holds none");
            Assert.That(plan.Files.Select(f => f.Path), Has.None.Matches("(?i)\\.(pem|crt|key|p12|pfx)$"), "no certificate, key or ACME account is ever generated");
        }

        [Test]
        public void TheAcmeContactGoesIntoTheTableAndNowhereElse()
        {
            GridPlan plan = Plan(("tls", "caddy"), ("emit", "compose"), ("acme-email", "ops@example.org"));

            Assert.That(Text(plan, "config/proxy/Caddyfile"), Does.Contain("tls ops@example.org"));
            Assert.That(plan.Files.Where(f => f.Path != "config/proxy/Caddyfile").Select(f => f.Content), Has.None.Contain("ops@example.org"));
        }

        [Test]
        public void AnExternalProxyGetsTheSameTableWithTheServicesAddressForUpstreams()
        {
            GridPlan plan = Plan(("tls", "external"), ("emit", "compose,systemd"), ("services-address", "10.1.2.3"));
            string table = Text(plan, "config/proxy/Caddyfile");

            Assert.That(table, Does.Contain("reverse_proxy 10.1.2.3:8002").And.Contain("reverse_proxy 10.1.2.3:9000"));
            Assert.That(table, Does.Not.Contain("net:"));
            Assert.That(table, Does.Not.Contain("2020"), "no health listener of its own: the operator's proxy has its own");
        }

        #endregion

        #region The Compose project

        [Test]
        public void CaddyIsAServiceOfItsOwnOnPort443WithItsStateInANamedVolumeAndTheTableReadOnly()
        {
            GridPlan plan = Plan(("tls", "caddy"), ("emit", "compose"));
            string compose = Text(plan, "compose.yaml");
            string block = ServiceBlock(compose, "proxy");

            Assert.That(block, Does.Contain("image: " + ComposeRenderer.CaddyImage));
            Assert.That(block, Does.Contain("read_only: true").And.Contain("- ALL").And.Contain("no-new-privileges:true"));
            Assert.That(block, Does.Contain(":443\""));
            Assert.That(Regex.Matches(block, "(?m)^      - \".*:\\d+\"$").Count, Is.EqualTo(1), "443 and nothing else\n" + block);
            Assert.That(block, Does.Contain("./config/proxy/Caddyfile:/etc/caddy/Caddyfile:ro").And.Contain("proxy-data:/data"));
            Assert.That(block, Does.Not.Contain("/config:"), "nothing is mounted at /config (AGENTS.md rule 11)");
            Assert.That(block, Does.Not.Contain("network_mode"), "its own container: the others share the net container's namespace and would clash on the ports");
            Assert.That(compose, Does.Match("(?m)^volumes:\\n(?:  .*\\n)*  proxy-data:"));
            Assert.That(compose, Does.Match("(?m)^networks:\\n  edge:"));
        }

        [Test]
        public void TheCaddyImageIsTheOneTheTestGridsOverlayPins()
        {
            string overlay = File.ReadAllText(Path.Combine(GridPlanTests.RepositoryRoot(), "deploy", "compose", "compose.tls.yaml"));

            Assert.That(overlay, Does.Contain("image: " + ComposeRenderer.CaddyImage));
            Assert.That(ComposeRenderer.CaddyImage, Does.Match("^caddy:\\d+\\.\\d+\\.\\d+@sha256:[0-9a-f]{64}$"));
        }

        [Test]
        public void TheNetworkContainerPublishesOnlyUdpAndTheAdminApiAndNoPlainViewerPort()
        {
            GridPlan plan = Plan(("tls", "caddy"), ("emit", "compose"), ("regions", "2"));
            string net = ServiceBlock(Text(plan, "compose.yaml"), "net");

            Assert.That(net, Does.Contain("/udp"));
            Assert.That(net, Does.Not.Contain("HALCYON_LOGIN_PORT").And.Not.Contain("HALCYON_APERTURE_PORT").And.Not.Contain("HALCYON_INVENTORY_PORT").And.Not.Contain("HALCYON_PAGES_PORT"));
            Assert.That(Regex.Matches(net, "(?m)^      - \".*\"$").Select(m => m.Value).Where(l => !l.EndsWith("/udp\"", StringComparison.Ordinal) && !l.Contains("ADMIN_API")), Is.Empty,
                "every published port of the network container is a UDP port or the loopback-only admin API\n" + net);
        }

        [Test]
        public void AnExternalProxysPlainPortsAreOnThisMachineOnlyUntilTheOperatorSaysOtherwise()
        {
            GridPlan plan = Plan(("tls", "external"), ("emit", "compose"));
            string net = ServiceBlock(Text(plan, "compose.yaml"), "net");

            Assert.That(net, Does.Contain("${HALCYON_PROXY_BIND:-127.0.0.1}:${HALCYON_LOGIN_PORT:-8002}:8002"));
            Assert.That(net, Does.Contain("${HALCYON_BIND:-").And.Contain(":9000/udp"), "the regions' UDP is published where viewers can reach it");
            Assert.That(Text(plan, "compose.yaml"), Does.Not.Contain("caddy"), "no Caddy: the proxy is yours");
            Assert.That(Text(plan, ".env"), Does.Contain("HALCYON_PROXY_BIND=127.0.0.1"));
        }

        #endregion

        #region The summary

        [Test]
        public void TheNextStepsNameBothDnsRecordsThePortsAndTheLoginAddress()
        {
            GridAnswers a = Answer(("tls", "caddy"));
            GridPlan plan = GridPlanTests.PlanOf(a);
            string steps = string.Join("\n", Summary.NextSteps(a, new GridInitReport { Plan = plan }));

            Assert.That(steps, Does.Contain("https://grid.example.org/login"));
            Assert.That(steps, Does.Contain("grid.example.org").And.Contain("sim.example.org").And.Contain("203.0.113.10"), "both DNS records");
            Assert.That(steps, Does.Contain("443").And.Contain("UDP"));
            Assert.That(steps, Does.Not.Contain("http://grid.example.org"));
        }

        #endregion
    }
}

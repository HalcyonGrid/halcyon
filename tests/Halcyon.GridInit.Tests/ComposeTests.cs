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
    [TestFixture]
    public class ComposeTests
    {
        private string m_dir;

        [SetUp]
        public void MakeDirectory()
        {
            m_dir = Path.Combine(Path.GetTempPath(), "halcyon-compose-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void RemoveDirectory()
        {
            if (Directory.Exists(m_dir))
                Directory.Delete(m_dir, true);
        }

        private GridPlan Everything(params (string, string)[] changes)
        {
            List<(string, string)> all = new List<(string, string)> { ("output", m_dir + "/grid") };
            all.AddRange(changes);
            return GridPlanTests.PlanOf(GridPlanTests.WithEverything(all.ToArray()));
        }

        private static string Text(GridPlan plan, string path) => plan.Files.Single(f => f.Path == path).Content;

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void TheProjectHoldsNoSecretAndEachServiceReadsItsOwnSecretFile()
        {
            GridPlan plan = Everything();
            List<string> secrets = plan.Secrets.All.Values.Concat(new[] { "whip-password-1", "xmpp-password-1" }).ToList();

            foreach (string path in new[] { "compose.yaml", ".env" })
                foreach (string secret in secrets)
                    Assert.That(Text(plan, path), Does.Not.Contain(secret), path);

            string compose = Text(plan, "compose.yaml");
            foreach (ServiceSpec service in plan.Services.Where(s => s.SecretFile != null))
            {
                string block = ServiceBlock(compose, service.Name);
                Assert.That(block, Does.Contain("- ./" + service.SecretFile), service.Name);
                Assert.That(block, Does.Contain("- ./" + service.ConfigDirectory + ":/config:ro"), service.Name);
                Assert.That(block, Does.Contain("<<: *halcyon-service"), service.Name);
                Assert.That(block, Does.Contain("stop_grace_period: " + service.GraceSeconds + "s"), service.Name);
            }
            Assert.That(compose, Does.Not.Contain("CONNECTION"), "no connection string is written in the project");
        }

        private static string[] ServiceNames(string compose)
        {
            string services = compose.Substring(compose.IndexOf("\nservices:\n", StringComparison.Ordinal), compose.IndexOf("\nvolumes:\n", StringComparison.Ordinal) - compose.IndexOf("\nservices:\n", StringComparison.Ordinal));
            return Regex.Matches(services, "(?m)^  ([a-z][a-z0-9-]*):\n").Select(m => m.Groups[1].Value).ToArray();
        }

        private static string ServiceBlock(string compose, string name)
        {
            Match m = Regex.Match(compose, "(?ms)^  " + Regex.Escape(name) + ":\n(.*?)(?=^  [a-z][a-z0-9-]*:\n|^volumes:)");
            Assert.That(m.Success, Is.True, name + " is not in compose.yaml");
            return m.Groups[1].Value;
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void TheServicesAreTheProcessesOfTheGridPlusTheNetworkTheStoreAndTheMetrics()
        {
            GridPlan plan = Everything();
            string compose = Text(plan, "compose.yaml");

            string[] names = ServiceNames(compose);

            Assert.That(names, Is.EquivalentTo(new[] { "net", "valkey", "prometheus", "grafana" }.Concat(plan.Services.Select(s => s.Name))));
        }

        [Test]
        public void ThePinsAreTheTestGridsAndTheBridgesValkeyRulesAreTheOverlays()
        {
            string root = GridPlanTests.RepositoryRoot();
            string compose = File.ReadAllText(Path.Combine(root, "deploy", "compose", "compose.yaml"));
            foreach (string pin in new[] { ComposeRenderer.PauseImage, ComposeRenderer.ValkeyImage, ComposeRenderer.PrometheusImage, ComposeRenderer.GrafanaImage })
                Assert.That(compose, Does.Contain("image: " + pin), pin);

            string phone = File.ReadAllText(Path.Combine(root, "deploy", "compose", "compose.phone.yaml"));
            string[] overlay = Regex.Matches(phone, "(?m)^      - \"(\\+[a-z|]+)\"$").Select(m => m.Groups[1].Value).ToArray();
            Assert.That(ComposeRenderer.ImBridgeValkeyRules, Is.EqualTo(overlay), "compose.phone.yaml's rules for the bridge's Valkey user");
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void ThePublishedPortsAreTheViewerFacingOnesAndTheApiOnLoopback()
        {
            GridPlan plan = Everything(("regions", "2"), ("region-base-port", "9300"));
            string net = ServiceBlock(Text(plan, "compose.yaml"), "net");

            Assert.That(net, Does.Contain("\"${HALCYON_BIND:-127.0.0.1}:${HALCYON_LOGIN_PORT:-8002}:8002\""));
            Assert.That(net, Does.Contain("\"${HALCYON_BIND:-127.0.0.1}:${HALCYON_APERTURE_PORT:-8000}:8000\""));
            Assert.That(net, Does.Contain("\"${HALCYON_BIND:-127.0.0.1}:${HALCYON_INVENTORY_PORT:-8004}:8004\""));
            Assert.That(net, Does.Contain("\"${HALCYON_BIND:-127.0.0.1}:${HALCYON_PAGES_PORT:-8009}:8009\""));
            Assert.That(net, Does.Contain("\"127.0.0.1:${HALCYON_ADMIN_API_PORT:-9701}:9701\""), "the API is on loopback whatever HALCYON_BIND says");
            Assert.That(net, Does.Contain("\"${HALCYON_BIND:-127.0.0.1}:9300:9300/udp\"").And.Contain("\"${HALCYON_BIND:-127.0.0.1}:9301:9301\""));
            foreach (int internalPort in new[] { 8001, 8005, 8006, 8008, 8011, 6379 })
                Assert.That(net, Does.Not.Contain(":" + internalPort + "\""), internalPort + " is not published");
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void APublicAddressOpensThePortsToTheNetworkAndALoopbackOneDoesNot()
        {
            Assert.That(Text(Everything(), ".env"), Does.Contain("HALCYON_BIND=127.0.0.1"));
            Assert.That(Text(Everything(("public-address", "grid.example.org")), ".env"), Does.Contain("HALCYON_BIND=0.0.0.0"));
            Assert.That(ServiceBlock(Text(Everything(("public-address", "grid.example.org")), "compose.yaml"), "net"), Does.Contain("${HALCYON_BIND:-0.0.0.0}"));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void StartUpOrderIsTheComposeGridsAndTheStoreComesFirst()
        {
            string compose = Text(Everything(), "compose.yaml");

            Assert.That(ServiceBlock(compose, "userserver"), Does.Contain("valkey:\n        condition: service_healthy"));
            Assert.That(ServiceBlock(compose, "gridserver"), Does.Contain("userserver:\n        condition: service_healthy"));
            Assert.That(ServiceBlock(compose, "messagingserver"), Does.Contain("gridserver:\n        condition: service_healthy"));
            Assert.That(ServiceBlock(compose, "aperture"), Does.Contain("messagingserver:\n        condition: service_healthy"));
            Assert.That(ServiceBlock(compose, "region-9000"), Does.Contain("aperture:\n        condition: service_healthy").And.Contain("inventoryserver:\n        condition: service_healthy"));
            Assert.That(compose, Does.Not.Contain("offlinemessages:"), "with the bridge there is no built-in offline message service (the two are exclusive)");
            Assert.That(ServiceBlock(compose, "imbridge"), Does.Not.Contain("offlinemessages"));

            string withoutBridge = Text(GridPlanTests.PlanOf(GridPlanTests.WithEverything(("output", m_dir + "/grid"), ("im-bridge", null))), "compose.yaml");
            Assert.That(ServiceBlock(withoutBridge, "offlinemessages"), Does.Not.Contain("depends_on"));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void TheValkeyServiceTakesItsPasswordFromTheFileOnItsStandardInputAndNotFromACommandLine()
        {
            GridPlan plan = Everything();
            string valkey = ServiceBlock(Text(plan, "compose.yaml"), "valkey");

            Assert.That(valkey, Does.Contain("printf 'requirepass %s").And.Contain("\"$$VALKEY_PASSWORD\"").And.Contain("exec valkey-server - --protected-mode yes --maxmemory-policy noeviction --appendonly yes"));
            Assert.That(valkey, Does.Not.Contain("--requirepass"));
            Assert.That(valkey, Does.Contain("user: \"999:999\"").And.Contain("read_only: true").And.Contain("cap_drop"));
            Assert.That(valkey, Does.Not.Contain("ports:"), "the store is not published");
            Assert.That(valkey, Does.Contain("user imbridge on >%s resetkeys ~halcyon:imrate:* ~halcyon:probe:* -@all +get"));

            string withoutBridge = ServiceBlock(Text(GridPlanTests.PlanOf(GridPlanTests.WithEverything(("output", m_dir + "/grid"), ("im-bridge", null))), "compose.yaml"), "valkey");
            Assert.That(withoutBridge, Does.Not.Contain("imbridge"));
        }

        [Test]
        public void WithoutOptionsTheProjectIsTheGridAndNothingElse()
        {
            GridAnswers a = GridAnswers.From(Answers.Good(("emit", "compose"), ("image-tag", "1.0.0"), ("services-database-host", "db.internal"), ("output", m_dir + "/grid")), Answers.GoodSecrets());
            GridPlan plan = GridPlanTests.PlanOf(a);
            string compose = Text(plan, "compose.yaml");

            string[] names = ServiceNames(compose);
            Assert.That(names, Is.EquivalentTo(new[] { "net", "userserver", "gridserver", "messagingserver", "aperture", "inventoryserver", "offlinemessages", "gridpages", "region-9000" }));
            Assert.That(compose, Does.Not.Contain("valkey").And.Not.Contain("prometheus").And.Not.Contain("mysql").And.Not.Contain("whip:"));
            Assert.That(plan.Files.Select(f => f.Path), Does.Not.Contain("secrets/valkey.env"));
            Assert.That(compose, Does.Not.Contain("Test User").And.Not.Contain("startup_commands").And.Not.Contain("seed"), "a production grid starts with no account but the first administrator");
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void TheMetricsProfileIsOffUnlessAskedAndCarriesTheTestGridsFilesAsTheyAre()
        {
            GridPlan plan = Everything();
            string root = GridPlanTests.RepositoryRoot();
            string compose = Text(plan, "compose.yaml");

            Assert.That(ServiceBlock(compose, "prometheus"), Does.Contain("profiles: [\"metrics\"]"));
            Assert.That(ServiceBlock(compose, "grafana"), Does.Contain("profiles: [\"metrics\"]").And.Contain("- ./secrets/grafana.env"));
            Assert.That(Text(plan, "config/prometheus/prometheus.yml"), Is.EqualTo(File.ReadAllText(Path.Combine(root, "deploy", "compose", "config", "prometheus", "prometheus.yml")).Replace("\r\n", "\n")));
            Assert.That(Text(plan, "config/grafana/dashboards/halcyon-overview.json"), Is.EqualTo(File.ReadAllText(Path.Combine(root, "deploy", "compose", "config", "grafana", "dashboards", "halcyon-overview.json")).Replace("\r\n", "\n")));
            Assert.That(Text(plan, "secrets/grafana.env"), Does.Contain("GF_SECURITY_ADMIN_PASSWORD=" + plan.Secrets[SecretNames.GrafanaPassword]));
            Assert.That(ServiceBlock(compose, "userserver"), Does.Contain("HALCYON__METRICS__OTLP_ENDPOINT: \"http://prometheus:9090/api/v1/otlp\""));
        }

        /// <summary>
        /// A service that runs in another's network namespace (<c>network_mode: "service:net"</c>, directly or through the anchors that carry it) has no name of its own on the Compose network, so an address that
        /// names it as the host resolves nowhere: it is <c>127.0.0.1</c> from inside the namespace and <c>net</c> from outside.
        /// </summary>
        [Test]
        public void NoAddressInTheComposeFilesNamesAServiceThatSharesTheNetworkNamespace()
        {
            string directory = Path.Combine(GridPlanTests.RepositoryRoot(), "deploy", "compose");
            string[] files = Directory.GetFiles(directory, "compose*.yaml");

            HashSet<string> sharing = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in files)
            {
                string text = File.ReadAllText(file).Replace("\r\n", "\n") + "\nvolumes:";
                foreach (Match block in Regex.Matches(text, "(?ms)^  ([a-z][a-z0-9-]*):\n(.*?)(?=^  [a-z][a-z0-9-]*:\n|^[a-z])"))
                {
                    if (Regex.IsMatch(block.Groups[2].Value, "(?m)^    (<<: \\*(halcyon-service|lab-region)|network_mode: \"service:net\")"))
                        sharing.Add(block.Groups[1].Value);
                }
            }

            Assert.That(sharing, Is.SupersetOf(new[] { "userserver", "gridpages", "region-a", "region-lab-01", "aperture-2", "imbridge" }), "the services that share the namespace were found");

            string names = string.Join("|", sharing.Select(Regex.Escape));
            Regex address = new Regex("(?:(?://|//[^/\\s\"]*@|\\bServer=|\\bhost=)(?:" + names + ")(?![\\w.-])|(?:: |=)\"?(?:" + names + "):[0-9]+)");

            List<string> wrong = new List<string>();
            foreach (string file in files.Concat(Directory.GetFiles(Path.Combine(directory, "config"), "*", SearchOption.AllDirectories)))
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (!lines[i].TrimStart().StartsWith('#') && address.IsMatch(lines[i]))
                        wrong.Add(Path.GetRelativePath(directory, file) + ":" + (i + 1) + ": " + lines[i].Trim());
                }
            }

            Assert.That(wrong, Is.Empty);
        }

        // ---- against docker compose itself ----------------------------------------------------------------------------------------------------------------

        private static bool HasCompose()
        {
            try
            {
                using Process p = Process.Start(new ProcessStartInfo("docker", "compose version") { RedirectStandardOutput = true, RedirectStandardError = true });
                p.WaitForExit(30000);
                return p.ExitCode == 0;
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return false;
            }
        }

        private JsonElement ComposeConfig(GridPlan plan, params string[] profiles)
        {
            new OutputWriter(m_dir + "/grid", false, false).Write(plan.Files);
            ProcessStartInfo start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = m_dir + "/grid" };
            foreach (string a in new[] { "compose", "-f", m_dir + "/grid/compose.yaml" })
                start.ArgumentList.Add(a);
            foreach (string profile in profiles)
            {
                start.ArgumentList.Add("--profile");
                start.ArgumentList.Add(profile);
            }
            foreach (string a in new[] { "config", "--format", "json" })
                start.ArgumentList.Add(a);
            using Process config = Process.Start(start);
            string output = config.StandardOutput.ReadToEnd();
            string error = config.StandardError.ReadToEnd();
            config.WaitForExit(60000);
            Assert.That(config.ExitCode, Is.EqualTo(0), error);
            return JsonDocument.Parse(output).RootElement.Clone();
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void DockerComposeAcceptsTheCaddyProjectWithTheProxyAloneOnTheEdgeAndNoPlainViewerPort()
        {
            Assume.That(HasCompose(), "docker compose is not available here: the text tests above are what ran");
            GridPlan plan = Everything(("emit", "compose"), ("tls", "caddy"), ("public-address", "grid.example.org"), ("region-address", "sim.example.org"), ("region-ip", "203.0.113.10"));

            JsonElement config = ComposeConfig(plan);
            JsonElement services = config.GetProperty("services");

            Assert.That(services.EnumerateObject().Select(p => p.Name), Does.Contain("proxy"));
            JsonElement proxy = services.GetProperty("proxy");
            Assert.That(proxy.GetProperty("ports").EnumerateArray().Select(p => p.GetProperty("target").GetInt32()), Is.EqualTo(new[] { 443 }));
            Assert.That(proxy.GetProperty("networks").GetProperty("edge").GetProperty("ipv4_address").GetString(), Is.EqualTo(ComposeRenderer.EdgeProxyAddress));
            Assert.That(proxy.GetProperty("read_only").GetBoolean(), Is.True);
            Assert.That(proxy.GetProperty("volumes").EnumerateArray().Select(v => v.GetProperty("target").GetString()), Is.EquivalentTo(new[] { "/etc/caddy/Caddyfile", "/data" }));

            JsonElement net = services.GetProperty("net");
            Assert.That(net.GetProperty("ports").EnumerateArray().Where(p => p.GetProperty("protocol").GetString() == "tcp").Select(p => p.GetProperty("target").GetInt32()), Is.EqualTo(new[] { GridPorts.AdminApi }),
                "no plain TCP viewer port is published: the admin API on 127.0.0.1 is the one TCP port");
            Assert.That(net.GetProperty("networks").GetProperty("edge").GetProperty("ipv4_address").GetString(), Is.EqualTo(ComposeRenderer.EdgeNetAddress));
            Assert.That(config.GetProperty("volumes").EnumerateObject().Select(p => p.Name), Does.Contain("proxy-data"));
            Assert.That(services.GetProperty("userserver").GetProperty("environment").GetProperty("HALCYON__USERSERVER__TRUSTED_PROXIES").GetString(), Is.EqualTo(ComposeRenderer.EdgeProxyAddress));
        }

        [Test]
        [Platform(Exclude = "Win", Reason = LinuxOnly.GridInit)]
        public void DockerComposeAcceptsTheProjectAndSeesWhatWasMeant()
        {
            Assume.That(HasCompose(), "docker compose is not available here: the text tests above are what ran");
            GridPlan plan = Everything();

            JsonElement config = ComposeConfig(plan, "metrics");
            JsonElement services = config.GetProperty("services");

            Assert.That(services.EnumerateObject().Select(p => p.Name), Is.EquivalentTo(new[] { "net", "valkey", "prometheus", "grafana" }.Concat(plan.Services.Select(s => s.Name))));
            foreach (ServiceSpec s in plan.Services)
            {
                JsonElement service = services.GetProperty(s.Name);
                Assert.That(service.GetProperty("image").GetString(), Is.EqualTo("ghcr.io/halcyongrid/" + s.Image + ":" + plan.Answers.ImageTag), s.Name);
                Assert.That(service.GetProperty("network_mode").GetString(), Is.EqualTo("service:net"), s.Name);
                Assert.That(service.GetProperty("read_only").GetBoolean(), Is.True, s.Name);
                if (s.SecretFile != null)
                    Assert.That(service.GetProperty("environment").EnumerateObject().Select(p => p.Name), Is.SupersetOf(s.Secrets.Select(p => p.Key)), s.Name + ": env_file's variables reach the container");
            }
            Assert.That(services.GetProperty("region-9001").GetProperty("environment").GetProperty("HALCYON__NETWORK__HTTP_LISTENER_PORT").GetString(), Is.EqualTo("9001"));
            Assert.That(services.GetProperty("prometheus").GetProperty("profiles").EnumerateArray().Select(e => e.GetString()), Is.EqualTo(new[] { "metrics" }));

            JsonElement withoutProfile = ComposeConfig(plan);
            Assert.That(withoutProfile.GetProperty("services").EnumerateObject().Select(p => p.Name), Does.Not.Contain("prometheus"), "off unless asked");
        }
    }
}

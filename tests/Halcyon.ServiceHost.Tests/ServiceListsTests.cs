using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// Every list a service built on the host is in (brief 37 decision 19; docs/service-host.md, "A new service's checklist"): the
    /// project in the solution, the image (Dockerfile target, build list, port, probe, sample, log4net file), the bake file, the
    /// .dockerignore, the Compose service and the developer-grid overlay, the editor's launch and task entries and the developer-grid
    /// tool's message. No Docker is needed: the files are read. A service added after the offline one adds one TestCase line, and the
    /// test names every list it forgot.
    /// </summary>
    [TestFixture]
    public class ServiceListsTests
    {
        private static string Root()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null);
            return directory.FullName;
        }

        private static string Read(params string[] path)
        {
            string file = Path.Combine(new[] { Root() }.Concat(path).ToArray());
            Assert.That(File.Exists(file), Is.True, "Missing: " + file);
            return File.ReadAllText(file);
        }

        /// <summary>The text of one service in a Compose file: from its two-space key to the next key at that indentation.</summary>
        private static string ComposeBlock(string compose, string service)
        {
            Match start = Regex.Match(compose, "^  " + Regex.Escape(service) + ":\\s*$", RegexOptions.Multiline);
            Assert.That(start.Success, Is.True, "No service '" + service + "' in the Compose file.");
            Match next = Regex.Match(compose.Substring(start.Index + start.Length), "^  \\S[^\\n]*:\\s*$", RegexOptions.Multiline);
            return next.Success ? compose.Substring(start.Index, start.Length + next.Index) : compose.Substring(start.Index);
        }

        [TestCase("offlinemessages", "Halcyon.OfflineMessages", "OfflineMessages", "OpenSim/Grid/OfflineMessages", 8008, "Offline Messages")]
        public void TheServiceIsInEveryListAServiceIsIn(string name, string assembly, string section, string projectDirectory, int port, string launchName)
        {
            string project = projectDirectory + "/" + assembly + ".csproj";
            string variable = "HALCYON__" + section.ToUpperInvariant() + "__";

            // The solution, and the tests' own project.
            Assert.That(Read("Halcyon.slnx"), Does.Contain(project), "Halcyon.slnx");

            // The image.
            string dockerfile = Read("deploy", "docker", "Dockerfile");
            Assert.That(dockerfile, Does.Contain(name + ":" + project), "the Dockerfile's build loop");
            Assert.That(dockerfile, Does.Contain("FROM runtime AS halcyon-" + name), "the Dockerfile's target");
            Assert.That(dockerfile, Does.Contain("COPY --chown=1654:1654 bin/" + name + ".sample.toml /app/" + name + ".sample.toml"), "the sample in the image");
            Assert.That(dockerfile, Does.Contain("deploy/docker/log4net." + name + ".config /app/" + assembly + ".dll.config"), "the container log4net file");
            Assert.That(dockerfile, Does.Contain("EXPOSE " + port + "/tcp"), "the port");
            Assert.That(dockerfile, Does.Contain("ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:" + port + "/health/ready"), "the probe's URL");
            Assert.That(dockerfile, Does.Contain("[\"dotnet\", \"/app/" + assembly + ".dll\", \"--health-check\"]"), "the exec-form HEALTHCHECK");
            Assert.That(dockerfile, Does.Contain("ENTRYPOINT [\"dotnet\", \"/app/" + assembly + ".dll\"]"), "the entry point");
            Assert.That(File.Exists(Path.Combine(Root(), "deploy", "docker", "log4net." + name + ".config")), Is.True, "deploy/docker/log4net." + name + ".config");
            Assert.That(File.Exists(Path.Combine(Root(), "bin", name + ".sample.toml")), Is.True, "bin/" + name + ".sample.toml");

            string bake = Read("deploy", "docker", "docker-bake.hcl");
            Assert.That(bake, Does.Contain("target \"halcyon-" + name + "\""), "the bake target");
            Assert.That(Regex.Match(bake, "group \"default\" \\{[^}]*\\}").Value, Does.Contain("\"halcyon-" + name + "\""), "the bake default group");
            Assert.That(Read(".dockerignore"), Does.Contain("!bin/" + name + ".sample.toml"), ".dockerignore");

            // The Compose grid.
            string compose = Read("deploy", "compose", "compose.yaml");
            string service = ComposeBlock(compose, name);
            Assert.That(service, Does.Contain("<<: *halcyon-service"));
            Assert.That(service, Does.Contain("halcyon-" + name + ":${HALCYON_TAG:-dev}"));
            Assert.That(service, Does.Contain(variable + "TOKEN: ${HALCYON_OFFLINE_TOKEN:-halcyon-test-offline-token}"), "the token comes from the environment");
            Assert.That(service, Does.Contain(variable + "CORE_CONNECTION_STRING: Server=mysql;"), "the connection string comes from the environment");
            Assert.That(service, Does.Contain("./config/" + name + "/" + name + ".toml:/config/" + name + ".toml:ro"));
            Assert.That(service, Does.Contain("interval: 5s"));
            Assert.That(service, Does.Contain("stop_grace_period: 30s"));
            Assert.That(service, Does.Contain("db-init-core:").And.Contain("service_completed_successfully"), "it needs the schema");
            Assert.That(File.Exists(Path.Combine(Root(), "deploy", "compose", "config", name, name + ".toml")), Is.True, "its configuration file");

            // A region starts without the service and its module fails soft, so it does not wait for it; and the port is not published.
            Assert.That(ComposeBlock(compose, "region-a"), Does.Not.Contain(name));
            Assert.That(ComposeBlock(compose, "region-b"), Does.Not.Contain(name));
            Assert.That(ComposeBlock(compose, "net"), Does.Not.Contain(port.ToString()), "the port is internal");

            // The developer grid.
            string dev = Read("deploy", "compose", "compose.dev.yaml");
            string devService = ComposeBlock(dev, name);
            Assert.That(devService, Does.Contain("/app/" + assembly + ".dll"));
            Assert.That(devService, Does.Contain("artifacts/bin/" + assembly + "/debug"));
            Assert.That(devService, Does.Contain("http://127.0.0.1:" + port + "/health/ready"));
            Assert.That(devService, Does.Contain("action: restart"));
            Assert.That(dev, Does.Contain(port.ToString()), "the header of compose.dev.yaml lists the ports");

            // The editor and the developer-grid tool.
            Assert.That(Read(".vscode", "launch.json"), Does.Contain("Dev grid: " + launchName + " (host)").And.Contain("grid:stage:" + name));
            string tasks = Read(".vscode", "tasks.json");
            Assert.That(tasks, Does.Contain("\"grid:stage:" + name + "\"").And.Contain("\"grid:container:" + name + "\""));
            Assert.That(Read("tools", "Halcyon.DevGrid", "Program.cs"), Does.Contain(name));

            // The container tests that list services.
            Assert.That(Read("tests", "Halcyon.ContainerTests", "ComposeGridTests.cs"), Does.Contain("\"" + name + "\""));
            Assert.That(Read("tests", "Halcyon.ContainerTests", "DeveloperGridTests.cs"), Does.Contain("\"" + name + "\""));
        }

        [Test]
        public void TheComposeFilesAreStrictByDefaultAndTheirPublishedTestTokenStartsTheServiceStrictly()
        {
            foreach (string file in new[] { "compose.yaml", "compose.dev.yaml" })
            {
                string block = ComposeBlock(Read("deploy", "compose", file), "offlinemessages");
                Assert.That(block, Does.Contain("HALCYON__OFFLINEMESSAGES__TOKEN: ${HALCYON_OFFLINE_TOKEN:-halcyon-test-offline-token}"), file);

                // The waiver is opt in: an operator who sets a weak token of their own and says nothing else is refused, not waved through.
                Assert.That(block, Does.Contain("HALCYON__OFFLINEMESSAGES__ALLOW_TEST_TOKEN: ${HALCYON_ALLOW_TEST_TOKENS:-false}"), file + ": strict by default");

                // The default token of the files is the one the strict check must accept, or the test grid would not start with the waiver off.
                string token = Regex.Match(block, "OFFLINE_TOKEN:-([^}]+)\\}").Groups[1].Value;
                Assert.That(token, Is.Not.Empty, file);
                Assert.That(new TestSettings { Token = token, AllowTestToken = false }.Problems(), Is.Empty, file + ": the Compose test token passes the strict check");
            }

            string readme = Read("deploy", "compose", "README.md");
            Assert.That(readme, Does.Contain("HALCYON_ALLOW_TEST_TOKENS"));
            Assert.That(Regex.IsMatch(readme, "HALCYON_ALLOW_TEST_TOKENS` \\| `false`"), Is.True, "the README gives the default as false");
        }

        [Test]
        public void TheComposeFilesSayTheNetworkIsPrivateSoThePlainHttpWarningIsAnswered()
        {
            foreach (string file in new[] { "compose.yaml", "compose.dev.yaml" })
            {
                string block = ComposeBlock(Read("deploy", "compose", file), "offlinemessages");

                Assert.That(block, Does.Contain("HALCYON__OFFLINEMESSAGES__BEHIND_TLS_PROXY: \"true\""), file);
                Assert.That(block, Does.Not.Contain("ports:"), file + ": the port is not published, which is what makes the acknowledgement true");
            }

            Assert.That(Read("deploy", "compose", "compose.yaml"), Does.Contain("Compose network"), "the file says why it is true");
        }

        [Test]
        public void TheComposeGracePeriodCoversTheWorstCaseStopOfTheDefaultsAndTheDocsSayHowToWorkItOut()
        {
            string compose = Read("deploy", "compose", "compose.yaml");
            Match grace = Regex.Match(ComposeBlock(compose, "offlinemessages"), "stop_grace_period:\\s*(\\d+)s");
            Assert.That(grace.Success, Is.True, "offlinemessages has a stop_grace_period in seconds");

            // The worst case of a stop: the drain, then the wait for requests in flight, then the process's own exit. docs/service-host.md.
            TestSettings defaults = new TestSettings();
            double worst = defaults.ShutdownDrain.TotalSeconds + defaults.ShutdownTimeout.TotalSeconds
                + defaults.HostedServiceStopTimeout.TotalSeconds + ServiceSettings.StopMarginSeconds;
            Assert.That(int.Parse(grace.Groups[1].Value), Is.GreaterThan(worst), "SIGKILL would end a stop that has not finished");

            string docs = Read("docs", "service-host.md");
            Assert.That(docs, Does.Contain("shutdown_drain_seconds + shutdown_timeout_seconds + hosted_service_stop_timeout_seconds").And.Contain("stop_grace_period"));
        }

        [Test]
        public void TheRegionsAreGivenTheServiceAddressAndTheSharedTokenAndTheTokenIsTheServicesOwn()
        {
            string compose = Read("deploy", "compose", "compose.yaml");

            Assert.That(compose, Does.Contain("HALCYON__MESSAGING__OFFLINEMESSAGESERVICE: http://127.0.0.1:8008"), "the processes share a network namespace");
            Assert.That(compose, Does.Contain("HALCYON__MESSAGING__OFFLINEMESSAGETOKEN: ${HALCYON_OFFLINE_TOKEN:-halcyon-test-offline-token}"), "the same secret as the service's");
        }
    }
}

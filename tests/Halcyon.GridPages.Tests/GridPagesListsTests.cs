using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Halcyon.GridPages.Tests
{
    /// <summary>
    /// Every list a service built on the host is in (docs/service-host.md, "A new service's checklist"), for the grid pages: the project in the solution, the image
    /// (Dockerfile target, build list, port, probe, sample, log4net file), the bake file, the .dockerignore, the Compose service and the developer-grid overlay, the
    /// editor's entries, the developer-grid tool's message and the container tests that list services. What differs from the offline message service is the point of
    /// the second half: its port is published (the pages are public), its database string is optional, and the user server and the simulators are told where it is.
    /// No Docker is needed: the files are read.
    /// </summary>
    [TestFixture]
    public class GridPagesListsTests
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

        private static string ComposeBlock(string compose, string service)
        {
            Match start = Regex.Match(compose, "^  " + Regex.Escape(service) + ":\\s*$", RegexOptions.Multiline);
            Assert.That(start.Success, Is.True, "No service '" + service + "' in the Compose file.");
            Match next = Regex.Match(compose.Substring(start.Index + start.Length), "^  \\S[^\\n]*:\\s*$", RegexOptions.Multiline);
            return next.Success ? compose.Substring(start.Index, start.Length + next.Index) : compose.Substring(start.Index);
        }

        [Test]
        public void TheServiceIsInEveryListAServiceIsIn()
        {
            const string name = "gridpages";
            const string assembly = "Halcyon.GridPages";
            const int port = 8009;
            string project = "src/Halcyon.GridPages/" + assembly + ".csproj";

            Assert.That(Read("Halcyon.slnx"), Does.Contain(project).And.Contain("tests/Halcyon.GridPages.Tests/Halcyon.GridPages.Tests.csproj"));

            string dockerfile = Read("deploy", "docker", "Dockerfile");
            Assert.That(dockerfile, Does.Contain(name + ":" + project), "the Dockerfile's build loop");
            Assert.That(dockerfile, Does.Contain("FROM runtime AS halcyon-" + name), "the Dockerfile's target");
            Assert.That(dockerfile, Does.Contain("COPY --chown=1654:1654 bin/" + name + ".sample.toml /app/" + name + ".sample.toml"), "the sample in the image");
            Assert.That(dockerfile, Does.Contain("deploy/docker/log4net." + name + ".config /app/" + assembly + ".dll.config"), "the container log4net file");
            Assert.That(dockerfile, Does.Contain("EXPOSE " + port + "/tcp"));
            Assert.That(dockerfile, Does.Contain("ENV HALCYON_HEALTHCHECK_URL=http://127.0.0.1:" + port + "/health/ready"));
            Assert.That(dockerfile, Does.Contain("[\"dotnet\", \"/app/" + assembly + ".dll\", \"--health-check\"]"), "the exec-form HEALTHCHECK");
            Assert.That(dockerfile, Does.Contain("ENTRYPOINT [\"dotnet\", \"/app/" + assembly + ".dll\"]"));
            Assert.That(File.Exists(Path.Combine(Root(), "deploy", "docker", "log4net." + name + ".config")), Is.True);
            Assert.That(File.Exists(Path.Combine(Root(), "bin", name + ".sample.toml")), Is.True);

            string bake = Read("deploy", "docker", "docker-bake.hcl");
            Assert.That(bake, Does.Contain("target \"halcyon-" + name + "\""));
            Assert.That(Regex.Match(bake, "group \"default\" \\{[^}]*\\}").Value, Does.Contain("\"halcyon-" + name + "\""));
            Assert.That(Read(".dockerignore"), Does.Contain("!bin/" + name + ".sample.toml"));

            // The Compose grid.
            string compose = Read("deploy", "compose", "compose.yaml");
            string service = ComposeBlock(compose, name);
            Assert.That(service, Does.Contain("<<: *halcyon-service"));
            Assert.That(service, Does.Contain("halcyon-" + name + ":${HALCYON_TAG:-dev}"));
            Assert.That(service, Does.Contain("HALCYON__GRIDPAGES__TOKEN: ${HALCYON_PAGES_TOKEN:-halcyon-test-pages-token}"), "the token comes from the environment");
            Assert.That(service, Does.Contain("HALCYON__GRIDPAGES__ALLOW_TEST_TOKEN: ${HALCYON_ALLOW_TEST_TOKENS:-false}"), "strict by default");
            Assert.That(service, Does.Contain("HALCYON__GRIDPAGES__BEHIND_TLS_PROXY: \"true\""));
            Assert.That(service, Does.Contain("HALCYON__GRIDPAGES__PUBLIC_URL: http://${HALCYON_PUBLIC_HOST:-127.0.0.1}:8009"), "from the one public host setting");
            Assert.That(service, Does.Contain("HALCYON__GRIDPAGES__CORE_CONNECTION_STRING: Server=mysql;"), "the connection string comes from the environment");
            Assert.That(service, Does.Contain("HALCYON__METRICS__OTLP_ENDPOINT: ${HALCYON_METRICS_ENDPOINT-http://prometheus:9090/api/v1/otlp}"), "pushes its metrics like the others");
            Assert.That(service, Does.Contain("./config/" + name + "/" + name + ".toml:/config/" + name + ".toml:ro"));
            Assert.That(service, Does.Contain("./config/" + name + "/pages:/config/pages:ro"), "the content folder is a read-only mount");
            Assert.That(service, Does.Contain("interval: 5s"));
            Assert.That(service, Does.Contain("stop_grace_period: 30s"));
            Assert.That(service, Does.Contain("db-init-core:").And.Contain("service_completed_successfully"));
            Assert.That(File.Exists(Path.Combine(Root(), "deploy", "compose", "config", name, name + ".toml")), Is.True);
            Assert.That(Directory.Exists(Path.Combine(Root(), "deploy", "compose", "config", name, "pages")), Is.True);

            // Nothing waits for it, and the one port is published (viewers' browsers fetch the pages).
            Assert.That(ComposeBlock(compose, "region-a"), Does.Not.Contain(name + ":"));
            Assert.That(ComposeBlock(compose, "region-b"), Does.Not.Contain(name + ":"));
            Assert.That(ComposeBlock(compose, "net"), Does.Contain("${HALCYON_PAGES_PORT:-8009}:8009"));

            // The developer grid.
            string dev = Read("deploy", "compose", "compose.dev.yaml");
            string devService = ComposeBlock(dev, name);
            Assert.That(devService, Does.Contain("/app/" + assembly + ".dll"));
            Assert.That(devService, Does.Contain("artifacts/bin/" + assembly + "/debug"));
            Assert.That(devService, Does.Contain("http://127.0.0.1:" + port + "/health/ready"));
            Assert.That(devService, Does.Contain("action: restart"));
            Assert.That(dev, Does.Contain("grid pages " + port), "the header of compose.dev.yaml lists the ports");

            // The editor, the developer-grid tool and the container tests.
            Assert.That(Read(".vscode", "launch.json"), Does.Contain("Dev grid: Grid Pages (host)").And.Contain("grid:stage:" + name));
            Assert.That(Read(".vscode", "tasks.json"), Does.Contain("\"grid:stage:" + name + "\"").And.Contain("\"grid:container:" + name + "\""));
            Assert.That(Read("tools", "Halcyon.DevGrid", "Program.cs"), Does.Contain(name));
            Assert.That(Read("tests", "Halcyon.ContainerTests", "ComposeGridTests.cs"), Does.Contain("\"" + name + "\""));
            Assert.That(Read("tests", "Halcyon.ContainerTests", "DeveloperGridTests.cs"), Does.Contain("\"" + name + "\""));
        }

        [Test]
        public void TheUserServerAndTheSimulatorsAreToldWherethePagesAreFromTheOnePublicHostSetting()
        {
            string compose = Read("deploy", "compose", "compose.yaml");
            string url = "HALCYON__GRIDPAGES__PUBLIC_URL: http://${HALCYON_PUBLIC_HOST:-127.0.0.1}:8009";

            Assert.That(ComposeBlock(compose, "userserver"), Does.Contain(url), "get_grid_info is the user server's");
            Assert.That(Regex.Match(compose, "x-simulator-environment: &simulator-environment[\\s\\S]*?\\nservices:").Value, Does.Contain(url), "SimulatorFeatures is each region's, through the shared simulator environment");
        }

        [Test]
        public void TheComposeTestTokenPassesTheStrictCheckSoTheGridStartsWithTheWaiverOff()
        {
            string compose = Read("deploy", "compose", "compose.yaml");
            string token = Regex.Match(ComposeBlock(compose, "gridpages"), "PAGES_TOKEN:-([^}]+)\\}").Groups[1].Value;

            Assert.That(token, Is.Not.Empty);
            Assert.That(new GridPagesSettings { Token = token, AllowTestToken = false }.Problems(), Is.Empty);
        }

        [Test]
        public void TheComposeFilesListTheServicesOfTheGridAndTheirHealthAddresses()
        {
            string toml = Read("deploy", "compose", "config", "gridpages", "gridpages.toml");
            GridPagesSettings settings = GridPagesSettings.FromConfig(Halcyon.Configuration.TomlConfigSource.Parse(toml, "gridpages.toml"));

            Assert.That(settings.StatusServiceProblems, Is.Empty);
            Assert.That(settings.StatusServices.Select(s => s.Name), Is.EqualTo(new[] { "user", "grid", "messaging", "inventory", "aperture", "offline-messages", "region-a", "region-b", "region-lab-01", "region-lab-02", "region-lab-03", "region-lab-04", "region-lab-05", "region-lab-06", "region-lab-09", "region-lab-0a", "region-lab-0b", "region-lab-0c", "region-lab-0d", "region-lab-07", "region-lab-08" }), "the services of the grid: the map lab's regions are regions of the grid (handoff brief 107)");
            Assert.That(settings.StatusServices.All(s => s.HealthUrl.EndsWith("/health/ready", StringComparison.Ordinal)), Is.True);
            Assert.That(settings.ContentDir, Is.EqualTo("/config/pages"));
        }

        [Test]
        public void TheMetricsServiceNameIsHalcyonGridpages()
        {
            Assert.That(GridPagesService.Definition.MetricsServiceName, Is.EqualTo("halcyon-gridpages"));
        }
    }
}

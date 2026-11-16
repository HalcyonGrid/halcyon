using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;

namespace Halcyon.DevGrid.Tests
{
    [TestFixture]
    public class RunDirectoryTests
    {
        private string m_root;

        [SetUp]
        public void SetUp()
        {
            m_root = Path.Combine(Path.GetTempPath(), "hc-devgrid-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_root);
        }

        [TearDown]
        public void TearDown()
        {
            Directory.Delete(m_root, true);
        }

        [Test]
        public void ContainerPathsBecomeRunDirectoryPaths()
        {
            string run = Path.Combine(m_root, "run", "region-a");

            Assert.That(RunDirectory.Translate("/config", run), Is.EqualTo(Path.Combine(run, "config")));
            Assert.That(RunDirectory.Translate("/data", run), Is.EqualTo(Path.Combine(run, "var")));
            Assert.That(RunDirectory.Translate("-config_master=/work/Halcyon.sample.toml", run), Is.EqualTo("-config_master=" + run + "/Halcyon.sample.toml"));
            Assert.That(RunDirectory.Translate("/config/startup_commands.txt", run), Is.EqualTo(Path.Combine(run, "config") + "/startup_commands.txt"));
        }

        [Test]
        public void ValuesThatOnlyContainSuchWordsAreLeftAlone()
        {
            string run = Path.Combine(m_root, "run", "region-a");
            const string connection = "Server=127.0.0.1;Port=3306;Database=halcyon;User ID=halcyon;Password=/data-is-not-a-path;";

            Assert.That(RunDirectory.Translate(connection, run), Is.EqualTo(connection));
            Assert.That(RunDirectory.Translate("http://127.0.0.1:9000/health/ready", run), Is.EqualTo("http://127.0.0.1:9000/health/ready"));
            Assert.That(RunDirectory.Translate("/app/Halcyon.dll", run), Is.EqualTo("/app/Halcyon.dll"));
            Assert.That(RunDirectory.Translate(null, run), Is.Null);
        }

        [Test]
        public void ComposeJsonIsReadIntoServices()
        {
            const string json = @"{ ""services"": { ""region-a"": {
                ""entrypoint"": [""dotnet"", ""/app/Halcyon.dll""],
                ""command"": [""-background=true""],
                ""environment"": { ""A"": ""1"", ""B"": null },
                ""volumes"": [
                    { ""type"": ""bind"", ""source"": ""/h/c.toml"", ""target"": ""/config/c.toml"", ""read_only"": true },
                    { ""type"": ""volume"", ""source"": ""named"", ""target"": ""/other"" } ] } } }";

            ServiceDefinition service = ComposeModel.Parse(json)["region-a"];

            Assert.That(service.Entrypoint, Is.EqualTo(new[] { "dotnet", "/app/Halcyon.dll" }));
            Assert.That(service.Command, Is.EqualTo(new[] { "-background=true" }));
            Assert.That(service.Environment["A"], Is.EqualTo("1"));
            Assert.That(service.Environment["B"], Is.EqualTo(string.Empty));
            Assert.That(service.Mounts, Has.Count.EqualTo(1), "Only bind mounts are the host's to reproduce.");
            Assert.That(service.Mounts[0].ReadOnly, Is.True);
        }

        [Test]
        public void TheRunDirectoryHoldsTheSameConfigurationAsTheContainer()
        {
            string repository = Path.Combine(m_root, "repo");
            Directory.CreateDirectory(Path.Combine(repository, "InWorldz", "Halcyon"));
            File.WriteAllText(Path.Combine(repository, "InWorldz", "Halcyon", "Halcyon.csproj"), "<Project/>");
            string toml = Path.Combine(repository, "config.toml");
            File.WriteAllText(toml, "a = 1");
            string regions = Path.Combine(repository, "regions");
            Directory.CreateDirectory(regions);
            File.WriteAllText(Path.Combine(regions, "region-a.toml"), "[Region]");
            string assets = Path.Combine(repository, "bin", "assets");
            Directory.CreateDirectory(assets);
            File.WriteAllText(Path.Combine(assets, "one.xml"), "x");
            string sample = Path.Combine(repository, "bin", "Halcyon.sample.toml");
            File.WriteAllText(sample, "sample");

            ServiceDefinition service = new ServiceDefinition { Name = "region-a" };
            service.Entrypoint.AddRange(new[] { "dotnet", "/app/Halcyon.dll" });
            service.Command.AddRange(new[] { "-background=true", "-config_master=/work/Halcyon.sample.toml" });
            service.Environment["HALCYON_CONFIG_DIR"] = "/config";
            service.Environment["HALCYON_DATA_DIR"] = "/data";
            service.Environment["DOTNET_EnableDiagnostics"] = "0";
            service.Environment["TERM"] = "dumb";
            service.Environment["HALCYON__STARTUP__CORE_CONNECTION_STRING"] = "Server=127.0.0.1;Port=3306;";
            service.Mounts.Add(new Mount { Source = toml, Target = "/config/Halcyon.toml", ReadOnly = true });
            service.Mounts.Add(new Mount { Source = regions, Target = "/config/Regions", ReadOnly = true });
            service.Mounts.Add(new Mount { Source = assets, Target = "/work/assets", ReadOnly = true });
            service.Mounts.Add(new Mount { Source = sample, Target = "/work/Halcyon.sample.toml", ReadOnly = true });
            service.Mounts.Add(new Mount { Source = Path.Combine(repository, "artifacts", "bin", "Halcyon", "debug"), Target = "/app", ReadOnly = true });

            string runRoot = Path.Combine(repository, "run");
            RunPlan plan = RunDirectory.Generate(service, runRoot, repository);

            string run = Path.Combine(runRoot, "region-a");
            Assert.That(plan.RunDirectory, Is.EqualTo(run));
            Assert.That(File.ReadAllText(Path.Combine(run, "config", "Halcyon.toml")), Is.EqualTo("a = 1"));
            Assert.That(File.ReadAllText(Path.Combine(run, "config", "Regions", "region-a.toml")), Is.EqualTo("[Region]"));
            Assert.That(File.ReadAllText(Path.Combine(run, "assets", "one.xml")), Is.EqualTo("x"), "Run-time data is visible where the process looks for it.");
            Assert.That(File.ReadAllText(Path.Combine(run, "Halcyon.sample.toml")), Is.EqualTo("sample"));
            Assert.That(Directory.Exists(Path.Combine(run, "var")), Is.True);
            Assert.That(plan.ProjectPath, Is.EqualTo(Path.Combine(repository, "InWorldz", "Halcyon", "Halcyon.csproj")));

            Assert.That(plan.Environment["HALCYON_CONFIG_DIR"], Is.EqualTo(Path.Combine(run, "config")));
            Assert.That(plan.Environment["HALCYON_DATA_DIR"], Is.EqualTo(Path.Combine(run, "var")));
            Assert.That(plan.Environment["HALCYON__STARTUP__CORE_CONNECTION_STRING"], Is.EqualTo("Server=127.0.0.1;Port=3306;"));
            Assert.That(plan.Environment.ContainsKey("DOTNET_EnableDiagnostics"), Is.False, "A debugger needs diagnostics.");
            Assert.That(plan.Environment.ContainsKey("TERM"), Is.False);
            Assert.That(plan.Arguments, Is.EqualTo(new[] { "-background=true", "-config_master=" + run + "/Halcyon.sample.toml" }));
            Assert.That(File.ReadAllText(Path.Combine(run, ".env")), Does.Contain("HALCYON_DATA_DIR=" + Path.Combine(run, "var")));

            // Generating again replaces the configuration (an edit to a compose file's config shows up) and keeps the state.
            File.WriteAllText(Path.Combine(run, "var", "state.txt"), "kept");
            File.WriteAllText(toml, "a = 2");
            RunDirectory.Generate(service, runRoot, repository);
            Assert.That(File.ReadAllText(Path.Combine(run, "config", "Halcyon.toml")), Is.EqualTo("a = 2"));
            Assert.That(File.ReadAllText(Path.Combine(run, "var", "state.txt")), Is.EqualTo("kept"));
        }

        [Test]
        public void AMountThatDoesNotExistIsReportedNotIgnored()
        {
            ServiceDefinition service = new ServiceDefinition { Name = "gridserver" };
            service.Mounts.Add(new Mount { Source = Path.Combine(m_root, "missing.xml"), Target = "/config/GridServer_Config.xml" });

            Assert.Throws<FileNotFoundException>(() => RunDirectory.Generate(service, Path.Combine(m_root, "run"), m_root));
        }
    }
}

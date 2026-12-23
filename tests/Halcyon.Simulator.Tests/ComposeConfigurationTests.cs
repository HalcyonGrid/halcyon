using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Halcyon;
using Halcyon.Configuration;
using Halcyon.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// The Compose grid's simulator reads <c>bin/Halcyon.sample.toml</c> as the master file (the image carries it as
    /// <c>/app/Halcyon.sample.toml</c>) under <c>deploy/compose/config/simulator/Halcyon.toml</c>, so that everything the second does
    /// not name has its documented default. A live example address in the sample is therefore a setting of the grid: the regions
    /// announce it to viewers, which then ask a host that is not there.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ComposeConfigurationTests
    {
        /// <summary>Text only an example carries: the address the sample used for its machine, and the placeholders of its connection strings.</summary>
        private static readonly string[] ExampleMarkers =
        {
            "192.168.147.100",
            "Data Source=SERVER",
            "Database=DATABASE",
            "User ID=USERNAME",
        };

        private string _directory;
        private string _previousDirectory;

        [SetUp]
        public void SetUp()
        {
            _previousDirectory = Environment.CurrentDirectory;
            _directory = Path.Combine(Path.GetTempPath(), "halcyon-compose-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Environment.CurrentDirectory = _directory;
        }

        [TearDown]
        public void TearDown()
        {
            Environment.CurrentDirectory = _previousDirectory;
            Directory.Delete(_directory, true);
        }

        /// <summary>The configuration the image's simulator starts with, without the environment variables compose.yaml sets: the sample as the master file, then the mounted Halcyon.toml.</summary>
        private static HalcyonConfigSource ComposeEffectiveConfiguration()
        {
            string root = Metrics.MetricsCatalog.RepositoryRoot();
            File.Copy(Path.Combine(root, "bin", "Halcyon.sample.toml"), "Halcyon.sample.toml");
            File.Copy(Path.Combine(root, "deploy", "compose", "config", "simulator", "Halcyon.toml"), "Halcyon.toml");

            return new ConfigurationLoader().LoadConfigSettings(Application.CreateArgumentSource(new[] { "--config_master=Halcyon.sample.toml" }), out ConfigSettings _, out NetworkServersInfo _);
        }

        [Test]
        public void NoSettingOfTheComposeGridHoldsAnExampleAddress()
        {
            HalcyonConfigSource config = ComposeEffectiveConfiguration();

            List<string> examples = new List<string>();
            foreach (IConfig section in config.Source.Configs)
            {
                foreach (string key in section.GetKeys())
                {
                    string value = section.GetString(key, string.Empty);
                    foreach (string marker in ExampleMarkers)
                    {
                        if (value.Contains(marker, StringComparison.OrdinalIgnoreCase))
                            examples.Add("[" + section.Name + "] " + key + " holds the example \"" + marker + "\"");
                    }
                }
            }

            Assert.That(examples, Is.Empty, "the sample's examples are comments, so that the sample as a master file gives the documented defaults");
        }
    }
}

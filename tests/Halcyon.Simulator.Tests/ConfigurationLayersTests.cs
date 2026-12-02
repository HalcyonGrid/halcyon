using System;
using System.IO;
using System.Linq;
using log4net;
using log4net.Appender;
using log4net.Config;
using log4net.Core;
using NUnit.Framework;
using Halcyon;
using Halcyon.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// The layers of ADR 0016 decision 4, through the real loader: defaults, the master file, config/*.toml,
    /// Halcyon.toml, the environment, the command line, each overriding the one before; and the one-release fallback
    /// to the INI files it replaces.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ConfigurationLayersTests
    {
        private const string Variable = "HALCYON__STARTUP__LAYER_TEST_KEY";

        private string _directory;
        private string _previousDirectory;
        private MemoryAppender _log;

        [SetUp]
        public void SetUp()
        {
            _previousDirectory = Environment.CurrentDirectory;
            _directory = Path.Combine(Path.GetTempPath(), "halcyon-layers-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Environment.CurrentDirectory = _directory;

            _log = new MemoryAppender();
            BasicConfigurator.Configure(LogManager.GetRepository(typeof(ConfigurationLoader).Assembly), _log);
        }

        [TearDown]
        public void TearDown()
        {
            Environment.SetEnvironmentVariable(Variable, null);
            Environment.SetEnvironmentVariable("HALCYON__NETWORK__HTTP_LISTENER_PORT", null);
            LogManager.GetRepository(typeof(ConfigurationLoader).Assembly).ResetConfiguration();
            Environment.CurrentDirectory = _previousDirectory;
            Directory.Delete(_directory, true);
        }

        private static HalcyonConfigSource Load(params string[] args)
        {
            return new ConfigurationLoader().LoadConfigSettings(Application.CreateArgumentSource(args), out ConfigSettings _, out NetworkServersInfo _);
        }

        private static string Key(HalcyonConfigSource config)
        {
            return config.Source.Configs["Startup"].GetString("layer_test_key", "unset");
        }

        /// <summary>What the configuration loader logged (the [CONFIG] lines), at that level or above.</summary>
        private string[] Messages(Level atLeast)
        {
            return _log.GetEvents().Where(e => e.Level >= atLeast && e.RenderedMessage.StartsWith("[CONFIG]")).Select(e => e.RenderedMessage).ToArray();
        }

        [Test]
        public void HalcyonTomlIsReadWithTypedValues()
        {
            File.WriteAllText("Halcyon.toml", "[Startup]\nlayer_test_key = \"main\"\n\n[Network]\nhttp_listener_port = 9123\n");

            HalcyonConfigSource config = new ConfigurationLoader().LoadConfigSettings(Application.CreateArgumentSource(new string[0]), out ConfigSettings settings, out NetworkServersInfo network);

            Assert.That(Key(config), Is.EqualTo("main"));
            Assert.That(network.HttpListenerPort, Is.EqualTo(9123u));
            Assert.That(Messages(Level.Warn), Is.Empty, "no deprecation warning for a TOML file");
        }

        [Test]
        public void EachLayerOverridesTheOneBelowIt()
        {
            File.WriteAllText("master.toml", "[Startup]\nlayer_test_key = \"master\"\nonly_in_master = \"m\"\n");
            Directory.CreateDirectory("config");
            File.WriteAllText(Path.Combine("config", "a.toml"), "[Startup]\nlayer_test_key = \"dropin a\"\nonly_in_dropin = \"d\"\n");
            File.WriteAllText(Path.Combine("config", "b.toml"), "[Startup]\nlayer_test_key = \"dropin b\"\n");

            File.WriteAllText("Halcyon.toml", "[Startup]\nonly_in_main = \"x\"\n");
            HalcyonConfigSource config = Load("--config_master=master.toml");
            Assert.That(Key(config), Is.EqualTo("dropin b"), "drop-ins in name order override the master");
            Assert.That(config.Source.Configs["Startup"].GetString("only_in_master"), Is.EqualTo("m"));
            Assert.That(config.Source.Configs["Startup"].GetString("only_in_dropin"), Is.EqualTo("d"));

            File.WriteAllText("Halcyon.toml", "[Startup]\nlayer_test_key = \"main\"\n");
            Assert.That(Key(Load("--config_master=master.toml")), Is.EqualTo("main"), "Halcyon.toml overrides the drop-ins");

            Environment.SetEnvironmentVariable(Variable, "environment");
            Assert.That(Key(Load("--config_master=master.toml")), Is.EqualTo("environment"), "the environment overrides the files");

            Assert.That(Key(Load("--config_master=master.toml", "--layer_test_key=never")), Is.EqualTo("environment"),
                "a switch that is not registered is not configuration");
        }

        [Test]
        public void TheEnvironmentSetsTypedSettingsToo()
        {
            File.WriteAllText("Halcyon.toml", "[Network]\nhttp_listener_port = 9000\n");
            Environment.SetEnvironmentVariable("HALCYON__NETWORK__HTTP_LISTENER_PORT", "9700");

            new ConfigurationLoader().LoadConfigSettings(Application.CreateArgumentSource(new string[0]), out ConfigSettings _, out NetworkServersInfo network);

            Assert.That(network.HttpListenerPort, Is.EqualTo(9700u));
            Assert.That(Messages(Level.Info), Has.Some.Contain("Layer: environment variable HALCYON__NETWORK__HTTP_LISTENER_PORT"));
            Assert.That(Messages(Level.Info), Has.None.Contain("9700"), "the log names a variable, never its value");
        }

        [Test]
        public void TheMetricsReceiversTokenComesFromTheEnvironmentAndAnEmptyOneInTheFileIsNotRefused()
        {
            // A token in a file stops start-up (the loader exits the process, as for an unreadable file; MetricsSettings.FileProblem, tested
            // in the framework's tests, is what decides). What is accepted is the environment, with the sample's empty value in the file.
            File.WriteAllText("Halcyon.toml", "[Metrics]\notlp_endpoint = \"http://collector:4318\"\notlp_headers = \"\"\n");
            Environment.SetEnvironmentVariable("HALCYON__METRICS__OTLP_HEADERS", "authorization=Bearer from-the-environment");
            try
            {
                HalcyonConfigSource config = Load();

                Assert.That(config.Source.Configs["Metrics"].GetString("otlp_headers"), Is.EqualTo("authorization=Bearer from-the-environment"));
                Assert.That(Messages(Level.Info), Has.None.Contain("from-the-environment"), "the log names a variable, never its value");
            }
            finally
            {
                Environment.SetEnvironmentVariable("HALCYON__METRICS__OTLP_HEADERS", null);
            }
        }

        [Test]
        public void TheCommandLineOverridesTheEnvironment()
        {
            File.WriteAllText("Halcyon.toml", "[Startup]\nPIDFile = \"from-the-file\"\n");
            Environment.SetEnvironmentVariable("HALCYON__STARTUP__PIDFILE", "from-the-environment");
            try
            {
                HalcyonConfigSource config = Load("--pidfile=from-the-command-line");
                Assert.That(config.Source.Configs["Startup"].GetString("pidfile"), Is.EqualTo("from-the-command-line"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("HALCYON__STARTUP__PIDFILE", null);
            }
        }

        [TestCase("--config=Other.toml")]
        [TestCase("-config Other.toml")]
        [TestCase("--config_file=Other.toml")]
        [TestCase("--inifile=Other.toml")]
        public void TheMainFileCanBeNamedOnTheCommandLine(string commandLine)
        {
            File.WriteAllText("Halcyon.toml", "[Startup]\nlayer_test_key = \"default file\"\n");
            File.WriteAllText("Other.toml", "[Startup]\nlayer_test_key = \"other file\"\n");

            Assert.That(Key(Load(commandLine.Split(' '))), Is.EqualTo("other file"));
        }

        [Test]
        public void TheOldSwitchNamesGetOneInformationLineNotAWarning()
        {
            File.WriteAllText("Halcyon.toml", "[Startup]\n");
            File.WriteAllText("Region.toml", "[Startup]\nlayer_test_key = \"region\"\n");

            Load("--inifile=Region.toml");

            Assert.That(Messages(Level.Info), Has.Some.Contain("-inifile is the old name of -config_file"));
            Assert.That(Messages(Level.Warn), Is.Empty);
        }

        [Test]
        public void ALegacyHalcyonIniIsReadWithAWarningThatNamesTheConverter()
        {
            File.WriteAllText("Halcyon.ini", "[Startup]\n    layer_test_key = \"old\"   ; a trailing comment\n");

            HalcyonConfigSource config = Load();

            Assert.That(Key(config), Is.EqualTo("old"));
            Assert.That(Messages(Level.Warn), Has.Some.Contain("old INI format").And.Contain("--convert-config"));
            Assert.That(Messages(Level.Warn), Has.Some.Contain("until Halcyon 11.0"), "ADR 0047 point 7: the promise is until 11.0, not one release");
            Assert.That(Messages(Level.Warn), Has.None.Contain("this release only"));
            Assert.That(ApplicationBase.iniFilePath, Does.EndWith("Halcyon.toml"), "the console's save writes the new form");
        }

        [Test]
        public void ATomlFileWinsOverAnIniOfTheSameName()
        {
            File.WriteAllText("Halcyon.ini", "[Startup]\nlayer_test_key = \"old\"\n");
            File.WriteAllText("Halcyon.toml", "[Startup]\nlayer_test_key = \"new\"\n");

            Assert.That(Key(Load()), Is.EqualTo("new"));
            Assert.That(Messages(Level.Warn), Is.Empty);
        }

        [Test]
        public void ADropInIniIsReadUnlessItsConvertedFileIsThere()
        {
            File.WriteAllText("Halcyon.toml", "[Startup]\n");
            Directory.CreateDirectory("config");
            File.WriteAllText(Path.Combine("config", "old.ini"), "[Startup]\nlayer_test_key = \"from ini\"\nother = \"from ini\"\n");

            Assert.That(Key(Load()), Is.EqualTo("from ini"));

            File.WriteAllText(Path.Combine("config", "old.toml"), "[Startup]\nlayer_test_key = \"from toml\"\n");
            HalcyonConfigSource config = Load();
            Assert.That(Key(config), Is.EqualTo("from toml"));
            Assert.That(config.Source.Configs["Startup"].GetString("other", "absent"), Is.EqualTo("absent"), "the .ini beside a .toml is not read");
        }

        [Test]
        public void SectionAndKeyNamesIgnoreCase()
        {
            File.WriteAllText("Halcyon.toml", "[startup]\nLAYER_TEST_KEY = \"found\"\n");

            Assert.That(Key(Load()), Is.EqualTo("found"));
        }
    }
}

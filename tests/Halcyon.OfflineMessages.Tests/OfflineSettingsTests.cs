using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Text.RegularExpressions;
using Halcyon.Configuration;
using Halcyon.ServiceHost;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.OfflineMessages.Tests
{
    /// <summary>The <c>[OfflineMessages]</c> section (brief 37 decision 12): defaults, every problem named, and a sample that tells the truth.</summary>
    [TestFixture]
    public class OfflineSettingsTests
    {
        private static ConfigSource From(string section, params (string Key, string Value)[] values)
        {
            ConfigSource source = new ConfigSource();
            IConfig config = source.AddConfig(section);
            foreach ((string key, string value) in values)
                config.Set(key, value);
            return source;
        }

        [Test]
        public void EveryKeyHasADefaultButTheTokenAndTheConnectionString()
        {
            OfflineSettings settings = OfflineSettings.FromConfig(new ConfigSource());

            Assert.That(settings.Section, Is.EqualTo("OfflineMessages"));
            Assert.That(settings.Port, Is.EqualTo(8008));
            Assert.That(settings.ListenAddress, Is.EqualTo("*"));
            Assert.That(settings.ShutdownDrain, Is.EqualTo(TimeSpan.Zero));
            Assert.That(settings.Token, Is.Empty);
            Assert.That(settings.CoreConnectionString, Is.Empty);
        }

        [Test]
        public void TheTokenAndTheConnectionStringAreRequiredAndEachProblemNamesItsSettingAndItsEnvironmentVariable()
        {
            string[] problems = new OfflineSettings().Problems().ToArray();

            Assert.That(problems, Has.Length.EqualTo(2));
            Assert.That(problems.Single(p => p.Contains("token")), Does.Contain("HALCYON__OFFLINEMESSAGES__TOKEN"));
            Assert.That(problems.Single(p => p.Contains("core_connection_string")), Does.Contain("HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING"));
        }

        [Test]
        public void AGoodConfigurationHasNoProblemsAndTheValuesAreRead()
        {
            OfflineSettings settings = OfflineSettings.FromConfig(From("OfflineMessages",
                ("token", "a-long-enough-token-1234"),
                ("core_connection_string", "Server=db;Database=halcyon;"),
                ("port", "18008"),
                ("listen_address", "127.0.0.1"),
                ("shutdown_drain_seconds", "9")));

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.Token, Is.EqualTo("a-long-enough-token-1234"));
            Assert.That(settings.CoreConnectionString, Is.EqualTo("Server=db;Database=halcyon;"));
            Assert.That(settings.Port, Is.EqualTo(18008));
            Assert.That(settings.ListenAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(settings.ShutdownDrain, Is.EqualTo(TimeSpan.FromSeconds(9)));
        }

        [TestCase("port")]
        [TestCase("shutdown_drain_seconds")]
        public void AMistypedNumberIsAProblemNotADefault(string key)
        {
            OfflineSettings settings = OfflineSettings.FromConfig(From("OfflineMessages",
                ("token", "a-long-enough-token-1234"), ("core_connection_string", "Server=db;"), (key, "abc")));

            Assert.That(settings.Problems().Single(), Does.Contain("[OfflineMessages] " + key).And.Contain("whole number"));
        }

        [Test]
        public void TheConnectionStringIsNeverInAProblemSentence()
        {
            OfflineSettings settings = new OfflineSettings { Token = "short", CoreConnectionString = "Server=db;Password=hunter2-hunter2;" };

            Assert.That(string.Join("\n", settings.Problems()), Does.Not.Contain("hunter2"));
        }

        [Test]
        public void TheSampleConfigurationShowsEveryDefaultAndItsCommentedDefaultsAreTheRealOnes()
        {
            string path = Path.Combine(FindRepositoryRoot(), "bin", "offlinemessages.sample.toml");
            Assert.That(File.Exists(path), Is.True, path);

            // The sample is a valid file as it stands (its secrets are empty strings, which the service refuses at start-up) ...
            ConfigSource asShipped = ConfigFiles.Open(path);
            Assert.That(asShipped.Configs["OfflineMessages"], Is.Not.Null, "the sample has the [OfflineMessages] section");
            Assert.That(OfflineSettings.FromConfig(asShipped).Problems().Count(), Is.EqualTo(2), "the token and the connection string are the two things an operator must fill in");
            Assert.That(asShipped.Configs["OfflineMessages"].Get("token"), Is.Null.Or.Empty, "a token is a secret: the sample has none, and a file that has one is refused at start-up");

            // ... and every commented-out `#key = value` line is the default the code has: uncomment them all and nothing changes.
            string uncommented = string.Join("\n", File.ReadAllLines(path).Select(line => Regex.Replace(line, @"^(\s*)#(\w+ = )", "$1$2")));
            string temporary = Path.Combine(Path.GetTempPath(), "offlinemessages-sample-" + Guid.NewGuid().ToString("N") + ".toml");
            File.WriteAllText(temporary, uncommented);
            try
            {
                OfflineSettings defaults = new OfflineSettings();
                OfflineSettings shown = OfflineSettings.FromConfig(ConfigFiles.Open(temporary));

                Assert.That(shown.Port, Is.EqualTo(defaults.Port));
                Assert.That(shown.ListenAddress, Is.EqualTo(defaults.ListenAddress));
                Assert.That(shown.ShutdownDrain, Is.EqualTo(defaults.ShutdownDrain));
                Assert.That(shown.AllowTestToken, Is.EqualTo(defaults.AllowTestToken));
                Assert.That(shown.BehindTlsProxy, Is.EqualTo(defaults.BehindTlsProxy));
                Assert.That(shown.ShutdownTimeout, Is.EqualTo(defaults.ShutdownTimeout));
                Assert.That(shown.HostedServiceStopTimeout, Is.EqualTo(defaults.HostedServiceStopTimeout));
                Assert.That(shown.MaxRequestHeaderBytes, Is.EqualTo(defaults.MaxRequestHeaderBytes));
                Assert.That(shown.RequestHeaderTimeout, Is.EqualTo(defaults.RequestHeaderTimeout));
                Assert.That(shown.RequestTimeout, Is.EqualTo(defaults.RequestTimeout));
                Assert.That(shown.KeepAliveTimeout, Is.EqualTo(defaults.KeepAliveTimeout));
                Assert.That(shown.MaxConcurrentConnections, Is.EqualTo(defaults.MaxConcurrentConnections));
            }
            finally
            {
                File.Delete(temporary);
            }
        }

        // The connection string holds the database password: a secret like the token (owner decision, brief 37 stage 2).

        private static string Toml(string body)
        {
            string path = Path.Combine(Path.GetTempPath(), "offlinemessages-settings-" + Guid.NewGuid().ToString("N") + ".toml");
            File.WriteAllText(path, body);
            return path;
        }

        [Test]
        public void TheConnectionStringIsASecretTheDefinitionListsSoTheSettingsFileMayNotHoldIt()
        {
            Assert.That(OfflineService.Definition.SecretKeys, Does.Contain("core_connection_string"));
        }

        [Test]
        public void AConnectionStringInTheSettingsFileStopsStartUpNamingTheKeyAndNeverTheValue()
        {
            string file = Toml("[OfflineMessages]\ncore_connection_string = \"Server=db;Database=halcyon;Password=hunter2-hunter2;\"\n");
            try
            {
                using (LogCapture log = new LogCapture())
                {
                    ConfigSource loaded = ServiceConfiguration.Load(new[] { "-config=" + file }, OfflineSettings.SectionName, OfflineService.Definition.CommandLineKeys,
                        "offlinemessages.toml", "OFFLINE MESSAGES", new Hashtable(), OfflineService.Definition.SecretKeys);

                    Assert.That(loaded, Is.Null, "the file is refused, as a token in it is");
                    string fatal = log.Lines(Level.Fatal).Single();
                    Assert.That(fatal, Does.Contain("core_connection_string").And.Contain("HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING").And.Contain("core_connection_string_file"));
                    Assert.That(log.Text(), Does.Not.Contain("hunter2"));
                }
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public void AnEmptyConnectionStringInTheFileIsNotASecretAndTheEnvironmentMayStillSetIt()
        {
            string file = Toml("[OfflineMessages]\ncore_connection_string = \"\"\n");
            try
            {
                Hashtable environment = new Hashtable { { "HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING", "Server=env-db;" } };
                ConfigSource loaded = ServiceConfiguration.Load(new[] { "-config=" + file }, OfflineSettings.SectionName, OfflineService.Definition.CommandLineKeys,
                    "offlinemessages.toml", "OFFLINE MESSAGES", environment, OfflineService.Definition.SecretKeys);

                Assert.That(loaded, Is.Not.Null);
                Assert.That(OfflineSettings.FromConfig(loaded).CoreConnectionString, Is.EqualTo("Server=env-db;"));
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public void TheConnectionStringMayComeFromAFileANamedKeyPointsAtAndItsTrailingNewlineIsStripped()
        {
            string secret = Toml("Server=file-db;Database=halcyon;Password=from-a-file;\r\n");
            try
            {
                OfflineSettings settings = OfflineSettings.FromConfig(From("OfflineMessages",
                    ("token", "a-long-enough-token-1234"), ("core_connection_string_file", secret)));

                Assert.That(settings.Problems(), Is.Empty);
                Assert.That(settings.CoreConnectionString, Is.EqualTo("Server=file-db;Database=halcyon;Password=from-a-file;"));
            }
            finally
            {
                File.Delete(secret);
            }
        }

        [Test]
        public void TheConnectionStringAndItsFileBothSetIsAProblemAnEmptyFileIsAProblemAndNeitherNamesTheValue()
        {
            string secret = Toml("Server=file-db;Password=from-a-file;");
            string empty = Toml("\n");
            try
            {
                OfflineSettings both = OfflineSettings.FromConfig(From("OfflineMessages", ("token", "a-long-enough-token-1234"),
                    ("core_connection_string", "Server=db;Password=in-the-environment;"), ("core_connection_string_file", secret)));
                Assert.That(both.Problems().Single(), Does.Contain("core_connection_string and core_connection_string_file are both set"));
                Assert.That(string.Join("\n", both.Problems()), Does.Not.Contain("in-the-environment").And.Not.Contain("from-a-file"));

                OfflineSettings blank = OfflineSettings.FromConfig(From("OfflineMessages", ("token", "a-long-enough-token-1234"), ("core_connection_string_file", empty)));
                Assert.That(blank.Problems().First(), Does.Contain("core_connection_string_file").And.Contain("is empty"));
            }
            finally
            {
                File.Delete(secret);
                File.Delete(empty);
            }
        }

        [Test]
        public void TheSampleDoesNotShipAConnectionStringAndSaysWhereItGoes()
        {
            string sample = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "bin", "offlinemessages.sample.toml"));

            Assert.That(Regex.IsMatch(sample, @"^\s*core_connection_string\s*=", RegexOptions.Multiline), Is.False, "a line that sets it is refused by the service");
            Assert.That(sample, Does.Contain("HALCYON__OFFLINEMESSAGES__CORE_CONNECTION_STRING").And.Contain("core_connection_string_file"));
        }

        private static string FindRepositoryRoot()
        {
            DirectoryInfo directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Halcyon.slnx")))
                directory = directory.Parent;
            Assert.That(directory, Is.Not.Null, "Halcyon.slnx not found above " + AppContext.BaseDirectory);
            return directory.FullName;
        }
    }
}

using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Halcyon.Configuration;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// The configuration layers and the exit codes of <c>Main</c> (brief 37 stage 1 item 1c): the file, then the environment over
    /// it, then the command line over that; no file means the environment only, with one warning; each problem is fatal; the log
    /// names an environment variable and never its value.
    /// </summary>
    [TestFixture]
    public class ConfigurationTests
    {
        private string m_directory;

        [SetUp]
        public void MakeADirectory()
        {
            m_directory = Path.Combine(Path.GetTempPath(), "halcyon-servicehost-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(m_directory);
        }

        [TearDown]
        public void RemoveIt()
        {
            Directory.Delete(m_directory, true);
        }

        private string WriteFile(string text)
        {
            string path = Path.Combine(m_directory, "testservice.toml");
            File.WriteAllText(path, text);
            return path;
        }

        private static TestSettings Read(ConfigSource config)
        {
            TestSettings settings = new TestSettings();
            settings.ReadFrom(config);
            return settings;
        }

        private static ConfigSource Load(string[] args, IDictionary environment)
        {
            return ServiceConfiguration.Load(args, TestSettings.SectionName, TestService.CommandLineKeys, "testservice.toml", "TEST SERVICE", environment);
        }

        [Test]
        public void TheFileIsReadThenTheEnvironmentOverItThenTheCommandLineOverThat()
        {
            string file = WriteFile("[TestService]\nport = 1111\nlisten_address = \"127.0.0.1\"\nshutdown_drain_seconds = 7\ncustom = \"from the file\"\n");

            TestSettings fileOnly = Read(Load(new[] { "-config=" + file }, TestService.NoEnvironment()));
            Assert.That(fileOnly.Port, Is.EqualTo(1111));
            Assert.That(fileOnly.ListenAddress, Is.EqualTo("127.0.0.1"));
            Assert.That(fileOnly.ShutdownDrain, Is.EqualTo(TimeSpan.FromSeconds(7)));
            Assert.That(fileOnly.Custom, Is.EqualTo("from the file"));

            Hashtable environment = new Hashtable { { "HALCYON__TESTSERVICE__PORT", "2222" }, { "HALCYON__TESTSERVICE__CUSTOM", "from the environment" } };
            TestSettings withEnvironment = Read(Load(new[] { "-config=" + file }, environment));
            Assert.That(withEnvironment.Port, Is.EqualTo(2222), "the environment over the file");
            Assert.That(withEnvironment.Custom, Is.EqualTo("from the environment"));
            Assert.That(withEnvironment.ListenAddress, Is.EqualTo("127.0.0.1"), "what neither overrides stays");

            TestSettings withCommandLine = Read(Load(new[] { "-config=" + file, "-port=3333", "-custom=from the command line" }, environment));
            Assert.That(withCommandLine.Port, Is.EqualTo(3333), "the command line over the environment");
            Assert.That(withCommandLine.Custom, Is.EqualTo("from the command line"));
        }

        [Test]
        public void TheTokenCannotBeGivenOnTheCommandLineWhereEveryoneOnTheMachineCanReadIt()
        {
            string file = WriteFile("[TestService]\nport = 1111\n");

            TestSettings settings = Read(Load(new[] { "-config=" + file, "-token=a-token-on-the-command-line", "-token_previous=another-token-on-the-line" }, TestService.NoEnvironment()));

            Assert.That(settings.Token, Is.EqualTo(TestSettings.GoodToken), "the default the test settings start with, not the command line's");
            Assert.That(settings.PreviousToken, Is.Empty);
        }

        // Secrets come from the environment or from a file a key names (ADR 0016: "the normal way to supply secrets"), never from the settings file

        [TestCase("token", "token = \"a-token-written-in-the-file-0123\"", "HALCYON__TESTSERVICE__TOKEN")]
        [TestCase("token_previous", "token_previous = \"a-token-written-in-the-file-0123\"", "HALCYON__TESTSERVICE__TOKEN_PREVIOUS")]
        public void ASecretWrittenInTheSettingsFileIsRefusedAndTheMessageNamesTheKeyAndNeverTheValue(string key, string line, string variable)
        {
            string file = WriteFile("[TestService]\n" + line + "\n");

            using (LogCapture log = new LogCapture())
            {
                Assert.That(Load(new[] { "-config=" + file }, TestService.NoEnvironment()), Is.Null, "start-up stops");

                string fatal = log.Lines(Level.Fatal).Single();
                Assert.That(fatal, Does.Contain(file).And.Contain("[TestService]").And.Contain(key));
                Assert.That(fatal, Does.Contain(variable).And.Contain(key + "_file"), "it says where the secret belongs");
                Assert.That(log.Text(), Does.Not.Contain("a-token-written-in-the-file"));
            }
        }

        [Test]
        public void TheMetricsReceiversTokenWrittenInTheSettingsFileIsRefusedLikeTheServiceTokenAndTheEnvironmentMaySetIt()
        {
            string file = WriteFile("[TestService]\nport = 1111\n\n[Metrics]\notlp_endpoint = \"http://collector:4318\"\notlp_headers = \"authorization=Bearer the-receivers-token-0123\"\n");

            using (LogCapture log = new LogCapture())
            {
                Assert.That(Load(new[] { "-config=" + file }, TestService.NoEnvironment()), Is.Null, "start-up stops");

                string fatal = log.Lines(Level.Fatal).Single();
                Assert.That(fatal, Does.Contain(file).And.Contain("[Metrics]").And.Contain("otlp_headers").And.Contain("HALCYON__METRICS__OTLP_HEADERS"));
                Assert.That(log.Text(), Does.Not.Contain("the-receivers-token"));
            }

            string clean = WriteFile("[TestService]\nport = 1111\n\n[Metrics]\notlp_endpoint = \"http://collector:4318\"\notlp_headers = \"\"\n");
            Hashtable environment = new Hashtable { { "HALCYON__METRICS__OTLP_HEADERS", "authorization=Bearer from-the-environment" } };

            ConfigSource config = Load(new[] { "-config=" + clean }, environment);

            Assert.That(config, Is.Not.Null);
            Assert.That(config.Configs["Metrics"].Get("otlp_headers"), Is.EqualTo("authorization=Bearer from-the-environment"));
        }

        [Test]
        public void AnEmptySecretInTheFileIsNotASecretAndANamedFileIsNotRefused()
        {
            string file = WriteFile("[TestService]\ntoken = \"\"\ntoken_file = \"/run/secrets/token\"\n");

            ConfigSource config = Load(new[] { "-config=" + file }, TestService.NoEnvironment());

            Assert.That(config, Is.Not.Null);
            Assert.That(config.Configs["TestService"].Get("token_file"), Is.EqualTo("/run/secrets/token"));
        }

        [Test]
        public void ASecretFromTheEnvironmentIsAcceptedEvenWhenTheFileHasTheSectionAndAnotherKeyIsNotASecret()
        {
            string file = WriteFile("[TestService]\ncustom = \"token = not a secret\"\n");
            Hashtable environment = new Hashtable { { "HALCYON__TESTSERVICE__TOKEN", "a-token-from-the-environment-0123" } };

            TestSettings settings = Read(Load(new[] { "-config=" + file }, environment));

            Assert.That(settings.Token, Is.EqualTo("a-token-from-the-environment-0123"));
        }

        [Test]
        public void AServiceCanNameMoreSecretsThatTheFileMayNotHold()
        {
            string file = WriteFile("[TestService]\ncustom = \"a-connection-with-a-password\"\n");

            using (LogCapture log = new LogCapture())
            {
                ConfigSource config = ServiceConfiguration.Load(new[] { "-config=" + file }, TestSettings.SectionName, TestService.CommandLineKeys,
                    "testservice.toml", "TEST SERVICE", TestService.NoEnvironment(), new[] { "custom" });

                Assert.That(config, Is.Null);
                Assert.That(log.Lines(Level.Fatal).Single(), Does.Contain("custom").And.Contain("HALCYON__TESTSERVICE__CUSTOM"));
                Assert.That(log.Text(), Does.Not.Contain("a-connection-with-a-password"));
            }
        }

        [Test]
        public void WithNoFileTheEnvironmentAloneIsUsedAndTheLogSaysSoOnce()
        {
            string missing = Path.Combine(m_directory, "not-there.toml");
            Hashtable environment = new Hashtable { { "HALCYON__TESTSERVICE__PORT", "4444" } };

            using (LogCapture log = new LogCapture())
            {
                TestSettings settings = Read(Load(new[] { "-config=" + missing }, environment));

                Assert.That(settings.Port, Is.EqualTo(4444));
                string[] warnings = log.Lines(Level.Warn).ToArray();
                Assert.That(warnings, Has.Length.EqualTo(1), log.Text());
                Assert.That(warnings[0], Does.Contain(missing));
            }
        }

        [Test]
        public void AFileThatCannotBeReadIsNotSilentlyIgnored()
        {
            string file = WriteFile("[TestService\nport = ");

            using (LogCapture log = new LogCapture())
            {
                Assert.That(Load(new[] { "-config=" + file }, TestService.NoEnvironment()), Is.Null);
                Assert.That(log.Lines(Level.Fatal), Has.Count.EqualTo(1), log.Text());
            }
        }

        [TestCase("token = super-secret-unquoted-token-123456", "token")]
        [TestCase("core_connection_string = Server=db;Password=hunter2-hunter2;", "core_connection_string")]
        public void ATomlSyntaxErrorLogsTheLineAndTheKeyAndNeverAFragmentOfTheValue(string line, string key)
        {
            string file = WriteFile("[TestService]\n" + line + "\n");

            using (LogCapture log = new LogCapture())
            {
                Assert.That(Load(new[] { "-config=" + file }, TestService.NoEnvironment()), Is.Null);

                string fatal = log.Lines(Level.Fatal).Single();
                Assert.That(fatal, Does.Contain(file).And.Contain("line 2").And.Contain("'" + key + "'"));
                foreach (string fragment in new[] { "super", "unquoted", "123456", "Server=", "hunter2", "db;" })
                    Assert.That(log.Text(), Does.Not.Contain(fragment));
            }
        }

        [Test]
        public void TheLogNamesAnEnvironmentVariableAndNeverItsValue()
        {
            Hashtable environment = new Hashtable
            {
                { "HALCYON__TESTSERVICE__TOKEN", "a-secret-value-that-must-not-be-logged" },
                { "HALCYON__TESTSERVICE__CUSTOM", "another-value-nobody-should-see" },
            };

            using (LogCapture log = new LogCapture())
            {
                Load(new[] { "-config=" + Path.Combine(m_directory, "absent.toml") }, environment);

                string text = log.Text();
                Assert.That(text, Does.Contain("HALCYON__TESTSERVICE__TOKEN"));
                Assert.That(text, Does.Contain("HALCYON__TESTSERVICE__CUSTOM"));
                Assert.That(text, Does.Not.Contain("a-secret-value-that-must-not-be-logged"));
                Assert.That(text, Does.Not.Contain("another-value-nobody-should-see"));
            }
        }

        // Main

        private static ServiceRunContext NoLoggingSetup(IDictionary environment = null)
        {
            // The test process's own log4net setup (LogCapture) must not be replaced.
            return new ServiceRunContext { Environment = environment ?? TestService.NoEnvironment(), ConfigureLogging = false, HandleCrashes = false };
        }

        [Test]
        public void EachProblemIsLoggedAsFatalAndTheExitCodeIsOneBeforeAnythingIsBuilt()
        {
            bool configured = false;
            ServiceDefinition<TestSettings> definition = new ServiceDefinition<TestSettings>(TestSettings.SectionName, "TEST SERVICE", "testservice.toml",
                source =>
                {
                    TestSettings settings = new TestSettings { Token = String.Empty, Port = 70000 };
                    return settings;
                },
                (builder, settings) => configured = true);

            using (LogCapture log = new LogCapture())
            {
                int exit = ServiceProgram.Run(new[] { "-config=" + Path.Combine(m_directory, "absent.toml") }, definition, NoLoggingSetup());

                Assert.That(exit, Is.EqualTo(1));
                Assert.That(configured, Is.False, "nothing is built when a setting is wrong");
                Assert.That(log.Lines(Level.Fatal), Has.Count.EqualTo(2), "one Fatal line per problem: " + log.Text());
                Assert.That(log.Text(), Does.Contain("token").And.Contain("70000"));
            }
        }

        /// <summary>Settings whose own sentences throw when they are asked for: a service that builds a Uri or a connection string there.</summary>
        private sealed class SettingsWhoseProblemsThrow : ServiceSettings
        {
            public SettingsWhoseProblemsThrow() : base("Throwing", 0)
            {
                Token = "a-token-that-is-long-enough-for-it";
            }

            public override System.Collections.Generic.IEnumerable<string> Problems()
            {
                yield return "[Throwing] one sentence first";
                throw new FormatException("Server=db;Password=hunter2 is not a connection string");
            }
        }

        [Test]
        public void ProblemsThatThrowAreExitCodeOneAndALineThatNamesTheTypeAndNeverTheMessage()
        {
            bool configured = false;
            ServiceDefinition<SettingsWhoseProblemsThrow> definition = new ServiceDefinition<SettingsWhoseProblemsThrow>("Throwing", "THROWING", "throwing.toml",
                source => new SettingsWhoseProblemsThrow(), (builder, settings) => configured = true);

            using (LogCapture log = new LogCapture())
            {
                int exit = ServiceProgram.Run(new[] { "-config=" + Path.Combine(m_directory, "absent.toml") }, definition, NoLoggingSetup(new Hashtable()));

                Assert.That(exit, Is.EqualTo(1), "an exception from Problems() is not a runtime abort (134): " + log.Text());
                Assert.That(configured, Is.False);
                Assert.That(log.Text(), Does.Contain("settings could not be checked").And.Contain("FormatException"));
                Assert.That(log.Text(), Does.Not.Contain("hunter2"));
            }
        }

        [Test]
        public void AConfigurationFileThatCannotBeReadIsExitCodeOne()
        {
            string file = WriteFile("[TestService\nport = ");

            Assert.That(ServiceProgram.Run(new[] { "-config=" + file }, TestService.Definition(), NoLoggingSetup()), Is.EqualTo(1));
        }

        [Test]
        public void AServiceThatCannotListenIsExitCodeTwo()
        {
            TcpListener taken = new TcpListener(IPAddress.Loopback, 0);
            taken.Start();
            try
            {
                int port = ((IPEndPoint)taken.LocalEndpoint).Port;
                Hashtable environment = new Hashtable
                {
                    { "HALCYON__TESTSERVICE__TOKEN", TestSettings.GoodToken },
                    { "HALCYON__TESTSERVICE__PORT", port.ToString() },
                    { "HALCYON__TESTSERVICE__LISTEN_ADDRESS", "127.0.0.1" },
                };

                int exit = ServiceProgram.Run(new[] { "-config=" + Path.Combine(m_directory, "absent.toml") }, TestService.Definition(), NoLoggingSetup(environment));

                Assert.That(exit, Is.EqualTo(2));
            }
            finally
            {
                taken.Stop();
            }
        }

        [Test]
        public void TheCommonKeysHaveTheirDefaultsAndTheEnvironmentNameIsTheDocumentedOne()
        {
            ServiceSettings settings = new TestSettings();

            Assert.That(settings.Section, Is.EqualTo("TestService"));
            Assert.That(settings.ShutdownDrain, Is.EqualTo(TimeSpan.Zero), "no drain unless asked");
            Assert.That(settings.EnvironmentName("shutdown_drain_seconds"), Is.EqualTo("HALCYON__TESTSERVICE__SHUTDOWN_DRAIN_SECONDS"));
            Assert.That(new TestSettings { ShutdownDrain = TimeSpan.FromSeconds(-1) }.Problems().Single(), Does.Contain("shutdown_drain_seconds"));
            Assert.That(new TestSettings { Port = -1 }.Problems().Single(), Does.Contain("port"));
        }
    }
}

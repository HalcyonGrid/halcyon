using System;
using System.Collections.Generic;
using System.Linq;
using Halcyon.Configuration;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.ServiceHost.Tests
{
    /// <summary>
    /// ADR 0016 point 3: "a typo in a number is an error rather than a silent default". <c>GetInt</c> logs a warning and returns the default,
    /// which for <c>port</c> means listening on a port nobody asked for and for <c>shutdown_drain_seconds</c> means no drain, so the host
    /// reads every number strictly: a value that is not a whole number is a start-up problem naming the key and never the value.
    /// </summary>
    [TestFixture]
    public class NumberTests
    {
        /// <summary>Every numeric key of the common settings.</summary>
        public static readonly string[] NumericKeys =
        {
            "port",
            "shutdown_drain_seconds",
            "max_request_header_bytes",
            "request_header_timeout_seconds",
            "request_timeout_seconds",
            "keep_alive_timeout_seconds",
            "max_concurrent_connections",
            "shutdown_timeout_seconds",
            "hosted_service_stop_timeout_seconds",
        };

        private static TestSettings Read(string key, string value)
        {
            ConfigSource source = new ConfigSource();
            source.AddConfig(TestSettings.SectionName).Set(key, value);
            TestSettings settings = new TestSettings();
            settings.ReadFrom(source);
            return settings;
        }

        [Test, Combinatorial]
        public void ANumberThatIsNotAWholeNumberIsAProblemNamingTheKeyAndNeverAWarningWithADefault(
            [ValueSource(nameof(NumericKeys))] string key, [Values("abc", "12x", "1.5", "8008.0", "0x10", "99999999999", "1e3", "--1")] string value)
        {
            using (LogCapture log = new LogCapture())
            {
                string[] problems = Read(key, value).Problems().Where(p => p.Contains(key)).ToArray();

                Assert.That(problems, Has.Length.EqualTo(1), key + " = '" + value + "'");
                Assert.That(problems[0], Does.Contain("[TestService] " + key).And.Contain("whole number"));
                if (value.Trim().Length > 0)
                    Assert.That(problems[0], Does.Not.Contain(value), "the sentence does not echo the value");
                Assert.That(log.Lines(Level.Warn), Is.Empty, "no warning that says a default was used instead: " + log.Text());
            }
        }

        [TestCase("port", "8009", 8009)]
        [TestCase("port", " 8009 ", 8009)]
        [TestCase("port", "0", 0)]
        [TestCase("shutdown_drain_seconds", "30", 30)]
        public void AWholeNumberIsRead(string key, string value, int expected)
        {
            TestSettings settings = Read(key, value);

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(key == "port" ? settings.Port : (int)settings.ShutdownDrain.TotalSeconds, Is.EqualTo(expected));
        }

        [TestCase("")]
        [TestCase("  ")]
        public void AnEmptyValueIsNotSetAndTheDefaultStandsAsForAnEmptyEnvironmentVariable(string value)
        {
            TestSettings settings = Read("shutdown_drain_seconds", value);

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.ShutdownDrain, Is.EqualTo(TimeSpan.Zero));
        }

        [Test]
        public void ANativeTomlIntegerIsReadAsTheNumberItIs()
        {
            ConfigSource source = TomlConfigSource.Parse("[TestService]\nport = 8010\nshutdown_drain_seconds = 5\n", "test.toml");
            TestSettings settings = new TestSettings();
            settings.ReadFrom(source);

            Assert.That(settings.Problems(), Is.Empty);
            Assert.That(settings.Port, Is.EqualTo(8010));
            Assert.That(settings.ShutdownDrain, Is.EqualTo(TimeSpan.FromSeconds(5)));
        }

        [Test]
        public void ATomlFloatWhereAnIntegerIsWantedIsAProblemToo()
        {
            ConfigSource source = TomlConfigSource.Parse("[TestService]\nport = 8010.5\n", "test.toml");
            TestSettings settings = new TestSettings();
            settings.ReadFrom(source);

            Assert.That(settings.Problems().Single(), Does.Contain("port").And.Contain("whole number"));
        }
    }
}

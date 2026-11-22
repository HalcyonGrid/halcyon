using System;
using System.Linq;
using Halcyon.Configuration;
using log4net;
using log4net.Appender;
using log4net.Config;
using log4net.Core;
using NUnit.Framework;
using Halcyon;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// Handoff brief 64 stage a, item 1, at the simulator's start-up: a region whose <c>[Network] grid_send_key</c> or <c>grid_recv_key</c> is unset, empty or the literal <c>null</c> does not start
    /// (one fatal line that names the setting), unless <c>allow_insecure_grid_key</c> is true (one warning); real keys say nothing. The check is the start-up step <c>HalcyonBase</c> runs right after
    /// the configuration is read, so a region cannot get as far as publishing an HTTP port with the default.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class GridKeyStartupTests
    {
        private MemoryAppender _log;

        [SetUp]
        public void SetUp()
        {
            _log = new MemoryAppender();
            BasicConfigurator.Configure(LogManager.GetRepository(typeof(ConfigurationLoader).Assembly), _log);
        }

        [TearDown]
        public void TearDown()
        {
            LogManager.GetRepository(typeof(ConfigurationLoader).Assembly).ResetConfiguration();
        }

        private static IConfigSource Source(string network)
        {
            return TomlConfigSource.Parse("[Network]\n" + network, "test");
        }

        private string[] Lines(Level level)
        {
            return _log.GetEvents().Where(e => e.Level == level && e.RenderedMessage.Contains("grid_")).Select(e => e.RenderedMessage).ToArray();
        }

        [Test]
        public void RealKeysStartWithNothingSaid()
        {
            bool ok = new ConfigurationLoader().CheckGridKeys(Source("grid_send_key = \"abcdef0123456789\"\ngrid_recv_key = \"fedcba9876543210\"\n"));

            Assert.That(ok, Is.True);
            Assert.That(_log.GetEvents().Where(e => e.Level >= Level.Warn), Is.Empty);
        }

        [Test]
        public void TheDefaultKeysStopTheRegionWithOneFatalLineThatNamesTheSettings()
        {
            bool ok = new ConfigurationLoader().CheckGridKeys(Source("grid_send_key = \"null\"\ngrid_recv_key = \"null\"\n"));

            Assert.That(ok, Is.False);
            string[] fatal = Lines(Level.Fatal);
            Assert.That(fatal, Has.Length.EqualTo(1));
            Assert.That(fatal[0], Does.Contain("[Network] grid_send_key").And.Contain("[Network] grid_recv_key").And.Contain("openssl rand -hex 32"));
        }

        [Test]
        public void ARegionWithNoKeysAtAllIsStopped()
        {
            Assert.That(new ConfigurationLoader().CheckGridKeys(Source("http_listener_port = 9000\n")), Is.False);
        }

        [Test]
        public void TheOptInStartsOnTheDefaultKeyWithExactlyOneWarning()
        {
            bool ok = new ConfigurationLoader().CheckGridKeys(Source("allow_insecure_grid_key = true\ngrid_send_key = \"null\"\ngrid_recv_key = \"null\"\n"));

            Assert.That(ok, Is.True);
            Assert.That(_log.GetEvents().Where(e => e.Level == Level.Fatal), Is.Empty);
            Assert.That(_log.GetEvents().Where(e => e.Level >= Level.Warn).Count(), Is.EqualTo(1), "exactly one warning");
            Assert.That(Lines(Level.Warn), Has.Length.EqualTo(1));
        }

        [Test]
        public void NoMessageEverQuotesAKey()
        {
            new ConfigurationLoader().CheckGridKeys(Source("grid_send_key = \"S3cretSendValue\"\ngrid_recv_key = \"null\"\n"));

            Assert.That(_log.GetEvents().Select(e => e.RenderedMessage), Has.None.Contains("S3cretSendValue"));
        }

        [Test]
        public void TheDefaultConfigurationTheLoaderBuildsCarriesNoNullKey()
        {
            // Defaults used to be the literal "null", which is what made a hand-written configuration with no key look configured.
            string loader = System.IO.File.ReadAllText(System.IO.Path.Combine(Halcyon.Simulator.Tests.Metrics.MetricsCatalog.RepositoryRoot(), "src", "Halcyon", "ConfigurationLoader.cs"));

            Assert.That(loader, Does.Not.Contain("config.Set(\"grid_send_key\""));
            Assert.That(loader, Does.Not.Contain("config.Set(\"grid_recv_key\""));
        }

        [Test]
        public void TheSampleConfigurationShipsNoKeyValue()
        {
            string sample = System.IO.File.ReadAllText(System.IO.Path.Combine(Halcyon.Simulator.Tests.Metrics.MetricsCatalog.RepositoryRoot(), "bin", "Halcyon.sample.toml"));

            foreach (string line in sample.Split('\n'))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                    continue;
                Assert.That(trimmed, Does.Not.Match(@"^(grid|user)_(send|recv)_key\s*="), "the sample must not set a key: " + trimmed);
            }
        }
    }
}

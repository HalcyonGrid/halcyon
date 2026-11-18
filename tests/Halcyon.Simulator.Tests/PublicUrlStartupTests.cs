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
    /// What the simulator says at start-up about <c>[Network] public_url</c> (ADR 0030): once, a warning when it shares a host with <c>[GridPages] public_url</c> (regions are on a host
    /// of their own), naming both keys and quoting neither value; nothing when the hosts differ or either is unset; a path prefix is read like any other address.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class PublicUrlStartupTests
    {
        private string _directory;
        private string _previousDirectory;
        private MemoryAppender _log;

        [SetUp]
        public void SetUp()
        {
            _previousDirectory = Environment.CurrentDirectory;
            _directory = Path.Combine(Path.GetTempPath(), "halcyon-public-url-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Environment.CurrentDirectory = _directory;

            _log = new MemoryAppender();
            BasicConfigurator.Configure(LogManager.GetRepository(typeof(ConfigurationLoader).Assembly), _log);
        }

        [TearDown]
        public void TearDown()
        {
            LogManager.GetRepository(typeof(ConfigurationLoader).Assembly).ResetConfiguration();
            Environment.CurrentDirectory = _previousDirectory;
            Directory.Delete(_directory, true);
        }

        private string[] Warnings()
        {
            return _log.GetEvents().Where(e => e.Level >= Level.Warn && e.RenderedMessage.Contains("have the same host")).Select(e => e.RenderedMessage).ToArray();
        }

        private static NetworkServersInfo Load(string configToml)
        {
            File.WriteAllText("Halcyon.toml", configToml);
            new ConfigurationLoader().LoadConfigSettings(Application.CreateArgumentSource(new string[0]), out ConfigSettings _, out NetworkServersInfo network);
            return network;
        }

        [Test]
        public void TheSameHostIsOneWarningThatNamesBothKeysAndQuotesNeitherValue()
        {
            Load("[Network]\npublic_url = \"https://grid.example/east\"\n[GridPages]\npublic_url = \"https://grid.example:8443\"\n");

            string[] warnings = Warnings();
            Assert.That(warnings, Has.Length.EqualTo(1), string.Join("\n", warnings));
            Assert.That(warnings[0], Does.Contain("[Network] public_url").And.Contain("[GridPages] public_url"));
            Assert.That(warnings[0], Does.Not.Contain("grid.example").And.Not.Contain("8443").And.Not.Contain("east"));
        }

        [Test]
        public void ARegionOnAHostOfItsOwnIsNotWarnedAboutAndItsPrefixIsRead()
        {
            NetworkServersInfo network = Load("[Network]\npublic_url = \"https://sim.example/east\"\n[GridPages]\npublic_url = \"https://grid.example\"\n");

            Assert.That(Warnings(), Is.Empty);
            Assert.That(network.PublicUrl, Is.EqualTo("https://sim.example/east"));
        }

        [Test]
        public void NothingIsSaidWhenEitherIsUnset()
        {
            Load("[Network]\npublic_url = \"https://grid.example\"\n");
            Assert.That(Warnings(), Is.Empty);
        }
    }
}

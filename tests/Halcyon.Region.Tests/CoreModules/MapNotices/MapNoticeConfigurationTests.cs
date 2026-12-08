using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Halcyon.Configuration;
using Halcyon.Region.CoreModules.World.MapNotices;
using Halcyon.Region.Framework.Interfaces;
using Halcyon.ServiceHost.Tests.Contract;
using log4net.Core;
using NUnit.Framework;

namespace Halcyon.Region.Tests.CoreModules.MapNotices
{
    /// <summary>
    /// Handoff brief 123 item M1, off unless configured: it needs <c>[MapNotices] base_url</c> and a key. The key is read as the other secrets are (the environment as
    /// <c>HALCYON__MAPNOTICES__KEY</c>, or <c>key_file</c>), is never taken from the command line, never logged, and never quoted in a message about it.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class MapNoticeConfigurationTests : MapNoticeFixture
    {
        private const string Url = "https://maps.example.test:6473";

        [Test]
        public void NothingConfiguredIsOffAndSaysNothing()
        {
            MapNoticeSettings settings = MapNoticeSettings.Read(new ConfigSource(), out string problem);

            Assert.That(settings, Is.Null);
            Assert.That(problem, Is.Null);
        }

        [Test]
        public void AnEmptySectionIsOffAndSaysNothing()
        {
            ConfigSource config = Config(null, null);

            Assert.That(MapNoticeSettings.Read(config, out string problem), Is.Null);
            Assert.That(problem, Is.Null);
        }

        [Test]
        public void ABaseUrlWithoutAKeyIsOffAndTheMessageNamesBothKeys()
        {
            Assert.That(MapNoticeSettings.Read(Config(Url, null), out string problem), Is.Null);

            Assert.That(problem, Does.Contain("base_url").And.Contain("key"));
            Assert.That(problem, Does.Not.Contain("maps.example.test"), "a message names keys and quotes no value");
        }

        [Test]
        public void AKeyWithoutABaseUrlIsOffAndTheMessageNamesBothKeysAndNotTheKey()
        {
            Assert.That(MapNoticeSettings.Read(Config(null, "a-secret-key-1234567890"), out string problem), Is.Null);

            Assert.That(problem, Does.Contain("base_url").And.Contain("key"));
            Assert.That(problem, Does.Not.Contain("a-secret-key-1234567890"));
        }

        [Test]
        public void ABaseUrlAndAKeyAreOnWithTheDefaults()
        {
            MapNoticeSettings settings = MapNoticeSettings.Read(Config(Url + "/", "a-secret-key-1234567890"), out string problem);

            Assert.That(problem, Is.Null);
            Assert.That(settings.BaseUrl, Is.EqualTo(Url), "no trailing slash, so a path joins cleanly");
            Assert.That(settings.Key, Is.EqualTo("a-secret-key-1234567890"));
            Assert.That(settings.Debounce, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(settings.Timeout, Is.EqualTo(TimeSpan.FromSeconds(120)));
            Assert.That(settings.StopTimeout, Is.EqualTo(TimeSpan.FromSeconds(5)));
            Assert.That(settings.RulesRefresh, Is.EqualTo(TimeSpan.FromMinutes(10)));
        }

        [Test]
        public void AServiceBehindAProxyPathKeepsItsPrefix()
        {
            MapNoticeSettings settings = MapNoticeSettings.Read(Config("http://127.0.0.1:6473/maps/", "a-secret-key-1234567890"), out _);

            Assert.That(settings.BaseUrl, Is.EqualTo("http://127.0.0.1:6473/maps"));
        }

        [Test]
        public void TheTimesAreReadAndKeptInTheirRanges()
        {
            ConfigSource config = Config(Url, "a-secret-key-1234567890", ("debounce_seconds", "5"), ("timeout_seconds", "30"), ("stop_timeout_seconds", "2"), ("rules_refresh_seconds", "60"));
            MapNoticeSettings settings = MapNoticeSettings.Read(config, out _);
            Assert.That((settings.Debounce.TotalSeconds, settings.Timeout.TotalSeconds, settings.StopTimeout.TotalSeconds, settings.RulesRefresh.TotalSeconds), Is.EqualTo((5.0, 30.0, 2.0, 60.0)));

            MapNoticeSettings low = MapNoticeSettings.Read(Config(Url, "a-secret-key-1234567890", ("debounce_seconds", "0"), ("timeout_seconds", "0"), ("stop_timeout_seconds", "0"), ("rules_refresh_seconds", "0")), out _);
            Assert.That((low.Debounce.TotalSeconds, low.Timeout.TotalSeconds, low.StopTimeout.TotalSeconds, low.RulesRefresh.TotalSeconds), Is.EqualTo((1.0, 5.0, 1.0, 30.0)));

            MapNoticeSettings high = MapNoticeSettings.Read(Config(Url, "a-secret-key-1234567890", ("debounce_seconds", "999999"), ("timeout_seconds", "999999"), ("stop_timeout_seconds", "999999"), ("rules_refresh_seconds", "999999")), out _);
            Assert.That((high.Debounce.TotalSeconds, high.Timeout.TotalSeconds, high.StopTimeout.TotalSeconds, high.RulesRefresh.TotalSeconds), Is.EqualTo((3600.0, 600.0, 60.0, 86400.0)));
        }

        [TestCase("ftp://maps.example.test")]
        [TestCase("maps.example.test:6473")]
        [TestCase("https://user:pass@maps.example.test")]
        [TestCase("https://maps.example.test/?x=1")]
        [TestCase("https://maps.example.test/#top")]
        [TestCase("not a url")]
        public void ABaseUrlThatIsNotAnHttpAddressWithoutCredentialsIsOffAndNotQuoted(string url)
        {
            Assert.That(MapNoticeSettings.Read(Config(url, "a-secret-key-1234567890"), out string problem), Is.Null);

            Assert.That(problem, Does.Contain("base_url"));
            Assert.That(problem, Does.Not.Contain("user:pass"));
            Assert.That(problem, Does.Not.Contain("maps.example.test"));
        }

        [TestCase("two words")]
        [TestCase("line\r\nbreak: x")]
        [TestCase("tab\there")]
        [TestCase("café")]
        public void AKeyThatCannotBeAHeaderValueIsOffAndNotQuoted(string key)
        {
            Assert.That(MapNoticeSettings.Read(Config(Url, key), out string problem), Is.Null);

            Assert.That(problem, Does.Contain("key"));
            Assert.That(problem, Does.Not.Contain("two words").And.Not.Contain("break").And.Not.Contain("here"));
        }

        [Test]
        public void AKeyFromAFileIsReadAndItsNewlineDropped()
        {
            string file = Path.Combine(Path.GetTempPath(), "map-key-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(file, "a-secret-key-from-a-file\n");
            try
            {
                MapNoticeSettings settings = MapNoticeSettings.Read(Config(Url, null, ("key_file", file)), out string problem);

                Assert.That(problem, Is.Null);
                Assert.That(settings.Key, Is.EqualTo("a-secret-key-from-a-file"));
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public void AKeyFileThatIsMissingIsOffAndNamesTheSettingNotTheContents()
        {
            string file = Path.Combine(Path.GetTempPath(), "map-key-missing-" + Guid.NewGuid().ToString("N"));

            Assert.That(MapNoticeSettings.Read(Config(Url, null, ("key_file", file)), out string problem), Is.Null);

            Assert.That(problem, Does.Contain("key_file"));
        }

        [Test]
        public void KeyAndKeyFileTogetherAreAProblem()
        {
            string file = Path.Combine(Path.GetTempPath(), "map-key-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(file, "a-secret-key-from-a-file");
            try
            {
                Assert.That(MapNoticeSettings.Read(Config(Url, "a-secret-key-1234567890", ("key_file", file)), out string problem), Is.Null);

                Assert.That(problem, Does.Contain("key").And.Contain("key_file"));
                Assert.That(problem, Does.Not.Contain("a-secret-key"));
            }
            finally
            {
                File.Delete(file);
            }
        }

        [Test]
        public void TheKeyIsNeverShownByTheSettingsOwnText()
        {
            MapNoticeSettings settings = MapNoticeSettings.Read(Config(Url, "a-secret-key-1234567890"), out _);

            Assert.That(settings.ToString(), Does.Not.Contain("a-secret-key-1234567890"));
        }

        // ---- the module

        [Test]
        public async Task AModuleThatIsNotConfiguredSendsNothingAndReadsNoRules()
        {
            using LogCapture log = new LogCapture();
            MapNoticeModule module = Start(Scene, new ConfigSource());

            Scene.EventManager.TriggerRegionOnline();
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            module.RemoveRegion(Scene);
            await Quiet();

            Assert.That(module.Settings, Is.Null);
            Assert.That(Service.Requests, Is.Empty);
            Assert.That(log.Lines(Level.Error), Is.Empty);
            Assert.That(log.Lines(Level.Warn), Is.Empty);
        }

        [Test]
        public async Task AHalfConfiguredModuleIsOffAndSaysSoOnceForTheProcess()
        {
            using LogCapture log = new LogCapture();
            Halcyon.Region.Framework.Scenes.Scene other = NewScene();
            MapNoticeModule first = Start(Scene, Config(Service.BaseUrl, null));
            MapNoticeModule second = Start(other, Config(Service.BaseUrl, null));

            Scene.EventManager.TriggerRegionOnline();
            other.EventManager.TriggerRegionOnline();
            await Quiet();

            Assert.That(Service.Requests, Is.Empty);
            Assert.That(log.Lines(Level.Error).Where(l => l.Contains("[MAPNOTICE]")).ToList(), Has.Count.EqualTo(1), "one line for the process, not one for each region");
            Assert.That(log.Text(), Does.Not.Contain("127.0.0.1"));
        }

        [Test]
        public async Task TheKeyIsNotInTheLogWhateverHappens()
        {
            using LogCapture log = new LogCapture();
            Service.OnUpdate = seen => new MapServiceStandIn.Answer { Status = 403 };
            MapNoticeModule module = Start(Scene);
            Scene.EventManager.TriggerRegionOnline();
            await Service.WaitForUpdates(1);
            Scene.MarkMapTileTainted(WorldMapTaintReason.TerrainElevationChange);
            await Service.WaitForUpdates(2);
            module.RemoveRegion(Scene);
            module.Close();

            Assert.That(log.Text(), Does.Not.Contain(MapServiceStandIn.Key));
        }
    }
}

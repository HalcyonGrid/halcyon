using System;
using System.IO;
using System.Linq;
using log4net;
using log4net.Appender;
using log4net.Config;
using log4net.Core;
using NUnit.Framework;
using OpenSim;
using OpenSim.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// The library's three settings are read from <c>[Library]</c> (the inventory service's section, ADR 0040). Their old place, <c>[StandAlone]</c>,
    /// is read when <c>[Library]</c> lacks the key, with one warning that names the new place; no setting is lost.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class LibrarySettingsTests
    {
        private string _directory;
        private string _previousDirectory;
        private MemoryAppender _log;

        [SetUp]
        public void SetUp()
        {
            _previousDirectory = Environment.CurrentDirectory;
            _directory = Path.Combine(Path.GetTempPath(), "halcyon-library-settings-" + Guid.NewGuid().ToString("N"));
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

        private static ConfigSettings Load(string configToml)
        {
            File.WriteAllText("Halcyon.toml", configToml);
            new ConfigurationLoader().LoadConfigSettings(
                Application.CreateArgumentSource(new string[0]), out ConfigSettings settings, out NetworkServersInfo _);
            return settings;
        }

        private string[] Warnings(string about)
        {
            return _log.GetEvents()
                .Where(e => e.Level >= Level.Warn && e.RenderedMessage.Contains(about))
                .Select(e => e.RenderedMessage)
                .ToArray();
        }

        private static string Relative(string first, string second)
        {
            return "." + Path.DirectorySeparatorChar + first + Path.DirectorySeparatorChar + second;
        }

        [Test]
        public void TheDefaultsAreTheOnesTheStandAloneKeysHad()
        {
            ConfigSettings settings = Load("[Startup]\n");

            Assert.That(settings.LibraryName, Is.EqualTo("Library"));
            Assert.That(settings.LibrariesXMLFile, Is.EqualTo(Relative("inventory", "Libraries.xml")));
            Assert.That(settings.AssetSetsXMLFile, Is.EqualTo(Relative("assets", "AssetSets.xml")));
            Assert.That(Warnings("[CONFIG]"), Is.Empty);
        }

        [Test]
        public void TheLibrarySectionIsReadWithNoWarning()
        {
            ConfigSettings settings = Load("[Library]\nLibraryName = \"Our Library\"\nLibrariesXMLFile = \"./inv/L.xml\"\nAssetSetsXMLFile = \"./ast/A.xml\"\n");

            Assert.That(settings.LibraryName, Is.EqualTo("Our Library"));
            Assert.That(settings.LibrariesXMLFile, Is.EqualTo("./inv/L.xml"));
            Assert.That(settings.AssetSetsXMLFile, Is.EqualTo("./ast/A.xml"));
            Assert.That(Warnings("[CONFIG]"), Is.Empty);
        }

        [Test]
        public void TheOldPlaceIsStillReadWithOneWarningForEachKeyNamingTheNewPlace()
        {
            ConfigSettings settings = Load("[StandAlone]\nLibraryName = \"Old Library\"\nLibrariesXMLFile = \"./old/L.xml\"\nAssetSetsXMLFile = \"./old/A.xml\"\n");

            Assert.That(settings.LibraryName, Is.EqualTo("Old Library"));
            Assert.That(settings.LibrariesXMLFile, Is.EqualTo("./old/L.xml"));
            Assert.That(settings.AssetSetsXMLFile, Is.EqualTo("./old/A.xml"));

            string[] warnings = Warnings("[CONFIG]").Where(w => !w.Contains("starts as a region of a grid")).ToArray();
            Assert.That(warnings, Has.Length.EqualTo(3));
            foreach (string key in new[] { "LibraryName", "LibrariesXMLFile", "AssetSetsXMLFile" })
                Assert.That(warnings, Has.Exactly(1).Contain("[StandAlone] " + key + " is read for now: move it to [Library] " + key));
        }

        [Test]
        public void TheLibrarySectionWinsAndAKeyItLacksComesFromTheOldPlace()
        {
            ConfigSettings settings = Load("[Library]\nLibraryName = \"New\"\n[StandAlone]\nLibraryName = \"Old\"\nLibrariesXMLFile = \"./old/L.xml\"\n");

            Assert.That(settings.LibraryName, Is.EqualTo("New"));
            Assert.That(settings.LibrariesXMLFile, Is.EqualTo("./old/L.xml"));
            Assert.That(settings.AssetSetsXMLFile, Is.EqualTo(Relative("assets", "AssetSets.xml")));

            string[] warnings = Warnings("[CONFIG]").Where(w => !w.Contains("starts as a region of a grid")).ToArray();
            Assert.That(warnings, Has.Length.EqualTo(2), "the key that fell back, and the old key that [Library] overrides");
            Assert.That(warnings, Has.Exactly(1).Contain("[StandAlone] LibrariesXMLFile is read for now"));
            Assert.That(warnings, Has.Exactly(1).Contain("[StandAlone] LibraryName is ignored because [Library] LibraryName takes precedence"));
        }

        /// <summary>
        /// The shipped sample, which has [Library], is the master file under an operator's own file: an old [StandAlone] library key in that file
        /// is overridden by the sample's value, so it is said once that it is ignored (ADR 0040), not read.
        /// </summary>
        [Test]
        public void AnOldKeyOverriddenByTheLibrarySectionIsWarnedAboutOnceForEachKey()
        {
            ConfigSettings settings = Load("[Library]\nLibraryName = \"Library\"\nLibrariesXMLFile = \"./inventory/Libraries.xml\"\nAssetSetsXMLFile = \"./assets/AssetSets.xml\"\n"
                + "[StandAlone]\nLibraryName = \"Mine\"\nAssetSetsXMLFile = \"./mine/A.xml\"\n");

            Assert.That(settings.LibraryName, Is.EqualTo("Library"));
            Assert.That(settings.AssetSetsXMLFile, Is.EqualTo("./assets/AssetSets.xml"));

            string[] warnings = Warnings("is ignored because [Library]");
            Assert.That(warnings, Has.Length.EqualTo(2));
            Assert.That(warnings, Has.Exactly(1).Contain("[StandAlone] LibraryName is ignored because [Library] LibraryName takes precedence"));
            Assert.That(warnings, Has.Exactly(1).Contain("[StandAlone] AssetSetsXMLFile is ignored because [Library] AssetSetsXMLFile takes precedence"));
            Assert.That(Warnings("is read for now"), Is.Empty);
        }
    }
}

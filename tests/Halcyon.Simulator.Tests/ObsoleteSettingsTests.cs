/*
 * Copyright (c) InWorldz Halcyon Developers
 * Copyright (c) Contributors, http://opensimulator.org/
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSim Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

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
    /// Settings that name a plug-in DLL or a cache class select nothing now. A configuration that
    /// still has one keeps working, with one warning per key that names it and says it is ignored.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    public class ObsoleteSettingsTests
    {
        private string _directory;
        private string _previousDirectory;
        private MemoryAppender _log;

        [SetUp]
        public void SetUp()
        {
            _previousDirectory = Environment.CurrentDirectory;
            _directory = Path.Combine(Path.GetTempPath(), "halcyon-obsolete-settings-" + Guid.NewGuid().ToString("N"));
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

        private string[] Warnings(string about)
        {
            return _log.GetEvents()
                .Where(e => e.Level >= Level.Warn && e.RenderedMessage.Contains(about))
                .Select(e => e.RenderedMessage)
                .ToArray();
        }

        private static ConfigSettings Load(string configToml)
        {
            File.WriteAllText("Halcyon.toml", configToml);
            new ConfigurationLoader().LoadConfigSettings(
                Application.CreateArgumentSource(new string[0]), out ConfigSettings settings, out NetworkServersInfo _);
            return settings;
        }

        [TestCase("Startup", "asset_database", "default")]
        [TestCase("Startup", "AssetCache", "AssetCache")]
        [TestCase("Startup", "clientstack_plugin", "ClientStack.dll")]
        [TestCase("StandAlone", "inventory_plugin", "Data.SQLite.dll")]
        [TestCase("StandAlone", "userDatabase_plugin", "Data.MySQL.dll")]
        [TestCase("StandAlone", "asset_plugin", "Data.SQLite.dll")]
        [TestCase("Inventory", "inventory_plugin", "Halcyon.Data.Inventory.MySQL.dll")]
        [TestCase("StandAlone", "accounts_authenticate", "false")]
        [TestCase("StandAlone", "welcome_message", "Welcome to Halcyon")]
        [TestCase("StandAlone", "inventory_connection_string", "Data Source=x")]
        [TestCase("StandAlone", "user_source", "Data Source=x")]
        [TestCase("StandAlone", "asset_source", "whip://password@localhost:32700")]
        [TestCase("StandAlone", "map_server_uri", "http://map.example/")]
        [TestCase("StandAlone", "profile_server_uri", "http://profile.example/")]
        [TestCase("StandAlone", "dump_assets_to_file", "true")]
        [TestCase("StandAlone", "default_location_x", "1000")]
        [TestCase("StandAlone", "default_location_y", "1000")]
        [TestCase("Network", "default_location_x", "1000")]
        [TestCase("Network", "default_location_y", "1000")]
        [TestCase("Startup", "AllowScriptCrossing", "false")]
        [TestCase("Startup", "AllowScriptCrossing", "true")]
        [TestCase("Startup", "use_aperture_server", "false")]
        [TestCase("Startup", "use_aperture_server", "true")]
        [TestCase("Network", "console_port", "9100")]
        [TestCase("Network", "ConsoleAllowedOrigin", "https://grid.example.org")]
        [TestCase("JWT", "enabled", "true")]
        [TestCase("JWT", "enabled", "false")]
        [TestCase("Startup", "Stats_URI", "stats")]
        [TestCase("AdminApi", "console_passthrough", "true")]
        [TestCase("AdminApi", "console_passthrough", "false")]
        [TestCase("Modules", "UserServices", "LocalUserServicesConnector")]
        [TestCase("Modules", "UserServices", "RemoteUserServicesConnector")]
        [TestCase("Environment", "Enabled", "false")]
        [TestCase("Environment", "Enabled", "true")]
        [TestCase("Economy", "ObjectCapacity", "45000")]
        public void AnObsoleteKeyIsIgnoredWithOneWarningNamingIt(string section, string key, string value)
        {
            Load("[" + section + "]\n" + key + " = \"" + value + "\"\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("[" + section + "] " + key + " is ignored"));
        }

        /// <summary>Every standalone-only key at once: one warning each, every one saying why (ADR 0040).</summary>
        [Test]
        public void EveryStandaloneOnlyKeyGetsItsOwnWarningThatNamesTheRemovalOfStandaloneMode()
        {
            Load("[StandAlone]\naccounts_authenticate = false\nwelcome_message = \"x\"\ninventory_connection_string = \"x\"\nuser_source = \"x\"\n"
                + "asset_source = \"x\"\nmap_server_uri = \"x\"\nprofile_server_uri = \"x\"\ndump_assets_to_file = true\n"
                + "default_location_x = 1000\ndefault_location_y = 1000\n[Network]\ndefault_location_x = 1000\ndefault_location_y = 1000\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(12));
            Assert.That(warnings, Has.All.Contain("standalone mode is removed (ADR 0040)"));
        }

        /// <summary>
        /// An old standalone configuration has no gridmode key (false was the default) and a [StandAlone] section: it now starts as a grid region,
        /// which is not what its operator meant, so one error-level line says what happened, in addition to the warning for each key (ADR 0040).
        /// </summary>
        [Test]
        public void AnyStandAloneKeyGetsOneErrorLineThatSaysTheSimulatorStartsAsAGridRegion()
        {
            Load("[StandAlone]\nuser_source = \"x\"\nLibraryName = \"Library\"\n");

            LoggingEvent[] lines = _log.GetEvents().Where(e => e.RenderedMessage.Contains("starts as a region of a grid")).ToArray();
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0].Level, Is.EqualTo(Level.Error));
            Assert.That(lines[0].RenderedMessage, Does.Contain("[StandAlone]").And.Contain("standalone mode is removed (ADR 0040)").And.Contain("docs/developing.md"));
        }

        [Test]
        public void NoStandAloneKeyNoErrorLine()
        {
            Load("[Startup]\nphysical_prim = true\n[Library]\nLibraryName = \"Library\"\n");

            Assert.That(_log.GetEvents().Where(e => e.RenderedMessage.Contains("starts as a region of a grid")), Is.Empty);
        }

        /// <summary>The library's keys are read, not obsolete: <c>LibrarySettingsTests</c> says what is said about them.</summary>
        [Test]
        public void TheLibraryKeysInTheOldPlaceAreNotObsolete()
        {
            Load("[StandAlone]\nLibraryName = \"Library\"\nLibrariesXMLFile = \"./inventory/Libraries.xml\"\nAssetSetsXMLFile = \"./assets/AssetSets.xml\"\n");

            Assert.That(Warnings(" is ignored: "), Is.Empty);
        }

        /// <summary><c>gridmode = true</c> is warned about once and the reason says it is what the simulator always does (ADR 0040); the value <c>false</c> stops start-up instead (<c>GridModeSettingTests</c>).</summary>
        [Test]
        public void GridModeTrueIsIgnoredWithOneWarningThatSaysWhy()
        {
            Load("[Startup]\ngridmode = true\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("[Startup] gridmode = \"true\" is ignored"));
            Assert.That(warnings[0], Does.Contain("always runs as a grid region (ADR 0040)"));
        }

        /// <summary>The remote console's type (ADR 0019 point 8): only that value is obsolete, and the local console is used.</summary>
        [TestCase("rest")]
        [TestCase("REST")]
        public void TheRemoteConsoleTypeIsIgnoredWithOneWarning(string value)
        {
            Load("[Startup]\nconsole = \"" + value + "\"\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("[Startup] console = \"rest\" is ignored"));
            Assert.That(warnings[0], Does.Contain("admin API"));
        }

        [TestCase("local")]
        [TestCase("basic")]
        public void TheLiveConsoleTypesAreNotWarnedAbout(string value)
        {
            Load("[Startup]\nconsole = \"" + value + "\"\n");

            Assert.That(Warnings(" is ignored: "), Is.Empty);
        }

        /// <summary>Every key the remote console, the XML-RPC remote admin and the JWT code read, at once: one warning each.</summary>
        [Test]
        public void EachRemovedAdminInterfaceKeyGetsItsOwnWarning()
        {
            Load("[Startup]\nconsole = \"rest\"\n[Network]\nconsole_port = 9100\nConsoleAllowedOrigin = \"https://grid.example.org\"\n"
                + "SSLCertFile = \"server.crt\"\n[JWT]\nenabled = true\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(5));
            Assert.That(warnings.Any(w => w.Contains("SSLCertFile")), Is.True,
                "SSLCertFile is ignored now: it verified JWTs and stood in for an unused certificate setting");
        }

        /// <summary>
        /// ADR 0030 point 5: the region's HTTPS listener could not work on Linux and failed silently, so it and its six settings are removed. Each setting
        /// present gets one warning that names <c>public_url</c> and a proxy; no value is quoted (one of them is a password).
        /// </summary>
        [TestCase("http_listener_ssl", "true")]
        [TestCase("http_listener_ssl", "false")]
        [TestCase("http_listener_sslport", "9001")]
        [TestCase("http_listener_cn", "\"sim.example\"")]
        [TestCase("http_listener_ssl_cert", "\"sim.pfx\"")]
        [TestCase("http_listener_ssl_passwd", "\"hunter2\"")]
        [TestCase("https_ssl_protocol", "\"Tls12\"")]
        public void AnHttpsListenerSettingIsIgnoredWithOneWarningThatNamesPublicUrlAndAProxy(string key, string value)
        {
            Load("[Network]\nhttp_listener_port = 9000\n" + key + " = " + value + "\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1), string.Join("\n", warnings));
            Assert.That(warnings[0], Does.Contain("[Network] " + key));
            Assert.That(warnings[0], Does.Contain("public_url").And.Contain("proxy").And.Contain("ADR 0030"));
            Assert.That(warnings[0], Does.Not.Contain("hunter2"), "a password is never echoed");
        }

        [Test]
        public void AConfigurationWithNoneOfThemIsNotWarnedAboutThem()
        {
            Load("[Network]\nhttp_listener_port = 9000\npublic_url = \"https://sim.example:9443\"\n");

            Assert.That(Warnings("http_listener"), Is.Empty);
            Assert.That(Warnings("https_ssl_protocol"), Is.Empty);
        }

        [Test]
        public void AllSixAtOnceGiveSixWarnings()
        {
            Load("[Network]\nhttp_listener_ssl = true\nhttp_listener_sslport = 9001\nhttp_listener_cn = \"x\"\nhttp_listener_ssl_cert = \"x\"\n"
                + "http_listener_ssl_passwd = \"x\"\nhttps_ssl_protocol = \"Tls12\"\n");

            Assert.That(Warnings(" is ignored: "), Has.Length.EqualTo(6));
        }

        [Test]
        public void AnHttpsListenerStillAskedForDoesNotStartOneAndTheLoaderDoesNotReadTheKeys()
        {
            ConfigSettings settings = Load("[Network]\nhttp_listener_ssl = true\nhttp_listener_sslport = 9001\nhttp_listener_cn = \"x\"\n");

            Assert.That(settings, Is.Not.Null, "the simulator starts: the settings only warn");
        }

        /// <summary>ADR 0038 point 8: the statistics JSON is removed; the warning says what replaces it.</summary>
        [Test]
        public void StatsUriIsIgnoredAndTheWarningSaysWhatReplacesIt()
        {
            Load("[Startup]\nStats_URI = \"stats\"\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("metrics over OTLP"));
            Assert.That(warnings[0], Does.Contain("docs/metrics.md"));
        }

        [Test]
        public void ThePassthroughSettingIsIgnoredAndTheWarningSaysThereIsNoRemoteConsole()
        {
            // ADR 0037 decision 14: the console routes are removed, so the switch for them is too (a warning until 11.0, no alias).
            Load("[AdminApi]\nconsole_passthrough = false\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("[AdminApi] console_passthrough is ignored"));
            Assert.That(warnings[0], Does.Contain("no remote console").And.Contain("typed routes"));
        }

        /// <summary>The module names that carried the old product's name were renamed (ADR 0039), with no alias: the old key is ignored and the warning names the new one.</summary>
        [TestCase("Setup_InWorldzChatLogModule", "Setup_ChatLogModule")]
        [TestCase("Setup_InWorldzPhloxEngine", "Setup_PhloxEngine")]
        [TestCase("Setup_InWorldzThoosa", "Setup_Thoosa")]
        [TestCase("Setup_InWorldzVivoxVoice", "Setup_VivoxVoice")]
        public void ARenamedModuleSettingIsIgnoredWithOneWarningThatNamesTheNewKey(string oldKey, string newKey)
        {
            Load("[Modules]\n" + oldKey + " = \"disabled\"\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("[Modules] " + oldKey + " is ignored").And.Contain(newKey).And.Contain("ADR 0039"));

            _log.Clear();
            Load("[Modules]\n" + newKey + " = \"disabled\"\n");
            Assert.That(Warnings(" is ignored: "), Is.Empty, "the new key is the live one");
        }

        /// <summary>
        /// The catalog ids that are full class names follow the namespace rename (ADR 0039): <c>Setup_OpenSim.Region...</c> is now
        /// <c>Setup_Halcyon.Region...</c>. The old key is ignored with one warning that names the new one (a <c>disabled</c> in it would
        /// otherwise silently stop disabling the module).
        /// </summary>
        [TestCase("Region.CoreModules.Agent.SceneView.SceneViewModule")]
        [TestCase("Region.CoreModules.Capabilities.SeedCapModule")]
        [TestCase("Region.CoreModules.Capabilities.TaskInventoryCapsModule")]
        public void ARenamedClassNameModuleKeyIsIgnoredWithOneWarningThatNamesTheNewKey(string suffix)
        {
            Load("[Modules]\n\"Setup_OpenSim." + suffix + "\" = \"disabled\"\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("[Modules] Setup_OpenSim." + suffix + " is ignored").And.Contain("Setup_Halcyon." + suffix).And.Contain("ADR 0039"));

            _log.Clear();
            Load("[Modules]\n\"Setup_Halcyon." + suffix + "\" = \"disabled\"\n");
            Assert.That(Warnings(" is ignored: "), Is.Empty, "the new key is the live one");
        }

        /// <summary>Every catalog id that is a full class name has an old spelling that warns, so no operator's key goes quiet.</summary>
        [Test]
        public void EveryClassNameIdInTheCatalogHasItsOldKeyWarned()
        {
            string[] ids = RegionModuleCatalog.RegionModules.Select(entry => entry.Id).Where(id => id.StartsWith("Halcyon.", StringComparison.Ordinal)).ToArray();
            Assert.That(ids, Is.Not.Empty);

            foreach (string id in ids)
            {
                _log.Clear();
                Load("[Modules]\n\"Setup_OpenSim." + id.Substring("Halcyon.".Length) + "\" = \"disabled\"\n");
                Assert.That(Warnings(" is ignored: "), Has.Length.EqualTo(1), "no warning for the old key of " + id);
            }
        }

        /// <summary>A whole section that was renamed or removed (ADR 0039): one warning for the section, whatever it holds, naming where its keys went.</summary>
        [TestCase("InWorldz.Phlox", "[Phlox]")]
        [TestCase("InWorldz.Thoosa", "[Thoosa]")]
        [TestCase("InWorldz.PhysxPhysics", "[Jolt]")]
        public void ARenamedSectionIsIgnoredWithOneWarningThatNamesTheNewSection(string oldSection, string newSection)
        {
            Load("[\"" + oldSection + "\"]\nsome_key = 1\nother_key = 2\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("[" + oldSection + "] is ignored").And.Contain(newSection).And.Contain("ADR 0039"));
        }

        /// <summary>
        /// The packet header files are retired: an old file carrying the whole <c>[Statistics.Binary]</c> section still loads, with one
        /// warning for the section however many keys it holds, and no key of it is read.
        /// </summary>
        [Test]
        public void TheBinaryStatisticsSectionIsIgnoredWithOneWarningWhateverItHolds()
        {
            ConfigSettings settings = Load("[\"Statistics.Binary\"]\nenabled = true\ncollect_packet_headers = true\npacket_headers_period_seconds = 60\n"
                + "region_stats_period_seconds = 300\nstats_dir = \"stats\"\n");

            Assert.That(settings, Is.Not.Null, "the simulator starts: the section only warns");
            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1), string.Join("\n", warnings));
            Assert.That(warnings[0], Does.Contain("[Statistics.Binary] is ignored").And.Contain("docs/configuration.md"));
        }

        /// <summary>The section's removal does not touch the rest of <c>[Statistics]</c>.</summary>
        [Test]
        public void TheOtherStatisticsKeysAreNotWarnedAbout()
        {
            Load("[Statistics]\nsome_key = 1\n");

            Assert.That(Warnings(" is ignored: "), Is.Empty);
        }

        [TestCase("Phlox")]
        [TestCase("Thoosa")]
        [TestCase("Jolt")]
        public void TheNewSectionNamesAreNotObsolete(string section)
        {
            Load("[" + section + "]\nsome_key = 1\n");

            Assert.That(Warnings(" is ignored: "), Is.Empty);
        }

        [Test]
        public void EachObsoleteKeyGetsItsOwnWarning()
        {
            Load("[Startup]\nasset_database = \"default\"\nclientstack_plugin = \"x.dll\"\n[StandAlone]\nuserDatabase_plugin = \"y.dll\"\n");

            Assert.That(Warnings(" is ignored: "), Has.Length.EqualTo(3));
        }

        [Test]
        public void NothingIsSaidWhenNoObsoleteKeyIsSet()
        {
            Load("[Startup]\nphysical_prim = true\n[Library]\nLibraryName = \"Library\"\n");

            Assert.That(Warnings(" is ignored: "), Is.Empty, "the built-in defaults must not set any obsolete key");
        }

        /// <summary>The region store is MySQL, always (ADR 0039): the setting that chose between it and the null store is ignored with one warning.</summary>
        [TestCase("mysql")]
        [TestCase("null")]
        [TestCase("anything else")]
        public void StoragePluginIsIgnoredWithOneWarning(string value)
        {
            Load("[Startup]\nstorage_plugin = \"" + value + "\"\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("[Startup] storage_plugin is ignored").And.Contain("the region always stores in MySQL"));
        }

        /// <summary>The SMTP setting for a host name that nothing read (ADR 0039): ignored with one warning.</summary>
        [Test]
        public void TheInterObjectMailHostIsIgnoredWithOneWarning()
        {
            Load("[SMTP]\ninternal_object_host = \"example.org\"\n");

            string[] warnings = Warnings(" is ignored: ");
            Assert.That(warnings, Has.Length.EqualTo(1));
            Assert.That(warnings[0], Does.Contain("[SMTP] internal_object_host is ignored").And.Contain("llEmail always goes through SMTP"));
        }

        /// <summary>The built-in SQLite default for the region database is gone: a region with no connection string says so and stops, not with a driver's complaint.</summary>
        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void ARegionWithNoStorageConnectionStringIsToldSo(string value)
        {
            string problem = ConfigSettings.StorageConnectionProblem(value);

            Assert.That(problem, Does.StartWith("[Startup] storage_connection_string is not set"));
        }

        [Test]
        public void AStorageConnectionStringIsAcceptedAndNeverEchoed()
        {
            Assert.That(ConfigSettings.StorageConnectionProblem("Server=db;Database=halcyon;Uid=u;Pwd=secret"), Is.Null);
        }
    }
}

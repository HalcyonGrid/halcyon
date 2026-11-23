using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Halcyon.Region.Framework.Interfaces;
using NUnit.Framework;

namespace Halcyon.Simulator.Tests
{
    /// <summary>
    /// The console commands the owner decided to delete (handoff brief 43 stage 5; ADR 0037 decision 5 of 2026-11-17 and the decision of 2026-11-18 on <c>show queues</c>) are not there: the XML and XML2 object
    /// formats and the <c>export</c> commander, the inventory archives, the <c>sun</c>, <c>wind</c> and <c>tree</c> commands, <c>trust reload</c> (the simulator's and the user server's), <c>terrain effect</c>, <c>show queues</c> and <c>show modules</c>,
    /// and the dead ones deleted before them. A command is registered by a string in the source (<c>AddCommand</c>, a commander, a format that builds the words), and every process is built from that source, so
    /// the scan over every file under <c>src</c> is a test of the simulator, the user server, the grid server and the messaging server together; the code that existed only for the commands is checked by type.
    /// </summary>
    [TestFixture]
    public sealed class RemovedConsoleCommandsTests
    {
        private static string Root()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Halcyon.slnx")))
                dir = Path.GetDirectoryName(dir);
            return dir ?? throw new InvalidOperationException("The repository root was not found.");
        }

        private static readonly Lazy<(string File, string Text)[]> s_sources = new Lazy<(string, string)[]>(() =>
        {
            string src = Path.Combine(Root(), "src");
            return Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Replace('\\', '/').Contains("/obj/") && !f.Replace('\\', '/').Contains("/bin/"))
                .Select(f => (Path.GetRelativePath(src, f), File.ReadAllText(f)))
                .ToArray();
        });

        // What each removed command's registration looks like in source: the words as a string literal, or the call that builds them.
        public static readonly string[] Registrations =
        {
            "\"save xml\"", "\"load xml\"", "\"save xml2\"", "\"load xml2\"", "\"save prims xml2\"",
            "new Commander(\"export\")",
            "\"load iar\"", "\"save iar\"",
            "\"tree plant\"", "\"tree active\"",
            "String.Format(\"sun {0}\"", "String.Format(\"wind {0} {1}\"", "String.Format(\"wind base wind_plugin {0}\"", "String.Format(\"wind base wind_update_rate\"",
            "AddCommand(this, String.Empty, \"sun\"", "AddCommand(this, \"sun\"", "AddCommand(this, String.Empty, \"wind\"", "AddCommand(this, \"wind\"",
            "\"trust reload\"",
            "new Command(\"effect\"",
            "\"show queues\"", "GetQueuesReport",
            // The owner's decision of 2026-11-18 (ADR 0037 "Console leftovers"): it edited every object of that name in every region, with no owner check.
            "\"edit scale\"", "HandleEditScale", "HandleEditCommand",
            // The owner's decision of 2026-11-18: the module list is fixed in RegionModuleCatalog and "modules list" prints the same. ("modules list" and "modules unload" stay.)
            "\"show modules\"",
            // The owner's decision of 2026-11-22 (brief 65 R7): it printed every packet to standard output past the log's redaction, unbounded.
            "\"debug packet\"",
            // Deleted before stage 5 (docs/admin-operations.md, "Not relevant, and dead"):
            "\"clear assets\"", "\"trace script\"", "\"Add-InventoryHost\"", "\"modules load\"", "\"test-inventory\"", "\"show threads\"", "\"show stats\"", "\"show assets\"",
        };

        [TestCaseSource(nameof(Registrations))]
        public void NoSourceFileRegistersTheCommand(string registration)
        {
            string[] found = s_sources.Value.Where(s => s.Text.Contains(registration, StringComparison.Ordinal)).Select(s => s.File).ToArray();

            Assert.That(found, Is.Empty, registration + " is a removed console command; it must not be registered by anything");
        }

        [Test]
        public void NoCommandIsRegisteredWithTheWordsOfAnyRemovedCommandWhateverTheCallLooksLike()
        {
            // The same, looser: any AddCommand call, whatever the spelling, whose words begin with a removed command's first words.
            Regex call = new Regex("AddCommand\\s*\\((?<args>[^;]*?)\\)\\s*;", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            Regex removedWords = new Regex("\"(save|load) (xml2?|iar|prims)\\b|\"(sun|wind)(\"| )|\"tree |\"trust |\"show queues|\"show modules|\"export", RegexOptions.CultureInvariant);

            List<string> found = new List<string>();
            foreach ((string file, string text) in s_sources.Value)
            {
                foreach (Match m in call.Matches(text))
                {
                    if (removedWords.IsMatch(m.Groups["args"].Value))
                        found.Add(file + ": " + Regex.Replace(m.Value, "\\s+", " ").Substring(0, Math.Min(120, Regex.Replace(m.Value, "\\s+", " ").Length)));
                }
            }

            Assert.That(found, Is.Empty);
        }

        [Test]
        public void TheCodeThatExistedOnlyForTheRemovedCommandsIsGone()
        {
            Assembly region = typeof(Halcyon.Region.Framework.Scenes.Scene).Assembly;

            // The inventory archiver module and its writer (the commands were its whole use), and the export commander's serializers.
            foreach (string gone in new[]
            {
                "Halcyon.Region.CoreModules.Avatar.Inventory.Archiver.InventoryArchiverModule",
                "Halcyon.Region.CoreModules.Avatar.Inventory.Archiver.InventoryArchiveWriteRequest",
                // The reader's path replication was kept for two integration tests and moved into that test project on 2026-11-18.
                "Halcyon.Region.CoreModules.Avatar.Inventory.Archiver.InventoryArchiveReadRequest",
                "Halcyon.Region.Framework.Interfaces.IInventoryArchiverModule",
                "Halcyon.Region.CoreModules.World.Serializer.IFileSerializer",
                "Halcyon.Region.CoreModules.World.Serializer.SerializeObjects",
                "Halcyon.Region.CoreModules.World.Serializer.SerializeTerrain",
                "Halcyon.Region.Modules.Terrain.Extensions.DefaultEffects.Effects.ChannelDigger",
            })
                Assert.That(region.GetType(gone), Is.Null, gone);

            // The file-based XML forms of the serializer, the sun's console setter, the terrain's plug-in installer.
            Assert.That(typeof(IRegionSerializerModule).GetMethods().Select(m => m.Name),
                Has.None.EqualTo("SavePrimsToXml").And.None.EqualTo("LoadPrimsFromXml").And.None.EqualTo("SaveNamedPrimsToXml2").And.None.EqualTo("SerializeRegion"));
            Assert.That(typeof(IRegionSerializerModule).GetMethods().SelectMany(m => m.GetParameters()).Select(p => p.Name), Has.None.EqualTo("fileName").And.None.EqualTo("saveDir"), "no method of the serializer takes a file or a directory any more");
            Assert.That(typeof(IRegionSerializerModule).GetMethods().Where(m => m.Name == "LoadPrimsFromXml2").Select(m => m.GetParameters().Length), Is.EqualTo(new[] { 3 }), "only the reader form of the xml2 loader remains: no overload takes a file name");
            Assert.That(typeof(IRegionSerializerModule).GetMethods().Where(m => m.Name == "SavePrimsToXml2").Select(m => m.GetParameters().Length), Is.EqualTo(new[] { 4 }), "and only the writer form of the saver");
            Assert.That(typeof(ISunModule).GetMethod("SetSunParameter"), Is.Null);
            Assert.That(typeof(ITerrainModule).GetMethod("InstallPlugin"), Is.Null);
            Assert.That(typeof(Halcyon.Region.Framework.Scenes.SceneManager).GetMethods().Select(m => m.Name),
                Has.None.EqualTo("SaveCurrentSceneToXml").And.None.EqualTo("LoadCurrentSceneFromXml").And.None.EqualTo("SaveCurrentSceneToXml2").And.None.EqualTo("LoadCurrentSceneFromXml2").And.None.EqualTo("SaveNamedPrimsToXml2"));
            Assert.That(typeof(Halcyon.Region.ClientStack.LindenUDP.LLClientView).GetMethod("Report"), Is.Null, "show queues printed this, and it returned an empty string");
        }

        [Test]
        public void TheCodeThatExistedOnlyForShowModulesIsGone()
        {
            // The scene's "modules" report (SceneBase.Show) was the other half of the command; the simulator's handler case went with the registration.
            Assert.That(typeof(Halcyon.Region.Framework.Scenes.SceneBase).GetMethod("Show"), Is.Null);

            string simulator = s_sources.Value.Single(s => s.File.Replace('\\', '/') == "Halcyon/HalcyonSimulator.cs").Text;
            Assert.That(simulator, Does.Not.Contain("The currently loaded shared modules are:"), "the show handler's modules case");
            Assert.That(simulator, Does.Contain("\"modules list\""), "modules list and modules unload stay");
            Assert.That(simulator, Does.Contain("\"modules unload\""));
        }

        /// <summary>
        /// The packet loggers are retired (owner, 2026-11-22): <c>debug packet</c> printed packets to standard output past the log's redaction, with no bound, and
        /// <c>[Statistics.Binary]</c> wrote circuit codes and packet types to files nothing reads. Nothing of either is left in the code.
        /// </summary>
        [Test]
        public void TheCodeThatExistedOnlyForThePacketLoggersIsGone()
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            Type view = typeof(Halcyon.Region.ClientStack.LindenUDP.LLClientView);
            Assert.That(view.GetMethod("DebugPacket", all), Is.Null, "debug packet's printer");
            Assert.That(view.GetMethod("SetDebugPacketLevel", all), Is.Null);
            Assert.That(view.GetField("m_debugPacketLevel", all), Is.Null);
            Assert.That(typeof(Halcyon.Framework.IClientAPI).GetMethod("SetDebugPacketLevel"), Is.Null);
            Assert.That(typeof(Halcyon.Region.Framework.Scenes.SceneManager).GetMethod("SetDebugPacketLevelOnCurrentScene"), Is.Null);

            Type server = typeof(Halcyon.Region.ClientStack.LindenUDP.LLUDPServer);
            Assert.That(server.GetMethod("LogPacketHeader", all), Is.Null, "the binary statistics' writer");
            Assert.That(server.GetField("PacketLog", all), Is.Null);
            Assert.That(server.GetNestedType("PacketLogger", all), Is.Null);
            Assert.That(server.GetField("m_shouldCollectStats", all), Is.Null);

            // No setting of the retired section is read (the loader only warns about the section: ObsoleteSettingsTests).
            string udpServer = s_sources.Value.Single(s => s.File.Replace('\\', '/') == "Halcyon.Region/ClientStack/LindenUDP/LLUDPServer.cs").Text;
            Assert.That(udpServer, Does.Not.Contain("collect_packet_headers").And.Not.Contain("packet_headers_period_seconds").And.Not.Contain("stats_dir"));
            Assert.That(udpServer, Does.Not.Contain("Statistics.Binary"));
        }

        [Test]
        public void TheCodeThatExistedOnlyForEditScaleIsGone()
        {
            Assert.That(typeof(Halcyon.Region.Framework.Scenes.Scene).GetMethod("HandleEditCommand"), Is.Null);
            Assert.That(typeof(Halcyon.Region.Framework.Scenes.SceneManager).GetMethod("HandleEditCommandOnCurrentScene"), Is.Null);
        }

        [Test]
        public void TheLocalConsoleKeepsItsSceneSwitchesCommandAndSharesTheSceneMethodWithTheTypedRoute()
        {
            // The command stays for a developer at the terminal (there is no remote console); it calls the one Scene method the route calls.
            string simulator = s_sources.Value.Single(s => s.File.Replace('\\', '/') == "Halcyon/HalcyonSimulator.cs").Text;
            string route = s_sources.Value.Single(s => s.File.Replace('\\', '/') == "Halcyon/Startup/SimulatorDebugRoutes.cs").Text;

            Assert.That(simulator, Does.Contain("SetSceneSwitches"));
            Assert.That(route, Does.Contain("SetSceneSwitches"));
        }

        [Test]
        public void TheCatalogNoLongerListsTheInventoryArchiverModule()
        {
            Assert.That(RegionModuleCatalog.RegionModules.Select(e => e.Type).Concat(RegionModuleCatalog.LegacyRegionModules).Select(t => t.FullName), Has.None.Contains("InventoryArchiver"));
        }
    }
}
